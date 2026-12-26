namespace VolumeControl.Audio;

/// Something with a level the UI can draw. Take* return the peak since the previous call.
public interface ILevelSource
{
    float TakeIn();
    float TakeOut();
    float Ceiling { get; }
}

/// Peak that the audio thread raises and the UI thread collects.
public sealed class PeakCell
{
    float _v;
    public void Push(float v) { if (v > Volatile.Read(ref _v)) Volatile.Write(ref _v, v); }
    public float Take() => Interlocked.Exchange(ref _v, 0);
}

/// One application in the mixer; may own several Windows audio sessions.
/// The UI writes the settings, the audio thread reads them on its next pass.
public sealed class Channel(string key, string? exePath, bool isSystem) : ILevelSource
{
    public string Key { get; } = key;
    public string? ExePath { get; } = exePath;
    public bool IsSystem { get; } = isSystem;

    public volatile float Volume = 1;
    public volatile bool Muted;
    public volatile bool LimitOn;
    public volatile float Limit = 0.2f;
    public volatile bool MuteInBackground;
    /// Not counted in, nor turned down by, the system-wide limit.
    public volatile bool SkipGlobal;

    /// Device picked for this app, null = follows the default one. Change it with AudioEngine.SetOutput.
    public volatile string? Output;

    public volatile bool Active;
    /// Loudest this app can get right now (system volume x app volume), on the slider scale.
    public volatile float CeilingLevel;
    public readonly PeakCell In = new(), Out = new();

    public float Ceiling => CeilingLevel;
    public float TakeIn() => In.Take();
    public float TakeOut() => Out.Take();

    internal readonly List<Session> Sessions = [];
    internal readonly GainEnvelope Envelope = new();
    /// While it moves to another device it may briefly have no session; it must not lose its volume then.
    internal long KeepUntil;
    internal float Level; // amplitude before limiting, this pass
    internal bool EffectiveMute;
}

internal sealed class Session(Device device, string id, int pid, IAudioSessionControl2 ctl)
{
    public readonly Device Device = device;
    public readonly string Id = id;
    public readonly int Pid = pid;
    public readonly IAudioSessionControl2 Control = ctl;
    public readonly IAudioMeterInformation Meter = (IAudioMeterInformation)ctl;
    public readonly ISimpleAudioVolume Vol = (ISimpleAudioVolume)ctl;
    public float LastVolume;
    public bool LastMute;
    public bool Seen;
}

internal sealed class Device
{
    public required string Id;
    public required string Name;
    public required IAudioEndpointVolume Volume;
    public required IAudioSessionManager2 Manager;
    public float Scalar, Amplitude;
    public bool Muted;
    public bool Seen;
}

public sealed record DeviceInfo(string Id, string Name, bool IsDefault);
