using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace VolumeControl.Shell;

/// Our icon in the notification area, plus hiding Windows' own volume icon while we are running.
public sealed unsafe partial class TrayIcon : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    struct NotifyIconData
    {
        public int Size; public IntPtr Hwnd; public int Id; public int Flags; public int Callback; public IntPtr Icon;
        public fixed char Tip[128];
        public int State, StateMask;
        public fixed char Info[256];
        public int Version;
        public fixed char InfoTitle[64];
        public int InfoFlags; public Guid Guid; public IntPtr BalloonIcon;
    }
    [StructLayout(LayoutKind.Sequential)] struct NotifyIconId { public int Size; public IntPtr Hwnd; public int Id; public Guid Guid; }
    [StructLayout(LayoutKind.Sequential)] public struct Rect { public int L, T, R, B; }
    [StructLayout(LayoutKind.Sequential)] struct Point { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct RawInputDevice { public ushort Page, Usage; public int Flags; public IntPtr Target; }

    [LibraryImport("shell32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool Shell_NotifyIconW(int msg, ref NotifyIconData data);
    [LibraryImport("shell32.dll")] private static partial int Shell_NotifyIconGetRect(in NotifyIconId id, out Rect rect);
    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)] private static partial int RegisterWindowMessageW(string name);
    [LibraryImport("user32.dll")] private static partial IntPtr CreateIconFromResourceEx(byte* bits, int size, [MarshalAs(UnmanagedType.Bool)] bool icon, int ver, int cx, int cy, int flags);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool DestroyIcon(IntPtr icon);
    [LibraryImport("user32.dll")] private static partial int GetSystemMetricsForDpi(int index, int dpi);
    [LibraryImport("user32.dll")] private static partial int GetDpiForSystem();
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetCursorPos(out Point p);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool RegisterRawInputDevices(in RawInputDevice d, int count, int size);
    [LibraryImport("user32.dll")] private static partial int GetRawInputData(IntPtr h, int cmd, byte* data, ref int size, int header);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool SetForegroundWindow(IntPtr h);

    const int Add = 0, Modify = 1, Delete = 2, SetVersion = 4;
    const int FMessage = 1, FIcon = 2, FTip = 4, FState = 8, FGuid = 0x20, FShowTip = 0x80;
    const int WmApp = 0x8001, WmInput = 0xFF;
    static readonly Guid WindowsVolumeIcon = new("7820AE73-23E3-4229-82C1-E41CB67D5B9C");

    readonly HwndSource _hwnd;
    readonly int _taskbarCreated = RegisterWindowMessageW("TaskbarCreated");
    IntPtr _icon;
    string _tip = "VolumeControl";
    (int waves, bool muted, bool limiting, bool light) _look = (-1, false, false, false);
    bool _wheelArmed, _windowsHidden;
    Rect _iconRect;
    SpeakerVisibility? _speaker;

    public event Action? LeftClick, MiddleClick, RightClick;
    public event Action<int>? Wheel;
    public IntPtr Handle => _hwnd.Handle;
    public static (int x, int y) CursorAt() { GetCursorPos(out var p); return (p.X, p.Y); }

    public TrayIcon()
    {
        _hwnd = new HwndSource(new HwndSourceParameters("VolumeControl tray") { Width = 0, Height = 0, WindowStyle = unchecked((int)0x80000000), ExtendedWindowStyle = 0x80 });
        _hwnd.AddHook(WndProc);
    }

    NotifyIconData Data(int flags) => new() { Size = sizeof(NotifyIconData), Hwnd = _hwnd.Handle, Id = 1, Flags = flags, Callback = WmApp, Icon = _icon };

    static void SetTip(ref NotifyIconData d, string tip)
    {
        fixed (char* t = d.Tip) tip.AsSpan(0, Math.Min(tip.Length, 127)).CopyTo(new Span<char>(t, 128));
    }

    void AddIcon()
    {
        var d = Data(FMessage | FIcon | FTip | FShowTip);
        SetTip(ref d, _tip);
        Shell_NotifyIconW(Add, ref d);
        d.Version = 4;
        Shell_NotifyIconW(SetVersion, ref d);
    }

    public void Update(float volume, bool muted, bool limiting, string tip)
    {
        bool light = Registry.GetValue(@"HKEY_CURRENT_USER\SOFTWARE\Microsoft\Windows\CurrentVersion\Themes\Personalize", "SystemUsesLightTheme", 0) is 1;
        int waves = volume <= 0.001f ? 0 : volume < 0.34f ? 1 : volume < 0.67f ? 2 : 3;
        var look = (waves, muted, limiting, light);
        bool first = _icon == 0, redraw = look != _look;
        if (!redraw && tip == _tip) return;
        _tip = tip;
        var old = _icon;
        if (redraw) { _look = look; _icon = Draw(waves, muted, limiting, light); }
        if (first) AddIcon();
        else
        {
            var d = Data(FIcon | FTip | FShowTip);
            SetTip(ref d, tip);
            Shell_NotifyIconW(Modify, ref d);
        }
        if (redraw && old != 0) DestroyIcon(old);
    }

    static readonly Typeface IconFont = new(new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

    static Geometry Glyph(string glyph) => new FormattedText(glyph, System.Globalization.CultureInfo.InvariantCulture,
        FlowDirection.LeftToRight, IconFont, 16, Brushes.Black, 1).BuildGeometry(new(0, 0));

    static IntPtr Draw(int waves, bool muted, bool limiting, bool light)
    {
        int px = GetSystemMetricsForDpi(49, GetDpiForSystem());
        var bmp = Render(px, waves, muted, limiting, light);
        var png = new PngBitmapEncoder { Frames = { BitmapFrame.Create(bmp) } };
        using var ms = new MemoryStream();
        png.Save(ms);
        var bytes = ms.ToArray();
        fixed (byte* b = bytes) return CreateIconFromResourceEx(b, bytes.Length, true, 0x30000, px, px, 0);
    }

    /// The same speaker as in the mixer and in Windows. The waves show the volume and turn yellow while the limiter works.
    internal static RenderTargetBitmap Render(int px, int waves, bool muted, bool limiting, bool light)
    {
        var ink = new SolidColorBrush(light ? Color.FromRgb(0x1A, 0x1A, 0x1A) : Colors.White);
        var active = limiting ? new SolidColorBrush(light ? Color.FromRgb(0xC7, 0x8A, 0x00) : Color.FromRgb(0xFF, 0xC8, 0x2E)) : ink;
        var dim = new SolidColorBrush(active.Color) { Opacity = limiting ? 0.5 : 0.35 };
        var v = new DrawingVisual();
        using (var c = v.RenderOpen())
        {
            c.PushTransform(new ScaleTransform(px / 16.0, px / 16.0));
            if (muted) c.DrawGeometry(ink, null, Glyph("\uE74F"));
            else
            {
                var speaker = Glyph("\uE992");
                Geometry Waves(string glyph) => Geometry.Combine(Glyph(glyph), speaker, GeometryCombineMode.Exclude, null, 0.001, ToleranceType.Absolute);
                c.DrawGeometry(ink, null, speaker);
                c.DrawGeometry(dim, null, Waves("\uE995"));
                if (waves > 0) c.DrawGeometry(active, null, Waves(waves == 1 ? "\uE993" : waves == 2 ? "\uE994" : "\uE995"));
            }
        }
        var bmp = new RenderTargetBitmap(px, px, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(v);
        return bmp;
    }

    /// Hides or shows Windows' own volume icon. Lasts until Explorer restarts, so nothing in the system is changed for good.
    public bool HideWindowsIcon(bool hide)
    {
        _windowsHidden = hide;
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
        {
            if (hide) (_speaker ??= new SpeakerVisibility()).Connect();
            else { _speaker?.Dispose(); _speaker = null; }
            return true;
        }
        var d = new NotifyIconData { Size = sizeof(NotifyIconData), Flags = FGuid | FState, Guid = WindowsVolumeIcon, State = hide ? 1 : 0, StateMask = 1 };
        return Shell_NotifyIconW(Modify, ref d);
    }

    IntPtr WndProc(IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled)
    {
        if (msg == _taskbarCreated)
        {
            AddIcon();
            if (_windowsHidden) // Explorer adds its own icon a little after creating the taskbar
                _ = Task.Delay(3000).ContinueWith(_ => _hwnd.Dispatcher.BeginInvoke(() => { if (_windowsHidden) HideWindowsIcon(true); }));
        }
        else if (msg == WmApp)
        {
            switch ((int)(l & 0xFFFF))
            {
                case 0x400: case 0x401: LeftClick?.Invoke(); break; // NIN_SELECT, NIN_KEYSELECT
                case 0x7B: RightClick?.Invoke(); break;
                case 0x208: MiddleClick?.Invoke(); break;
                case 0x200: ArmWheel(); break;
            }
            handled = true;
        }
        else if (msg == WmInput) OnRawInput(l);
        return 0;
    }

    /// Listen to the wheel only while the pointer is over our icon; raw input never delays the mouse in games.
    void ArmWheel()
    {
        var id = new NotifyIconId { Size = sizeof(NotifyIconId), Hwnd = _hwnd.Handle, Id = 1 };
        if (_wheelArmed || Shell_NotifyIconGetRect(id, out _iconRect) < 0) return;
        _wheelArmed = RegisterRawInputDevices(new RawInputDevice { Page = 1, Usage = 2, Flags = 0x100, Target = _hwnd.Handle }, 1, sizeof(RawInputDevice));
    }

    void OnRawInput(IntPtr h)
    {
        GetCursorPos(out var p);
        if (p.X < _iconRect.L || p.X >= _iconRect.R || p.Y < _iconRect.T || p.Y >= _iconRect.B)
        {
            RegisterRawInputDevices(new RawInputDevice { Page = 1, Usage = 2, Flags = 1 }, 1, sizeof(RawInputDevice));
            _wheelArmed = false;
            return;
        }
        int size = 64;
        byte* buf = stackalloc byte[size];
        if (GetRawInputData(h, 0x10000003, buf, ref size, 24) <= 0) return;
        // RAWINPUTHEADER is 24 bytes, then RAWMOUSE: usFlags, padding, usButtonFlags, usButtonData
        if ((*(ushort*)(buf + 28) & 0x400) != 0) Wheel?.Invoke(*(short*)(buf + 30) / 120);
    }

    public void Dispose()
    {
        if (_windowsHidden) HideWindowsIcon(false);
        var d = Data(0);
        Shell_NotifyIconW(Delete, ref d);
        _hwnd.Dispose();
    }
}
