using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using VolumeControl.Audio;

namespace VolumeControl;

public sealed class AppPrefs
{
    public bool LimitOn { get; set; }
    /// Null until the user first turns the limit on: it then starts at the volume they are using.
    public float? Limit { get; set; }
    public bool MuteInBackground { get; set; }
    public bool SkipGlobal { get; set; }
}

public sealed class Settings
{
    /// "pl", "en", or null to follow Windows.
    public string? Language { get; set; }
    public bool GlobalLimitOn { get; set; }
    public float? GlobalLimit { get; set; }
    public ReleaseSpeed Release { get; set; } = ReleaseSpeed.Normal;
    public bool HideWindowsIcon { get; set; }
    public bool Pinned { get; set; }
    public Dictionary<string, string> Hotkeys { get; set; } = [];
    public Dictionary<string, AppPrefs> Apps { get; set; } = [];

    /// VOLUMECONTROL_DATA lets tests run without touching the real settings.
    public static readonly string Folder = Environment.GetEnvironmentVariable("VOLUMECONTROL_DATA") is { Length: > 0 } d ? d : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "VolumeControl");
    public static string JournalPath => Path.Combine(Folder, "volumes.json");
    static string FilePath => Path.Combine(Folder, "settings.json");
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
    readonly Lock _lock = new();
    Timer? _timer;

    public static Settings Load()
    {
        Directory.CreateDirectory(Folder);
        try
        {
            if (File.Exists(FilePath)) return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath), Json) ?? new();
        }
        catch (Exception e)
        {
            Log(e);
            try { File.Copy(FilePath, FilePath + ".bak", true); } catch { }
        }
        return new();
    }

    /// Called from both the UI and the audio thread.
    public AppPrefs? For(string key) { lock (_lock) return Apps.GetValueOrDefault(key); }

    public void Edit(string key, Action<AppPrefs> change)
    {
        lock (_lock)
        {
            if (!Apps.TryGetValue(key, out var p)) Apps[key] = p = new();
            change(p);
        }
        SaveSoon();
    }

    public void SaveSoon()
    {
        _timer ??= new Timer(_ => Save());
        _timer.Change(400, Timeout.Infinite);
    }

    public void Save()
    {
        lock (_lock)
        {
            try
            {
                var tmp = FilePath + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json));
                File.Move(tmp, FilePath, true);
            }
            catch (Exception e) { Log(e); }
        }
    }

    static string _lastLog = "";
    public static void Log(Exception e)
    {
        try
        {
            string text = e.ToString();
            if (text == _lastLog) return;
            _lastLog = text;
            var path = Path.Combine(Folder, "log.txt");
            if (File.Exists(path) && new FileInfo(path).Length > 500_000) File.Delete(path);
            File.AppendAllText(path, $"{DateTime.Now:s} {text}\n\n");
        }
        catch { }
    }
}
