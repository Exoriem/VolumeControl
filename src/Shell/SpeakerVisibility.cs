using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace VolumeControl.Shell;

// Windows 11 hosts the speaker inside the XAML Quick Settings button.
internal sealed class SpeakerVisibility : IDisposable
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr FindWindow(string cls, string? title);
    [DllImport("user32.dll")]
    static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
    [DllImport("Windows.UI.Xaml.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern int InitializeXamlDiagnosticsEx(string connection, uint process,
        string diagnostics, string tap, Guid clsid, string? data);

    const string Request = @"Local\VolumeControl.Speaker.Request.1";
    const string Ready = @"Local\VolumeControl.Speaker.Ready.1";
    static readonly Guid Tap = new("A065ADEE-6708-4688-9323-D9A00E1D2FBE");
    readonly EventWaitHandle _request = new(true, EventResetMode.ManualReset, Request);
    static readonly Lock Gate = new();

    static FileStream OpenModule()
    {
        using var resource = typeof(SpeakerVisibility).Assembly.GetManifestResourceStream("Speaker.dll")
            ?? throw new FileNotFoundException("Missing Speaker.dll");
        var hash = SHA256.HashData(resource);
        string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "VolumeControl", "Modules", Convert.ToHexString(hash));
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, "Speaker.dll");
        if (!File.Exists(path))
        {
            resource.Position = 0;
            using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
            resource.CopyTo(output);
        }
        var file = File.OpenRead(path);
        if (SHA256.HashData(file).SequenceEqual(hash)) return file;
        file.Dispose();
        throw new InvalidDataException("Speaker.dll does not match the bundled module.");
    }

    public static bool Hidden
    {
        get
        {
            try
            {
                if (!EventWaitHandle.TryOpenExisting(Ready, out var ready)) return false;
                using (ready) return ready.WaitOne(0);
            }
            catch (UnauthorizedAccessException) { return false; }
        }
    }

    public void Connect() => _ = Task.Run(() =>
    {
        try
        {
            lock (Gate)
            {
                if (_request.SafeWaitHandle.IsClosed) return;
                if (EventWaitHandle.TryOpenExisting(Ready, out var ready))
                {
                    ready.Dispose();
                    return;
                }
                var bar = FindWindow("Shell_TrayWnd", null);
                if (bar == 0 || GetWindowThreadProcessId(bar, out uint pid) == 0) return;
                using var process = System.Diagnostics.Process.GetProcessById((int)pid);
                if (!string.Equals(process.MainModule?.FileName,
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"),
                    StringComparison.OrdinalIgnoreCase)) return;
                using var file = OpenModule();
                int hr = 0;
                for (int i = 1; i <= 256; i++)
                {
                    if (_request.SafeWaitHandle.IsClosed) return;
                    hr = InitializeXamlDiagnosticsEx($"VisualDiagConnection{i}", pid, "", file.Name, Tap, null);
                    if (hr != unchecked((int)0x80070490)) break; // ERROR_NOT_FOUND
                }
                Marshal.ThrowExceptionForHR(hr);
            }
        }
        catch (Exception e) { Settings.Log(e); }
    });

    public void Dispose() => _request.Dispose();
}
