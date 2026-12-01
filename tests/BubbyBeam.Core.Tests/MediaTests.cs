using BubbyBeam.Core.Mapping;
using BubbyBeam.Core.Profiles;

namespace BubbyBeam.Core.Tests;

public class GifTimelineTests
{
    [Fact]
    public void Frames_follow_delays_and_loop()
    {
        var t = new GifTimeline([100, 200, 300]);
        Assert.Equal(600, t.TotalMs);
        Assert.Equal(0, t.FrameAt(0, true));
        Assert.Equal(0, t.FrameAt(99, true));
        Assert.Equal(1, t.FrameAt(100, true));
        Assert.Equal(2, t.FrameAt(450, true));
        Assert.Equal(0, t.FrameAt(600, true));   // wraps
        Assert.Equal(1, t.FrameAt(1350, true)); // 1350 % 600 = 150 → second frame
    }

    [Fact]
    public void Without_loop_last_frame_stays()
    {
        var t = new GifTimeline([100, 100]);
        Assert.Equal(1, t.FrameAt(5000, false));
    }

    [Fact]
    public void Tiny_delays_are_treated_like_browsers_do()
    {
        var t = new GifTimeline([0, 10, 20]);
        Assert.Equal([100, 100, 20], t.Delays);
    }

    [Fact]
    public void Single_frame_and_empty()
    {
        Assert.Equal(0, new GifTimeline([50]).FrameAt(12345, true));
        Assert.Throws<ArgumentException>(() => new GifTimeline([]));
    }
}

public class WindowMatcherTests
{
    private static WindowCandidate C(long h, string p, string t, string c = "Chrome_WidgetWin_1") => new(h, p, t, c);
    private static readonly WindowMatch Saved = new() { ProcessName = "chrome", Title = "Dashboard - Chrome", ClassName = "Chrome_WidgetWin_1" };

    [Fact]
    public void Exact_title_wins()
    {
        var m = WindowMatcher.Find(Saved, [C(1, "chrome", "Other"), C(2, "chrome", "Dashboard - Chrome"), C(3, "obs", "Dashboard - Chrome")]);
        Assert.Equal(2, m!.Value.Handle);
    }

    [Fact]
    public void Title_changed_but_only_window_of_that_class_matches()
    {
        var m = WindowMatcher.Find(Saved, [C(5, "chrome", "Dashboard (2) - Chrome"), C(6, "chrome", "x", "OtherClass")]);
        Assert.Equal(5, m!.Value.Handle);
    }

    [Fact]
    public void Ambiguous_windows_are_not_guessed()
    {
        Assert.Null(WindowMatcher.Find(Saved, [C(5, "chrome", "A"), C(6, "chrome", "B")]));
    }

    [Fact]
    public void Other_process_never_matches()
    {
        Assert.Null(WindowMatcher.Find(Saved, [C(9, "msedge", "Dashboard - Chrome")]));
    }

    [Theory]
    [InlineData("a.GIF", SourceKind.Gif)]
    [InlineData("clip.mp4", SourceKind.Video)]
    [InlineData("clip.WebM", SourceKind.Video)]
    [InlineData("photo.jpeg", SourceKind.Image)]
    public void File_kinds(string file, SourceKind kind) => Assert.Equal(kind, WindowMatcher.KindForFile(file));

    [Fact]
    public void Unknown_extension_is_null() => Assert.Null(WindowMatcher.KindForFile("notes.txt"));
}

public class MediaSourceModelTests : IDisposable
{
    private readonly TempDir _dir = new();
    public void Dispose() => _dir.Dispose();

    [Fact]
    public void Sanitize_clamps_rate_and_volume()
    {
        var s = new ContentSource { PlaybackRate = 99, Volume = -3 }.Sanitized();
        Assert.Equal(ContentSource.MaxRate, s.PlaybackRate);
        Assert.Equal(0, s.Volume);
        Assert.Equal(1, new ContentSource { PlaybackRate = double.NaN }.Sanitized().PlaybackRate);
    }

    [Fact]
    public void Animated_flags()
    {
        Assert.True(new ContentSource { Kind = SourceKind.Video }.IsAnimated);
        Assert.True(new ContentSource { Kind = SourceKind.Window }.IsAnimated);
        Assert.False(new ContentSource { Kind = SourceKind.Image }.IsAnimated);
    }

    [Fact]
    public void Media_and_window_sources_round_trip_and_are_sanitized_on_load()
    {
        var store = new ProfileStore(_dir.Path);
        var video = new ContentSource { Name = "v", Kind = SourceKind.Video, FilePath = @"D:\clips\a.mp4", Loop = false, PlaybackRate = 1.5, Volume = 0.3, Muted = true, AutoPlay = false };
        var win = new ContentSource { Name = "w", Kind = SourceKind.Window, Window = new WindowMatch { ProcessName = "chrome", Title = "T", ClassName = "C" } };
        var sv = SurfaceGeometry.Create("sv", video.Id, 16.0 / 9, 1920, 1080);
        var sw = SurfaceGeometry.Create("sw", win.Id, 4.0 / 3, 1920, 1080);
        store.Save(new Profile { Name = "M", Sources = [video, win], Surfaces = [sv, sw] });
        var p = store.Load("M");
        var v = p.Sources[0];
        Assert.Equal((SourceKind.Video, false, 1.5, 0.3, true, false), (v.Kind, v.Loop, v.PlaybackRate, v.Volume, v.Muted, v.AutoPlay));
        Assert.Equal("chrome", p.Sources[1].Window!.ProcessName);
        Assert.DoesNotContain("isAnimated", File.ReadAllText(store.PathFor("M")));

        var bad = """{ "schemaVersion": 2, "name": "B", "sources": [ { "kind": "Video", "playbackRate": 50, "volume": 9 } ] }""";
        var b = store.Parse(bad);
        Assert.Equal(ContentSource.MaxRate, b.Sources[0].PlaybackRate);
        Assert.Equal(1, b.Sources[0].Volume);
    }
}
