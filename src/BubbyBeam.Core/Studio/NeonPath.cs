using BubbyBeam.Core.Geometry;
using BubbyBeam.Core.Masks;

namespace BubbyBeam.Core.Studio;

/// <summary>A neon line in display pixels: closed loop of points with the running length at each point.</summary>
public sealed record NeonPath(Vec2[] Points, double[] Along, double Length, Rect2 Bounds);

public static class NeonPaths
{
    public const int MaxPoints = 128;

    /// <summary>
    /// The outline of a mask as a closed neon path in pixels, simplified to at most <see cref="MaxPoints"/> points
    /// (the GPU measures the distance to every segment per pixel).
    /// </summary>
    public static NeonPath? Build(Mask m, double width, double height)
    {
        var poly = MaskGeometry.ToPixelPolygon(m, width, height).ToList();
        if (poly.Count < 2) return null;
        double eps = 0.5;
        var pts = poly;
        while (pts.Count > MaxPoints && eps < 64)
        {
            var open = poly.Append(poly[0]).ToList();
            pts = PolygonMath.Simplify(open, eps);
            if (pts.Count > 1 && Vec2.Distance(pts[0], pts[^1]) < 1e-6) pts.RemoveAt(pts.Count - 1);
            eps *= 1.6;
        }
        if (pts.Count > MaxPoints) pts = pts.Where((_, i) => i % (int)Math.Ceiling(pts.Count / (double)MaxPoints) == 0).ToList();
        var closed = pts.Append(pts[0]).ToArray();
        var along = new double[closed.Length];
        for (int i = 1; i < closed.Length; i++) along[i] = along[i - 1] + Vec2.Distance(closed[i - 1], closed[i]);
        return new NeonPath(closed, along, along[^1], Rect2.FromPoints(closed));
    }
}
