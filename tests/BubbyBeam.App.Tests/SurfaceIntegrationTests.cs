using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using System.Windows.Threading;
using BubbyBeam.App.Native;
using BubbyBeam.App.Projection;
using BubbyBeam.App.Rendering;
using BubbyBeam.App.Services;
using BubbyBeam.Core.Displays;
using BubbyBeam.Core.Geometry;
using BubbyBeam.Core.Mapping;
using BubbyBeam.Core.Masks;
using BubbyBeam.Core.Profiles;

namespace BubbyBeam.App.Tests;

public class SurfaceIntegrationTests
{
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr h);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr h, IntPtr dc);
    [DllImport("gdi32.dll")] private static extern uint GetPixel(IntPtr dc, int x, int y);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr h, uint cmd);
    [DllImport("user32.dll")] private static extern IntPtr GetTopWindow(IntPtr h);

    private static (int R, int G, int B) Pixel(int x, int y)
    {
        var dc = GetDC(IntPtr.Zero);
        try { uint c = GetPixel(dc, x, y); return ((int)(c & 0xFF), (int)((c >> 8) & 0xFF), (int)((c >> 16) & 0xFF)); }
        finally { ReleaseDC(IntPtr.Zero, dc); }
    }

    /// <summary>Position in the top-level z-order (0 = top-most).</summary>
    private static int ZIndex(IntPtr hwnd)
    {
        int i = 0;
        for (var h = GetTopWindow(IntPtr.Zero); h != IntPtr.Zero; h = GetWindow(h, 2 /* GW_HWNDNEXT */), i++)
            if (h == hwnd) return i;
        return -1;
    }

    private static DisplayInfo Primary => DisplayService.Enumerate().First(d => d.IsPrimary);

    private static readonly ContentSource Red = new() { Name = "r", Kind = SourceKind.TestPattern, Pattern = TestPatternKind.Corners, PixelWidth = 400, PixelHeight = 400 };

    [Fact]
    public void Masks_always_draw_above_content()
    {
        Sta.Run(() =>
        {
            var d = Primary;
            // A surface showing the red top-left quadrant around (0.3,0.3), and a black mask over part of it.
            var surface = new Surface { Name = "s", SourceId = Red.Id, Corners = [new(0.1, 0.1), new(0.7, 0.1), new(0.7, 0.7), new(0.1, 0.7)] };
            using var gpu = new SurfaceRenderWindow(d, excludeFromCapture: false);
            gpu.Render([surface], [Red]);
            var overlay = new OverlayWindow(d);
            overlay.SetMasks([Mask.Rectangle(new Vec2(0.25, 0.25), new Vec2(0.06, 0.06))]);
            overlay.Show();
            Sta.Pump(400);
            gpu.ReassertTopmost();   // simulate a foreground change re-asserting the GPU window first…
            overlay.ReassertTopmost(); // …then the masks, as the controller does
            Sta.Pump(300);
            var masked = Pixel(d.X + (int)(d.Width * 0.25), d.Y + (int)(d.Height * 0.25));
            var content = Pixel(d.X + (int)(d.Width * 0.18), d.Y + (int)(d.Height * 0.18));
            overlay.Close();
            Assert.True(masked.R < 30 && masked.G < 30 && masked.B < 30, $"mask should be black over content, got {masked}");
            Assert.True(content.R > 200 && content.G < 60, $"content visible next to the mask, got {content}");
        });
    }

    private sealed class Rig : IDisposable
    {
        public readonly TempDataDir Dir = new();
        public List<DisplayInfo> Displays;
        public readonly DisplayService Service;
        public readonly ProjectionController C;
        public Rig(List<DisplayInfo> displays)
        {
            Displays = displays;
            Service = new DisplayService(Dispatcher.CurrentDispatcher, () => Displays.ToList());
            C = new ProjectionController(Dispatcher.CurrentDispatcher, Service,
                new ProfileStore(Path.Combine(Dir.Path, "profiles")), new BubbyBeam.Core.Settings.SettingsStore(Path.Combine(Dir.Path, "settings.json")));
        }
        public void Dispose() { C.Dispose(); Service.Dispose(); Dir.Dispose(); }
    }

    [Fact]
    public void Gpu_window_exists_only_while_there_is_content_to_show()
    {
        Sta.Run(() =>
        {
            using var r = new Rig([Primary]);
            r.C.StartProjection();
            Assert.Null(r.C.SurfaceWindow); // masks-only: no GPU window, no VRAM
            var s = r.C.AddTestPattern(TestPatternKind.Grid);
            Assert.NotNull(r.C.SurfaceWindow);
            Assert.True(r.C.SurfaceWindow!.RenderCount >= 1);
            // Masks above content in the z-order.
            Assert.True(ZIndex(r.C.Overlay!.Handle) < ZIndex(r.C.SurfaceWindow.Handle), "overlay must be above the GPU window");

            r.C.UpdateSurfaces(l => l.Select(x => x with { Visible = false }).ToList());
            Assert.Null(r.C.SurfaceWindow); // nothing visible → released
            r.C.Undo();
            Assert.NotNull(r.C.SurfaceWindow);

            r.C.SetBypass(true);
            Assert.Null(r.C.SurfaceWindow); // emergency hides content too
            r.C.SetBypass(false);
            Assert.NotNull(r.C.SurfaceWindow);

            r.C.StopProjection();
            Assert.Null(r.C.SurfaceWindow);
            Assert.Single(r.C.Profile.Surfaces);
            Assert.Equal(s.Id, r.C.Profile.Surfaces[0].Id);
        });
    }

    [Fact]
    public void Live_drag_frames_are_coalesced_and_not_in_undo()
    {
        Sta.Run(() =>
        {
            using var r = new Rig([Primary]);
            r.C.StartProjection();
            var s = r.C.AddTestPattern(TestPatternKind.Checker);
            int undoBefore = 0; while (r.C.CanUndo) { r.C.Undo(); undoBefore++; }
            for (int i = 0; i < undoBefore; i++) r.C.Redo();
            int renders = r.C.SurfaceWindow!.RenderCount;
            for (int i = 0; i < 30; i++)
                r.C.PreviewSurfaces([SurfaceGeometry.Translate(s, new Vec2(i * 0.001, 0))]);
            Sta.Pump(150);
            Assert.InRange(r.C.SurfaceWindow!.RenderCount - renders, 1, 3);
            r.C.StopProjection();
        });
    }

    [Fact]
    public void Removing_content_drops_unused_sources_and_undo_restores_them()
    {
        Sta.Run(() =>
        {
            using var r = new Rig([Primary]);
            var a = r.C.AddTestPattern(TestPatternKind.Grid);
            r.C.AddTestPattern(TestPatternKind.ColorBars);
            Assert.Equal(2, r.C.Profile.Sources.Count);
            r.C.UpdateSurfaces(l => l.Where(x => x.Id != a.Id).ToList());
            Assert.Single(r.C.Profile.Sources);
            r.C.Undo();
            Assert.Equal(2, r.C.Profile.Sources.Count);
            Assert.Equal(2, r.C.Profile.Surfaces.Count);
        });
    }

    [Fact]
    public void Imported_picture_is_copied_and_survives_original_deletion()
    {
        Sta.Run(() =>
        {
            using var r = new Rig([Primary]);
            string original = Path.Combine(r.Dir.Path, "photo.png");
            var px = SourcePixels.TestPattern(TestPatternKind.ColorBars, 300, 200);
            var bmp = System.Windows.Media.Imaging.BitmapSource.Create(300, 200, 96, 96, System.Windows.Media.PixelFormats.Pbgra32, null, px.Bgra, px.Stride);
            using (var fs = File.Create(original)) { var enc = new System.Windows.Media.Imaging.PngBitmapEncoder(); enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp)); enc.Save(fs); }

            var s = r.C.AddImage(original);
            var src = r.C.Profile.SourceFor(s)!;
            Assert.Equal(300, src.PixelWidth);
            Assert.StartsWith(r.C.MediaFolder, src.FilePath);
            // aspect kept in pixels
            var (w, h) = r.C.DisplaySize;
            double wPx = (s.Corners[1].X - s.Corners[0].X) * w, hPx = (s.Corners[3].Y - s.Corners[0].Y) * h;
            Assert.Equal(1.5, wPx / hPx, 3);

            File.Delete(original);
            r.C.SaveNow();
            r.C.StartProjection();
            Assert.Null(r.C.SurfaceWindow!.LastError); // loads from the media copy
            r.C.StopProjection();
            var reloaded = r.C.Profiles.Load(r.C.Profile.Name);
            Assert.Equal(src.FilePath, reloaded.Sources[0].FilePath);
        });
    }

    [Fact]
    public void Projector_unplug_releases_gpu_window_and_replug_restores_it()
    {
        Sta.Run(() =>
        {
            var p = Primary;
            using var r = new Rig([p]);
            r.C.StartProjection();
            r.C.AddTestPattern(TestPatternKind.Grid);
            Assert.NotNull(r.C.SurfaceWindow);
            r.Displays = [];
            r.Service.Refresh();
            Assert.Null(r.C.SurfaceWindow);
            r.Displays = [p];
            r.Service.Refresh();
            Assert.NotNull(r.C.SurfaceWindow);
            Assert.True(ZIndex(r.C.Overlay!.Handle) < ZIndex(r.C.SurfaceWindow!.Handle));
            r.C.StopProjection();
        });
    }

    [Fact]
    public void Many_surfaces_render_quickly()
    {
        Sta.Run(() =>
        {
            using var gpu = new SurfaceRenderWindow(Primary);
            var sources = Enum.GetValues<TestPatternKind>().Select(k => new ContentSource { Name = k.ToString(), Kind = SourceKind.TestPattern, Pattern = k, PixelWidth = 1280, PixelHeight = 720 }).ToList();
            var surfaces = Enumerable.Range(0, 16).Select(i =>
            {
                var s = SurfaceGeometry.Create("s" + i, sources[i % sources.Count].Id, 16.0 / 9, 1920, 1080, new Vec2(0.15 + (i % 4) * 0.23, 0.15 + (i / 4) * 0.23), 0.18,
                    (SurfaceShape)(i % 4));
                return i % 3 == 0 ? SurfaceGeometry.EnableMesh(s, 4, 4) : s;
            }).ToList();
            gpu.Render(surfaces, sources); // warm-up: loads textures and masks
            var times = new List<double>();
            for (int i = 0; i < 30; i++)
            {
                var moved = surfaces.Select(s => SurfaceGeometry.Translate(s, new Vec2(0.0005 * (i % 2 == 0 ? 1 : -1), 0))).ToList();
                var sw = Stopwatch.StartNew();
                gpu.Render(moved, sources);
                times.Add(sw.Elapsed.TotalMilliseconds);
            }
            times.Sort();
            double median = times[times.Count / 2];
            Assert.True(median < 16, $"16 surfaces should render within a 60 Hz frame, median {median:0.00} ms");
            Assert.Equal(sources.Count, gpu.CachedSourceTextures);
        });
    }
}

/// <summary>Content editing through the real UI (UI Automation + real mouse for one drag).</summary>
[Trait("Category", "Interactive")]
public class ContentUiTests
{
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern void mouse_event(uint flags, int dx, int dy, uint data, UIntPtr extra);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr h);

    private static JsonArray Surfaces(string dir, int expected)
    {
        var sw = Stopwatch.StartNew();
        JsonArray? last = null;
        while (sw.ElapsedMilliseconds < 6000)
        {
            var f = Directory.GetFiles(Path.Combine(dir, "profiles"), "*.json").FirstOrDefault();
            if (f != null)
            {
                try { last = JsonNode.Parse(File.ReadAllText(f))!["surfaces"]?.AsArray(); if (last?.Count == expected) return last; }
                catch (Exception) { }
            }
            Thread.Sleep(150);
        }
        throw new Xunit.Sdk.XunitException($"expected {expected} surfaces, found {last?.Count.ToString() ?? "none"}");
    }

    [Fact]
    public void Add_test_pattern_then_perspective_drag_a_corner_and_undo()
    {
        using var dir = new TempDataDir();
        using var app = new AppProcess(dir.Path);
        var w = UiTests.WaitWindow(app);
        UiTests.Activate(w, "Desktop Mapping");
        UiTests.Activate(w, "Live preview");
        UiTests.Activate(w, "Content mode");
        UiTests.Activate(w, "Add Checkerboard pattern");
        var arr = Surfaces(dir.Path, 1);
        var c0 = arr[0]!["corners"]![0]!;
        double x0 = c0["x"]!.GetValue<double>(), y0 = c0["y"]!.GetValue<double>();

        UiTests.Activate(w, "Corners perspective");
        var editor = UiTests.Find(w, "Content editor");
        var hwnd = IntPtr.Zero;
        foreach (System.Windows.Automation.AutomationElement e in System.Windows.Automation.AutomationElement.RootElement.FindAll(System.Windows.Automation.TreeScope.Children,
                     new System.Windows.Automation.PropertyCondition(System.Windows.Automation.AutomationElement.ProcessIdProperty, app.Process.Id)))
            if (e.Current.Name == "BubbyBeam") hwnd = new IntPtr(e.Current.NativeWindowHandle);
        SetForegroundWindow(hwnd);
        var r = editor.Current.BoundingRectangle;
        // Map normalized display coords → editor pixels (same letterbox math as the control: 14 px padding).
        double pad = 14, aw = r.Width - 2 * pad, ah = r.Height - 2 * pad;
        var disp = DisplayService.Enumerate().First(d => d.IsPrimary);
        double scale = Math.Min(aw / disp.Width, ah / disp.Height);
        double cw = disp.Width * scale, ch = disp.Height * scale, ox = r.Left + pad + (aw - cw) / 2, oy = r.Top + pad + (ah - ch) / 2;
        int sx = (int)(ox + x0 * cw), sy = (int)(oy + y0 * ch);

        SetCursorPos(sx, sy); Thread.Sleep(50);
        mouse_event(0x2, 0, 0, 0, UIntPtr.Zero);
        for (int i = 1; i <= 10; i++) { SetCursorPos(sx + i * 3, sy + i * 2); Thread.Sleep(15); }
        mouse_event(0x4, 0, 0, 0, UIntPtr.Zero);
        Thread.Sleep(300);

        var moved = Surfaces(dir.Path, 1)[0]!["corners"]!;
        var sw = Stopwatch.StartNew();
        while (Math.Abs(moved[0]!["x"]!.GetValue<double>() - x0) < 1e-6 && sw.ElapsedMilliseconds < 4000) { Thread.Sleep(200); moved = Surfaces(dir.Path, 1)[0]!["corners"]!; }
        Assert.True(moved[0]!["x"]!.GetValue<double>() > x0, "top-left corner moved right");
        // Perspective mode: the other corners stay put.
        Assert.Equal(arr[0]!["corners"]![2]!["x"]!.GetValue<double>(), moved[2]!["x"]!.GetValue<double>(), 9);

        UiTests.Activate(w, "Undo");
        sw.Restart();
        double back = 0;
        while (sw.ElapsedMilliseconds < 4000) { back = Surfaces(dir.Path, 1)[0]!["corners"]![0]!["x"]!.GetValue<double>(); if (Math.Abs(back - x0) < 1e-9) break; Thread.Sleep(200); }
        Assert.Equal(x0, back, 9);
    }
}
