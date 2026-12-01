using Microsoft.Win32;

namespace BubbyBeam.App.Services;

/// <summary>
/// Optional launch-at-sign-in. Uses only the per-user Run key (HKCU). No services, no scheduled tasks.
/// Off unless the user enables it in Settings.
/// </summary>
public static class StartupRegistration
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "BubbyBeam";

    public static bool IsEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(ValueName) is string;
    }

    public static void Set(bool enabled)
    {
        // Tests run with BUBBYBEAM_DATA_DIR; never touch the real Run key from a test copy.
        if (Environment.GetEnvironmentVariable("BUBBYBEAM_DATA_DIR") != null) return;
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled)
        {
            string exe = Environment.ProcessPath ?? throw new InvalidOperationException("Unknown executable path.");
            key.SetValue(ValueName, $"\"{exe}\" --tray");
        }
        else if (key.GetValue(ValueName) != null)
        {
            key.DeleteValue(ValueName);
        }
    }
}
