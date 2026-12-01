using BubbyBeam.Core.Geometry;

namespace BubbyBeam.Core.Masks;

/// <summary>Converts masks between normalized storage and pixel space, and edits them.</summary>
public static class MaskGeometry
{
    public const int DefaultEllipseSegments = 96;

    /// <summary>Pixel-space outline of a mask for a display of the given size.</summary>
    public static IReadOnlyList<Vec2> ToPixelPolygon(Mask m, double width, double height, int ellipseSegments = DefaultEllipseSegments)
    {
        if (width <= 0 || height <= 0) return Array.Empty<Vec2>();
        switch (m.Kind)
        {
            case MaskKind.Rectangle:
            {
                var c = m.Center.Scale(width, height);
                double hw = m.Size.X * width / 2, hh = m.Size.Y * height / 2;
                return new[]
                {
                    new Vec2(c.X - hw, c.Y - hh).RotateAround(c, m.RotationDegrees),
                    new Vec2(c.X + hw, c.Y - hh).RotateAround(c, m.RotationDegrees),
                    new Vec2(c.X + hw, c.Y + hh).RotateAround(c, m.RotationDegrees),
                    new Vec2(c.X - hw, c.Y + hh).RotateAround(c, m.RotationDegrees),
                };
            }
            case MaskKind.Ellipse:
            {
                var c = m.Center.Scale(width, height);
                double rx = m.Size.X * width / 2, ry = m.Size.Y * height / 2;
                int n = Math.Clamp(ellipseSegments, 8, 1024);
                var pts = new Vec2[n];
                for (int i = 0; i < n; i++)
                {
                    double t = 2 * Math.PI * i / n;
                    pts[i] = new Vec2(c.X + rx * Math.Cos(t), c.Y + ry * Math.Sin(t)).RotateAround(c, m.RotationDegrees);
                }
                return pts;
            }
            default:
            {
                var pts = m.Points.Select(p => p.Scale(width, height)).ToArray();
                return PolygonMath.ChaikinClosed(pts, m.Smoothing);
            }
        }
    }

    /// <summary>Feather width in pixels for a display of the given height.</summary>
    public static double FeatherPixels(Mask m, double height) => Math.Clamp(m.Feather, 0, Mask.MaxFeather) * height;

    public static bool IsValid(Mask m)
    {
        if (m.IsParametric)
            return m.Center.IsFinite && m.Size.IsFinite && m.Size.X > 1e-4 && m.Size.Y > 1e-4;
        if (m.Points.Count < 3 || m.Points.Any(p => !p.IsFinite)) return false;
        return PolygonMath.Area(m.Points) > 1e-7;
    }

    /// <summary>True when the point (normalized) lies inside the mask on a display of the given size.</summary>
    public static bool Contains(Mask m, Vec2 normalizedPoint, double width, double height)
    {
        var poly = ToPixelPolygon(m, width, height, 48);
        return PolygonMath.Contains(poly, normalizedPoint.Scale(width, height));
    }

    /// <summary>Normalized bounds of a mask's outline.</summary>
    public static Rect2 NormalizedBounds(Mask m, double width, double height)
    {
        var px = Rect2.FromPoints(ToPixelPolygon(m, width, height, 48));
        return new Rect2(px.X / width, px.Y / height, px.Width / width, px.Height / height);
    }

    public static Mask Translate(Mask m, Vec2 deltaNormalized)
    {
        if (m.Locked) return m;
        return m.IsParametric
            ? m with { Center = m.Center + deltaNormalized }
            : m with { Points = m.Points.Select(p => p + deltaNormalized).ToArray() };
    }

    /// <summary>Uniformly scales around the mask centre.</summary>
    public static Mask Scale(Mask m, double factor, double width, double height)
    {
        if (m.Locked || factor <= 0 || !double.IsFinite(factor)) return m;
        if (m.IsParametric) return m with { Size = m.Size * factor };
        var c = PolygonMath.Centroid(m.Points);
        return m with { Points = m.Points.Select(p => c + (p - c) * factor).ToArray() };
    }

    /// <summary>Rotates the mask. Polygon rotation happens in pixel space so the aspect ratio is preserved.</summary>
    public static Mask Rotate(Mask m, double degrees, double width, double height)
    {
        if (m.Locked || degrees == 0) return m;
        if (m.IsParametric) return m with { RotationDegrees = Mask.NormalizeAngle(m.RotationDegrees + degrees) };
        var cPx = PolygonMath.Centroid(m.Points).Scale(width, height);
        return m with
        {
            Points = m.Points
                .Select(p => p.Scale(width, height).RotateAround(cPx, degrees).Scale(1 / width, 1 / height))
                .ToArray()
        };
    }

    /// <summary>Copy with a new id, offset slightly so the user can see it.</summary>
    public static Mask Duplicate(Mask m, Vec2? offset = null)
    {
        var copy = Translate(m with { Locked = false }, offset ?? new Vec2(0.02, 0.02));
        return copy with { Id = Guid.NewGuid(), Name = m.Name + " copy", Locked = m.Locked };
    }

    /// <summary>
    /// Converts a parametric mask into an editable polygon (used by Advanced Mode vertex editing).
    /// </summary>
    public static Mask ToPolygon(Mask m, double width, double height)
    {
        if (!m.IsParametric) return m;
        int seg = m.Kind == MaskKind.Ellipse ? 32 : 4;
        var px = ToPixelPolygon(m, width, height, seg);
        return m with
        {
            Kind = MaskKind.Polygon,
            Points = px.Select(p => p.Scale(1 / width, 1 / height)).ToArray(),
            Center = default, Size = default, RotationDegrees = 0,
        };
    }

    /// <summary>
    /// Builds a freehand mask from a raw pointer stroke (normalized coordinates).
    /// Simplifies in pixel space so tolerance is resolution-aware. Returns null if the stroke is too small.
    /// </summary>
    public static Mask? FromFreehandStroke(IReadOnlyList<Vec2> stroke, double width, double height, double tolerancePx = 1.5)
    {
        if (stroke.Count < 3) return null;
        var px = stroke.Select(p => p.Scale(width, height)).ToList();
        var simplified = PolygonMath.Simplify(px, tolerancePx);
        if (simplified.Count >= 2 && Vec2.Distance(simplified[0], simplified[^1]) < tolerancePx)
            simplified.RemoveAt(simplified.Count - 1);
        if (simplified.Count < 3 || PolygonMath.Area(simplified) < 16) return null;
        return Mask.Freehand(simplified.Select(p => p.Scale(1 / width, 1 / height)));
    }

    /// <summary>Topmost (last in list) visible mask containing the point, or null.</summary>
    public static Mask? HitTest(IReadOnlyList<Mask> masks, Vec2 normalizedPoint, double width, double height)
    {
        for (int i = masks.Count - 1; i >= 0; i--)
            if (masks[i].Visible && Contains(masks[i], normalizedPoint, width, height))
                return masks[i];
        return null;
    }
}
