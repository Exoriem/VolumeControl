using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using VolumeControl.Audio;
using VolumeControl.Shell;
using VolumeControl.UI;

namespace VolumeControl;

public partial class App : Application
{
    [LibraryImport("user32.dll")] private static partial int AllowSetForegroundWindow(int pid);

    public static bool Quitting { get; private set; }

    Mutex? _single;
    Settings _settings = null!;
    AudioEngine _engine = null!;
    MixerModel _model = null!;
    TrayIcon _tray = null!;
    MixerWindow _window = null!;
    bool _trayDirty;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var show = new EventWaitHandle(false, EventResetMode.AutoReset, "VolumeControl.Show");
        _single = new Mutex(true, "VolumeControl.Single", out bool first);
        var quit = new EventWaitHandle(false, EventResetMode.AutoReset, "VolumeControl.Quit");
        bool quitAsked = e.Args.Contains("--quit");
        if (first && quitAsked) { Quitting = true; Shutdown(); return; }
        // This process was just started by the user, so it may pass on its right to come to the front.
        if (!first) { AllowSetForegroundWindow(-1); (quitAsked ? quit : show).Set(); Quitting = true; Shutdown(); return; }

        DispatcherUnhandledException += (_, x) => { Settings.Log(x.Exception); x.Handled = true; };
        AppDomain.CurrentDomain.UnhandledException += (_, x) => { if (x.ExceptionObject is Exception ex) Settings.Log(ex); _engine?.Dispose(); };

        _settings = Settings.Load();
        Loc.Use(_settings.Language);
        _engine = new AudioEngine(Settings.JournalPath)
        {
            GlobalLimitOn = _settings.GlobalLimitOn,
            GlobalLimit = _settings.GlobalLimit ?? 0.2f,
            Release = _settings.Release,
            Error = Settings.Log,
            ConfigureChannel = c =>
            {
                if (_settings.For(c.Key) is not { } p) return;
                c.LimitOn = p.LimitOn;
                c.Limit = p.Limit ?? 0.2f;
                c.MuteInBackground = p.MuteInBackground;
                c.SkipGlobal = p.SkipGlobal;
            },
        };
        _model = new MixerModel(_engine, _settings);
        _tray = new TrayIcon();
        _window = new MixerWindow(_model, _settings, _tray);
        _window.AttachHotkeys(new Hotkeys(_tray.Handle, _settings,
        [
            new("open", "HkOpen", () => _window.Toggle()),
            new("limit", "HkLimit", () => { _model.LimitOn ^= true; UpdateTray(); }),
            new("mute-app", "HkMute", () => OnForeground(c => c.Muted ^= true)),
            new("app-up", "HkUp", () => OnForeground(c => { c.Volume = Math.Min(1, c.Volume + 0.05f); c.Muted = false; })),
            new("app-down", "HkDown", () => OnForeground(c => c.Volume = Math.Max(0, c.Volume - 0.05f))),
        ]));

        _tray.LeftClick += _window.Toggle;
        _tray.MiddleClick += () => _engine.SetMasterMute(!_engine.MasterMuted);
        _tray.Wheel += n => { if (!GlobalWheel.On) _engine.SetMaster(MathF.Round(_engine.MasterVolume * 100 + n * 2) / 100); };
        _tray.RightClick += TrayMenu;
        Loc.Changed += UpdateTray;
        _engine.Changed += QueueTrayUpdate;
        _engine.Start();
        UpdateTray();

        if (_settings.HideWindowsIcon) _tray.HideWindowsIcon(true);
        try { Autostart.Refresh(); } catch (Exception x) { Settings.Log(x); }

        ThreadPool.RegisterWaitForSingleObject(show, (_, _) => Dispatcher.BeginInvoke(_window.ShowMixer), null, -1, false);
        ThreadPool.RegisterWaitForSingleObject(quit, (_, _) => Dispatcher.BeginInvoke(Shutdown), null, -1, true);
        _window.Prewarm();
        if (!e.Args.Contains("--tray")) After(250, _window.ShowMixer);
    }

    static void After(int ms, Action run)
    {
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
        t.Tick += (_, _) => { t.Stop(); run(); };
        t.Start();
    }

    void OnForeground(Action<Channel> change)
    {
        var key = _engine.ForegroundKey();
        if (_engine.Channels.FirstOrDefault(c => c.Key == key) is not { } c) return;
        change(c);
        _engine.Wake();
    }

    void QueueTrayUpdate()
    {
        if (Volatile.Read(ref _trayDirty)) return;
        Volatile.Write(ref _trayDirty, true);
        Dispatcher.BeginInvoke(DispatcherPriority.Background, UpdateTray);
    }

    void UpdateTray()
    {
        Volatile.Write(ref _trayDirty, false);
        string tip = !_engine.HasDevice ? "VolumeControl: " + Loc.T("TipNoDevice") : _engine.MasterMuted ? "VolumeControl: " + Loc.T("TipMuted") : $"VolumeControl: {Math.Round(_engine.MasterVolume * 100)}";
        if (_engine.GlobalLimitOn) tip += $", {Loc.T("TipLimit")} {Math.Round(_engine.GlobalLimit * 100)}";
        _tray.Update(_engine.MasterVolume, _engine.MasterMuted || !_engine.HasDevice, _engine.Limiting, tip);
    }

    void TrayMenu()
    {
        TrayIcon.SetForegroundWindow(_tray.Handle);
        var m = new ContextMenu { Placement = PlacementMode.MousePoint };
        MenuItem Item(string text, bool check, Action run)
        {
            var i = new MenuItem { Header = text, IsChecked = check };
            i.Click += (_, _) => run();
            m.Items.Add(i);
            return i;
        }
        Item(Loc.T("HkOpen"), false, _window.ShowMixer);
        Item(Loc.T("GlobalLimit"), _model.LimitOn, () => { _model.LimitOn ^= true; UpdateTray(); });
        Item(Loc.T("MuteAll"), _engine.MasterMuted, () => _engine.SetMasterMute(!_engine.MasterMuted));
        m.Items.Add(new Separator());
        Item(Loc.T("Quit"), false, Shutdown);
        m.IsOpen = true;
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e) { base.OnSessionEnding(e); Cleanup(); }
    protected override void OnExit(ExitEventArgs e) { Cleanup(); base.OnExit(e); }

    void Cleanup()
    {
        if (Quitting) return;
        Quitting = true;
        _engine.Dispose(); // puts every app back at its real volume
        _settings.Save();
        _tray.Dispose();
    }
}
