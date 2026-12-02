namespace BubbyBeam.Core.Profiles;

/// <summary>
/// Daily copies of every profile, so a bad save, a crash or a wrong click can always be undone by hand.
/// Kept in &lt;data&gt;\backups\yyyy-MM-dd (outside the profiles folder, so they never show up as profiles).
/// The uninstaller leaves them alone together with the profiles.
/// </summary>
public static class ProfileBackups
{
    public const int KeepDays = 14;

    /// <summary>Copies the profiles into today's folder (once per day). Returns that folder, or null if nothing was copied.</summary>
    public static string? SnapshotToday(string profilesDir, string backupsRoot, DateTime today)
    {
        if (!Directory.Exists(profilesDir)) return null;
        var files = Directory.GetFiles(profilesDir, "*.json");
        if (files.Length == 0) return null;
        string dest = Path.Combine(backupsRoot, today.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
        if (Directory.Exists(dest) && Directory.GetFiles(dest, "*.json").Length > 0) return null;
        Directory.CreateDirectory(dest);
        foreach (var f in files) File.Copy(f, Path.Combine(dest, Path.GetFileName(f)), overwrite: true);
        Prune(backupsRoot, KeepDays);
        return dest;
    }

    /// <summary>Removes the oldest day folders beyond <paramref name="keep"/>. Only touches yyyy-MM-dd folders.</summary>
    public static void Prune(string backupsRoot, int keep)
    {
        if (!Directory.Exists(backupsRoot)) return;
        var days = Directory.GetDirectories(backupsRoot)
            .Where(d => DateTime.TryParseExact(Path.GetFileName(d), "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out _))
            .OrderByDescending(d => Path.GetFileName(d), StringComparer.Ordinal)
            .Skip(keep);
        foreach (var d in days) Directory.Delete(d, recursive: true);
    }
}
