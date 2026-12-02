using BubbyBeam.App.Projection;
using BubbyBeam.App.Services;

namespace BubbyBeam.App.Tests;

public class SessionAndParkingTests
{
    private const int Query = 0x11, End = 0x16;

    [Fact]
    public void Asking_to_end_the_session_only_saves()
        => Assert.Equal(SessionGuard.Action.SaveOnly, SessionGuard.Decide(Query, 0, unchecked((nint)0x80000000)));

    [Fact]
    public void Cancelled_sign_out_keeps_running()
    {
        Assert.Equal(SessionGuard.Action.None, SessionGuard.Decide(End, 0, 0));
        Assert.Equal(SessionGuard.Action.None, SessionGuard.Decide(End, 0, 0x1));
    }

    [Fact]
    public void Installer_close_exits_and_restarts()
        => Assert.Equal(SessionGuard.Action.ExitAndRelaunch, SessionGuard.Decide(End, 1, 0x1));

    [Fact]
    public void Real_sign_out_or_shutdown_exits()
    {
        Assert.Equal(SessionGuard.Action.Exit, SessionGuard.Decide(End, 1, unchecked((nint)0x80000000)));
        Assert.Equal(SessionGuard.Action.Exit, SessionGuard.Decide(End, 1, 0));
    }

    // Main monitor 0,0 1280x800; projector above it at 0,-768 1280x768 (the layout on the development PC).
    private static readonly System.Windows.Int32Rect[] Monitors = [new(0, 0, 1280, 800), new(0, -768, 1280, 768)];
    private static bool OnAny(int x, int y, int w, int h) =>
        Monitors.Any(m => x < m.X + m.Width && x + w > m.X && y < m.Y + m.Height && y + h > m.Y);

    [Fact]
    public void Parked_windows_use_only_free_corners_and_keep_a_few_pixels_on_the_projector()
    {
        var proj = Monitors[1];
        var slots = ProjectionController.ParkCorners(proj, 3, 1280, 768, OnAny);
        Assert.NotNull(slots[0]);
        Assert.NotNull(slots[1]);
        Assert.Null(slots[2]);                       // bottom corners touch the main monitor
        foreach (var s in slots.Where(s => s != null).Select(s => s!.Value))
        {
            // Visible part on the projector is a small corner square.
            int vx = Math.Max(0, Math.Min(s.X + 1280, proj.X + proj.Width) - Math.Max(s.X, proj.X));
            int vy = Math.Max(0, Math.Min(s.Y + 768, proj.Y + proj.Height) - Math.Max(s.Y, proj.Y));
            Assert.Equal(ProjectionController.ParkVisiblePx, vx);
            Assert.Equal(ProjectionController.ParkVisiblePx, vy);
            // Never on the main monitor.
            Assert.False(Monitors[0].X < s.X + 1280 && s.X < Monitors[0].X + Monitors[0].Width && Monitors[0].Y < s.Y + 768 && s.Y < Monitors[0].Y + Monitors[0].Height);
        }
        Assert.NotEqual(slots[0], slots[1]);
    }

    [Fact]
    public void No_free_corner_when_monitors_surround_the_projector()
    {
        System.Windows.Int32Rect[] all = [new(-2000, -2000, 5000, 5000)];
        var slots = ProjectionController.ParkCorners(new(0, 0, 1280, 768), 2, 1280, 768,
            (x, y, w, h) => all.Any(m => x < m.X + m.Width && x + w > m.X && y < m.Y + m.Height && y + h > m.Y));
        Assert.All(slots, s => Assert.Null(s));
    }
}
