using BubbyBeam.Core.Profiles;

namespace BubbyBeam.Core.Tests;

public class ProfileBackupTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "bb-backup-" + Guid.NewGuid().ToString("N"));
    private string Profiles => Path.Combine(_root, "profiles");
    private string Backups => Path.Combine(_root, "backups");

    public ProfileBackupTests()
    {
        Directory.CreateDirectory(Profiles);
        File.WriteAllText(Path.Combine(Profiles, "Desk.json"), "{\"name\":\"Desk\"}");
        File.WriteAllText(Path.Combine(Profiles, "Wall.json"), "{\"name\":\"Wall\"}");
    }

    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }

    [Fact]
    public void Copies_every_profile_once_per_day()
    {
        var day = new DateTime(2026, 12, 1);
        var dest = ProfileBackups.SnapshotToday(Profiles, Backups, day);
        Assert.NotNull(dest);
        Assert.True(File.Exists(Path.Combine(dest!, "Desk.json")));
        Assert.True(File.Exists(Path.Combine(dest!, "Wall.json")));
        File.WriteAllText(Path.Combine(Profiles, "Desk.json"), "{\"name\":\"changed\"}");
        Assert.Null(ProfileBackups.SnapshotToday(Profiles, Backups, day));            // the day's first copy is kept
        Assert.Contains("Desk", File.ReadAllText(Path.Combine(dest!, "Desk.json")));
    }

    [Fact]
    public void Keeps_only_the_newest_days_and_nothing_else_is_touched()
    {
        for (int i = 0; i < ProfileBackups.KeepDays + 5; i++) ProfileBackups.SnapshotToday(Profiles, Backups, new DateTime(2026, 11, 1).AddDays(i));
        Directory.CreateDirectory(Path.Combine(Backups, "my stuff"));
        ProfileBackups.Prune(Backups, ProfileBackups.KeepDays);
        var days = Directory.GetDirectories(Backups).Select(Path.GetFileName).Where(n => n != "my stuff").ToList();
        Assert.Equal(ProfileBackups.KeepDays, days.Count);
        Assert.DoesNotContain("2026-11-01", days);
        Assert.True(Directory.Exists(Path.Combine(Backups, "my stuff")));
    }

    [Fact]
    public void Nothing_to_back_up_is_fine()
    {
        Assert.Null(ProfileBackups.SnapshotToday(Path.Combine(_root, "missing"), Backups, DateTime.Today));
    }
}
