using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using BubbyBeam.App.Projection;
using BubbyBeam.App.Rendering;
using BubbyBeam.App.Services;
using BubbyBeam.Core.Displays;
using BubbyBeam.Core.Geometry;
using BubbyBeam.Core.Mapping;
using BubbyBeam.Core.Masks;
using BubbyBeam.Core.Profiles;
using BubbyBeam.Core.Settings;
using BubbyBeam.Core.Studio;
using Xunit.Abstractions;

namespace BubbyBeam.App.Tests;

/// <summary>v0.8 features on the real GPU and controller: sharp downscaling, effects, neon, 3D models, wire, solid pictures.</summary>
public class WallFeatureTests(ITestOutputHelper output)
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
    private static (int R, int G, int B) At(DisplayInfo d, Vec2 n) => Pixel(d.X + (int)Math.Round(n.X * d.Width), d.Y + (int)Math.Round(n.Y * d.Height));
    private static double Lum((int R, int G, int B) c) => (c.R + c.G + c.B) / 3.0;
    private static WallScene Dark => new(new WallSettings { Material = WallMaterial.Paint, Color = "#202020" }, true, 1, false, true);

    static WallFeatureTests() => Task.WaitAll([.. Enum.GetValues<WallMaterial>().Select(WallRenderer.PrepareAsync), .. Enum.GetValues<EffectKind>().Select(EffectSource.PrepareAsync)]);

    private static bool PumpUntil(Func<bool> cond, int ms = 8000)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < ms) { if (cond()) return true; Sta.Pump(30); }
        return cond();
    }

    [Fact]
    public void Fine_detail_shrunk_into_a_small_frame_is_smooth_not_sparkly()
    {
        // A 1-pixel black/white checkerboard (like small text) shown at 1/10 size. Without mip maps the GPU picks single
        // pixels and the result is random black/white noise; with them it averages to an even grey.
        const int n = 1024;
        var px = new byte[n * n * 4];
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                byte v = (byte)(((x + y) & 1) == 0 ? 255 : 0);
                int i = (y * n + x) * 4; px[i] = px[i + 1] = px[i + 2] = v; px[i + 3] = 255;
            }
        Sta.Run(() =>
        {
            var d = Primary;
            using var w = new SurfaceRenderWindow(d, excludeFromCapture: false) { PixelProvider = _ => new PixelData(n, n, px) };
            var src = new ContentSource { Name = "fine", Kind = SourceKind.Image, PixelWidth = n, PixelHeight = n };
            double sw = 100.0 / d.Width, sh = 100.0 / d.Height;
            var s = new Surface { SourceId = src.Id, Corners = [new(0.3, 0.3), new(0.3 + sw, 0.3), new(0.3 + sw, 0.3 + sh), new(0.3, 0.3 + sh)] };
            w.Render([s], [src], Dark);
            Sta.Pump(400);
            var vals = new List<double>();
            for (int i = 0; i < 8; i++) for (int j = 0; j < 8; j++) vals.Add(Lum(At(d, new Vec2(0.3 + sw * (0.15 + i * 0.1), 0.3 + sh * (0.15 + j * 0.1)))));
            double mean = vals.Average(), spread = vals.Max() - vals.Min();
            output.WriteLine($"mean {mean:0.0} spread {spread:0.0} vals {string.Join(" ", vals.Select(v => v.ToString("0")))} tex {w.TextureBytes}");
            Assert.InRange(mean, 90, 170);       // even grey (gamma/night light may shift it a little)
            Assert.True(spread < 40, $"noisy: spread {spread}");
        });
    }

    [Fact]
    public void Every_effect_compiles_and_draws_a_picture()
    {
        Sta.Run(() =>
        {
            var d = Primary;
            using var w = new SurfaceRenderWindow(d, excludeFromCapture: false);
            var lit = new List<EffectKind>();
            foreach (var k in Enum.GetValues<EffectKind>())
            {
                var src = ProjectionController.CreateEffectSource(k);
                var s = new Surface { SourceId = src.Id, Corners = [new(0.1, 0.1), new(0.9, 0.1), new(0.9, 0.9), new(0.1, 0.9)] };
                w.Render([s], [src], Dark);
                Assert.True(PumpUntil(() => (w.Dynamic(src.Id)?.FramesShown ?? 0) >= 2, 5000), $"{k} drew no frames ({w.Dynamic(src.Id)?.Status})");
                double lum = Enumerable.Range(0, 30).Average(i => Lum(At(d, new Vec2(0.15 + (i % 6) * 0.14, 0.15 + (i / 6) * 0.15))));
                output.WriteLine($"{k}: {lum:0.0}");
                if (lum > 3) lit.Add(k);
                w.Render([], [], Dark);
            }
            // Some effects are dark most of the time (lightning between flashes, music effects in silence).
            Assert.True(lit.Count >= 18, $"only {lit.Count} effects visible: {string.Join(", ", lit)}");
            Assert.Contains(EffectKind.Plasma, lit);
            Assert.Contains(EffectKind.Fire, lit);
        });
    }

    [Fact]
    public void Music_levels_drive_the_equalizer()
    {
        Sta.Run(() =>
        {
            var d = Primary;
            try
            {
                using var w = new SurfaceRenderWindow(d, excludeFromCapture: false);
                var src = ProjectionController.CreateEffectSource(EffectKind.Equalizer);
                var s = new Surface { SourceId = src.Id, Corners = [new(0.1, 0.1), new(0.9, 0.1), new(0.9, 0.9), new(0.1, 0.9)] };
                double Lit() => Enumerable.Range(0, 60).Average(i => Lum(At(d, new Vec2(0.12 + (i % 12) * 0.065, 0.3 + (i / 12) * 0.1))));
                AudioMonitor.TestLevels = () => default;
                w.Render([s], [src], Dark);
                PumpUntil(() => (w.Dynamic(src.Id)?.FramesShown ?? 0) >= 3, 5000);
                Sta.Pump(300);
                double quiet = Lit();
                AudioMonitor.TestLevels = () => new Core.Audio.AudioLevels(0.9, 0.95, 0.9, 0.8, 1);
                Sta.Pump(500);
                double loud = Lit();
                output.WriteLine($"quiet {quiet:0.0} loud {loud:0.0}");
                Assert.True(loud > quiet + 5, $"quiet {quiet} loud {loud}");
            }
            finally { AudioMonitor.TestLevels = null; }
        });
    }

    [Fact]
    public void Neon_light_glows_along_the_outline_and_light_only_is_not_a_cutout()
    {
        Sta.Run(() =>
        {
            var d = Primary;
            using var w = new SurfaceRenderWindow(d, excludeFromCapture: false);
            var m = Mask.Rectangle(new Vec2(0.5, 0.5), new Vec2(0.4, 0.4)) with { Neon = new NeonSpec { Effect = NeonEffect.Solid, Color = "#FF0000", LightOnly = true } };
            w.Render([], [], Dark, [m]);
            Sta.Pump(400);
            var onLine = At(d, new Vec2(0.3, 0.5));            // left edge of the rectangle
            var near = At(d, new Vec2(0.3 - 0.02, 0.5));         // glow just outside
            var far = At(d, new Vec2(0.05, 0.05));
            output.WriteLine($"line {onLine} near {near} far {far}");
            Assert.True(onLine.R > 180 && onLine.R > onLine.B + 40, $"line {onLine}");
            Assert.True(near.R > far.R + 15, $"glow {near} vs {far}");
            Assert.True(Math.Abs(far.R - 0x20) < 20, $"far {far}");
            Assert.True(w.NeonDraws >= 1);
            var p = new Profile { Masks = [m, Mask.Rectangle(new Vec2(0.2, 0.2), new Vec2(0.1, 0.1))] };
            Assert.Single(p.CutoutMasks());
            Assert.Single(p.NeonMasks());
        });
    }

    [Fact]
    public void A_3D_model_renders_lit_and_turns()
    {
        using var dir = new TempDataDir();
        var path = Path.Combine(dir.Path, "cube.obj");
        File.WriteAllText(path, """
            v -1 -1 -1
            v 1 -1 -1
            v 1 1 -1
            v -1 1 -1
            v -1 -1 1
            v 1 -1 1
            v 1 1 1
            v -1 1 1
            f 1 2 3 4
            f 5 8 7 6
            f 1 5 6 2
            f 2 6 7 3
            f 3 7 8 4
            f 5 1 4 8
            """);
        Sta.Run(() =>
        {
            var d = Primary;
            using var w = new SurfaceRenderWindow(d, excludeFromCapture: false);
            var src = new ContentSource { Name = "cube", Kind = SourceKind.Model, FilePath = path, PixelWidth = ModelSource.Size, PixelHeight = ModelSource.Size, Model = new ModelSpec { Tint = "#3399FF" } };
            double sh = 0.5, sw = sh * d.Height / d.Width;
            var s = new Surface { SourceId = src.Id, Corners = [new(0.5 - sw / 2, 0.25), new(0.5 + sw / 2, 0.25), new(0.5 + sw / 2, 0.75), new(0.5 - sw / 2, 0.75)] };
            w.Render([s], [src], Dark);
            Assert.True(PumpUntil(() => (w.Dynamic(src.Id)?.FramesShown ?? 0) >= 3, 5000));
            var centre = At(d, new Vec2(0.5, 0.5));
            var corner = At(d, new Vec2(0.5 - sw / 2 + 0.005, 0.26));
            output.WriteLine($"centre {centre} corner {corner} {w.Dynamic(src.Id)!.Status}");
            Assert.True(centre.B > centre.R + 30 && centre.B > 80, $"model not drawn: {centre}");
            Assert.True(Math.Abs(corner.R - 0x20) < 15, $"background not transparent: {corner}");
            int f0 = w.Dynamic(src.Id)!.FramesShown;
            Sta.Pump(300);
            Assert.True(w.Dynamic(src.Id)!.FramesShown > f0, "model is not turning");
        });
    }

    [Fact]
    public void Hanging_wire_and_nail_are_drawn_above_a_framed_picture()
    {
        Sta.Run(() =>
        {
            var d = Primary;
            using var w = new SurfaceRenderWindow(d, excludeFromCapture: false);
            var wall = new WallScene(new WallSettings { Material = WallMaterial.Paint, Color = "#E0E0E0" }, true, 1, false, true);
            var src = new ContentSource { Name = "q", Kind = SourceKind.TestPattern, Pattern = TestPatternKind.Corners, PixelWidth = 640, PixelHeight = 480 };
            double pw = 0.25, ph = pw * d.Width / d.Height * 480 / 640;
            var frame = FrameSpec.ForStyle(FrameStyle.Black);
            var s = new Surface { SourceId = src.Id, Corners = [new(0.4, 0.45), new(0.4 + pw, 0.45), new(0.4 + pw, 0.45 + ph), new(0.4, 0.45 + ph)], Frame = frame };
            var outer = Rect2.FromPoints(FrameGeometry.OuterCorners(s, d.Width, d.Height));
            var nail = new Vec2(outer.Center.X, outer.Y - FrameGeometry.NailDrop(frame with { Wire = true }) * outer.Height);
            w.Render([s], [src], wall);
            Sta.Pump(300);
            double without = Lum(At(d, nail));
            w.Render([s with { Frame = frame with { Wire = true } }], [src], wall);
            Sta.Pump(300);
            double with = Lum(At(d, nail));
            output.WriteLine($"nail spot without {without:0} with {with:0}");
            Assert.True(without > 200, $"wall should be light there: {without}");
            Assert.True(with < without - 40, $"no nail drawn: {with}");
        });
    }

    private sealed class Rig : IDisposable
    {
        public readonly TempDataDir Dir = new();
        public readonly DisplayService Service;
        public readonly ProjectionController C;
        public Rig()
        {
            Service = new DisplayService(Dispatcher.CurrentDispatcher, () => [Primary]);
            C = new ProjectionController(Dispatcher.CurrentDispatcher, Service, new ProfileStore(Path.Combine(Dir.Path, "profiles")), new SettingsStore(Path.Combine(Dir.Path, "settings.json")));
        }
        public void Dispose() { C.Dispose(); Service.Dispose(); Dir.Dispose(); }
    }

    [Fact]
    public void Mouse_bumps_a_picture_which_swings_and_solid_pictures_stop_the_pointer()
    {
        Sta.Run(() =>
        {
            using var r = new Rig();
            var d = Primary;
            r.C.StartProjection();
            r.C.SetMode(ProjectionMode.Hybrid);
            var clock = r.C.AddClock();
            PumpUntil(() => r.C.HangingCount == 0, 10000);
            var s = r.C.Profile.Surfaces.First(x => x.Id == clock.Id);
            var outer = Rect2.FromPoints(FrameGeometry.OuterCorners(s, d.Width, d.Height));
            // Pointer moving right into the lower half of the clock.
            var inside = new Vec2(d.X + (outer.X + 0.02) * d.Width, d.Y + (outer.Y + outer.Height * 0.8) * d.Height);
            var before = new Vec2(inside.X - 30, inside.Y);
            bool held = r.C.ProcessCursor(before, inside, 0.016, d.X, d.Y, d.Width, d.Height, mouseDown: false, moveCursor: false);
            Assert.True(held, "solid picture should stop the pointer");
            Assert.Equal(1, r.C.Bumps);
            Assert.Equal(1, r.C.HangingCount);
            // Holding a mouse button (dragging a window) is never blocked.
            PumpUntil(() => r.C.HangingCount == 0, 10000);
            Sta.Pump(250);
            Assert.False(r.C.ProcessCursor(before, inside, 0.016, d.X, d.Y, d.Width, d.Height, mouseDown: true, moveCursor: false));
            // Off: the pointer passes, the picture still swings.
            r.C.UpdateSettings(r.C.Settings with { SolidDecorations = false });
            Sta.Pump(250);
            r.C.ProcessCursor(before, before, 0.016, d.X, d.Y, d.Width, d.Height, false, false);
            Assert.False(r.C.ProcessCursor(before, inside, 0.016, d.X, d.Y, d.Width, d.Height, mouseDown: false, moveCursor: false));
            Assert.True(r.C.Bumps >= 2);
        });
    }

    [Fact]
    public void Remove_takes_a_clock_off_the_wall_and_undo_brings_it_back()
    {
        Sta.Run(() =>
        {
            using var r = new Rig();
            var clock = r.C.AddClock();
            Assert.Single(r.C.Profile.Sources);
            r.C.RemoveSurface(clock.Id);
            Assert.Empty(r.C.Profile.Surfaces);
            Assert.Empty(r.C.Profile.Sources);
            r.C.Undo();
            Assert.Single(r.C.Profile.Surfaces);
            Assert.Single(r.C.Profile.Sources);
        });
    }

    [Fact]
    public void Tracing_in_the_editor_is_shown_on_the_projector()
    {
        Sta.Run(() =>
        {
            using var r = new Rig();
            r.C.StartProjection();
            r.C.SetDraft([new(0.1, 0.1), new(0.4, 0.1), new(0.4, 0.3)], new Vec2(0.4, 0.3));
            Sta.Pump(100);
            Assert.True(r.C.Overlay!.DraftElements >= 5, $"{r.C.Overlay.DraftElements}");
            r.C.SetDraft(null, null);
            Assert.Equal(0, r.C.Overlay.DraftElements);
            r.C.SetBypass(true);
            r.C.SetDraft([new(0.1, 0.1), new(0.4, 0.1)], new Vec2(0.2, 0.2));
            Assert.Equal(0, r.C.Overlay.DraftElements);
        });
    }

    [Fact]
    public void Firefox_fix_adds_one_line_and_undo_removes_it()
    {
        using var dir = new TempDataDir();
        var prof = Directory.CreateDirectory(Path.Combine(dir.Path, "abc.default-release")).FullName;
        File.WriteAllText(Path.Combine(prof, "prefs.js"), "// prefs");
        File.WriteAllText(Path.Combine(prof, "user.js"), "user_pref(\"a\", 1);");
        Assert.Equal(1, BrowserFix.ApplyFirefox(dir.Path));
        Assert.Equal(0, BrowserFix.ApplyFirefox(dir.Path));                 // only once
        var text = File.ReadAllText(Path.Combine(prof, "user.js"));
        Assert.Contains("user_pref(\"a\", 1);", text);                     // user's own lines kept
        foreach (var pr in BrowserFix.Prefs) Assert.Contains(pr + "\", false)", text);   // occlusion + EcoQoS + bg video
        Assert.Equal(1, BrowserFix.UndoFirefox(dir.Path));
        var after = File.ReadAllText(Path.Combine(prof, "user.js"));
        foreach (var pr in BrowserFix.Prefs) Assert.DoesNotContain(pr, after);
    }

    [Fact]
    public void Firefox_fix_from_older_version_gets_only_the_new_lines()
    {
        using var dir = new TempDataDir();
        var prof = Directory.CreateDirectory(Path.Combine(dir.Path, "x.default")).FullName;
        File.WriteAllText(Path.Combine(prof, "prefs.js"), "// prefs");
        File.WriteAllText(Path.Combine(prof, "user.js"), "user_pref(\"" + BrowserFix.Pref + "\", false); // added by BubbyBeam\n");
        Assert.Equal(1, BrowserFix.ApplyFirefox(dir.Path));
        var text = File.ReadAllText(Path.Combine(prof, "user.js"));
        foreach (var pr in BrowserFix.Prefs)
            Assert.Single(System.Text.RegularExpressions.Regex.Matches(text, System.Text.RegularExpressions.Regex.Escape("\"" + pr + "\"")));
    }
}
