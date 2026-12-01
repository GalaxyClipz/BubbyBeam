using BubbyBeam.Core.Geometry;

namespace BubbyBeam.Core.Studio;

/// <summary>
/// Suggests a free spot on the wall for a new picture: as big as fits (up to a limit), not covering cut-outs, objects
/// found by calibration, or other pictures, preferring eye level and the middle. Coordinates are display-normalized.
/// </summary>
public static class WallPlacement
{
    public const int GridCols = 96, GridRows = 54;

    /// <param name="pictureAspect">Picture width / height in pixels (including its frame).</param>
    /// <param name="displayAspect">Projector width / height.</param>
    /// <param name="blocked">Areas to keep clear (polygons in display-normalized coordinates).</param>
    /// <param name="maxWidth">Largest width to try, as a fraction of the display width.</param>
    /// <param name="minWidth">Smallest acceptable width; null result if nothing that big fits.</param>
    /// <param name="margin">Gap kept around blocked areas, as a fraction of the display width.</param>
    public static Rect2? FindSpot(double pictureAspect, double displayAspect, IEnumerable<IReadOnlyList<Vec2>> blocked,
        double maxWidth = 0.32, double minWidth = 0.08, double margin = 0.02, double eyeLevel = 0.42)
    {
        if (!(pictureAspect > 0) || !(displayAspect > 0) || !double.IsFinite(pictureAspect) || !double.IsFinite(displayAspect)) return null;
        var occ = Occupancy(blocked, margin, displayAspect);
        // Summed-area table for O(1) "is this rectangle free?" checks.
        var sat = new int[(GridCols + 1) * (GridRows + 1)];
        for (int y = 0; y < GridRows; y++)
            for (int x = 0; x < GridCols; x++)
                sat[(y + 1) * (GridCols + 1) + x + 1] = (occ[y * GridCols + x] ? 1 : 0)
                    + sat[y * (GridCols + 1) + x + 1] + sat[(y + 1) * (GridCols + 1) + x] - sat[y * (GridCols + 1) + x];

        double edge = 0.03;           // never touch the very edge of the projection
        for (double w = maxWidth; w >= minWidth - 1e-9; w *= 0.92)
        {
            double h = w * displayAspect / pictureAspect;          // normalized height for this width
            if (h > 1 - 2 * edge) continue;
            int cw = (int)Math.Ceiling(w * GridCols), ch = (int)Math.Ceiling(h * GridRows);
            Rect2? best = null; double bestScore = double.MaxValue;
            int x0 = (int)Math.Ceiling(edge * GridCols), y0 = (int)Math.Ceiling(edge * GridRows);
            for (int y = y0; y + ch <= GridRows - y0; y++)
                for (int x = x0; x + cw <= GridCols - x0; x++)
                {
                    int sum = sat[(y + ch) * (GridCols + 1) + x + cw] - sat[y * (GridCols + 1) + x + cw] - sat[(y + ch) * (GridCols + 1) + x] + sat[y * (GridCols + 1) + x];
                    if (sum != 0) continue;
                    double cx = (x + cw / 2.0) / GridCols, cy = (y + ch / 2.0) / GridRows;
                    double score = Math.Abs(cy - eyeLevel) * 1.5 + Math.Abs(cx - 0.5);
                    if (score < bestScore) { bestScore = score; best = new Rect2(cx - w / 2, cy - h / 2, w, h); }
                }
            if (best != null) return best;
        }
        return null;
    }

    /// <summary>Grid cells covered (with margin) by any blocked polygon.</summary>
    public static bool[] Occupancy(IEnumerable<IReadOnlyList<Vec2>> blocked, double margin, double displayAspect)
    {
        var occ = new bool[GridCols * GridRows];
        double mx = margin, my = margin * displayAspect;
        foreach (var poly in blocked)
        {
            if (poly.Count < 3 || poly.Any(p => !p.IsFinite)) continue;
            var bb = Rect2.FromPoints(poly);
            int xa = Math.Max(0, (int)Math.Floor((bb.X - mx) * GridCols)), xb = Math.Min(GridCols - 1, (int)Math.Ceiling((bb.Right + mx) * GridCols));
            int ya = Math.Max(0, (int)Math.Floor((bb.Y - my) * GridRows)), yb = Math.Min(GridRows - 1, (int)Math.Ceiling((bb.Bottom + my) * GridRows));
            for (int y = ya; y <= yb; y++)
                for (int x = xa; x <= xb; x++)
                {
                    if (occ[y * GridCols + x]) continue;
                    var c = new Vec2((x + 0.5) / GridCols, (y + 0.5) / GridRows);
                    // Inside the polygon, or within the margin of its bounding box edge cells.
                    if (PolygonMath.Contains(poly, c) || NearPolygon(poly, c, mx, my)) occ[y * GridCols + x] = true;
                }
        }
        return occ;
    }

    private static bool NearPolygon(IReadOnlyList<Vec2> poly, Vec2 c, double mx, double my)
    {
        // Distance in an aspect-corrected space (margin is a fraction of display width).
        double sy = my > 0 ? mx / my : 1;
        double best = double.MaxValue;
        for (int i = 0; i < poly.Count; i++)
        {
            var a = poly[i]; var b = poly[(i + 1) % poly.Count];
            var A = new Vec2(a.X, a.Y * sy); var B = new Vec2(b.X, b.Y * sy); var P = new Vec2(c.X, c.Y * sy);
            var ab = B - A;
            double t = ab.LengthSquared > 0 ? Math.Clamp(Vec2.Dot(P - A, ab) / ab.LengthSquared, 0, 1) : 0;
            best = Math.Min(best, Vec2.Distance(P, A + ab * t));
        }
        return best <= mx + 0.5 / GridCols;
    }

    /// <summary>Axis-aligned rectangle as four corners TL, TR, BR, BL.</summary>
    public static Vec2[] Corners(Rect2 r) => [new(r.X, r.Y), new(r.Right, r.Y), new(r.Right, r.Bottom), new(r.X, r.Bottom)];

    /// <summary>Shrinks a rectangle that includes a frame border to the picture area inside it.</summary>
    public static Rect2 Inset(Rect2 outer, double borderOfShortSide, double displayAspect)
    {
        double wPx = outer.Width * displayAspect, hPx = outer.Height;      // in "height units"
        // border b·s on each side where s is the picture's shorter side: solve for picture size.
        double bw = borderOfShortSide;
        // picture short side s: (wPx - 2·b·s, hPx - 2·b·s), s = min of those.
        double s = Math.Min(wPx, hPx) / (1 + 2 * bw);
        double dx = bw * s / displayAspect, dy = bw * s;
        return new Rect2(outer.X + dx, outer.Y + dy, outer.Width - 2 * dx, outer.Height - 2 * dy);
    }
}
