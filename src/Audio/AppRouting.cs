using System.Runtime.InteropServices;

namespace VolumeControl.Audio;

/// Which output device an app plays on. The same undocumented Windows interface as behind Settings > Sound > App volume
/// and device preferences, so both always show the same choice. Windows remembers it per program, also after a restart.
static unsafe partial class AppRouting
{
    [LibraryImport("combase.dll", StringMarshalling = StringMarshalling.Utf16)] private static partial int WindowsCreateString(string s, int length, out IntPtr h);
    [LibraryImport("combase.dll")] private static partial int WindowsDeleteString(IntPtr h);
    [LibraryImport("combase.dll")] private static partial char* WindowsGetStringRawBuffer(IntPtr h, out int length);
    [LibraryImport("combase.dll")] private static partial int RoGetActivationFactory(IntPtr className, in Guid iid, out IntPtr factory);

    // Same methods, but the interface got a new id in Windows 11.
    static readonly Guid[] Iids = [new("ab3d4648-e242-459f-b02f-541c70306324"), new("2a59116d-6c4f-45e0-a74f-707e3fef9258")];
    const int SetSlot = 25, GetSlot = 26;
    const string Prefix = @"\\?\SWD#MMDEVAPI#", Suffix = "#{e6327cad-dcec-4949-ae8a-991e976a79d2}";

    static IntPtr _factory;
    static bool _tried;

    /// False on Windows versions without this feature.
    public static bool Available
    {
        get
        {
            if (_tried) return _factory != 0;
            _tried = true;
            const string name = "Windows.Media.Internal.AudioPolicyConfig";
            if (WindowsCreateString(name, name.Length, out var h) < 0) return false;
            foreach (var iid in Iids) if (RoGetActivationFactory(h, iid, out _factory) >= 0) break; else _factory = 0;
            WindowsDeleteString(h);
            return _factory != 0;
        }
    }

    /// Gives the device id, or null when the app follows the default device. False when the process is gone.
    public static bool TryGet(int pid, out string? deviceId)
    {
        deviceId = null;
        if (!Available) return false;
        IntPtr h = 0;
        var get = (delegate* unmanaged[Stdcall]<IntPtr, int, int, int, IntPtr*, int>)(*(void***)_factory)[GetSlot];
        if (get(_factory, pid, AudioNative.Render, AudioNative.RoleMultimedia, &h) < 0) return false;
        if (h == 0) return true;
        string full = new(WindowsGetStringRawBuffer(h, out int length), 0, length);
        WindowsDeleteString(h);
        if (full.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)) full = full[Prefix.Length..];
        int end = full.IndexOf('#');
        if (full.Length > 0) deviceId = end < 0 ? full : full[..end];
        return true;
    }

    public static void Set(int pid, string? deviceId)
    {
        if (!Available) return;
        IntPtr h = 0;
        if (deviceId != null)
        {
            string full = Prefix + deviceId + Suffix;
            Marshal.ThrowExceptionForHR(WindowsCreateString(full, full.Length, out h));
        }
        try
        {
            var set = (delegate* unmanaged[Stdcall]<IntPtr, int, int, int, IntPtr, int>)(*(void***)_factory)[SetSlot];
            int hr = set(_factory, pid, AudioNative.Render, AudioNative.RoleMultimedia, h);
            if (hr >= 0) hr = set(_factory, pid, AudioNative.Render, AudioNative.RoleConsole, h);
            Marshal.ThrowExceptionForHR(hr);
        }
        finally { if (h != 0) WindowsDeleteString(h); }
    }
}
