using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace VolumeControl.Audio;

/// Owns every Core Audio object on one dedicated high-priority thread: tracks devices and sessions,
/// applies volumes and runs the limiter. It only writes a session volume when it has to change.
public sealed class AudioEngine : IDisposable
{
    public sealed record SavedVolume(float Volume, bool Muted);

    sealed class MixLevels(AudioEngine e) : ILevelSource
    {
        public readonly PeakCell In = new(), Out = new();
        public float Ceiling => e.MasterMuted ? 0 : e.MasterVolume;
        public float TakeIn() => In.Take();
        public float TakeOut() => Out.Take();
    }

    // Settings: written by the UI, read by the audio thread.
    public volatile bool GlobalLimitOn;
    public volatile float GlobalLimit = 0.2f;
    public volatile ReleaseSpeed Release = ReleaseSpeed.Normal;
    public volatile bool UiVisible;

    // State: written by the audio thread.
    public volatile float MasterVolume;
    public volatile bool MasterMuted;
    public volatile bool HasDevice;
    public volatile IReadOnlyList<Channel> Channels = [];
    public volatile IReadOnlyList<DeviceInfo> Devices = [];
    /// True while anything is being turned down.
    public volatile bool Limiting;
    public ILevelSource Mix => _mix;

    /// Raised on the audio thread when a channel appears, before it is first processed.
    public Action<Channel>? ConfigureChannel;
    /// Raised on the audio thread when apps, devices or the master volume changed.
    public event Action? Changed;
    public Action<Exception>? Error;

    static readonly Guid OurContext = new("5b0e2f0a-6f0e-4b7c-9a37-0d3d5c0f7a11");
    static readonly string OwnKey = KeyFor(Environment.ProcessPath ?? ""); // opening the mixer must not mute the game
    const float VolumeEpsilon = 0.0015f;

    readonly MixLevels _mix;
    readonly string? _journalPath;
    readonly ConcurrentQueue<Action> _commands = new();
    readonly AutoResetEvent _wake = new(false);
    readonly Dictionary<string, Device> _devices = [];
    readonly Dictionary<string, Channel> _channels = [];
    readonly Dictionary<string, SavedVolume> _remembered = [];
    readonly Callbacks _callbacks;
    readonly Thread _thread;
    IMMDeviceEnumerator _enumerator = null!;
    Device? _default;
    volatile bool _stop, _rescan = true;
    float[] _levels = new float[16];
    string _journalJson = "";
    double _journalAt;

    public AudioEngine(string? journalPath)
    {
        _mix = new(this);
        _journalPath = journalPath;
        _callbacks = new(this);
        _thread = new Thread(Run) { IsBackground = true, Name = "Audio engine", Priority = ThreadPriority.Highest };
        _thread.SetApartmentState(ApartmentState.MTA);
    }

    public void Start() => _thread.Start();
    public void Wake() => _wake.Set();
    void Post(Action a) { _commands.Enqueue(a); _wake.Set(); }

    public void SetMaster(float level) => Post(() =>
    {
        if (_default == null) return;
        level = Math.Clamp(level, 0, 1);
        _default.Volume.SetMasterVolumeLevelScalar(level, OurContext);
        if (level > 0 && _default.Muted) _default.Volume.SetMute(false, OurContext);
    });

    public void SetMasterMute(bool mute) => Post(() => _default?.Volume.SetMute(mute, OurContext));

    public void SetDefaultDevice(string id) => Post(() =>
    {
        var policy = (IPolicyConfig)new PolicyConfigClass();
        policy.SetDefaultEndpoint(id, AudioNative.RoleConsole);
        policy.SetDefaultEndpoint(id, AudioNative.RoleMultimedia);
        Marshal.FinalReleaseComObject(policy);
        _rescan = true;
    });

    /// Makes one app play on the given device, or on whichever is the default when null.
    public void SetOutput(Channel c, string? deviceId) => Post(() =>
    {
        c.KeepUntil = Environment.TickCount64 + 6000;
        foreach (int pid in c.Sessions.Select(s => s.Pid).Distinct())
        {
            try { AppRouting.Set(pid, deviceId); }
            catch (Exception e) { if (AudioNative.ProcessPath(pid) != null) Error?.Invoke(e); } // else it has just quit
        }
        _rescan = true;
    });

    public string? ForegroundKey()
    {
        AudioNative.GetWindowThreadProcessId(AudioNative.GetForegroundWindow(), out int pid);
        return AudioNative.ProcessPath(pid) is { } p ? KeyFor(p) : null;
    }

    /// File name only, so settings survive apps that update into a new versioned folder.
    static string KeyFor(string path) => Path.GetFileName(path).ToLowerInvariant();

    void Run()
    {
        int task = 0;
        AudioNative.AvSetMmThreadCharacteristicsW("Pro Audio", ref task); // keeps us responsive when a game eats the CPU
        using var timer = new ManualResetEvent(false);
        var h = AudioNative.CreateWaitableTimerExW(0, 0, 2 /* high resolution */, 0x1F0003);
        if (h == 0) h = AudioNative.CreateWaitableTimerExW(0, 0, 0, 0x1F0003);
        timer.SafeWaitHandle = new SafeWaitHandle(h, true);
        WaitHandle[] waits = [timer, _wake];

        LoadJournal();
        _enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorClass();
        _enumerator.RegisterEndpointNotificationCallback(_callbacks);

        var clock = Stopwatch.StartNew();
        double last = 0, nextScan = 0, nextSlow = 0, lastSound = -10;
        while (!_stop)
        {
            double now = clock.Elapsed.TotalSeconds;
            int waitMs;
            try
            {
                while (_commands.TryDequeue(out var c)) c();
                if (_rescan || now >= nextScan)
                {
                    _rescan = false;
                    nextScan = now + 4;
                    Rescan();
                    nextSlow = 0;
                }
                bool slow = now >= nextSlow;
                if (slow) nextSlow = now + 0.05;
                bool limiting = Tick(now, Math.Min(now - last, 0.25), slow, out bool sound);
                if (sound) lastSound = now;
                // Fast only while there is something to protect against.
                waitMs = limiting ? (now - lastSound < 3 ? 4 : 12) : UiVisible ? 15 : 200;
                SaveJournal(now);
            }
            catch (Exception e)
            {
                Error?.Invoke(e);
                _rescan = true;
                waitMs = 500;
            }
            last = now;
            AudioNative.SetWaitableTimer(h, -waitMs * 10_000L, 0, 0, 0, false);
            WaitHandle.WaitAny(waits);
        }

        try { RestoreEverything(); } catch (Exception e) { Error?.Invoke(e); }
        _enumerator.UnregisterEndpointNotificationCallback(_callbacks);
    }

    /// Returns true when any limit is switched on.
    bool Tick(double now, double dt, bool slow, out bool sound)
    {
        sound = false;
        bool globalOn = GlobalLimitOn, anyLimit = globalOn, needForeground = false;
        foreach (var c in _channels.Values)
        {
            anyLimit |= c.LimitOn;
            needForeground |= c.MuteInBackground;
        }

        foreach (var d in _devices.Values)
        {
            if (!anyLimit && !slow) break;
            if (d.Volume.GetMasterVolumeLevel(out float db) < 0) { _rescan = true; continue; }
            d.Volume.GetMasterVolumeLevelScalar(out d.Scalar);
            d.Volume.GetMute(out d.Muted);
            d.Amplitude = d.Muted || d.Scalar <= 0 ? 0 : Loudness.FromDecibels(db);
        }
        if (_default is { } def && (Math.Abs(def.Scalar - MasterVolume) > 0.0005f || def.Muted != MasterMuted))
        {
            MasterVolume = def.Scalar;
            MasterMuted = def.Muted;
            Changed?.Invoke();
        }

        string? foreground = needForeground && slow ? ForegroundKey() : null;
        if (_levels.Length < _channels.Count) _levels = new float[_channels.Count * 2];

        // Pass 1: how loud would every app be with nothing limited?
        int n = 0;
        foreach (var c in _channels.Values)
        {
            if (slow) PickUpExternalChanges(c);
            if (!c.MuteInBackground) c.EffectiveMute = c.Muted;
            else if (slow && foreground != OwnKey) c.EffectiveMute = c.Muted || (foreground != null && foreground != c.Key);

            float raw = 0, loudestDevice = 0, loudestActive = 0;
            bool active = false;
            foreach (var s in c.Sessions)
            {
                if (slow)
                {
                    int hr = s.Control.GetState(out int state);
                    if (hr < 0 || state == 2) { _rescan = true; continue; }
                    if (state == 1) { active = true; loudestActive = Math.Max(loudestActive, s.Device.Amplitude); }
                }
                if (s.Meter.GetPeakValue(out float peak) >= 0) raw += peak * s.Device.Amplitude;
                loudestDevice = Math.Max(loudestDevice, s.Device.Amplitude);
            }
            if (slow)
            {
                c.Active = active;
                c.CeilingLevel = c.EffectiveMute ? 0 : Loudness.FromAmplitude((active ? loudestActive : loudestDevice) * c.Volume);
            }
            if (raw > 0) sound = true;
            c.Level = c.EffectiveMute ? 0 : raw * c.Volume;
            if (!c.SkipGlobal) _levels[n++] = c.LimitOn ? Math.Min(c.Level, Loudness.ToAmplitude(c.Limit)) : c.Level;
        }
        float shared = globalOn ? GainEnvelope.SharedCap(_levels.AsSpan(0, n), Loudness.ToAmplitude(GlobalLimit)) : float.PositiveInfinity;

        // Pass 2: turn down whatever is over its limit.
        float mixIn = 0, mixOut = 0;
        bool limitingNow = false;
        var release = Release;
        foreach (var c in _channels.Values)
        {
            float cap = Math.Min(c.SkipGlobal ? float.PositiveInfinity : shared, c.LimitOn ? Loudness.ToAmplitude(c.Limit) : float.PositiveInfinity);
            float gain = c.Envelope.Update(c.Level, cap, now, dt, release);
            if (!anyLimit && gain < 1) { c.Envelope.Reset(); gain = 1; }
            limitingNow |= gain < 0.97f;

            float want = Math.Clamp(c.Volume * gain, 0, 1);
            foreach (var s in c.Sessions) Apply(s, want, c.EffectiveMute, gain >= 1);

            float o = c.Level * gain;
            if (!c.SkipGlobal) { mixIn += c.Level; mixOut += o; }
            c.In.Push(Loudness.FromAmplitude(c.Level));
            c.Out.Push(Loudness.FromAmplitude(o));
        }
        _mix.In.Push(Loudness.FromAmplitude(mixIn));
        _mix.Out.Push(Loudness.FromAmplitude(mixOut));
        if (limitingNow != Limiting) { Limiting = limitingNow; Changed?.Invoke(); }
        return anyLimit;
    }

    static void Apply(Session s, float want, bool mute, bool exact)
    {
        float diff = Math.Abs(want - s.LastVolume);
        // While ramping, skip inaudible steps (under ~0.1 dB) to save calls into the audio service.
        if (want < s.LastVolume ? diff > 1e-5f : diff > (exact ? 1e-5f : s.LastVolume * 0.01f))
        {
            s.Vol.SetMasterVolume(want, OurContext);
            s.LastVolume = want;
        }
        if (mute != s.LastMute)
        {
            s.Vol.SetMute(mute, OurContext);
            s.LastMute = mute;
        }
    }

    /// Someone moved this app's slider elsewhere (the app itself, sndvol...): adopt it as the user's choice.
    static void PickUpExternalChanges(Channel c)
    {
        foreach (var s in c.Sessions)
        {
            if (s.Vol.GetMasterVolume(out float v) >= 0 && Math.Abs(v - s.LastVolume) > VolumeEpsilon)
            {
                s.LastVolume = v;
                c.Volume = v;
            }
            if (s.Vol.GetMute(out bool m) >= 0 && m != s.LastMute)
            {
                s.LastMute = m;
                c.Muted = m;
            }
        }
    }

    void Rescan()
    {
        foreach (var d in _devices.Values) d.Seen = false;
        if (_enumerator.EnumAudioEndpoints(AudioNative.Render, AudioNative.StateActive, out var list) >= 0)
        {
            list.GetCount(out int count);
            for (int i = 0; i < count; i++)
            {
                if (list.Item(i, out var dev) < 0 || dev.GetId(out string id) < 0) continue;
                if (_devices.TryGetValue(id, out var known)) { known.Seen = true; continue; }
                if (OpenDevice(dev, id) is { } added) _devices[id] = added;
            }
        }
        foreach (var gone in _devices.Values.Where(d => !d.Seen).ToList())
        {
            _devices.Remove(gone.Id);
            gone.Volume.UnregisterControlChangeNotify(_callbacks);
            gone.Manager.UnregisterSessionNotification(_callbacks);
        }

        string? defId = _enumerator.GetDefaultAudioEndpoint(AudioNative.Render, AudioNative.RoleMultimedia, out var defDev) >= 0
            && defDev.GetId(out string did) >= 0 ? did : null;
        _default = defId != null ? _devices.GetValueOrDefault(defId) : null;
        HasDevice = _default != null;

        foreach (var c in _channels.Values) foreach (var s in c.Sessions) s.Seen = false;
        foreach (var d in _devices.Values) ScanSessions(d);

        foreach (var c in _channels.Values.ToList())
        {
            foreach (var s in c.Sessions)
                // The app quit while turned down, and Windows will remember that level for it. Note the real one.
                if (!s.Seen && (Math.Abs(s.LastVolume - c.Volume) > VolumeEpsilon || s.LastMute != c.Muted))
                    _remembered[c.Key] = new(c.Volume, c.Muted);
            c.Sessions.RemoveAll(s => !s.Seen);
            foreach (var s in c.Sessions)
                if (!c.IsSystem && AppRouting.TryGet(s.Pid, out var output)) { c.Output = output; break; }
            if (c.Sessions.Count == 0 && Environment.TickCount64 >= c.KeepUntil) _channels.Remove(c.Key);
        }

        var channels = _channels.Values.ToArray();
        var devices = _devices.Values.Select(d => new DeviceInfo(d.Id, d.Name, d == _default)).OrderBy(d => d.Name).ToArray();
        if (!channels.SequenceEqual(Channels) || !devices.SequenceEqual(Devices))
        {
            Channels = channels;
            Devices = devices;
            Changed?.Invoke();
        }
    }

    Device? OpenDevice(IMMDevice dev, string id)
    {
        var vol = dev.Activate<IAudioEndpointVolume>();
        var mgr = dev.Activate<IAudioSessionManager2>();
        if (vol == null || mgr == null) return null;
        string name = "Audio";
        if (dev.OpenPropertyStore(0, out var props) >= 0 && props.GetValue(AudioNative.FriendlyName, out var pv) >= 0)
        {
            if (pv.Vt == 31) name = Marshal.PtrToStringUni(pv.P1) ?? name;
            AudioNative.PropVariantClear(ref pv);
        }
        vol.RegisterControlChangeNotify(_callbacks);
        mgr.RegisterSessionNotification(_callbacks);
        return new Device { Id = id, Name = name, Volume = vol, Manager = mgr, Seen = true };
    }

    void ScanSessions(Device d)
    {
        if (d.Manager.GetSessionEnumerator(out var sessions) < 0) return;
        sessions.GetCount(out int count);
        for (int i = 0; i < count; i++)
        {
            if (sessions.GetSession(i, out var o) < 0 || o is not IAudioSessionControl2 ctl) continue;
            if (ctl.GetState(out int state) < 0 || state == 2) continue;
            if (ctl.GetSessionInstanceIdentifier(out string sid) < 0) continue;

            Session? known = null;
            foreach (var c in _channels.Values)
                if ((known = c.Sessions.Find(s => s.Device == d && s.Id == sid)) != null) break;
            if (known != null) { known.Seen = true; continue; }

            bool system = ctl.IsSystemSoundsSession() == 0;
            ctl.GetProcessId(out int pid);
            string? path = system ? null : AudioNative.ProcessPath(pid);
            if (!system && path == null) continue; // process already gone
            AddSession(new Session(d, sid, pid, ctl) { Seen = true }, system ? "system" : KeyFor(path!), path, system);
        }
    }

    void AddSession(Session s, string key, string? path, bool system)
    {
        s.Vol.GetMasterVolume(out s.LastVolume);
        s.Vol.GetMute(out s.LastMute);
        if (!_channels.TryGetValue(key, out var c))
        {
            c = new Channel(key, path, system) { Volume = s.LastVolume, Muted = s.LastMute };
            if (_remembered.Remove(key, out var saved)) { c.Volume = saved.Volume; c.Muted = saved.Muted; }
            c.EffectiveMute = c.Muted;
            ConfigureChannel?.Invoke(c);
            _channels[key] = c;
        }
        c.Sessions.Add(s);
    }

    // ---- Leaving no trace: Windows persists session volumes, so a level we lowered must never outlive us. ----

    void RestoreEverything()
    {
        foreach (var c in _channels.Values)
            foreach (var s in c.Sessions) Apply(s, c.Volume, c.Muted, true);
        WriteJournal(JsonSerializer.Serialize(_remembered));
    }

    void LoadJournal()
    {
        try
        {
            if (_journalPath == null || !File.Exists(_journalPath)) return;
            foreach (var (k, v) in JsonSerializer.Deserialize<Dictionary<string, SavedVolume>>(File.ReadAllText(_journalPath)) ?? [])
                _remembered[k] = v;
        }
        catch (Exception e) { Error?.Invoke(e); }
    }

    /// Notes the real volume of every app we may be holding down, in case we get killed.
    void SaveJournal(double now)
    {
        if (_journalPath == null || now < _journalAt) return;
        _journalAt = now + 1;
        var all = new Dictionary<string, SavedVolume>(_remembered);
        foreach (var c in _channels.Values)
            if (GlobalLimitOn || c.LimitOn || c.MuteInBackground) all[c.Key] = new(c.Volume, c.Muted);
        string json = JsonSerializer.Serialize(all);
        if (json == _journalJson) return;
        _journalJson = json;
        ThreadPool.QueueUserWorkItem(_ => { if (!_stop) WriteJournal(json); });
    }

    void WriteJournal(string json)
    {
        if (_journalPath == null) return;
        lock (_commands)
        {
            try { File.WriteAllText(_journalPath, json); }
            catch (Exception e) { Error?.Invoke(e); }
        }
    }

    public void Dispose()
    {
        if (_stop) return;
        _stop = true;
        _wake.Set();
        if (_thread.IsAlive) _thread.Join(2000);
    }

    /// Windows calls these on its own threads; they only flag work for ours.
    [ComVisible(true)]
    sealed class Callbacks(AudioEngine e) : IMMNotificationClient, IAudioEndpointVolumeCallback, IAudioSessionNotification
    {
        int Rescan() { e._rescan = true; e._wake.Set(); return 0; }
        public int OnDeviceStateChanged(string id, int state) => Rescan();
        public int OnDeviceAdded(string id) => Rescan();
        public int OnDeviceRemoved(string id) => Rescan();
        public int OnDefaultDeviceChanged(int flow, int role, string? id) => Rescan();
        public int OnPropertyValueChanged(string id, PropertyKey key) => 0;
        public int OnSessionCreated(IntPtr session) => Rescan();
        public int OnNotify(IntPtr data) { e._wake.Set(); return 0; }
    }
}
