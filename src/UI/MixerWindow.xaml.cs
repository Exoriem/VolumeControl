using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using VolumeControl.Audio;
using VolumeControl.Shell;

namespace VolumeControl.UI;

public partial class MixerWindow : Window
{
    [LibraryImport("user32.dll")] private static partial IntPtr GetWindowLongPtrW(IntPtr h, int i);
    [LibraryImport("user32.dll")] private static partial IntPtr SetWindowLongPtrW(IntPtr h, int i, IntPtr v);
    [LibraryImport("dwmapi.dll")] private static partial int DwmSetWindowAttribute(IntPtr h, int attr, in int value, int size);

    readonly MixerModel _model;
    readonly Settings _settings;
    readonly TrayIcon _tray;
    Hotkeys? _hotkeys;
    long _hiddenAt;
    bool _loading = true; // setting a switch from code must not count as the user flipping it
    bool _moved, _open;

    public MixerWindow(MixerModel model, Settings settings, TrayIcon tray)
    {
        (_model, _settings, _tray) = (model, settings, tray);
        InitializeComponent();
        DataContext = model;
        Pin.IsChecked = settings.Pinned;
        PaintPin();
        ShowRelease();
        (Loc.Language == "pl" ? LangPl : LangEn).IsChecked = true;
        _loading = false;
        Deactivated += (_, _) => { if (!_settings.Pinned) HideMixer(); };
        SizeChanged += (_, _) => { if (_open && !_moved) Anchor(); };
        Closing += (_, e) => { if (!App.Quitting) { e.Cancel = true; HideMixer(); } };
        SourceInitialized += (_, _) =>
        {
            var h = new WindowInteropHelper(this).Handle;
            SetWindowLongPtrW(h, -20, GetWindowLongPtrW(h, -20) | 0x80); // tool window: not in Alt+Tab
            DwmSetWindowAttribute(h, 33, 2, 4); // rounded on Windows 11, ignored on 10
        };
    }

    public void AttachHotkeys(Hotkeys hotkeys)
    {
        _hotkeys = hotkeys;
        ListHotkeys();
    }

    void ListHotkeys()
    {
        HotkeyList.Children.Clear();
        foreach (var d in _hotkeys!.All) HotkeyList.Children.Add(HotkeyRow(d));
    }

    void OnLanguage(object s, RoutedEventArgs e)
    {
        if (_loading) return;
        Loc.Use(_settings.Language = s == LangPl ? "pl" : "en");
        _settings.SaveSoon();
        ShowRelease();
        HotkeyHint.SetResourceReference(TextBlock.TextProperty, "L.HotkeysHint");
        ListHotkeys();
    }

    /// Builds the visual tree off screen so the first real opening is instant.
    public void Prewarm()
    {
        ShowActivated = false;
        Left = Top = -10000;
        Show();
        Dispatcher.BeginInvoke(() => { if (!_open) Hide(); ShowActivated = true; }, System.Windows.Threading.DispatcherPriority.ContextIdle);
    }

    public void Toggle()
    {
        // Clicking the tray icon first deactivates (hides) the window; that click must not reopen it.
        if (_open) HideMixer();
        else if (Environment.TickCount64 - _hiddenAt > 250) ShowMixer();
    }

    public void ShowMixer()
    {
        if (_open) { Activate(); return; }
        _open = true;
        ShowActivated = true;
        _model.Sync();
        ShowPage(false);
        // Both would react to the same loud sound, one on the system volume and one on the app.
        Conflict.Visibility = System.Diagnostics.Process.GetProcessesByName("SoundLock").Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _moved = false;
        _model.Engine.UiVisible = true;
        _model.Engine.Wake();
        FrameClock.Tick += OnFrame;
        Show();
        UpdateLayout();
        Anchor();
        Activate();
        TrayIcon.SetForegroundWindow(new WindowInteropHelper(this).Handle);
        Master.Focus();
        if (SystemParameters.ClientAreaAnimation)
        {
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var t = TimeSpan.FromMilliseconds(130);
            Slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(24, 0, t) { EasingFunction = ease });
            Root.BeginAnimation(OpacityProperty, new DoubleAnimation(0.2, 1, t));
        }
    }

    void HideMixer()
    {
        if (!_open) return;
        _open = false;
        FrameClock.Tick -= OnFrame;
        _model.Engine.UiVisible = false;
        _hiddenAt = Environment.TickCount64;
        Hide();
    }

    double _sinceSync;
    void OnFrame(double dt)
    {
        if ((_sinceSync += dt) < 0.1) return;
        _sinceSync = 0;
        _model.Sync();
    }

    /// Sits in the screen corner next to the notification area, whichever edge the taskbar is on.
    void Anchor()
    {
        var a = SystemParameters.WorkArea;
        MaxHeight = Math.Min(a.Height, 860);
        Left = a.Left > 0 ? a.Left : a.Right - ActualWidth;
        Top = a.Top > 0 ? a.Top : a.Bottom - ActualHeight;
    }

    void ShowPage(bool settings)
    {
        MixerPage.Visibility = settings ? Visibility.Collapsed : Visibility.Visible;
        SettingsPage.Visibility = settings ? Visibility.Visible : Visibility.Collapsed;
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape && Keyboard.FocusedElement is not (HotkeyBox { Recording: true } or ValueBox))
        {
            if (SettingsPage.IsVisible) OnCloseSettings(this, e); else HideMixer();
            e.Handled = true;
        }
        base.OnPreviewKeyDown(e);
    }

    /// Clicking anywhere else finishes typing a number, even where nothing else takes the focus.
    protected override void OnPreviewMouseDown(MouseButtonEventArgs e)
    {
        if (Keyboard.FocusedElement is ValueBox { IsMouseOver: false }) Master.Focus();
        base.OnPreviewMouseDown(e);
    }

    void OnHeaderDrag(object s, MouseButtonEventArgs e) { if (_settings.Pinned) { _moved = true; DragMove(); } }

    void OnPin(object s, RoutedEventArgs e)
    {
        if (_loading) return;
        _settings.Pinned = Pin.IsChecked == true;
        _settings.SaveSoon();
        PaintPin();
        if (!_settings.Pinned) { _moved = false; Anchor(); }
    }

    void PaintPin()
    {
        if (_settings.Pinned) Pin.Foreground = (Brush)FindResource("Accent"); else Pin.ClearValue(ForegroundProperty);
        Pin.Content = _settings.Pinned ? "\uE77A" : "\uE718";
    }

    void OnScrolled(object s, ScrollChangedEventArgs e) { if (e.VerticalChange != 0) DragBar.WheelBlockedUntil = Environment.TickCount64 + 350; }

    static void Open(ContextMenu m, UIElement at) { m.PlacementTarget = at; m.Placement = PlacementMode.Bottom; m.IsOpen = true; }

    static MenuItem Item(string text, bool check, Action run)
    {
        var i = new MenuItem { Header = new TextBlock { Text = text }, IsChecked = check };
        i.Click += (_, _) => run();
        return i;
    }

    void OnDevices(object s, RoutedEventArgs e)
    {
        var m = new ContextMenu();
        foreach (var d in _model.Engine.Devices) m.Items.Add(Item(d.Name, d.IsDefault, () => _model.Engine.SetDefaultDevice(d.Id)));
        if (m.Items.Count > 0) Open(m, (UIElement)s);
    }

    void OnRowMenu(object s, RoutedEventArgs e)
    {
        var row = (RowModel)((FrameworkElement)s).DataContext;
        var m = new ContextMenu();
        if (!row.Channel.IsSystem) m.Items.Add(Item(Loc.T("MenuBackground"), row.MuteInBackground, () => row.MuteInBackground ^= true));
        m.Items.Add(Item(Loc.T("MenuSkip"), row.SkipGlobal, () => row.SkipGlobal ^= true));
        Open(m, (UIElement)s);
    }

    // ---- Settings page ----

    void OnOpenSettings(object s, RoutedEventArgs e)
    {
        _loading = true;
        AutoStart.IsChecked = Autostart.Enabled;
        HideWin.IsChecked = _settings.HideWindowsIcon;
        _loading = false;
        ShowPage(true);
        Back.Focus();
    }

    void OnCloseSettings(object s, RoutedEventArgs e) { ShowPage(false); Master.Focus(); }

    void OnAutoStart(object s, RoutedEventArgs e)
    {
        if (_loading) return;
        try { Autostart.Enabled = AutoStart.IsChecked == true; }
        catch (Exception x) { Settings.Log(x); }
        _loading = true;
        AutoStart.IsChecked = Autostart.Enabled;
        _loading = false;
    }

    void OnHideWindowsIcon(object s, RoutedEventArgs e)
    {
        if (_loading) return;
        _settings.HideWindowsIcon = HideWin.IsChecked == true;
        _tray.HideWindowsIcon(_settings.HideWindowsIcon);
        _settings.SaveSoon();
    }

    void OnGitHub(object s, RoutedEventArgs e) => Launch("https://github.com/Exoriem");

    /// The classic Sound window with the Playback and Recording tabs.
    void OnSoundPanel(object s, RoutedEventArgs e) => Launch("control.exe", "mmsys.cpl,,0");

    static void Launch(string what, string args = "")
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(what, args) { UseShellExecute = true })?.Dispose(); }
        catch (Exception x) { Settings.Log(x); }
    }

    void OnRelease(object s, RoutedEventArgs e)
    {
        if (_loading) return;
        _settings.Release = _model.Engine.Release = s == RInstant ? ReleaseSpeed.Instant : s == RFast ? ReleaseSpeed.Fast : s == RSlow ? ReleaseSpeed.Slow : ReleaseSpeed.Normal;
        _settings.SaveSoon();
        ShowRelease();
    }

    void ShowRelease()
    {
        var r = _settings.Release;
        (r == ReleaseSpeed.Instant ? RInstant : r == ReleaseSpeed.Fast ? RFast : r == ReleaseSpeed.Slow ? RSlow : RNormal).IsChecked = true;
        ReleaseHint.Text = Loc.T(r + "Hint");
    }

    FrameworkElement HotkeyRow(Hotkeys.Def d)
    {
        var box = new HotkeyBox { Style = (Style)FindResource("Flat"), Background = (Brush)FindResource("Panel2"), MinWidth = 120 };
        AutomationProperties.SetName(box, Loc.T(d.Label));
        void Refresh()
        {
            string t = _hotkeys!.Text(d);
            box.Content = t == "" ? Loc.T("HkNone") : t;
            box.Foreground = (Brush)FindResource(t == "" ? "Quiet" : "Text");
        }
        void Hint(string? error)
        {
            HotkeyHint.Text = error ?? Loc.T("HotkeysHint");
            HotkeyHint.Foreground = (Brush)FindResource(error == null ? "Quiet" : "Limit");
        }
        box.Started += () => { box.Content = Loc.T("HkPress"); Hint(null); };
        box.Stopped += Refresh;
        box.Cleared += () => _hotkeys!.Clear(d);
        box.Captured += (m, k) => Hint(_hotkeys!.Set(d, m, k));
        Refresh();
        var p = new DockPanel { Margin = new(0, 0, 0, 6) };
        DockPanel.SetDock(box, Dock.Right);
        p.Children.Add(box);
        p.Children.Add(new TextBlock { Text = Loc.T(d.Label), VerticalAlignment = VerticalAlignment.Center });
        return p;
    }
}

public sealed class HotkeyBox : Button
{
    public bool Recording { get; private set; }
    public event Action? Started, Stopped, Cleared;
    public event Action<ModifierKeys, Key>? Captured;

    protected override void OnClick() { base.OnClick(); Recording = true; Started?.Invoke(); }
    void Stop() { Recording = false; Stopped?.Invoke(); }
    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e) { base.OnLostKeyboardFocus(e); if (Recording) Stop(); }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (!Recording) { base.OnPreviewKeyDown(e); return; }
        e.Handled = true;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin) return;
        var mods = Keyboard.Modifiers;
        if (Keyboard.IsKeyDown(Key.LWin) || Keyboard.IsKeyDown(Key.RWin)) mods |= ModifierKeys.Windows;
        if (key == Key.Back && mods == 0) Cleared?.Invoke();
        else if (key != Key.Escape) Captured?.Invoke(mods, key);
        Stop();
    }
}
