using Microsoft.Win32;

namespace VolumeControl.Shell;

static class Autostart
{
    const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run", Name = "VolumeControl";
    static string Command => $"\"{Environment.ProcessPath}\" --tray";

    public static bool Enabled
    {
        get { using var k = Registry.CurrentUser.OpenSubKey(Run); return k?.GetValue(Name) is string; }
        set
        {
            using var k = Registry.CurrentUser.CreateSubKey(Run);
            if (value) k.SetValue(Name, Command); else k.DeleteValue(Name, false);
        }
    }

    /// Keeps the entry pointing at this exe if the folder was moved.
    public static void Refresh() { if (Enabled) Enabled = true; }
}
