using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using VolumeControl.Audio;
using VolumeControl.Shell;

namespace VolumeControl.UI;

public partial class MixerWindow : Window
{
    [LibraryImport("user32.dll")] private static partial IntPtr GetWindowLongPtrW(IntPtr h, int i);
    [LibraryImport("user32.dll")] private static partial IntPtr SetWindowLongPtrW(IntPtr h, int i, IntPtr v);
    [LibraryImport("dwmapi.dll")] private static partial int DwmSetWindowAttribute(IntPtr h, int attr, in int value, int size);
    [LibraryImport("dwmapi.dll")] private static partial int DwmFlush();
    [LibraryImport("gdi32.dll")] private static partial IntPtr CreateRectRgn(int l, int t, int r, int b);
    [LibraryImport("user32.dll")] private static partial int SetWindowRgn(IntPtr h, IntPtr rgn, [MarshalAs(UnmanagedType.Bool)] bool redraw);
    [LibraryImport("user32.dll")] private static partial short GetAsyncKeyState(int key);

    readonly MixerModel _model;
    readonly Settings _settings;
    readonly TrayIcon _tray;
    Hotkeys? _hotkeys;
    long _hiddenAt;
    bool _loading = true; // setting a switch from code must not count as the user flipping it
    bool _open;
    IntPtr _handle, _inFront; // _inFront: the window that kept the focus when Windows refused to activate this one
    (Point cursor, double left, double top)? _drag;

    public MixerWindow(MixerModel model, Settings settings, TrayIcon tray)
    {
        (_model, _settings, _tray) = (model, settings, tray);
        InitializeComponent();
        DataContext = model;
        Pin.IsChecked = settings.Pinned;
        PaintPin();
        ShowRelease();
        (Loc.Language == "pl" ? LangPl : LangEn).IsChecked = true;
        VersionText.Text = Updates.Current;
        ShowUpdate(_update);
        _loading = false;
        Activated += (_, _) => Dispatcher.BeginInvoke(() => { if (_open && IsActive) GlobalWheel.Start(TurnMaster); }, System.Windows.Threading.DispatcherPriority.Background);
        Deactivated += (_, _) => { GlobalWheel.Stop(); if (!_settings.Pinned) HideMixer(); };
        Frame.SizeChanged += (_, _) => { if (_open) Dispatcher.BeginInvoke(ClipToFrame, System.Windows.Threading.DispatcherPriority.Loaded); else ClipToFrame(); };
        Closing += (_, e) => { if (!App.Quitting) { e.Cancel = true; HideMixer(); } };
        SourceInitialized += (_, _) =>
        {
            _handle = new WindowInteropHelper(this).Handle;
            SetWindowLongPtrW(_handle, -20, GetWindowLongPtrW(_handle, -20) | 0x80); // tool window: not in Alt+Tab
            DwmSetWindowAttribute(_handle, 3, 1, 4); // no Windows open/close animation either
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
        ShowUpdate(_update);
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
        _inFront = 0;
        ShowActivated = true;
        _model.Sync();
        ShowPage(false);
        // Both would react to the same loud sound, one on the system volume and one on the app.
        Conflict.Visibility = System.Diagnostics.Process.GetProcessesByName("SoundLock").Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _model.Engine.UiVisible = true;
        _model.Engine.Wake();
        FrameClock.Tick += OnFrame;
        Cloak(true); // until the first frame is drawn, or the previous contents would flash
        Show();
        Anchor();
        Activate();
        TrayIcon.SetForegroundWindow(_handle);
        Master.Focus();
        AfterRender(() => Cloak(false));
    }

    void HideMixer()
    {
        if (!_open) return;
        _open = false;
        GlobalWheel.Stop();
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
        HideIfLeft();
    }

    /// Windows may refuse to activate the window (a full screen game, a second launch). Deactivated never comes then,
    /// so the mixer would stay on the screen: hide it once another window is used or anything outside is clicked.
    void HideIfLeft()
    {
        if (IsActive || _settings.Pinned) { _inFront = 0; return; }
        var front = AudioNative.GetForegroundWindow();
        bool clicked = (GetAsyncKeyState(1) | GetAsyncKeyState(2)) != 0; // held now or pressed since the last check
        if (front == 0 || front == _handle) return;
        if (_inFront == 0) { _inFront = front; return; }
        if (front != _inFront || clicked && !PointerOverFrame()) HideMixer();
    }

    bool PointerOverFrame() => TrayIcon.CursorAt() is var p && new Rect(Frame.PointToScreen(new(0, 0)), Frame.PointToScreen(new(Frame.ActualWidth, Frame.ActualHeight))).Contains(p.x, p.y);

    /// Sits in the screen corner next to the notification area, whichever edge the taskbar is on.
    void Anchor()
    {
        var a = SystemParameters.WorkArea;
        bool top = a.Top > 0;
        Height = Math.Min(a.Height, 860);
        Left = a.Left > 0 ? a.Left : a.Right - Width;
        Top = top ? a.Top : a.Bottom - Height;
        Frame.VerticalAlignment = top ? VerticalAlignment.Top : VerticalAlignment.Bottom;
        UpdateLayout();
        ClipToFrame();
    }

    // The window itself never changes size: Windows would stretch the old picture before we draw the new one,
    // which shows as a jump. It keeps its full height and only the part covered by Frame is visible and clickable.

    void ClipToFrame()
    {
        if (_handle == 0) return;
        double scale = VisualTreeHelper.GetDpi(this).DpiScaleY, y = Frame.TranslatePoint(new(0, 0), this).Y;
        SetWindowRgn(_handle, CreateRectRgn(0, (int)Math.Round(y * scale), (int)Math.Ceiling(Width * scale), (int)Math.Round((y + Frame.ActualHeight) * scale)), true);
    }

    /// Runs once the current layout has been drawn and is on the screen.
    void AfterRender(Action run) => Dispatcher.BeginInvoke(() => { DwmFlush(); DwmFlush(); run(); }, System.Windows.Threading.DispatcherPriority.Loaded);

    void Cloak(bool on) => DwmSetWindowAttribute(_handle, 13, on ? 1 : 0, 4);

    void ShowPage(bool settings)
    {
        if (settings && _update != "UpdateBusy") ShowUpdate("UpdateCheck");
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

    // Dragging by hand: the invisible part of the window may go off screen, which DragMove would push back.

    void OnHeaderDrag(object s, MouseButtonEventArgs e)
    {
        if (_settings.Pinned && CaptureMouse()) _drag = (PointToScreen(e.GetPosition(this)), Left, Top);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_drag is not { } d) return;
        var by = (PointToScreen(e.GetPosition(this)) - d.cursor) / VisualTreeHelper.GetDpi(this).DpiScaleX;
        double inset = Frame.TranslatePoint(new(0, 0), this).Y;
        Left = d.left + by.X;
        Top = Math.Clamp(d.top + by.Y, SystemParameters.VirtualScreenTop - inset, SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 60 - inset);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) { base.OnMouseLeftButtonUp(e); if (_drag != null) ReleaseMouseCapture(); }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (_drag == null || e.OriginalSource != this) return;
        _drag = null;
        // Grow towards the middle of the screen: down when in the upper half, up when in the lower one.
        double y = Top + Frame.TranslatePoint(new(0, 0), this).Y;
        bool upper = y + Frame.ActualHeight / 2 < SystemParameters.WorkArea.Top + SystemParameters.WorkArea.Height / 2;
        if (upper == (Frame.VerticalAlignment == VerticalAlignment.Top)) return;
        Cloak(true);
        Frame.VerticalAlignment = upper ? VerticalAlignment.Top : VerticalAlignment.Bottom;
        Top = upper ? y : y + Frame.ActualHeight - Height;
        UpdateLayout();
        ClipToFrame();
        AfterRender(() => Cloak(false));
    }

    void OnPin(object s, RoutedEventArgs e)
    {
        if (_loading) return;
        _settings.Pinned = Pin.IsChecked == true;
        _settings.SaveSoon();
        PaintPin();
        if (!_settings.Pinned) Anchor();
    }

    void PaintPin()
    {
        if (_settings.Pinned) Pin.Foreground = (Brush)FindResource("Accent"); else Pin.ClearValue(ForegroundProperty);
        Pin.Content = _settings.Pinned ? "\uE77A" : "\uE718";
    }

    void TurnMaster(int notches) => _model.Volume += notches;

    /// The wheel belongs to the slider under the pointer, or to a list too long to fit. Anywhere else it is the system volume.
    protected override void OnPreviewMouseWheel(MouseWheelEventArgs e)
    {
        base.OnPreviewMouseWheel(e);
        for (var o = e.OriginalSource as DependencyObject; o is Visual; o = VisualTreeHelper.GetParent(o))
            if (o is DragBar or ScrollViewer { ScrollableHeight: > 0 }) return;
        TurnMaster(Math.Sign(e.Delta));
        e.Handled = true;
    }

    void OnScrolled(object s, ScrollChangedEventArgs e) { if (e.VerticalChange != 0) DragBar.WheelBlockedUntil = Environment.TickCount64 + 350; }

    ContextMenu? _menu;
    UIElement? _dismissed;
    long _menuClosedAt;

    /// A second click on the same button only closes the menu: pressing the mouse has already closed it, so that click must not reopen it.
    void Open(Func<ContextMenu> build, object button, PlacementMode side = PlacementMode.Bottom)
    {
        var at = (UIElement)button;
        if (_dismissed == at) { _dismissed = null; return; }
        if (_menu?.PlacementTarget == at && Environment.TickCount64 - _menuClosedAt < 50) return; // pressed without a mouse: closed by this very click
        if (_menu is { IsOpen: true } open)
        {
            open.IsOpen = false;
            if (open.PlacementTarget == at) return;
        }
        var m = _menu = build();
        if (m.Items.Count == 0) return;
        m.PlacementTarget = at;
        m.Placement = side;
        m.IsOpen = true;
        // Not the Closed event: that one comes late, often after the button is already released.
        var isOpen = System.ComponentModel.DependencyPropertyDescriptor.FromProperty(ContextMenu.IsOpenProperty, typeof(ContextMenu));
        void OnClosing(object? s, EventArgs e)
        {
            isOpen.RemoveValueChanged(m, OnClosing);
            _menuClosedAt = Environment.TickCount64;
            if (Mouse.LeftButton == MouseButtonState.Pressed && new Rect(at.RenderSize).Contains(Mouse.GetPosition(at))) _dismissed = at;
        }
        isOpen.AddValueChanged(m, OnClosing);
    }

    protected override void OnPreviewMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseLeftButtonUp(e);
        Dispatcher.BeginInvoke(() => _dismissed = null); // after the click, if there was one
    }

    static MenuItem Item(string text, bool check, Action run)
    {
        var i = new MenuItem { Header = new TextBlock { Text = text }, IsChecked = check };
        i.Click += (_, _) => run();
        return i;
    }

    void OnDevices(object s, RoutedEventArgs e) => Open(() =>
    {
        var m = new ContextMenu();
        foreach (var d in _model.Engine.Devices) m.Items.Add(Item(d.Name, d.IsDefault, () => _model.Engine.SetDefaultDevice(d.Id)));
        return m;
    }, s);

    void OnRowMenu(object s, RoutedEventArgs e) => Open(() =>
    {
        var row = (RowModel)((FrameworkElement)s).DataContext;
        var m = new ContextMenu();
        var (engine, app) = (_model.Engine, row.Channel);
        var devices = engine.Devices;
        if (!app.IsSystem && AppRouting.Available && (devices.Count > 1 || app.Output != null))
        {
            string now = app.Output == null ? Loc.T("MenuOutputDefault") : row.OutputShort ?? Loc.T("MenuOutputGone");
            var label = new TextBlock { Text = Loc.T("MenuOutput") };
            label.Inlines.Add(new System.Windows.Documents.Run(now) { Foreground = (Brush)FindResource("Accent") });
            var list = new MenuItem { Header = label };
            AutomationProperties.SetName(list, Loc.T("MenuOutput") + now);
            list.Items.Add(Item(Loc.T("MenuOutputDefault"), app.Output == null, () => engine.SetOutput(app, null)));
            foreach (var d in devices) list.Items.Add(Item(d.Name, d.Id == app.Output, () => engine.SetOutput(app, d.Id)));
            m.Items.Add(list);
            m.Items.Add(new Separator());
        }
        if (!app.IsSystem) m.Items.Add(Item(Loc.T("MenuBackground"), row.MuteInBackground, () => row.MuteInBackground ^= true));
        m.Items.Add(Item(Loc.T("MenuSkip"), row.SkipGlobal, () => row.SkipGlobal ^= true));
        return m;
    }, s, PlacementMode.Top);

    // ---- Settings page ----

    void OnOpenSettings(object s, RoutedEventArgs e)
    {
        _loading = true;
        AutoStart.IsChecked = Autostart.Enabled;
        HideWin.IsChecked = _settings.HideWindowsIcon;
        _loading = false;
        ShowPage(true);
        CheckSpeaker();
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

    int _speakerCheck;
    async void CheckSpeaker()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) return;
        int check = ++_speakerCheck;
        SpeakerHint.SetResourceReference(TextBlock.TextProperty, "L.SpeakerExperiment");
        if (!_settings.HideWindowsIcon) return;
        for (int i = 0; i < 10; ++i)
        {
            if (SpeakerVisibility.Hidden)
            {
                SpeakerHint.SetResourceReference(TextBlock.TextProperty, "L.SpeakerHidden");
                return;
            }
            await Task.Delay(500);
            if (check != _speakerCheck || !SettingsPage.IsVisible) return;
        }
        SpeakerHint.SetResourceReference(TextBlock.TextProperty, "L.SpeakerFailed");
    }

    void OnHideWindowsIcon(object s, RoutedEventArgs e)
    {
        if (_loading) return;
        _settings.HideWindowsIcon = HideWin.IsChecked == true;
        _tray.HideWindowsIcon(_settings.HideWindowsIcon);
        CheckSpeaker();
        _settings.SaveSoon();
    }

    void OnGitHub(object s, RoutedEventArgs e) => Launch("https://github.com/Exoriem");

    string _update = "UpdateCheck", _newVersion = ""; // the text shown under the version number

    async void OnUpdate(object s, RoutedEventArgs e)
    {
        if (_update == "UpdateFound") { Launch(Updates.Repo); return; }
        ShowUpdate("UpdateBusy");
        try
        {
            var latest = await Updates.Check();
            _newVersion = latest ?? "";
            ShowUpdate(latest == null ? "UpdateLatest" : "UpdateFound");
        }
        catch { ShowUpdate("UpdateFailed"); } // no connection
    }

    void ShowUpdate(string state)
    {
        _update = state;
        UpdateText.Text = Loc.T(state) + (state == "UpdateFound" ? _newVersion : "");
        AutomationProperties.SetName(UpdateLink, UpdateText.Text);
        bool link = state is not ("UpdateBusy" or "UpdateLatest");
        UpdateLink.IsHitTestVisible = UpdateLink.Focusable = link;
        UpdateLink.SetResourceReference(ForegroundProperty, link ? "Accent" : "Quiet");
    }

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
