using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using BubbyBeam.App.Rendering;
using BubbyBeam.App.Services;
using BubbyBeam.Core.Displays;
using BubbyBeam.Core.Geometry;
using BubbyBeam.Core.Mapping;
using Xunit.Abstractions;

namespace BubbyBeam.App.Tests;

/// <summary>Animated and live content verified on the real screen (pixels read back after the GPU presents).</summary>
public class MediaSourceTests(ITestOutputHelper output)
{
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr h);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr h, IntPtr dc);
    [DllImport("gdi32.dll")] private static extern uint GetPixel(IntPtr dc, int x, int y);
    [DllImport("user32.dll")] private static extern bool SetWindowDisplayAffinity(IntPtr h, uint a);

    internal static (int R, int G, int B) Pixel(int x, int y)
    {
        var dc = GetDC(IntPtr.Zero);
        try { uint c = GetPixel(dc, x, y); return ((int)(c & 0xFF), (int)((c >> 8) & 0xFF), (int)((c >> 16) & 0xFF)); }
        finally { ReleaseDC(IntPtr.Zero, dc); }
    }

    internal static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", name);
    private static DisplayInfo Primary => DisplayService.Enumerate().First(d => d.IsPrimary);

    /// <summary>Surface in the right-hand part of the screen, away from test windows on the left.</summary>
    private static Surface SurfaceFor(ContentSource s) => new()
    {
        Name = s.Name, SourceId = s.Id,
        Corners = [new(0.62, 0.15), new(0.95, 0.15), new(0.95, 0.55), new(0.62, 0.55)],
    };

    private static (int X, int Y) Probe(DisplayInfo d) => (d.X + (int)(d.Width * 0.785), d.Y + (int)(d.Height * 0.35));

    private static bool IsRed((int R, int G, int B) c) => c.R > 180 && c.G < 80 && c.B < 80;
    private static bool IsGreen((int R, int G, int B) c) => c.G > 180 && c.R < 80 && c.B < 80;
    private static bool IsBlue((int R, int G, int B) c) => c.B > 180 && c.R < 80 && c.G < 80;

    /// <summary>Pumps the dispatcher (so the render tick runs) until the condition holds.</summary>
    private static bool PumpUntil(Func<bool> cond, int timeoutMs = 6000)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            if (cond()) return true;
            Sta.Pump(40);
        }
        return cond();
    }

    [Fact]
    public void Gif_animates_on_screen_and_pause_holds_the_frame()
    {
        Sta.Run(() =>
        {
            var d = Primary;
            var src = new ContentSource { Name = "gif", Kind = SourceKind.Gif, FilePath = Fixture("anim.gif"), PixelWidth = 160, PixelHeight = 90 };
            using var w = new SurfaceRenderWindow(d, excludeFromCapture: false);
            w.Render([SurfaceFor(src)], [src]);
            var (x, y) = Probe(d);
            Assert.True(w.IsTicking, "animated content must start the render tick");
            Assert.True(PumpUntil(() => IsRed(Pixel(x, y))), $"red frame, got {Pixel(x, y)}");
            Assert.True(PumpUntil(() => IsBlue(Pixel(x, y))), $"blue frame, got {Pixel(x, y)}");
            Assert.True(PumpUntil(() => IsRed(Pixel(x, y))), "loops back to red");
            var gif = (GifSource)w.Dynamic(src.Id)!;
            Assert.Equal(2, gif.FrameCount);
            gif.Pause();
            Sta.Pump(100);
            var held = Pixel(x, y);
            Sta.Pump(1200);
            Assert.Equal(held, Pixel(x, y));
            w.Render([], [src]);
            Assert.False(w.IsTicking, "no animated content → no render tick");
            Assert.Empty(w.DynamicSources);
        });
    }

    [Theory]
    [InlineData("colors.mp4")]
    [InlineData("colors.webm")]
    public void Video_plays_seeks_loops_on_screen(string file)
    {
        Sta.Run(() =>
        {
            var d = Primary;
            var src = new ContentSource { Name = file, Kind = SourceKind.Video, FilePath = Fixture(file), PixelWidth = 320, PixelHeight = 180, Muted = true };
            using var w = new SurfaceRenderWindow(d, excludeFromCapture: false);
            w.Render([SurfaceFor(src)], [src]);
            var (x, y) = Probe(d);
            var dyn = w.Dynamic(src.Id)!;
            PumpUntil(() => dyn.State is not SourceState.Loading, 8000);
            if (dyn.State == SourceState.Unsupported)
            {
                // Honest outcome on PCs without the codec (e.g. VP9 for WebM): reported, not crashed.
                output.WriteLine($"{file}: not supported on this PC — {dyn.Status}");
                Assert.Contains("can't be played", dyn.Status);
                return;
            }
            var video = (VideoSource)dyn;
            output.WriteLine($"{file}: native {video.NativeWidth}x{video.NativeHeight}, duration {video.DurationSeconds:0.00}s");
            Assert.True(PumpUntil(() => IsRed(Pixel(x, y))), $"first second is red, got {Pixel(x, y)} ({dyn.Status})");
            Assert.True(PumpUntil(() => IsGreen(Pixel(x, y)), 4000), $"then green, got {Pixel(x, y)}");
            // Loops back to red (Loop defaults to true).
            Assert.True(PumpUntil(() => IsRed(Pixel(x, y)), 4000), "loops");
            video.Pause();
            video.Seek(1.5);
            Assert.True(PumpUntil(() => IsGreen(Pixel(x, y)), 4000), $"seek to 1.5 s shows green, got {Pixel(x, y)}");
            Assert.Equal(SourceState.Paused, video.State);
            Sta.Pump(800);
            Assert.True(IsGreen(Pixel(x, y)), "paused frame holds");
            Assert.True(video.FramesShown > 10);
        });
    }

    [Fact]
    public void Missing_video_reports_missing_instead_of_crashing()
    {
        Sta.Run(() =>
        {
            var src = new ContentSource { Name = "gone", Kind = SourceKind.Video, FilePath = @"C:\nope\gone.mp4" };
            using var w = new SurfaceRenderWindow(Primary);
            w.Render([SurfaceFor(src)], [src]);
            Assert.Equal(SourceState.Missing, w.Dynamic(src.Id)!.State);
            Assert.Contains("missing", w.Dynamic(src.Id)!.Status);
        });
    }

    private static Window TestWindow(string title, Brush bg, double left = 40, double top = 60)
    {
        var win = new Window { Title = title, Width = 320, Height = 220, Left = left, Top = top, Background = bg, ShowActivated = false, WindowStyle = WindowStyle.SingleBorderWindow };
        win.Show();
        return win;
    }

    [Fact]
    public void Live_window_updates_resizes_minimises_closes_reconnects_and_reports_protection()
    {
        Sta.Run(() =>
        {
            var d = Primary;
            string title = "BubbyBeam capture test " + Guid.NewGuid().ToString("N")[..6];
            var win = TestWindow(title, Brushes.Red);
            Sta.Pump(300);
            var hwnd = new System.Windows.Interop.WindowInteropHelper(win).Handle;
            var src = new ContentSource { Name = "live", Kind = SourceKind.Window, Window = WindowList.MatchFor(hwnd) };
            using var w = new SurfaceRenderWindow(d, excludeFromCapture: false) { AllowOwnProcessCapture = true };
            w.Render([SurfaceFor(src)], [src]);
            var cap = (WindowCaptureSource)w.Dynamic(src.Id)!;
            var (x, y) = Probe(d);

            Assert.True(PumpUntil(() => IsRed(Pixel(x, y))), $"live window shows red, got {Pixel(x, y)} ({cap.Status})");
            win.Background = Brushes.Lime;
            Assert.True(PumpUntil(() => IsGreen(Pixel(x, y))), $"live update to green, got {Pixel(x, y)}");

            win.Width = 500; win.Height = 300;
            Assert.True(PumpUntil(() => cap.PoolRecreations >= 1), "resize rebuilds the frame pool");
            Assert.True(PumpUntil(() => IsGreen(Pixel(x, y))), "still shows the window after resize");

            win.WindowState = WindowState.Minimized;
            Assert.True(PumpUntil(() => cap.State == SourceState.Minimized), "minimised state");
            Sta.Pump(400);
            Assert.True(IsGreen(Pixel(x, y)), "last picture kept while minimised");
            win.WindowState = WindowState.Normal;

            win.Close();
            Assert.True(PumpUntil(() => cap.State == SourceState.Closed), "closed state");
            Assert.Contains("closed", cap.Status);

            var again = TestWindow(title, Brushes.Blue, 60, 80); // "the app opened it again"
            Assert.True(PumpUntil(() => cap.Reconnects >= 1, 8000), "reconnects to the reopened window");
            Assert.True(PumpUntil(() => IsBlue(Pixel(x, y))), $"shows the reopened window, got {Pixel(x, y)}");

            var h2 = new System.Windows.Interop.WindowInteropHelper(again).Handle;
            SetWindowDisplayAffinity(h2, 1 /* WDA_MONITOR */);
            Assert.True(PumpUntil(() => cap.State == SourceState.Protected), "protected window reported");
            Assert.Contains("does not allow", cap.Status);
            SetWindowDisplayAffinity(h2, 0);
            again.Close();
            output.WriteLine($"frames {cap.FramesShown}, reconnects {cap.Reconnects}, pool rebuilds {cap.PoolRecreations}");
        });
    }

    [Fact]
    public void Live_window_limit_is_enforced()
    {
        Sta.Run(() =>
        {
            var d = Primary;
            var wins = Enumerable.Range(0, 3).Select(i => TestWindow("BubbyBeam limit test " + i + " " + Guid.NewGuid().ToString("N")[..4], Brushes.Gray, 30 + i * 40, 30 + i * 40)).ToList();
            Sta.Pump(300);
            var sources = wins.Select(win => new ContentSource { Name = win.Title, Kind = SourceKind.Window, Window = WindowList.MatchFor(new System.Windows.Interop.WindowInteropHelper(win).Handle) }).ToList();
            using var w = new SurfaceRenderWindow(d) { AllowOwnProcessCapture = true, MaxLiveWindows = 2 };
            w.Render(sources.Select((s, i) => SurfaceGeometry.Create(s.Name, s.Id, 1.5, d.Width, d.Height, new Vec2(0.2 + i * 0.3, 0.8), 0.15)).ToList(), sources);
            Assert.Equal(2, w.DynamicSources.Count(x => x is WindowCaptureSource));
            var third = w.Dynamic(sources[2].Id)!;
            Assert.Equal(SourceState.LimitReached, third.State);
            Assert.Contains("Limit", third.Status);
            foreach (var win in wins) win.Close();
        });
    }

    [Fact]
    public void Repeated_media_and_capture_sources_do_not_leak()
    {
        Sta.Run(() =>
        {
            var d = Primary;
            var win = TestWindow("BubbyBeam leak test " + Guid.NewGuid().ToString("N")[..6], Brushes.Orange);
            Sta.Pump(300);
            var live = new ContentSource { Name = "live", Kind = SourceKind.Window, Window = WindowList.MatchFor(new System.Windows.Interop.WindowInteropHelper(win).Handle) };
            var vid = new ContentSource { Name = "v", Kind = SourceKind.Video, FilePath = Fixture("colors.mp4"), Muted = true };
            var gif = new ContentSource { Name = "g", Kind = SourceKind.Gif, FilePath = Fixture("anim.gif") };
            var all = new[] { live, vid, gif };
            var surfaces = all.Select((s, i) => SurfaceGeometry.Create(s.Name, s.Id, 1.6, d.Width, d.Height, new Vec2(0.6 + i * 0.12, 0.8), 0.12)).ToList();
            using var w = new SurfaceRenderWindow(d) { AllowOwnProcessCapture = true };
            void Cycle() { w.Render(surfaces, all); Sta.Pump(120); w.Render([], all); Sta.Pump(20); }
            for (int i = 0; i < 3; i++) Cycle();
            GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
            var start = NativeTest.Resources();
            using var proc = Process.GetCurrentProcess();
            long priv0 = proc.PrivateMemorySize64;
            for (int i = 0; i < 20; i++) Cycle();
            GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
            Sta.Pump(300);
            var end = NativeTest.Resources();
            proc.Refresh();
            long priv1 = proc.PrivateMemorySize64;
            output.WriteLine($"handles {start.handles}->{end.handles}, GDI {start.gdi}->{end.gdi}, USER {start.user}->{end.user}, private {priv0 / 1048576} MB -> {priv1 / 1048576} MB");
            Assert.InRange(end.handles - start.handles, -2000, 150);
            Assert.InRange((int)end.gdi - (int)start.gdi, -1000, 10);
            Assert.InRange((int)end.user - (int)start.user, -1000, 10);
            Assert.InRange(priv1 - priv0, long.MinValue, 120L * 1024 * 1024);
            Assert.Empty(w.DynamicSources);
            win.Close();
        });
    }
}
