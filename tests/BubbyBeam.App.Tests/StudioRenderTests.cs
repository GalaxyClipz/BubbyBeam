using System.Runtime.InteropServices;
using BubbyBeam.App.Rendering;
using BubbyBeam.App.Services;
using BubbyBeam.Core.Displays;
using BubbyBeam.Core.Geometry;
using BubbyBeam.Core.Mapping;
using BubbyBeam.Core.Studio;
using Xunit.Abstractions;

namespace BubbyBeam.App.Tests;

/// <summary>Wall Illusion Studio on the real GPU: pixels read back from the screen (capture exclusion off for the test).</summary>
public class StudioRenderTests(ITestOutputHelper output)
{
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr h);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr h, IntPtr dc);
    [DllImport("gdi32.dll")] private static extern uint GetPixel(IntPtr dc, int x, int y);

    private static (int R, int G, int B) Pixel(int x, int y)
    {
        var dc = GetDC(IntPtr.Zero);
        try { uint c = GetPixel(dc, x, y); return ((int)(c & 0xFF), (int)((c >> 8) & 0xFF), (int)((c >> 16) & 0xFF)); }
        finally { ReleaseDC(IntPtr.Zero, dc); }
    }

    private static DisplayInfo Primary => DisplayService.Enumerate().First(d => d.IsPrimary);
    private static (int X, int Y) Px(DisplayInfo d, Vec2 n) => (d.X + (int)Math.Round(n.X * d.Width), d.Y + (int)Math.Round(n.Y * d.Height));
    private static (int R, int G, int B) At(DisplayInfo d, Vec2 n) { var (x, y) = Px(d, n); return Pixel(x, y); }
    private static double Lum((int R, int G, int B) c) => (c.R + c.G + c.B) / 3.0;
    private static bool Near((int R, int G, int B) c, (int R, int G, int B) e, int tol) => Math.Abs(c.R - e.R) <= tol && Math.Abs(c.G - e.G) <= tol && Math.Abs(c.B - e.B) <= tol;

    private static readonly ContentSource Quadrants = new() { Name = "q", Kind = SourceKind.TestPattern, Pattern = TestPatternKind.Corners, PixelWidth = 640, PixelHeight = 360 };

    private static WallScene Scene(WallSettings w, bool lighting = true, bool decorations = true) => new(w, true, 1, lighting, decorations);

    /// <summary>Wall shaders compile in the background on first use (flat colour meanwhile); pixel tests want the real wall at once.</summary>
    static StudioRenderTests() => PrepareAllMaterials();

    private static void PrepareAllMaterials() => Task.WaitAll(Enum.GetValues<WallMaterial>().Select(WallRenderer.PrepareAsync).ToArray());

    [Fact]
    public void Flat_wall_without_lighting_is_exactly_the_chosen_colour()
    {
        Sta.Run(() =>
        {
            var d = Primary;
            using var w = new SurfaceRenderWindow(d, excludeFromCapture: false);
            w.Render([], [], Scene(new WallSettings { Material = WallMaterial.Paint, Color = "#3366CC" }, lighting: false));
            Sta.Pump(400);
            foreach (var p in new Vec2[] { new(0.1, 0.1), new(0.5, 0.5), new(0.9, 0.85) })
                Assert.True(Near(At(d, p), (0x33, 0x66, 0xCC), 25), $"{p}: {At(d, p)}"); // display colour filters (e.g. Night light) shift blue a little
        });
    }

    [Fact]
    public void Light_from_the_left_makes_the_left_side_brighter_and_materials_differ()
    {
        Sta.Run(() =>
        {
            var d = Primary;
            using var w = new SurfaceRenderWindow(d, excludeFromCapture: false);
            var wall = new WallSettings { Material = WallMaterial.Plaster, Color = "#B0B0B0", LightAngle = -90, LightStrength = 1, Warmth = 0 };
            w.Render([], [], Scene(wall));
            Sta.Pump(400);
            double left = Enumerable.Range(0, 9).Average(i => Lum(At(d, new Vec2(0.08, 0.1 + i * 0.1))));
            double right = Enumerable.Range(0, 9).Average(i => Lum(At(d, new Vec2(0.92, 0.1 + i * 0.1))));
            output.WriteLine($"left {left:0.0} right {right:0.0}");
            Assert.True(left > right + 10, $"left {left} right {right}");

            var samples = new List<double>();
            foreach (var m in Enum.GetValues<WallMaterial>())
            {
                w.Render([], [], Scene(new WallSettings { Material = m, Color = "#B08060" }));
                Sta.Pump(250);
                // Texture: brightness varies across a small area for every material.
                var vals = Enumerable.Range(0, 40).Select(i => Lum(At(d, new Vec2(0.3 + i * 0.01, 0.5 + (i % 7) * 0.01)))).ToArray();
                double spread = vals.Max() - vals.Min();
                output.WriteLine($"{m}: spread {spread:0.0}");
                Assert.True(spread > 1.5, $"{m} looks completely flat");
                samples.Add(vals.Average());
            }
            Assert.Equal(Enum.GetValues<WallMaterial>().Length, w.WallRenders - 1);   // each material rendered once (plus the first wall)
        });
    }

    public static TheoryData<int> Displays()
    {
        var t = new TheoryData<int>();
        for (int i = 0; i < DisplayService.Enumerate().Count; i++) t.Add(i);
        return t;
    }

    /// <summary>Runs on every connected display — on the test PC that includes the projector (Anker Capsule 3).</summary>
    [Theory]
    [MemberData(nameof(Displays))]
    public void Framed_picture_has_content_mat_frame_and_a_shadow_below(int displayIndex)
    {
        Sta.Run(() =>
        {
            var d = DisplayService.Enumerate()[displayIndex];
            output.WriteLine($"display {d.DisplayLabel} at ({d.X},{d.Y})");
            using var w = new SurfaceRenderWindow(d, excludeFromCapture: false);
            var frame = new FrameSpec { Style = FrameStyle.Black, Width = 0.12, Mat = 0.12, MatColor = "#F0F0F0", Glass = false, Depth = 1 };
            var s = new Surface { SourceId = Quadrants.Id, Corners = WallPlacement.Corners(new Rect2(0.35, 0.25, 0.3, 0.3 * d.Width / d.Height * 9 / 16)), Frame = frame };
            var wall = new WallSettings { Material = WallMaterial.Paint, Color = "#C8C8C8", LightAngle = 0, LightStrength = 0.8, Warmth = 0 };
            w.Render([s], [Quadrants], Scene(wall));
            Sta.Pump(400);
            var (bu, bv, mu, mv) = FrameGeometry.BorderUv(s, frame, d.Width, d.Height);
            var H = Homography.SquareToQuad(s.Corners);
            var content = At(d, H.Map(new Vec2(0.25, 0.25)));
            var mat = At(d, H.Map(new Vec2(0.5, -mv * 0.5)));
            var moulding = At(d, H.Map(new Vec2(0.5, -mv - (bv - mv) * 0.5)));
            var under = At(d, H.Map(new Vec2(0.5, 1 + bv + 0.03)));
            var farWall = At(d, new Vec2(0.5, 0.95));
            output.WriteLine($"content {content} mat {mat} frame {moulding} under {under} wall {farWall}");
            Assert.True(Near(content, (255, 0, 0), 40), "picture inside the frame");
            Assert.True(Lum(mat) > 200, "light mat around the picture");
            Assert.True(Lum(moulding) < 70, "black moulding");
            Assert.True(Lum(under) < Lum(farWall) - 12, "shadow on the wall below the frame (light from above)");
        });
    }

    [Fact]
    public void Decorations_off_draws_plain_content_and_shelf_without_content_is_drawn()
    {
        Sta.Run(() =>
        {
            var d = Primary;
            using var w = new SurfaceRenderWindow(d, excludeFromCapture: false);
            var frame = new FrameSpec { Style = FrameStyle.Black, Width = 0.15, Glass = false };
            var s = new Surface { SourceId = Quadrants.Id, Corners = WallPlacement.Corners(new Rect2(0.35, 0.3, 0.3, 0.3)), Frame = frame };
            var shelf = new Surface { Corners = WallPlacement.Corners(new Rect2(0.1, 0.8, 0.3, 0.04)), Frame = FrameSpec.ForStyle(FrameStyle.Shelf) };
            var wall = new WallSettings { Material = WallMaterial.Paint, Color = "#FFFFFF" };
            var H = Homography.SquareToQuad(s.Corners);
            var (_, bv, _, _) = FrameGeometry.BorderUv(s, frame, d.Width, d.Height);
            var band = H.Map(new Vec2(0.5, -bv * 0.5));

            w.Render([s, shelf], [Quadrants], Scene(wall, decorations: true));
            Sta.Pump(300);
            Assert.True(Lum(At(d, band)) < 80, "frame drawn");
            var plank = At(d, new Vec2(0.25, 0.82));
            Assert.True(plank.R > plank.B + 20 && Lum(plank) < 200, $"wooden shelf {plank}");

            w.Render([s, shelf], [Quadrants], Scene(wall, decorations: false));
            Sta.Pump(300);
            Assert.True(Lum(At(d, band)) > 150, "no frame when decorations are off");
            Assert.True(Near(At(d, H.Map(new Vec2(0.25, 0.25))), (255, 0, 0), 40), "content still shown");
        });
    }

    [Fact]
    public void First_use_of_a_material_never_blocks_shows_flat_colour_then_the_wall_and_is_cached_on_disk()
    {
        var dir = Path.Combine(Path.GetTempPath(), "bb-shaders-" + Guid.NewGuid().ToString("N"));
        ShaderCache.FolderOverride = dir;
        ShaderCache.ClearMemory();
        try
        {
            Sta.Run(() =>
            {
                var d = Primary;
                var sc = Scene(new WallSettings { Material = WallMaterial.Stone, Color = "#3366CC" }, lighting: false);
                int compiled = ShaderCache.CompileCount;
                using (var w = new SurfaceRenderWindow(d, excludeFromCapture: false))
                {
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    w.Render([], [], sc);
                    output.WriteLine($"first render (cold cache) {sw.ElapsedMilliseconds} ms");
                    Assert.True(sw.ElapsedMilliseconds < 1500, $"render blocked {sw.ElapsedMilliseconds} ms"); // small shaders compile inline; the big one must not
                    Assert.Equal(0, w.WallRenders);
                    Sta.Pump(250);
                    Assert.True(Near(At(d, new Vec2(0.5, 0.5)), (0x33, 0x66, 0xCC), 25), "flat colour while compiling");
                    var until = DateTime.UtcNow.AddSeconds(10);
                    while (w.WallRenders == 0 && DateTime.UtcNow < until) Sta.Pump(30);   // re-rendered by itself when ready
                    Assert.Equal(1, w.WallRenders);
                }
                Assert.True(ShaderCache.CompileCount > compiled);
                Assert.NotEmpty(Directory.GetFiles(dir, "*.cso"));

                // Next start: from disk, no compile, wall at once.
                ShaderCache.ClearMemory();
                compiled = ShaderCache.CompileCount;
                using (var w = new SurfaceRenderWindow(d, excludeFromCapture: false))
                {
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    w.Render([], [], sc);
                    output.WriteLine($"first render (warm disk cache) {sw.ElapsedMilliseconds} ms");
                    Assert.Equal(1, w.WallRenders);
                }
                Assert.Equal(compiled, ShaderCache.CompileCount);

                // A damaged cache file is ignored and replaced.
                foreach (var f in Directory.GetFiles(dir, "*.cso")) File.WriteAllBytes(f, [1, 2, 3, 4]);
                ShaderCache.ClearMemory();
                using (var w = new SurfaceRenderWindow(d, excludeFromCapture: false))
                {
                    w.Render([], [], sc);
                    var until = DateTime.UtcNow.AddSeconds(10);
                    while (w.WallRenders == 0 && DateTime.UtcNow < until) Sta.Pump(30);
                    Assert.Equal(1, w.WallRenders);
                }
            });
        }
        finally
        {
            ShaderCache.FolderOverride = null;
            ShaderCache.ClearMemory();
            PrepareAllMaterials();
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    /// <summary>Per-frame cost of a full studio scene (wall + 6 framed pictures with shadows) — the animated path redraws all of it.</summary>
    [Fact]
    public void Studio_frame_cost_stays_well_inside_one_60_hz_frame()
    {
        Sta.Run(() =>
        {
            var d = Primary;
            using var w = new SurfaceRenderWindow(d, excludeFromCapture: false);
            var surfaces = Enumerable.Range(0, 6).Select(i => new Surface
            {
                SourceId = Quadrants.Id,
                Corners = WallPlacement.Corners(new Rect2(0.05 + (i % 3) * 0.32, 0.1 + (i / 3) * 0.45, 0.25, 0.3)),
                Frame = FrameSpec.ForStyle((FrameStyle)(1 + i % 6)),
            }).ToList();
            var sc = Scene(new WallSettings { Material = WallMaterial.Brick });
            w.Render(surfaces, [Quadrants], sc);   // first: wall texture + content texture
            var times = new List<double>();
            for (int i = 0; i < 60; i++) { w.Render(surfaces, [Quadrants], sc); times.Add(w.LastRenderMs); }
            times.Sort();
            double median = times[30], p95 = times[56];
            output.WriteLine($"studio frame: median {median:0.00} ms, p95 {p95:0.00} ms, max {times[^1]:0.00} ms (incl. Present)");
            Assert.True(median < 8, $"median {median} ms");
        });
    }

    [Fact]
    public void Slow_animated_frames_lower_the_frame_rate_and_it_recovers()
    {
        Sta.Run(() =>
        {
            var gif = new ContentSource { Name = "g", Kind = SourceKind.Gif, FilePath = MediaSourceTests.Fixture("anim.gif"), PlaybackRate = 4 };
            var s = SurfaceGeometry.Create("g", gif.Id, 16.0 / 9, Primary.Width, Primary.Height, new Vec2(0.5, 0.5), 0.2);
            using var w = new SurfaceRenderWindow(Primary, excludeFromCapture: false) { FrameRate = 30 };
            w.Render([s], [gif]);
            Assert.True(w.IsTicking);
            w.TestExtraFrameCostMs = 40;                            // simulated slow GPU: 40 ms a frame at 30 fps
            var until = DateTime.UtcNow.AddSeconds(8);
            while (!w.FrameRateReduced && DateTime.UtcNow < until) Sta.Pump(50);
            output.WriteLine($"reduced to {w.EffectiveFrameRate} fps");
            Assert.True(w.FrameRateReduced, "adaptive quality should lower the rate");
            w.TestExtraFrameCostMs = 0;
            until = DateTime.UtcNow.AddSeconds(40);
            while (w.FrameRateReduced && DateTime.UtcNow < until) Sta.Pump(100);
            Assert.Equal(30, w.EffectiveFrameRate);
        }, timeoutSeconds: 90);
    }

    [Fact]
    public void Lower_wall_scale_uses_a_smaller_texture_and_still_fills_the_screen()
    {
        Sta.Run(() =>
        {
            var d = Primary;
            using var w = new SurfaceRenderWindow(d, excludeFromCapture: false) { WallScale = 0.5 };
            w.Render([], [], Scene(new WallSettings { Material = WallMaterial.Paint, Color = "#3366CC" }, lighting: false));
            Sta.Pump(300);
            Assert.Equal((long)Math.Round(d.Width * 0.5) * (long)Math.Round(d.Height * 0.5) * 4, w.WallTextureBytes);
            foreach (var p in new Vec2[] { new(0.02, 0.02), new(0.5, 0.5), new(0.98, 0.97) })
                Assert.True(Near(At(d, p), (0x33, 0x66, 0xCC), 25), $"{p}: {At(d, p)}");
        });
    }

    [Fact]
    public void Wall_material_is_cached_between_frames()
    {
        Sta.Run(() =>
        {
            using var w = new SurfaceRenderWindow(Primary, excludeFromCapture: false);
            var sc = Scene(new WallSettings { Material = WallMaterial.Brick });
            for (int i = 0; i < 5; i++) w.Render([], [], sc);
            Assert.Equal(1, w.WallRenders);
            w.Render([], [], sc with { Wall = sc.Wall with { Color = "#112233" } });
            Assert.Equal(2, w.WallRenders);
            Assert.Equal((long)Primary.Width * Primary.Height * 4, w.WallTextureBytes);
            w.Render([], [], WallScene.None);
            Assert.Equal(2, w.WallRenders);
        });
    }

    [Fact]
    public void Clock_face_shows_the_time()
    {
        Sta.Run(() =>
        {
            var px = ClockSource.Draw(new DateTime(2026, 1, 1, 3, 0, 0));
            int n = ClockSource.Size, c = n / 2;
            double L(int x, int y) { int i = (y * n + x) * 4; return (px[i] + px[i + 1] + px[i + 2]) / 3.0; }
            int r = (int)(n * 0.18);
            Assert.True(L(c + r, c) < 80, "hour hand points to 3");
            Assert.True(L(c, c - (int)(n * 0.3)) < 120, "minute (and second) hand point to 12");
            Assert.True(L(c - r, c) > 180, "nothing points to 9");
            Assert.Equal(0, px[3]);                         // transparent outside the dial (top-left corner)
            Assert.NotEqual(ClockSource.Draw(new DateTime(2026, 1, 1, 3, 0, 1)), px);
        });
    }
}
