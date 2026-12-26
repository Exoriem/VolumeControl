using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace VolumeControl.Shell;

/// Takes over the mouse wheel on the whole screen, except above our own windows, which handle it themselves.
/// Only switched on while the mixer is the active window, so it never touches the mouse in games.
static unsafe partial class GlobalWheel
{
    [StructLayout(LayoutKind.Sequential)] struct Point { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct HookData { public Point At; public int Data, Flags, Time; public IntPtr Extra; }

    [LibraryImport("user32.dll")] private static partial IntPtr SetWindowsHookExW(int id, delegate* unmanaged<int, IntPtr, HookData*, IntPtr> proc, IntPtr module, int thread);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool UnhookWindowsHookEx(IntPtr hook);
    [LibraryImport("user32.dll")] private static partial IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr w, HookData* l);
    [LibraryImport("user32.dll")] private static partial IntPtr WindowFromPoint(Point p);
    [LibraryImport("user32.dll")] private static partial int GetWindowThreadProcessId(IntPtr h, out int pid);
    [LibraryImport("kernel32.dll")] private static partial IntPtr GetModuleHandleW(IntPtr name);

    static IntPtr _hook;
    static Action<int>? _turned;
    static int _rest;

    public static bool On => _hook != 0;

    /// <param name="turned">Gets the number of notches, positive = up. Runs on the calling thread, which needs a message loop.</param>
    public static void Start(Action<int> turned)
    {
        if (On) return;
        (_turned, _rest) = (turned, 0);
        _hook = SetWindowsHookExW(14 /* WH_MOUSE_LL */, &Proc, GetModuleHandleW(0), 0);
    }

    public static void Stop()
    {
        if (On) UnhookWindowsHookEx(_hook);
        _hook = 0;
    }

    [UnmanagedCallersOnly]
    static IntPtr Proc(int code, IntPtr w, HookData* l)
    {
        if (code < 0 || w != 0x20A /* WM_MOUSEWHEEL */) return CallNextHookEx(_hook, code, w, l);
        GetWindowThreadProcessId(WindowFromPoint(l->At), out int pid);
        if (pid == Environment.ProcessId) return CallNextHookEx(_hook, code, w, l);
        _rest += l->Data >> 16; // touchpads send fractions of a notch
        int notches = _rest / 120;
        _rest -= notches * 120;
        try { if (notches != 0) _turned?.Invoke(notches); }
        catch (Exception e) { Settings.Log(e); }
        return 1; // the window under the pointer must not scroll as well
    }
}
