using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace BubbyBeam.App.Services;

/// <summary>
/// All on-disk locations. BUBBYBEAM_DATA_DIR overrides the root (used by automated tests so they
/// never touch the user's real profiles). Instance names are derived from the root so a test copy
/// and the user's copy can run side by side.
/// </summary>
public static class AppPaths
{
    public static string Root { get; } = ResolveRoot();

    public static string Profiles => Path.Combine(Root, "profiles");
    public static string Logs => Path.Combine(Root, "logs");
    public static string Backups => Path.Combine(Root, "backups");
    public static string SettingsFile => Path.Combine(Root, "settings.json");

    public static string InstanceKey { get; } =
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Root.ToUpperInvariant())))[..12];

    public static string MutexName => $@"Local\BubbyBeam.Instance.{InstanceKey}";
    public static string ShowEventName => $@"Local\BubbyBeam.Show.{InstanceKey}";
    public static string ExitEventName => $@"Local\BubbyBeam.Exit.{InstanceKey}";

    private static string ResolveRoot()
    {
        var env = Environment.GetEnvironmentVariable("BUBBYBEAM_DATA_DIR");
        if (!string.IsNullOrWhiteSpace(env)) return Path.GetFullPath(env);
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BubbyBeam");
    }
}
