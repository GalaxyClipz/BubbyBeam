using System.Runtime.InteropServices;
using System.Windows.Threading;
using BubbyBeam.App.Rendering;
using BubbyBeam.Core.Mapping;

namespace BubbyBeam.App.Projection;

/// <summary>
/// Chromium apps (Discord, Chrome, Edge, Spotify, VS Code…) treat a window that is fully covered by other windows as
/// hidden: they stop painting it and drop its input. So a framed app behind another window on the main monitor froze
/// on the wall and ignored clicks. While "Control apps in frames" is on, each framed app window is hung off a free
/// corner of the projector screen (a corner with no other monitor beyond it): only a few pixels stay on screen, under
/// BubbyBeam's click-through layers, which is enough for the app to count as visible. The rest is off every monitor,
/// so the projector's own desktop (wallpaper) still shows in Desktop Mapping. (1.0.2 put the whole window on the
/// projector screen, which hid the wallpaper there.) Capture and frame control work the same off screen.
/// Windows go back where they were when projection stops; one the user moves away afterwards is left alone.
/// </summary>
public sealed partial class ProjectionController
{
    [StructLayout(LayoutKind.Sequential)]
    private struct WINDOWPLACEMENT { public int Length, Flags, ShowCmd; public PT MinPos, MaxPos; public RECT Normal; }
    [DllImport("user32.dll")] private static extern bool GetWindowPlacement(IntPtr h, ref WINDOWPLACEMENT p);
    [DllImport("user32.dll")] private static extern bool SetWindowPlacement(IntPtr h, ref WINDOWPLACEMENT p);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromRect(ref RECT r, uint flags);

    /// <summary>Pixels of each parked window left on the projector screen (in its corner).</summary>
    internal const int ParkVisiblePx = 3;

    /// <summary>
    /// Window positions for <paramref name="count"/> parked windows of size ww x hh, one per free corner of
    /// <paramref name="d"/>, each overlapping the screen by <see cref="ParkVisiblePx"/> px in that corner.
    /// <paramref name="onAnyMonitor"/>(x, y, w, h) says whether a rectangle touches any monitor; a corner is free when
    /// the window, minus its visible corner, touches none. Null entries: no free corner left for that window.
    /// </summary>
    internal static (int X, int Y)?[] ParkCorners(System.Windows.Int32Rect d, int count, int ww, int hh, Func<int, int, int, int, bool> onAnyMonitor)
    {
        const int v = ParkVisiblePx;
        int l = d.X, t = d.Y, r = d.X + d.Width, b = d.Y + d.Height;
        var corners = new (int X, int Y, bool Left, bool Top)[]
        {
            (l + v - ww, t + v - hh, true, true),
            (r - v, t + v - hh, false, true),
            (l + v - ww, b - v, true, false),
            (r - v, b - v, false, false),
        };
        bool Free((int X, int Y, bool Left, bool Top) c)
        {
            // The part beside the corner (full height, minus the visible column) and the part above/below it.
            int sideX = c.Left ? c.X : c.X + v;
            int capY = c.Top ? c.Y : c.Y + v;
            return !onAnyMonitor(sideX, c.Y, ww - v, hh) && !onAnyMonitor(c.X, capY, ww, hh - v);
        }
        var free = corners.Where(Free).ToList();
        var result = new (int X, int Y)?[count];
        for (int i = 0; i < count && i < free.Count; i++) result[i] = (free[i].X, free[i].Y);
        return result;
    }

    private readonly Dictionary<IntPtr, WINDOWPLACEMENT> _parked = new();
    private DispatcherTimer? _parkTimer;

    /// <summary>Framed app windows moved onto the projector screen (tests, diagnostics).</summary>
    public int ParkedWindows => _parked.Count;

    private void UpdateParking(bool on)
    {
        if (on)
        {
            if (_parkTimer == null)
            {
                _parkTimer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => ParkTick(), _dispatcher);
                _parkTimer.Start();
            }
            ParkTick();
        }
        else
        {
            _parkTimer?.Stop(); _parkTimer = null;
            UnparkAll();
        }
    }

    private void ParkTick()
    {
        if (TargetDisplay is not { } d || _surfaceWindow is not { } win) return;
        var wins = new List<(IntPtr Hwnd, double Aspect)>();
        foreach (var s in Profile.Surfaces)
        {
            if (!IsControllable(s) || win.Dynamic(s.SourceId!.Value) is not WindowCaptureSource cap || cap.Hwnd == IntPtr.Zero) continue;
            if (wins.Any(w => w.Hwnd == cap.Hwnd)) continue;
            var c = s.Corners;
            double w = (Dist(c[0], c[1]) + Dist(c[3], c[2])) / 2 * d.Width, h = (Dist(c[0], c[3]) + Dist(c[1], c[2])) / 2 * d.Height;
            wins.Add((cap.Hwnd, h > 1 ? w / h : 16.0 / 10));
        }
        int n = wins.Count;
        var screen = new System.Windows.Int32Rect(d.X, d.Y, d.Width, d.Height);
        // Corners already taken by windows parked earlier keep their place; new windows get the next free ones.
        int ww0 = d.Width;
        var slots = ParkCorners(screen, n, ww0, d.Height, (x, y, w, h) =>
        {
            var rc = new RECT { L = x, T = y, R = x + w, B = y + h };
            return MonitorFromRect(ref rc, 0 /* DEFAULTTONULL */) != IntPtr.Zero;
        });
        for (int i = 0; i < n; i++)
        {
            var (hwnd, aspect) = wins[i];
            if (_parked.ContainsKey(hwnd)) continue;
            var p = new WINDOWPLACEMENT { Length = Marshal.SizeOf<WINDOWPLACEMENT>() };
            if (!GetWindowPlacement(hwnd, ref p)) continue;
            int ww = ww0;
            int hh = Math.Min(d.Height, (int)(ww / Math.Clamp(aspect, 0.5, 3.0)));
            int x, y;
            if (slots[i] is { } c)
            {
                // ParkCorners assumed a full-height window; keep the same visible corner for this height.
                x = c.X;
                y = c.Y < d.Y ? d.Y + ParkVisiblePx - hh : c.Y;
            }
            else
            {
                // No free corner (monitors all around): staggered on the projector screen as before.
                double step = n > 1 ? Math.Min(0.25, 0.5 / (n - 1)) : 0;
                ww = (int)(d.Width * (1 - step * (n - 1)));
                hh = Math.Min(d.Height, (int)(ww / Math.Clamp(aspect, 0.5, 3.0)));
                x = d.X + (int)(d.Width * step * i); y = d.Y + (d.Height - hh) / 2;
            }
            ShowWindow(hwnd, 9 /* SW_RESTORE */);
            SetWindowPos(hwnd, IntPtr.Zero, x, y, ww, hh, 0x0010 | 0x0004 /* NOACTIVATE | NOZORDER */);
            _parked[hwnd] = p;
            Services.Log.Info(slots[i] != null
                ? $"Framed app moved just off a corner of the projector screen so it stays live ({ww}x{hh})."
                : $"Framed app moved onto the projector screen so it stays live ({ww}x{hh}); no free screen corner.");
        }
    }

    private static double Dist(BubbyBeam.Core.Geometry.Vec2 a, BubbyBeam.Core.Geometry.Vec2 b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    private void UnparkAll()
    {
        foreach (var (hwnd, p) in _parked)
        {
            if (!IsWindow(hwnd)) continue;
            var pl = p;
            SetWindowPlacement(hwnd, ref pl);
        }
        _parked.Clear();
    }
}
