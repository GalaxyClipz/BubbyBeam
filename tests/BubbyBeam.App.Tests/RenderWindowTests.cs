using System.Runtime.InteropServices;
using BubbyBeam.App.Native;
using BubbyBeam.App.Rendering;
using BubbyBeam.App.Services;
using BubbyBeam.Core.Displays;
using BubbyBeam.Core.Geometry;
using BubbyBeam.Core.Mapping;
using Xunit.Abstractions;

namespace BubbyBeam.App.Tests;

/// <summary>
/// Verifies what actually reaches the screen: reads composed desktop pixels back from the screen DC after the
/// GPU window presents. Capture exclusion is turned off for these checks (and tested separately).
/// </summary>
public class RenderWindowTests(ITestOutputHelper output)
{
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr h);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr h, IntPtr dc);
    [DllImport("gdi32.dll")] private static extern uint GetPixel(IntPtr dc, int x, int y);

    private static (int R, int G, int B) Pixel(int x, int y)
    {
        var dc = GetDC(IntPtr.Zero);
        try
        {
            uint c = GetPixel(dc, x, y);
            return ((int)(c & 0xFF), (int)((c >> 8) & 0xFF), (int)((c >> 16) & 0xFF));
        }
        finally { ReleaseDC(IntPtr.Zero, dc); }
    }

    private static DisplayInfo Primary => DisplayService.Enumerate().First(d => d.IsPrimary);

    private static readonly ContentSource Quadrants = new() { Name = "q", Kind = SourceKind.TestPattern, Pattern = TestPatternKind.Corners, PixelWidth = 640, PixelHeight = 360 };

    private static Surface Skewed => new()
    {
        Name = "skew",
        SourceId = Quadrants.Id,
        Corners = [new(0.15, 0.20), new(0.70, 0.12), new(0.80, 0.85), new(0.22, 0.75)],
    };

    private static (int X, int Y) Px(DisplayInfo d, Vec2 n) => (d.X + (int)Math.Round(n.X * d.Width), d.Y + (int)Math.Round(n.Y * d.Height));

    private static void AssertColor((int R, int G, int B) c, (int R, int G, int B) expected, string what)
    {
        Assert.True(Math.Abs(c.R - expected.R) <= 40 && Math.Abs(c.G - expected.G) <= 40 && Math.Abs(c.B - expected.B) <= 40,
            $"{what}: expected ~{expected}, got {c}");
    }

    private static readonly (int, int, int) Red = (255, 0, 0), Green = (0, 255, 0), Blue = (0, 0, 255), Yellow = (255, 255, 0);

    private static (int, int, int) At(DisplayInfo d, Surface s, double u, double v)
    {
        var (x, y) = Px(d, SurfaceGeometry.Map(s, new Vec2(u, v)));
        return Pixel(x, y);
    }

    [Fact]
    public void Window_is_click_through_topmost_and_composition_based()
    {
        Sta.Run(() =>
        {
            var d = Primary;
            using var w = new SurfaceRenderWindow(d);
            w.Render([Skewed], [Quadrants]);
            Sta.Pump(300);
            long ex = Win32.GetExStyle(w.Handle);
            // Windows does not allow WS_EX_LAYERED together with WS_EX_NOREDIRECTIONBITMAP; WS_EX_TRANSPARENT does the job.
            Assert.True((ex & Win32.WS_EX_TRANSPARENT) != 0, $"click-through, exstyle 0x{ex:X}");
            Assert.True((ex & Win32.WS_EX_TOPMOST) != 0 && (ex & Win32.WS_EX_NOACTIVATE) != 0 && (ex & Win32.WS_EX_TOOLWINDOW) != 0, $"exstyle 0x{ex:X}");
            Assert.True((ex & 0x00200000) != 0, $"WS_EX_NOREDIRECTIONBITMAP, exstyle 0x{ex:X}");
            var (x, y) = Px(d, SurfaceGeometry.Center(Skewed));
            Assert.NotEqual(w.Handle, NativeTest.RootAt(x, y)); // drawn content never takes clicks
        });
    }

    [Fact]
    public void Corner_pinned_picture_appears_on_screen_perspective_correct()
    {
        Sta.Run(() =>
        {
            var d = Primary;
            using var w = new SurfaceRenderWindow(d, excludeFromCapture: false);
            var outside = Px(d, new Vec2(0.95, 0.05));
            var before = Pixel(outside.X, outside.Y);
            w.Render([Skewed], [Quadrants]);
            Sta.Pump(400);
            AssertColor(At(d, Skewed, 0.25, 0.25), Red, "top-left quadrant");
            AssertColor(At(d, Skewed, 0.75, 0.25), Green, "top-right quadrant");
            AssertColor(At(d, Skewed, 0.75, 0.75), Blue, "bottom-right quadrant");
            AssertColor(At(d, Skewed, 0.25, 0.75), Yellow, "bottom-left quadrant");
            // Points close to the quadrant borders only land right if the mapping is projective (not affine).
            AssertColor(At(d, Skewed, 0.46, 0.46), Red, "near centre, TL side");
            AssertColor(At(d, Skewed, 0.54, 0.54), Blue, "near centre, BR side");
            AssertDesktop(before, Pixel(outside.X, outside.Y)); // desktop untouched outside the surface
            output.WriteLine($"render {w.LastRenderMs:0.00} ms, textures {w.TextureBytes / 1024} KB");
        });
    }

    [Fact]
    public void Crop_circle_opacity_and_mesh_change_the_output()
    {
        Sta.Run(() =>
        {
            var d = Primary;
            using var w = new SurfaceRenderWindow(d, excludeFromCapture: false);

            var cropped = Skewed with { Crop = new Crop(0.5, 0, 0, 0) }; // right half of the pattern only
            w.Render([cropped], [Quadrants]);
            Sta.Pump(300);
            AssertColor(At(d, cropped, 0.25, 0.25), Green, "crop shows right half");

            var circle = Skewed with { Shape = SurfaceShape.Circle };
            var cornerProbe = Px(d, SurfaceGeometry.Map(circle, new Vec2(0.03, 0.03)));
            w.Render([], [Quadrants]);
            Sta.Pump(300);
            var bg = Pixel(cornerProbe.X, cornerProbe.Y);
            w.Render([circle], [Quadrants]);
            Sta.Pump(300);
            AssertColor(At(d, circle, 0.3, 0.3), Red, "inside circle");
            AssertDesktop(bg, Pixel(cornerProbe.X, cornerProbe.Y)); // corner is outside the circle → desktop shows

            var meshed = SurfaceGeometry.EnableMesh(Skewed, 2, 2);
            int mid = meshed.Mesh!.Index(1, 1);
            meshed = SurfaceGeometry.MoveMeshPoint(meshed, mid, meshed.Mesh.Points[mid] + new Vec2(0.08, 0.06));
            w.Render([meshed], [Quadrants]);
            Sta.Pump(300);
            AssertColor(At(d, meshed, 0.4, 0.4), Red, "bent mesh, TL");
            AssertColor(At(d, meshed, 0.6, 0.6), Blue, "bent mesh, BR");
            var straightTl = Px(d, SurfaceGeometry.Map(Skewed, new Vec2(0.55, 0.55)));
            // where the un-bent surface had blue, the bent one (centre pushed right/down) shows red now
            AssertColor(Pixel(straightTl.X, straightTl.Y), Red, "mesh moved content");

            var faded = Skewed with { Opacity = 0 };
            w.Render([faded], [Quadrants]);
            Sta.Pump(300);
            var p = At(d, Skewed, 0.25, 0.25);
            Assert.False(p.Item1 > 200 && p.Item2 < 50 && p.Item3 < 50, "opacity 0 draws nothing");
        });
    }

    [Fact]
    public void Excluded_from_capture_by_default_so_it_never_captures_itself()
    {
        Sta.Run(() =>
        {
            var d = Primary;
            using var w = new SurfaceRenderWindow(d); // default: excluded
            var (x, y) = Px(d, SurfaceGeometry.Map(Skewed, new Vec2(0.25, 0.25)));
            w.Render([Skewed], [Quadrants]);
            Sta.Pump(400);
            // Screen capture sees the desktop, not our output (the desktop itself may be animated, so check "not ours").
            var seen = Pixel(x, y);
            Assert.False(seen.R > 200 && seen.G < 60 && seen.B < 60, $"captured our red quadrant: {seen}");
            // Control: the same output with exclusion off IS captured — so the check above is meaningful.
            using var visible = new SurfaceRenderWindow(d, excludeFromCapture: false);
            visible.Render([Skewed], [Quadrants]);
            Sta.Pump(400);
            AssertColor(Pixel(x, y), Red, "control window is captured");
        });
    }

    [Fact]
    public void Unused_textures_are_released_and_windows_do_not_leak()
    {
        Sta.Run(() =>
        {
            var d = Primary;
            using (var w = new SurfaceRenderWindow(d))
            {
                var circ = Skewed with { Shape = SurfaceShape.Circle };
                w.Render([circ], [Quadrants]);
                Assert.Equal(1, w.CachedSourceTextures);
                Assert.True(w.TextureBytes > 0);
                w.Render([], [Quadrants]);
                Assert.Equal(0, w.CachedSourceTextures);
                Assert.Equal(0, w.TextureBytes);
            }
            for (int i = 0; i < 3; i++) { using var w = new SurfaceRenderWindow(d); w.Render([Skewed], [Quadrants]); }
            Sta.Pump(200);
            GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
            var start = NativeTest.Resources();
            for (int i = 0; i < 25; i++)
            {
                using var w = new SurfaceRenderWindow(d);
                w.Render([Skewed], [Quadrants]);
                Sta.Pump(10);
            }
            Sta.Pump(300);
            GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
            var end = NativeTest.Resources();
            output.WriteLine($"GDI {start.gdi}->{end.gdi} USER {start.user}->{end.user} handles {start.handles}->{end.handles}");
            Assert.InRange((int)end.gdi - (int)start.gdi, -1000, 10);
            Assert.InRange((int)end.user - (int)start.user, -1000, 10);
            Assert.InRange(end.handles - start.handles, -1000, 60);
        });
    }

    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern void mouse_event(uint flags, int dx, int dy, uint data, UIntPtr extra);

    /// <summary>Real mouse click on rendered content must reach the window underneath. Moves the cursor.</summary>
    [Fact]
    [Trait("Category", "Interactive")]
    public void Real_click_on_rendered_content_reaches_window_underneath()
    {
        Sta.Run(() =>
        {
            var d = Primary;
            var (x, y) = Px(d, SurfaceGeometry.Center(Skewed));
            int clicks = 0;
            var below = new System.Windows.Window
            {
                WindowStyle = System.Windows.WindowStyle.None, ResizeMode = System.Windows.ResizeMode.NoResize,
                Left = (x - 100) / d.DpiScale, Top = (y - 100) / d.DpiScale, Width = 200 / d.DpiScale, Height = 200 / d.DpiScale,
                Background = System.Windows.Media.Brushes.Gray, Topmost = true, ShowActivated = true,
            };
            below.MouseLeftButtonDown += (_, _) => clicks++;
            below.Show();
            Sta.Pump(200);
            using var w = new SurfaceRenderWindow(d, excludeFromCapture: false); // created later → above the test window
            w.Render([Skewed], [Quadrants]);
            Sta.Pump(300);
            var c = Pixel(x, y);
            Assert.False(c == (128, 128, 128), "surface should be drawn over the test window");
            SetCursorPos(x, y);
            Sta.Pump(50);
            mouse_event(0x2, 0, 0, 0, UIntPtr.Zero);
            mouse_event(0x4, 0, 0, 0, UIntPtr.Zero);
            Sta.Pump(300);
            below.Close();
            Assert.Equal(1, clicks);
        });
    }

    [Fact]
    public void Missing_image_file_reports_error_instead_of_crashing()
    {
        Sta.Run(() =>
        {
            using var w = new SurfaceRenderWindow(Primary);
            var gone = new ContentSource { Name = "gone", Kind = SourceKind.Image, FilePath = @"C:\definitely\missing\x.png", PixelWidth = 10, PixelHeight = 10 };
            w.Render([Skewed with { SourceId = gone.Id }], [gone]);
            Assert.Contains("gone", w.LastError);
        });
    }

    /// <summary>The desktop behind may change a little by itself (animated wallpaper, clock): allow a few levels, never our content.</summary>
    private static void AssertDesktop((int, int, int) expected, (int, int, int) actual) =>
        Assert.True(Math.Abs(expected.Item1 - actual.Item1) <= 12 && Math.Abs(expected.Item2 - actual.Item2) <= 12 && Math.Abs(expected.Item3 - actual.Item3) <= 12,
            $"expected desktop {expected}, got {actual}");
}
