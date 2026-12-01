namespace BubbyBeam.Core.Geometry;

/// <summary>Pure polygon helpers. Polygons are closed implicitly (last point connects to first).</summary>
public static class PolygonMath
{
    /// <summary>Signed area (shoelace). Positive = clockwise in Y-down screen space.</summary>
    public static double SignedArea(IReadOnlyList<Vec2> poly)
    {
        int n = poly.Count;
        if (n < 3) return 0;
        double a = 0;
        for (int i = 0, j = n - 1; i < n; j = i++)
            a += (poly[j].X * poly[i].Y) - (poly[i].X * poly[j].Y);
        return a / 2.0;
    }

    public static double Area(IReadOnlyList<Vec2> poly) => Math.Abs(SignedArea(poly));

    /// <summary>Even-odd point-in-polygon test. Points exactly on an edge may return either result.</summary>
    public static bool Contains(IReadOnlyList<Vec2> poly, Vec2 p)
    {
        int n = poly.Count;
        if (n < 3) return false;
        bool inside = false;
        for (int i = 0, j = n - 1; i < n; j = i++)
        {
            var pi = poly[i];
            var pj = poly[j];
            if ((pi.Y > p.Y) != (pj.Y > p.Y))
            {
                double xCross = (pj.X - pi.X) * (p.Y - pi.Y) / (pj.Y - pi.Y) + pi.X;
                if (p.X < xCross) inside = !inside;
            }
        }
        return inside;
    }

    /// <summary>Area-weighted centroid. Falls back to vertex average for degenerate polygons.</summary>
    public static Vec2 Centroid(IReadOnlyList<Vec2> poly)
    {
        int n = poly.Count;
        if (n == 0) return Vec2.Zero;
        double a = SignedArea(poly);
        if (Math.Abs(a) < 1e-12)
        {
            double sx = 0, sy = 0;
            foreach (var p in poly) { sx += p.X; sy += p.Y; }
            return new Vec2(sx / n, sy / n);
        }
        double cx = 0, cy = 0;
        for (int i = 0, j = n - 1; i < n; j = i++)
        {
            double f = poly[j].X * poly[i].Y - poly[i].X * poly[j].Y;
            cx += (poly[j].X + poly[i].X) * f;
            cy += (poly[j].Y + poly[i].Y) * f;
        }
        return new Vec2(cx / (6 * a), cy / (6 * a));
    }

    /// <summary>Chaikin corner-cutting on a closed polygon. Each iteration doubles the vertex count.</summary>
    public static IReadOnlyList<Vec2> ChaikinClosed(IReadOnlyList<Vec2> poly, int iterations)
    {
        if (iterations <= 0 || poly.Count < 3) return poly;
        iterations = Math.Min(iterations, 5); // 32x vertices max; protects against runaway sizes
        IReadOnlyList<Vec2> cur = poly;
        for (int it = 0; it < iterations; it++)
        {
            int n = cur.Count;
            var next = new List<Vec2>(n * 2);
            for (int i = 0; i < n; i++)
            {
                var a = cur[i];
                var b = cur[(i + 1) % n];
                next.Add(Vec2.Lerp(a, b, 0.25));
                next.Add(Vec2.Lerp(a, b, 0.75));
            }
            cur = next;
        }
        return cur;
    }

    /// <summary>Ramer–Douglas–Peucker simplification of an open polyline (used on freehand strokes).</summary>
    public static List<Vec2> Simplify(IReadOnlyList<Vec2> pts, double epsilon)
    {
        if (pts.Count < 3 || epsilon <= 0) return pts.ToList();
        var keep = new bool[pts.Count];
        keep[0] = keep[^1] = true;
        var stack = new Stack<(int, int)>();
        stack.Push((0, pts.Count - 1));
        while (stack.Count > 0)
        {
            var (s, e) = stack.Pop();
            double maxD = 0; int idx = -1;
            for (int i = s + 1; i < e; i++)
            {
                double d = DistanceToSegment(pts[i], pts[s], pts[e]);
                if (d > maxD) { maxD = d; idx = i; }
            }
            if (idx >= 0 && maxD > epsilon)
            {
                keep[idx] = true;
                stack.Push((s, idx));
                stack.Push((idx, e));
            }
        }
        var result = new List<Vec2>();
        for (int i = 0; i < pts.Count; i++) if (keep[i]) result.Add(pts[i]);
        return result;
    }

    public static double DistanceToSegment(Vec2 p, Vec2 a, Vec2 b)
    {
        var ab = b - a;
        double len2 = ab.LengthSquared;
        if (len2 < 1e-18) return Vec2.Distance(p, a);
        double t = Math.Clamp(Vec2.Dot(p - a, ab) / len2, 0, 1);
        return Vec2.Distance(p, a + ab * t);
    }

    /// <summary>True when any two non-adjacent edges cross. O(n²) — fine for mask-sized polygons.</summary>
    public static bool IsSelfIntersecting(IReadOnlyList<Vec2> poly)
    {
        int n = poly.Count;
        if (n < 4) return false;
        for (int i = 0; i < n; i++)
        {
            var a1 = poly[i]; var a2 = poly[(i + 1) % n];
            for (int j = i + 1; j < n; j++)
            {
                if (Math.Abs(i - j) <= 1 || (i == 0 && j == n - 1)) continue;
                var b1 = poly[j]; var b2 = poly[(j + 1) % n];
                if (SegmentsIntersect(a1, a2, b1, b2)) return true;
            }
        }
        return false;
    }

    public static bool SegmentsIntersect(Vec2 p1, Vec2 p2, Vec2 p3, Vec2 p4)
    {
        double d1 = Vec2.Cross(p4 - p3, p1 - p3);
        double d2 = Vec2.Cross(p4 - p3, p2 - p3);
        double d3 = Vec2.Cross(p2 - p1, p3 - p1);
        double d4 = Vec2.Cross(p2 - p1, p4 - p1);
        return ((d1 > 0 && d2 < 0) || (d1 < 0 && d2 > 0)) && ((d3 > 0 && d4 < 0) || (d3 < 0 && d4 > 0));
    }
}
