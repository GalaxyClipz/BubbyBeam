using BubbyBeam.Core.Geometry;
using BubbyBeam.Core.Mapping;

namespace BubbyBeam.Core.Studio;

/// <summary>
/// Frames are drawn by extending the picture's own perspective (its corner-pin homography) beyond the picture edge:
/// UV 0..1 is the picture, negative / >1 UVs are mat and frame. So a frame always follows the picture's perspective.
/// </summary>
public static class FrameGeometry
{
    /// <summary>Frames are supported on plain four-corner surfaces (not bent meshes or cut shapes).</summary>
    public static bool CanFrame(Surface s) => s.Shape == SurfaceShape.Quad && s.Mesh == null && s.Corners.Count == 4 && Homography.IsValidQuad(s.Corners);

    /// <summary>Picture size in display pixels (average of opposite edges).</summary>
    public static (double W, double H) PixelSize(Surface s, double displayW, double displayH)
    {
        Vec2 P(int i) => new(s.Corners[i].X * displayW, s.Corners[i].Y * displayH);
        double w = (Vec2.Distance(P(0), P(1)) + Vec2.Distance(P(3), P(2))) / 2;
        double h = (Vec2.Distance(P(0), P(3)) + Vec2.Distance(P(1), P(2))) / 2;
        return (w, h);
    }

    /// <summary>Frame+mat border and mat alone, in UV units horizontally (U) and vertically (V).</summary>
    public static (double BorderU, double BorderV, double MatU, double MatV) BorderUv(Surface s, FrameSpec f, double displayW, double displayH)
    {
        var (w, h) = PixelSize(s, displayW, displayH);
        if (w < 1 || h < 1) return (0, 0, 0, 0);
        double side = Math.Min(w, h);
        double b = f.Border * side, m = f.Mat * side;
        return (b / w, b / h, m / w, m / h);
    }

    /// <summary>
    /// A grid over UV [u0,u1]×[v0,v1] mapped through the picture's homography, in display-normalized positions.
    /// Fine enough that straight frame edges stay straight under perspective.
    /// </summary>
    public static (Vec2[] Positions, Vec2[] Uvs, int[] Indices) Grid(Surface s, double u0, double v0, double u1, double v1, int n = 12, Vec2 offset = default)
    {
        var H = Homography.SquareToQuad(s.Corners);
        var pos = new Vec2[(n + 1) * (n + 1)];
        var uv = new Vec2[pos.Length];
        for (int r = 0; r <= n; r++)
            for (int c = 0; c <= n; c++)
            {
                var t = new Vec2(u0 + (u1 - u0) * c / n, v0 + (v1 - v0) * r / n);
                pos[r * (n + 1) + c] = H.Map(t) + offset;
                uv[r * (n + 1) + c] = t;
            }
        var idx = new int[n * n * 6];
        int k = 0;
        for (int r = 0; r < n; r++)
            for (int c = 0; c < n; c++)
            {
                int a = r * (n + 1) + c, b = a + 1, d = a + n + 1, e = d + 1;
                idx[k++] = a; idx[k++] = b; idx[k++] = e; idx[k++] = a; idx[k++] = e; idx[k++] = d;
            }
        return (pos, uv, idx);
    }

    /// <summary>Outer corners of the framed picture (display-normalized), e.g. for placement and hit testing.</summary>
    public static Vec2[] OuterCorners(Surface s, double displayW, double displayH)
    {
        if (s.Frame == null || !CanFrame(s)) return s.Corners.ToArray();
        var (bu, bv, _, _) = BorderUv(s, s.Frame, displayW, displayH);
        var H = Homography.SquareToQuad(s.Corners);
        return [H.Map(new(-bu, -bv)), H.Map(new(1 + bu, -bv)), H.Map(new(1 + bu, 1 + bv)), H.Map(new(-bu, 1 + bv))];
    }

    /// <summary>
    /// How far above the frame's top edge the nail sits, as a fraction of the outer frame height. With a visible wire
    /// the nail is higher (the wire makes a triangle); without one it hides just behind the frame.
    /// </summary>
    public static double NailDrop(FrameSpec? f) => f is { Wire: true } ? 0.16 : 0.04;

    /// <summary>Light direction on screen (unit vector pointing from the light towards the wall) for an angle in degrees
    /// (0 = light from above, positive = from the right).</summary>
    public static Vec2 LightDirection(double angleDeg)
    {
        double a = angleDeg * Math.PI / 180;
        return new Vec2(-Math.Sin(a), Math.Cos(a));     // light from above → shadows fall downward (+y)
    }
}
