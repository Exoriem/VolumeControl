using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;

namespace VolumeControl.Shell;

public sealed partial class Hotkeys
{
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool RegisterHotKey(IntPtr h, int id, int mods, int vk);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool UnregisterHotKey(IntPtr h, int id);

    public sealed record Def(string Id, string Label, Action Run);

    readonly IntPtr _hwnd;
    readonly Settings _settings;
    public IReadOnlyList<Def> All { get; }

    public Hotkeys(IntPtr hwnd, Settings settings, IReadOnlyList<Def> all)
    {
        (_hwnd, _settings, All) = (hwnd, settings, all);
        HwndSource.FromHwnd(hwnd).AddHook(Hook);
        for (int i = 0; i < all.Count; i++)
            if (settings.Hotkeys.TryGetValue(all[i].Id, out var s) && TryParse(s, out var m, out var k)) Register(i, m, k);
    }

    public string Text(Def d) => _settings.Hotkeys.GetValueOrDefault(d.Id, "");

    /// Returns an error to show, or null when the shortcut was set.
    public string? Set(Def d, ModifierKeys mods, Key key)
    {
        int i = IndexOf(d);
        bool isF = key is >= Key.F1 and <= Key.F24;
        if (mods is ModifierKeys.None or ModifierKeys.Shift && !isF) return Loc.T("HkNeedMod");
        // AltGr is Ctrl+Alt, so these would swallow ą, ć, ę, ł, ó...
        if (mods.HasFlag(ModifierKeys.Control | ModifierKeys.Alt) && !mods.HasFlag(ModifierKeys.Windows) && key is >= Key.A and <= Key.Z)
            return Loc.T("HkAltGr");
        string text = Format(mods, key);
        if (_settings.Hotkeys.Any(p => p.Key != d.Id && p.Value == text)) return Loc.T("HkDuplicate");
        UnregisterHotKey(_hwnd, i + 1);
        if (!Register(i, mods, key))
        {
            if (TryParse(Text(d), out var m, out var k)) Register(i, m, k);
            return Loc.T("HkTaken");
        }
        _settings.Hotkeys[d.Id] = text;
        _settings.SaveSoon();
        return null;
    }

    public void Clear(Def d)
    {
        UnregisterHotKey(_hwnd, IndexOf(d) + 1);
        _settings.Hotkeys.Remove(d.Id);
        _settings.SaveSoon();
    }

    int IndexOf(Def d) { for (int i = 0; i < All.Count; i++) if (All[i] == d) return i; return -1; }
    bool Register(int i, ModifierKeys m, Key k) => RegisterHotKey(_hwnd, i + 1, (int)m, KeyInterop.VirtualKeyFromKey(k));

    IntPtr Hook(IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled)
    {
        if (msg == 0x312 && w >= 1 && w <= All.Count) { All[(int)w - 1].Run(); handled = true; }
        return 0;
    }

    static string Format(ModifierKeys m, Key k)
    {
        var parts = new List<string>();
        if (m.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
        if (m.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        if (m.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
        if (m.HasFlag(ModifierKeys.Windows)) parts.Add("Win");
        parts.Add(k.ToString());
        return string.Join("+", parts);
    }

    static bool TryParse(string s, out ModifierKeys m, out Key k)
    {
        (m, k) = (ModifierKeys.None, Key.None);
        foreach (var p in s.Split('+'))
            switch (p)
            {
                case "Ctrl": m |= ModifierKeys.Control; break;
                case "Alt": m |= ModifierKeys.Alt; break;
                case "Shift": m |= ModifierKeys.Shift; break;
                case "Win": m |= ModifierKeys.Windows; break;
                default: if (!Enum.TryParse(p, out k)) return false; break;
            }
        return k != Key.None;
    }
}
