using BubbyBeam.Core.Settings;

namespace BubbyBeam.Core.Tests;

public class RecoveryTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "bb-marker-" + Guid.NewGuid().ToString("N"));
    private string File_ => Path.Combine(_dir, "running.json");
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private static readonly DateTimeOffset T = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void First_run_and_clean_exits_are_normal()
    {
        var m = new RunMarker(File_);
        var p = m.Begin(T);
        Assert.True(p.EndedCleanly);
        Assert.False(p.SafeStart);
        Assert.True(File.Exists(File_));
        m.End();
        Assert.False(File.Exists(File_));
        Assert.True(new RunMarker(File_).Begin(T).EndedCleanly);
    }

    [Fact]
    public void One_quick_crash_is_tolerated_two_in_a_row_trigger_safe_start()
    {
        new RunMarker(File_).Begin(T);                 // crash 1 (never ended, never stable)
        var p1 = new RunMarker(File_).Begin(T);
        Assert.False(p1.EndedCleanly);
        Assert.Equal(1, p1.QuickFailures);
        Assert.False(p1.SafeStart);                     // e.g. a power cut while starting: still projects
        var p2 = new RunMarker(File_).Begin(T);         // crash 2 right after starting
        Assert.Equal(2, p2.QuickFailures);
        Assert.True(p2.SafeStart);
    }

    [Fact]
    public void A_crash_after_running_stably_is_not_a_crash_loop()
    {
        var m = new RunMarker(File_);
        new RunMarker(File_).Begin(T);                  // one quick failure on record
        m = new RunMarker(File_);
        m.Begin(T);
        m.MarkStable(T);                                // ran > 60 s, then killed
        var p = new RunMarker(File_).Begin(T);
        Assert.False(p.EndedCleanly);
        Assert.True(p.WasStable);
        Assert.Equal(0, p.QuickFailures);
        Assert.False(p.SafeStart);
    }

    [Fact]
    public void A_clean_exit_resets_the_count_and_a_damaged_marker_is_one_unclean_exit()
    {
        new RunMarker(File_).Begin(T);
        var m = new RunMarker(File_); m.Begin(T); m.End();
        Assert.Equal(0, new RunMarker(File_).Begin(T).QuickFailures);

        File.WriteAllText(File_, "{ not json");
        var p = new RunMarker(File_).Begin(T);
        Assert.False(p.EndedCleanly);
        Assert.False(p.SafeStart);
    }
}
