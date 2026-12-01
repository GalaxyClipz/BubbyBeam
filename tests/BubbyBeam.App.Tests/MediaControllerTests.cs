using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using BubbyBeam.App.Projection;
using BubbyBeam.App.Rendering;
using BubbyBeam.App.Services;
using BubbyBeam.Core.Displays;
using BubbyBeam.Core.Geometry;
using BubbyBeam.Core.Mapping;
using BubbyBeam.Core.Profiles;
using BubbyBeam.Core.Settings;
using Xunit.Abstractions;

namespace BubbyBeam.App.Tests;

public class MediaControllerTests(ITestOutputHelper output)
{
    private static DisplayInfo Primary => DisplayService.Enumerate().First(d => d.IsPrimary);

    private sealed class Rig : IDisposable
    {
        public readonly TempDataDir Dir = new();
        public readonly DisplayService Service;
        public ProjectionController C;
        public Rig(AppSettings? settings = null)
        {
            if (settings != null) new SettingsStore(Path.Combine(Dir.Path, "settings.json")).Save(settings);
            Service = new DisplayService(Dispatcher.CurrentDispatcher, () => [Primary]);
            C = Make();
        }
        public ProjectionController Make() => new(Dispatcher.CurrentDispatcher, Service,
            new ProfileStore(Path.Combine(Dir.Path, "profiles")), new SettingsStore(Path.Combine(Dir.Path, "settings.json")));
        public void Dispose() { C.Dispose(); Service.Dispose(); Dir.Dispose(); }
    }

    private static bool PumpUntil(Func<bool> cond, int ms = 6000)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < ms) { if (cond()) return true; Sta.Pump(40); }
        return cond();
    }

    [Fact]
    public void Add_gif_and_video_play_and_controls_apply_live()
    {
        Sta.Run(() =>
        {
            using var r = new Rig();
            var gif = r.C.AddMedia(MediaSourceTests.Fixture("anim.gif"));
            var vid = r.C.AddMedia(MediaSourceTests.Fixture("colors.mp4"));
            var gs = r.C.Profile.SourceFor(gif)!;
            var vs = r.C.Profile.SourceFor(vid)!;
            Assert.Equal(SourceKind.Gif, gs.Kind);
            Assert.StartsWith(r.C.MediaFolder, gs.FilePath);           // GIF copied
            Assert.Equal(SourceKind.Video, vs.Kind);
            Assert.Equal(MediaSourceTests.Fixture("colors.mp4"), vs.FilePath); // video used in place
            Assert.Equal((320, 180), (vs.PixelWidth, vs.PixelHeight)); // size from the shell

            Assert.Null(r.C.Media(vs.Id)); // not projecting → nothing running
            r.C.StartProjection();
            Assert.True(r.C.SurfaceWindow!.IsTicking);
            var media = r.C.Media(vs.Id)!;
            Assert.True(PumpUntil(() => media.IsPlaying && media.PositionSeconds > 0.2), "video plays");
            r.C.UpdateSource(vs.Id, x => x with { PlaybackRate = 2, Muted = true, Loop = false });
            Sta.Pump(100);
            var src = r.C.Profile.SourceFor(vid)!;
            Assert.Equal(2, src.PlaybackRate);
            Assert.Same(media, r.C.Media(vs.Id)); // settings applied without restarting the video
            Assert.True(PumpUntil(() => r.C.Live(vs.Id)!.State == SourceState.Ended, 5000), "ends when not looping");
            media.Play(); // replays from the end
            Assert.True(PumpUntil(() => media.IsPlaying), "plays again");

            r.C.Undo(); // undo the settings change
            Assert.Equal(1, r.C.Profile.SourceFor(vid)!.PlaybackRate);
            r.C.StopProjection();
            Assert.Null(r.C.SurfaceWindow);
        });
    }

    [Fact]
    public void Limits_are_enforced_when_adding()
    {
        Sta.Run(() =>
        {
            using var r = new Rig(new AppSettings { MaxVideos = 1, MaxLiveWindows = 1 });
            r.C.AddMedia(MediaSourceTests.Fixture("colors.mp4"));
            var ex = Assert.Throws<InvalidOperationException>(() => r.C.AddMedia(MediaSourceTests.Fixture("colors.webm")));
            Assert.Contains("limit 1", ex.Message);
            Assert.Throws<NotSupportedException>(() => r.C.AddMedia(Path.Combine(r.Dir.Path, "notes.txt")));
        });
    }

    [Fact]
    public void Live_window_setup_survives_restart_and_reconnects()
    {
        Sta.Run(() =>
        {
            string title = "BubbyBeam restart test " + Guid.NewGuid().ToString("N")[..6];
            var win = new Window { Title = title, Width = 300, Height = 200, Left = 50, Top = 50, Background = Brushes.Magenta, ShowActivated = false };
            win.Show();
            Sta.Pump(300);
            var hwnd = new System.Windows.Interop.WindowInteropHelper(win).Handle;
            using var r = new Rig();
            var s = r.C.AddWindow(hwnd);
            r.C.SaveNow();
            r.C.Dispose();

            r.C = r.Make(); // "BubbyBeam restarted"
            r.C.AllowOwnProcessCaptureForTests = true; // the test window lives in the test process
            var src = r.C.Profile.Sources.Single();
            Assert.Equal(SourceKind.Window, src.Kind);
            Assert.Equal(title, src.Window!.Title);
            r.C.StartProjection();
            Assert.True(PumpUntil(() => r.C.Live(src.Id)?.State == SourceState.Playing && r.C.Live(src.Id)!.FramesShown > 0, 8000),
                $"live after restart: {r.C.Live(src.Id)?.Status}");
            r.C.StopProjection();
            win.Close();
        });
    }

    [Fact]
    public void Several_videos_gifs_and_windows_at_once_all_reach_the_screen()
    {
        Sta.Run(() =>
        {
            var d = Primary;
            var wins = new[] { Brushes.Red, Brushes.Blue }.Select((b, i) =>
            {
                var w = new Window { Title = $"BubbyBeam multi {i} {Guid.NewGuid():N}"[..30], Width = 260, Height = 180, Left = 20 + i * 280, Top = 20, Background = b, ShowActivated = false };
                w.Show();
                return w;
            }).ToList();
            Sta.Pump(300);
            var sources = new List<ContentSource>();
            foreach (var w in wins)
                sources.Add(new ContentSource { Name = w.Title, Kind = SourceKind.Window, Window = WindowList.MatchFor(new System.Windows.Interop.WindowInteropHelper(w).Handle) });
            sources.Add(new ContentSource { Name = "v1", Kind = SourceKind.Video, FilePath = MediaSourceTests.Fixture("colors.mp4"), Muted = true });
            sources.Add(new ContentSource { Name = "v2", Kind = SourceKind.Video, FilePath = MediaSourceTests.Fixture("colors.webm"), Muted = true });
            sources.Add(new ContentSource { Name = "g1", Kind = SourceKind.Gif, FilePath = MediaSourceTests.Fixture("anim.gif") });
            sources.Add(new ContentSource { Name = "g2", Kind = SourceKind.Gif, FilePath = MediaSourceTests.Fixture("anim.gif"), PlaybackRate = 2 });
            // 3×2 grid in the lower part of the screen (away from the test windows).
            var surfaces = sources.Select((s, i) => SurfaceGeometry.Create(s.Name, s.Id, 16.0 / 9, d.Width, d.Height,
                new Vec2(0.2 + (i % 3) * 0.3, 0.55 + (i / 3) * 0.25), 0.18)).ToList();
            using var gpu = new SurfaceRenderWindow(d, excludeFromCapture: false) { AllowOwnProcessCapture = true };
            gpu.Render(surfaces, sources);
            (int, int) P(int i) { var c = SurfaceGeometry.Center(surfaces[i]); return (d.X + (int)(c.X * d.Width), d.Y + (int)(c.Y * d.Height)); }
            bool Near((int R, int G, int B) c, (int R, int G, int B) e) => Math.Abs(c.R - e.R) < 70 && Math.Abs(c.G - e.G) < 70 && Math.Abs(c.B - e.B) < 70;
            Assert.True(PumpUntil(() => { var (x, y) = P(0); return Near(MediaSourceTests.Pixel(x, y), (255, 0, 0)); }), "window 1 (red)");
            Assert.True(PumpUntil(() => { var (x, y) = P(1); return Near(MediaSourceTests.Pixel(x, y), (0, 0, 255)); }), "window 2 (blue)");
            foreach (int i in new[] { 2, 3 })
            {
                if (gpu.Dynamic(sources[i].Id)!.State == SourceState.Unsupported) { output.WriteLine($"{sources[i].Name} unsupported here"); continue; }
                Assert.True(PumpUntil(() => { var (x, y) = P(i); var c = MediaSourceTests.Pixel(x, y); return Near(c, (255, 0, 0)) || Near(c, (0, 255, 0)); }), $"video {i} visible");
            }
            foreach (int i in new[] { 4, 5 })
                Assert.True(PumpUntil(() => { var (x, y) = P(i); var c = MediaSourceTests.Pixel(x, y); return Near(c, (255, 0, 0)) || Near(c, (0, 0, 255)); }), $"gif {i} visible");
            var sw = Stopwatch.StartNew();
            int before = gpu.TickRenders;
            Sta.Pump(3000);
            double fps = (gpu.TickRenders - before) / sw.Elapsed.TotalSeconds;
            output.WriteLine($"6 live sources: {fps:0.0} composed frames/s (cap {gpu.FrameRate}), last render {gpu.LastRenderMs:0.0} ms, textures {gpu.TextureBytes / 1024} KB");
            Assert.True(fps <= gpu.FrameRate + 3, "frame-rate cap respected");
            foreach (var w in wins) w.Close();
        });
    }
}

/// <summary>Longer playback session: memory/handles must stay flat while everything keeps animating.</summary>
[Trait("Category", "Stress")]
public class MediaSoakTests(ITestOutputHelper output)
{
    [Fact]
    public void Ninety_seconds_of_looping_video_gif_and_live_window_stays_bounded()
    {
        Sta.Run(() =>
        {
            var d = DisplayService.Enumerate().First(x => x.IsPrimary);
            var win = new Window { Title = "BubbyBeam soak " + Guid.NewGuid().ToString("N")[..6], Width = 300, Height = 200, Left = 30, Top = 30, ShowActivated = false };
            win.Show();
            Sta.Pump(300);
            var sources = new[]
            {
                new ContentSource { Name = "w", Kind = SourceKind.Window, Window = WindowList.MatchFor(new System.Windows.Interop.WindowInteropHelper(win).Handle) },
                new ContentSource { Name = "v", Kind = SourceKind.Video, FilePath = MediaSourceTests.Fixture("colors.mp4"), Muted = true },
                new ContentSource { Name = "g", Kind = SourceKind.Gif, FilePath = MediaSourceTests.Fixture("anim.gif") },
            };
            var surfaces = sources.Select((s, i) => SurfaceGeometry.Create(s.Name, s.Id, 16.0 / 9, d.Width, d.Height, new Vec2(0.25 + i * 0.25, 0.75), 0.2)).ToList();
            using var gpu = new SurfaceRenderWindow(d) { AllowOwnProcessCapture = true };
            gpu.Render(surfaces, sources);
            var colors = new[] { Brushes.Red, Brushes.Green, Brushes.Blue, Brushes.Yellow };
            using var proc = Process.GetCurrentProcess();
            Sta.Pump(5000); // warm up
            GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
            proc.Refresh();
            long priv0 = proc.PrivateMemorySize64; int h0 = proc.HandleCount; int f0 = gpu.TickRenders;
            var sw = Stopwatch.StartNew();
            int i = 0;
            while (sw.Elapsed < TimeSpan.FromSeconds(90))
            {
                win.Background = colors[i++ % colors.Length]; // keep the live window changing
                Sta.Pump(500);
            }
            GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
            proc.Refresh();
            long priv1 = proc.PrivateMemorySize64; int h1 = proc.HandleCount;
            output.WriteLine($"90 s: {gpu.TickRenders - f0} frames, private {priv0 / 1048576} → {priv1 / 1048576} MB, handles {h0} → {h1}");
            foreach (var dyn in gpu.DynamicSources) output.WriteLine($"  {dyn.GetType().Name}: {dyn.State}, frames {dyn.FramesShown}");
            Assert.InRange(priv1 - priv0, long.MinValue, 40L * 1024 * 1024);
            Assert.InRange(h1 - h0, -1000, 60);
            Assert.All(gpu.DynamicSources, x => Assert.True(x.FramesShown > 50, $"{x.GetType().Name} kept updating"));
            win.Close();
        }, timeoutSeconds: 180);
    }
}

public class FileUrlTests
{
    [Fact]
    public void Escapes_segments_and_keeps_drive()
    {
        Assert.Equal("file:///C:/My%20Videos/a%23b.mp4", VideoSource.FileUrl(@"C:\My Videos\a#b.mp4"));
        Assert.Equal("file://server/share/clip.mp4", VideoSource.FileUrl(@"\\server\share\clip.mp4"));
    }

    [Fact]
    public void Long_paths_work() // regression: System.Uri threw "hostname could not be parsed" for the test fixtures in Release
    {
        string longPath = @"C:\" + string.Join(@"\", Enumerable.Repeat("very_long_folder_name_x", 12)) + @"\colors.mp4";
        var url = VideoSource.FileUrl(longPath);
        Assert.StartsWith("file:///C:/very_long_folder_name_x/", url);
        Assert.EndsWith("/colors.mp4", url);
    }
}
