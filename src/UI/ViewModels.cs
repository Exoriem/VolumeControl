using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VolumeControl.Audio;

namespace VolumeControl.UI;

public abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    protected void Raise([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new(name));
    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Raise(name);
        return true;
    }

    /// Segoe MDL2 glyph for a volume state.
    public static string SpeakerGlyph(double volume, bool muted) =>
        muted ? "\uE74F" : volume <= 0 ? "\uE992" : volume < 34 ? "\uE993" : volume < 67 ? "\uE994" : "\uE995";

    /// First limit = the volume in use right now: nothing changes yet, and turning the volume up becomes safe.
    protected static float StartingLimit(float level) => Math.Clamp(MathF.Round(level * 100) / 100, 0.01f, 1);
}

public sealed class RowModel : Observable
{
    readonly AudioEngine _engine;
    readonly Settings _settings;
    double _volume, _limit;
    bool _muted, _active;

    public Channel Channel { get; }
    readonly string _name;
    public string Name => Channel.IsSystem ? Loc.T("SystemSounds") : _name;
    public void Relabel() => Raise(nameof(Name));
    public ImageSource? Icon { get; }

    public RowModel(Channel c, AudioEngine engine, Settings settings)
    {
        (Channel, _engine, _settings) = (c, engine, settings);
        (_name, Icon) = AppInfo.Get(c);
        _volume = Math.Round(c.Volume * 100);
        _limit = Math.Round(c.Limit * 100);
        _muted = c.Muted;
        _active = c.Active;
        Sync();
    }

    /// Picks up changes made outside our window.
    public void Sync()
    {
        double v = Math.Round(Channel.Volume * 100);
        if (Set(ref _volume, v, nameof(Volume))) Raise(nameof(Glyph));
        if (Set(ref _muted, Channel.Muted, nameof(Muted))) Raise(nameof(Glyph));
        Set(ref _active, Channel.Active, nameof(Active));
        var device = Channel.Output is { } id ? _engine.Devices.FirstOrDefault(d => d.Id == id) : null;
        Set(ref _output, device?.Name, nameof(Output));
        Set(ref _outputShort, device == null ? null : ShortName(device), nameof(OutputShort));
    }

    /// "Headphones (Realtek(R) Audio)" is just "Headphones", unless two devices are called that.
    string ShortName(DeviceInfo device)
    {
        static string Cut(string n) => n.IndexOf(" (") is > 0 and var i ? n[..i] : n;
        string name = Cut(device.Name);
        return _engine.Devices.Count(d => Cut(d.Name) == name) > 1 ? device.Name : name;
    }

    string? _output, _outputShort;
    /// The device picked for this app; null when it follows the default one.
    public string? Output => _output;
    public string? OutputShort => _outputShort;

    public double Volume
    {
        get => _volume;
        set
        {
            value = Math.Clamp(value, 0, 100);
            if (!Set(ref _volume, value)) return;
            Channel.Volume = (float)(value / 100);
            if (value > 0) Muted = false;
            _engine.Wake();
            Raise(nameof(Glyph));
        }
    }

    public bool Muted
    {
        get => _muted;
        set { if (!Set(ref _muted, value)) return; Channel.Muted = value; _engine.Wake(); Raise(nameof(Glyph)); }
    }

    public string Glyph => SpeakerGlyph(_volume, _muted);
    public bool Active => _active;

    public bool LimitOn
    {
        get => Channel.LimitOn;
        set
        {
            if (value == Channel.LimitOn) return;
            var prefs = _settings.For(Channel.Key);
            if (value && prefs?.Limit == null) Limit = StartingLimit(Channel.Muted ? _engine.MasterVolume : Channel.CeilingLevel) * 100;
            Channel.LimitOn = value;
            _settings.Edit(Channel.Key, p => p.LimitOn = value);
            _engine.Wake();
            Raise();
        }
    }

    public double Limit
    {
        get => _limit;
        set
        {
            value = Math.Clamp(value, 1, 100);
            Set(ref _limit, value);
            Channel.Limit = (float)(value / 100);
            _settings.Edit(Channel.Key, p => p.Limit = Channel.Limit);
            _engine.Wake();
        }
    }

    public bool MuteInBackground
    {
        get => Channel.MuteInBackground;
        set { Channel.MuteInBackground = value; _settings.Edit(Channel.Key, p => p.MuteInBackground = value); _engine.Wake(); Raise(); }
    }

    public bool SkipGlobal
    {
        get => Channel.SkipGlobal;
        set { Channel.SkipGlobal = value; _settings.Edit(Channel.Key, p => p.SkipGlobal = value); _engine.Wake(); Raise(); }
    }
}

public sealed class MixerModel : Observable
{
    public AudioEngine Engine { get; }
    readonly Settings _settings;
    double _volume, _limit;
    bool _muted;
    string _device = "";

    public ObservableCollection<RowModel> Rows { get; } = [];
    public ILevelSource Mix => Engine.Mix;

    public MixerModel(AudioEngine engine, Settings settings)
    {
        (Engine, _settings) = (engine, settings);
        _limit = Math.Round((settings.GlobalLimit ?? 0.2f) * 100);
        Sync();
        Loc.Changed += () => { Sync(); foreach (var row in Rows) row.Relabel(); };
    }

    public void Sync()
    {
        if (Set(ref _volume, Math.Round(Engine.MasterVolume * 100), nameof(Volume))) Raise(nameof(Glyph));
        if (Set(ref _muted, Engine.MasterMuted, nameof(Muted))) Raise(nameof(Glyph));
        Set(ref _device, Engine.Devices.FirstOrDefault(d => d.IsDefault)?.Name ?? Loc.T("NoDevice"), nameof(Device));

        var live = Engine.Channels;
        for (int i = Rows.Count - 1; i >= 0; i--) if (!live.Contains(Rows[i].Channel)) Rows.RemoveAt(i);
        foreach (var c in live)
        {
            if (Rows.Any(r => r.Channel == c)) continue;
            var row = new RowModel(c, Engine, _settings);
            int at = 0;
            while (at < Rows.Count && Before(Rows[at], row)) at++;
            Rows.Insert(at, row);
        }
        foreach (var r in Rows) r.Sync();
        Set(ref _empty, Rows.Count == 0, nameof(Empty));
    }

    static bool Before(RowModel a, RowModel b) =>
        a.Channel.IsSystem != b.Channel.IsSystem ? b.Channel.IsSystem : string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase) <= 0;

    bool _empty = true;
    public bool Empty => _empty;
    public string Device => _device;
    public string Glyph => SpeakerGlyph(_volume, _muted);

    public double Volume
    {
        get => _volume;
        set
        {
            value = Math.Clamp(value, 0, 100);
            if (!Set(ref _volume, value)) return;
            Engine.SetMaster((float)(value / 100));
            Raise(nameof(Glyph));
        }
    }

    public bool Muted
    {
        get => _muted;
        set { if (!Set(ref _muted, value)) return; Engine.SetMasterMute(value); Raise(nameof(Glyph)); }
    }

    public bool LimitOn
    {
        get => Engine.GlobalLimitOn;
        set
        {
            if (value == Engine.GlobalLimitOn) return;
            if (value && _settings.GlobalLimit == null) Limit = StartingLimit(Engine.MasterVolume) * 100;
            Engine.GlobalLimitOn = _settings.GlobalLimitOn = value;
            _settings.SaveSoon();
            Engine.Wake();
            Raise();
        }
    }

    public double Limit
    {
        get => _limit;
        set
        {
            value = Math.Clamp(value, 1, 100);
            Set(ref _limit, value);
            Engine.GlobalLimit = (float)(value / 100);
            _settings.GlobalLimit = Engine.GlobalLimit;
            _settings.SaveSoon();
            Engine.Wake();
        }
    }
}

static partial class AppInfo
{
    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int PrivateExtractIconsW(string file, int index, int cx, int cy, out IntPtr icon, out int id, int count, int flags);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool DestroyIcon(IntPtr h);

    static readonly Dictionary<string, (string, ImageSource?)> Cache = [];

    public static (string name, ImageSource? icon) Get(Channel c)
    {
        if (c.IsSystem) return ("", null);
        if (c.ExePath is not { } path) return (c.Key, null);
        if (Cache.TryGetValue(path, out var hit)) return hit;
        string name = Path.GetFileNameWithoutExtension(path);
        try { if (FileVersionInfo.GetVersionInfo(path).FileDescription?.Trim() is { Length: > 0 } d) name = d; } catch { }
        ImageSource? icon = null;
        try
        {
            if (PrivateExtractIconsW(path, 0, 48, 48, out var h, out _, 1, 0) > 0 && h != 0)
            {
                icon = Imaging.CreateBitmapSourceFromHIcon(h, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                icon.Freeze();
                DestroyIcon(h);
            }
        }
        catch { }
        return Cache[path] = (name, icon);
    }
}
