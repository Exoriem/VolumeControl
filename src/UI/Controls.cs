using System.Diagnostics;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using VolumeControl.Audio;

namespace VolumeControl.UI;

static class Palette
{
    static SolidColorBrush B(string c) { var b = (SolidColorBrush)new BrushConverter().ConvertFrom(c)!; b.Freeze(); return b; }
    public static readonly Brush Track = B("#2D323D"), Volume = B("#C9D0DD"), Dim = B("#5A6170"), Thumb = B("#FFFFFF"),
        Level = B("#3FD0A0"), Cut = B("#FF5D6C"), Limit = B("#F5C542"), Focus = B("#4F9DFF"), Notch = B("#8A92A3");
}

/// One shared ~30 Hz tick that runs only while something visible listens. A timer rather than
/// CompositionTarget.Rendering, which would make WPF redraw at the full refresh rate of the monitor.
static class FrameClock
{
    static Action<double>? _tick;
    static long _last;
    static readonly DispatcherTimer Timer = new(TimeSpan.FromMilliseconds(33), DispatcherPriority.Render, OnTimer, Dispatcher.CurrentDispatcher) { IsEnabled = false };
    public static event Action<double> Tick
    {
        add { _tick += value; Timer.Start(); }
        remove { _tick -= value; if (_tick == null) Timer.Stop(); }
    }
    static void OnTimer(object? s, EventArgs e)
    {
        long t = Stopwatch.GetTimestamp();
        double dt = Math.Clamp(Stopwatch.GetElapsedTime(_last, t).TotalSeconds, 0, 0.1);
        _last = t;
        _tick?.Invoke(dt);
    }
}

/// Click or drag anywhere, scroll, or use the keyboard. RangeBase gives screen readers the value for free.
public abstract class DragBar : RangeBase
{
    /// Set while the app list scrolls, so sliders passing under the pointer are not changed by accident.
    public static long WheelBlockedUntil;
    protected const double Pad = 8;

    protected DragBar()
    {
        Minimum = 0; Maximum = 100; SmallChange = 1; LargeChange = 10;
        Focusable = true; FocusVisualStyle = null; Cursor = Cursors.Hand;
        IsEnabledChanged += (_, _) => InvalidateVisual();
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);
    sealed class Peer(DragBar o) : RangeBaseAutomationPeer(o)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Slider;
        protected override string GetClassNameCore() => "Slider";
    }

    protected double Usable => Math.Max(1, ActualWidth - 2 * Pad);
    protected virtual double ToPosition(double value) => value / 100;
    protected virtual double FromPosition(double pos) => pos * 100;
    protected double X(double value) => Pad + Usable * Math.Clamp(ToPosition(value), 0, 1);

    void SetFromMouse(MouseEventArgs e) =>
        Value = Math.Round(Math.Clamp(FromPosition(Math.Clamp((e.GetPosition(this).X - Pad) / Usable, 0, 1)), Minimum, Maximum));

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e) { Focus(); CaptureMouse(); SetFromMouse(e); InvalidateVisual(); e.Handled = true; }
    protected override void OnMouseMove(MouseEventArgs e) { if (IsMouseCaptured) SetFromMouse(e); }
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) { ReleaseMouseCapture(); InvalidateVisual(); }
    protected override void OnMouseEnter(MouseEventArgs e) => InvalidateVisual();
    protected override void OnMouseLeave(MouseEventArgs e) => InvalidateVisual();
    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e) => InvalidateVisual();
    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e) => InvalidateVisual();
    protected override void OnValueChanged(double o, double n) { base.OnValueChanged(o, n); InvalidateVisual(); }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        if (Environment.TickCount64 < WheelBlockedUntil) return;
        Value += Math.Sign(e.Delta);
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        e.Handled = true;
        switch (e.Key)
        {
            case Key.Left: case Key.Down: Value -= SmallChange; break;
            case Key.Right: case Key.Up: Value += SmallChange; break;
            case Key.PageDown: Value -= LargeChange; break;
            case Key.PageUp: Value += LargeChange; break;
            case Key.Home: Value = Minimum; break;
            case Key.End: Value = Maximum; break;
            default: e.Handled = false; break;
        }
    }

    protected bool KeyboardRing => IsKeyboardFocused && InputManager.Current.MostRecentInputDevice is KeyboardDevice;
    protected static void Bar(DrawingContext c, Brush b, double x0, double x1, double y, double h)
    {
        if (x1 > x0) c.DrawRoundedRectangle(b, null, new Rect(x0, y - h / 2, x1 - x0, h), h / 2, h / 2);
    }
}

public sealed class VolumeSlider : DragBar
{
    public static readonly DependencyProperty SilencedProperty = DependencyProperty.Register(nameof(Silenced), typeof(bool), typeof(VolumeSlider),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));
    public bool Silenced { get => (bool)GetValue(SilencedProperty); set => SetValue(SilencedProperty, value); }
    public double Thickness { get; set; } = 4;

    protected override void OnRender(DrawingContext c)
    {
        double y = ActualHeight / 2, x = X(Value);
        c.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        Bar(c, Palette.Track, Pad, Pad + Usable, y, Thickness);
        Bar(c, Silenced ? Palette.Dim : Palette.Volume, Pad, x, y, Thickness);
        double r = Thickness + (IsMouseOver || IsMouseCaptured ? 3 : 2);
        if (KeyboardRing) c.DrawEllipse(null, new Pen(Palette.Focus, 2), new(x, y), r + 2.5, r + 2.5);
        c.DrawEllipse(Silenced ? Palette.Notch : Palette.Thumb, null, new(x, y), r, r);
    }
}

/// Live level with a draggable ceiling. Green is what you hear, red is what the limiter took away.
/// The scale is stretched at the quiet end, where most listening happens.
public sealed class LimitMeter : DragBar
{
    public static readonly DependencyProperty SourceProperty = DependencyProperty.Register(nameof(Source), typeof(ILevelSource), typeof(LimitMeter));
    public static readonly DependencyProperty ArmedProperty = DependencyProperty.Register(nameof(Armed), typeof(bool), typeof(LimitMeter),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender, (d, e) =>
        {
            var m = (LimitMeter)d;
            m.Height = (bool)e.NewValue ? 22 : 6;
            m.IsHitTestVisible = m.Focusable = (bool)e.NewValue;
        }));
    public ILevelSource? Source { get => (ILevelSource?)GetValue(SourceProperty); set => SetValue(SourceProperty, value); }
    public bool Armed { get => (bool)GetValue(ArmedProperty); set => SetValue(ArmedProperty, value); }

    double _in, _out, _ceiling;
    bool _listening;

    public LimitMeter()
    {
        Minimum = 1; Height = 6; IsHitTestVisible = false; Focusable = false;
        IsVisibleChanged += (_, _) => Listen(IsVisible);
        Unloaded += (_, _) => Listen(false);
        Loaded += (_, _) => Listen(IsVisible);
    }

    void Listen(bool on)
    {
        if (on == _listening) return;
        _listening = on;
        if (on) FrameClock.Tick += OnTick; else FrameClock.Tick -= OnTick;
    }

    protected override double ToPosition(double value) => Math.Sqrt(value / 100);
    protected override double FromPosition(double pos) => pos * pos * 100;

    void OnTick(double dt)
    {
        if (Source is not { } s) return;
        double fall = dt * 0.9;
        double i = Math.Max(Math.Sqrt(s.TakeIn()), _in - fall), o = Math.Max(Math.Sqrt(s.TakeOut()), _out - fall), c = Math.Sqrt(s.Ceiling);
        i = Math.Clamp(i, 0, 1); o = Math.Clamp(o, 0, 1);
        if (Math.Abs(i - _in) < 0.002 && Math.Abs(o - _out) < 0.002 && Math.Abs(c - _ceiling) < 0.001) return;
        (_in, _out, _ceiling) = (i, o, c);
        Redraw();
    }

    /// The level is drawn into this group, so 30 updates a second never trigger a layout pass of the window.
    readonly DrawingGroup _drawing = new();
    protected override void OnRender(DrawingContext c) { Redraw(); c.DrawDrawing(_drawing); }
    void Redraw() { using var c = _drawing.Open(); Draw(c); }

    void Draw(DrawingContext c)
    {
        double y = ActualHeight / 2, h = Armed ? 8 : 3, end = Pad + Usable;
        c.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        Bar(c, Palette.Track, Pad, end, y, h);
        if (Armed && _in > _out + 0.01) Bar(c, Palette.Cut, Pad, Pad + Usable * _in, y, h);
        if (_out > 0.004) Bar(c, Palette.Level, Pad, Pad + Usable * _out, y, h);
        if (!Armed) return;
        // Notch: the loudest this can get at the current volume. A limit to the right of it has nothing to do.
        double cx = Pad + Usable * _ceiling;
        if (_ceiling > 0) c.DrawRectangle(Palette.Notch, null, new Rect(Math.Round(cx) - 0.5, y + h / 2 + 1, 1, 4));
        double x = X(Value), w = IsMouseOver || IsMouseCaptured ? 5 : 4;
        if (KeyboardRing) c.DrawRoundedRectangle(null, new Pen(Palette.Focus, 2), new Rect(x - w / 2 - 3, 0, w + 6, ActualHeight), 4, 4);
        c.DrawRoundedRectangle(Palette.Limit, null, new Rect(x - w / 2, y - 9, w, 18), 2, 2);
    }
}

/// The number next to a slider. Click it and type: Enter or clicking away applies, Esc cancels, up/down steps by 1.
public sealed class ValueBox : TextBox
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(nameof(Value), typeof(double), typeof(ValueBox),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, _) => { var b = (ValueBox)d; if (!b._typing) b.ShowValue(); }));
    public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public int Minimum { get; set; }

    bool _typing; // while true, live volume changes must not overwrite what is being typed

    public ValueBox() { MaxLength = 3; IsUndoEnabled = false; ContextMenu = null; Text = "0"; }

    void ShowValue() => Text = Value.ToString("0");

    void Apply()
    {
        if (_typing && int.TryParse(Text, out int n)) SetCurrentValue(ValueProperty, (double)Math.Clamp(n, Minimum, 100));
        _typing = false;
        ShowValue();
    }

    /// Hands the keyboard back to the slider this number belongs to.
    void Leave() => MoveFocus(new TraversalRequest(FocusNavigationDirection.Previous));

    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e) { base.OnGotKeyboardFocus(e); SelectAll(); }
    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e) { base.OnLostKeyboardFocus(e); Apply(); }

    protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (!IsKeyboardFocusWithin) { Focus(); e.Handled = true; } // the first click selects the whole number
        base.OnPreviewMouseLeftButtonDown(e);
    }

    protected override void OnPreviewTextInput(TextCompositionEventArgs e)
    {
        if (e.Text.All(char.IsAsciiDigit)) _typing = true; else e.Handled = true;
        base.OnPreviewTextInput(e);
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Enter: Apply(); Leave(); e.Handled = true; break;
            case Key.Escape: _typing = false; ShowValue(); Leave(); e.Handled = true; break;
            case Key.Up: case Key.Down:
                Apply();
                SetCurrentValue(ValueProperty, Math.Clamp(Value + (e.Key == Key.Up ? 1 : -1), Minimum, 100));
                SelectAll();
                e.Handled = true;
                break;
            case Key.Back: case Key.Delete: case Key.V when Keyboard.Modifiers == ModifierKeys.Control: _typing = true; break;
        }
        base.OnPreviewKeyDown(e);
    }
}
