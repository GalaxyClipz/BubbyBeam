using BubbyBeam.Core.Geometry;

namespace BubbyBeam.Core.Mapping;

/// <summary>A tessellated surface ready for the GPU: positions in normalized output space + texture coordinates.</summary>
public sealed record SurfaceMesh(Vec2[] Positions, Vec2[] Uvs, int[] Indices);

/// <summary>Pure surface math: creation, warping, tessellation, inverse mapping, editing.</summary>
public static class SurfaceGeometry
{
    /// <summary>Grid resolution per side when tessellating a corner pin. Vertices are exact; per-cell error is negligible.</summary>
    public const int DefaultTessellation = 24;

    public static readonly Vec2[] DefaultTriangle = [new(0.5, 0), new(1, 1), new(0, 1)];

    /// <summary>
    /// New rectangular surface centred at <paramref name="center"/>, <paramref name="heightFraction"/> of the display
    /// high, keeping the source's aspect ratio in real pixels.
    /// </summary>
    public static Surface Create(string name, Guid? sourceId, double sourceAspect, double displayW, double displayH,
        Vec2? center = null, double heightFraction = 0.4, SurfaceShape shape = SurfaceShape.Quad)
    {
        var c = center ?? new Vec2(0.5, 0.5);
        double hPx = displayH * Math.Clamp(heightFraction, 0.02, 1);
        double wPx = Math.Min(displayW * 0.95, hPx * (sourceAspect > 0 ? sourceAspect : 16.0 / 9));
        hPx = wPx / (sourceAspect > 0 ? sourceAspect : 16.0 / 9);
        double hw = wPx / displayW / 2, hh = hPx / displayH / 2;
        return new Surface
        {
            Name = name,
            SourceId = sourceId,
            Shape = shape,
            Corners = [new(c.X - hw, c.Y - hh), new(c.X + hw, c.Y - hh), new(c.X + hw, c.Y + hh), new(c.X - hw, c.Y + hh)],
            ShapePoints = shape == SurfaceShape.Triangle ? DefaultTriangle : Array.Empty<Vec2>(),
        };
    }

    public static bool IsValid(Surface s) =>
        s.Mesh is { } m ? m.IsValid : Homography.IsValidQuad(s.Corners);

    public static Homography CornerPin(Surface s) => Homography.SquareToQuad(s.Corners);

    /// <summary>Surface UV (0..1) → output (normalized display coordinates).</summary>
    public static Vec2 Map(Surface s, Vec2 uv) => s.Mesh is { IsValid: true } m ? m.Evaluate(uv) : CornerPin(s).Map(uv);

    /// <summary>Shape outline in UV space.</summary>
    public static IReadOnlyList<Vec2> ShapeUv(Surface s, int circleSegments = 64) => s.Shape switch
    {
        SurfaceShape.Quad => [new(0, 0), new(1, 0), new(1, 1), new(0, 1)],
        SurfaceShape.Circle => Enumerable.Range(0, circleSegments)
            .Select(i => new Vec2(0.5 + 0.5 * Math.Cos(2 * Math.PI * i / circleSegments), 0.5 + 0.5 * Math.Sin(2 * Math.PI * i / circleSegments))).ToArray(),
        SurfaceShape.Triangle => s.ShapePoints.Count >= 3 ? s.ShapePoints : DefaultTriangle,
        _ => s.ShapePoints.Count >= 3 ? s.ShapePoints : [new(0, 0), new(1, 0), new(1, 1), new(0, 1)],
    };

    /// <summary>Outline in output space, with edges subdivided so curved warps are followed.</summary>
    public static IReadOnlyList<Vec2> OutputOutline(Surface s, int stepsPerEdge = 8)
    {
        var uv = ShapeUv(s);
        int steps = s.Shape == SurfaceShape.Circle ? 1 : stepsPerEdge;
        var outPts = new List<Vec2>(uv.Count * steps);
        for (int i = 0; i < uv.Count; i++)
        {
            var a = uv[i]; var b = uv[(i + 1) % uv.Count];
            for (int k = 0; k < steps; k++) outPts.Add(Map(s, Vec2.Lerp(a, b, (double)k / steps)));
        }
        return outPts;
    }

    /// <summary>Regular grid over UV space mapped through the warp. The shape is applied later as a mask.</summary>
    public static SurfaceMesh Tessellate(Surface s, int n = DefaultTessellation)
    {
        n = Math.Clamp(n, 1, 128);
        var pos = new Vec2[(n + 1) * (n + 1)];
        var uv = new Vec2[pos.Length];
        Homography? h = s.Mesh is { IsValid: true } ? null : CornerPin(s);
        for (int r = 0; r <= n; r++)
            for (int c = 0; c <= n; c++)
            {
                var t = new Vec2((double)c / n, (double)r / n);
                int i = r * (n + 1) + c;
                uv[i] = t;
                pos[i] = h is { } hh ? hh.Map(t) : s.Mesh!.Evaluate(t);
            }
        var idx = new int[n * n * 6];
        int k = 0;
        for (int r = 0; r < n; r++)
            for (int c = 0; c < n; c++)
            {
                int i0 = r * (n + 1) + c, i1 = i0 + 1, i2 = i0 + n + 1, i3 = i2 + 1;
                idx[k++] = i0; idx[k++] = i1; idx[k++] = i2;
                idx[k++] = i1; idx[k++] = i3; idx[k++] = i2;
            }
        return new SurfaceMesh(pos, uv, idx);
    }

    /// <summary>
    /// Output point → surface UV, or null if outside the warped area. Works for corner pin and mesh warps
    /// (searches the tessellation and interpolates barycentrically).
    /// </summary>
    public static Vec2? Inverse(Surface s, Vec2 output)
    {
        if (s.Mesh is not { IsValid: true })
        {
            if (!IsValid(s)) return null;
            var uv = CornerPin(s).Inverse().Map(output);
            return uv.X is >= -1e-9 and <= 1 + 1e-9 && uv.Y is >= -1e-9 and <= 1 + 1e-9 ? uv : null;
        }
        var mesh = Tessellate(s, 32);
        for (int t = 0; t < mesh.Indices.Length; t += 3)
        {
            int a = mesh.Indices[t], b = mesh.Indices[t + 1], c = mesh.Indices[t + 2];
            if (Barycentric(output, mesh.Positions[a], mesh.Positions[b], mesh.Positions[c]) is { } w)
                return mesh.Uvs[a] * w.X + mesh.Uvs[b] * w.Y + mesh.Uvs[c] * (1 - w.X - w.Y);
        }
        return null;
    }

    /// <summary>True when the output point is inside the visible shape of the surface.</summary>
    public static bool Contains(Surface s, Vec2 output) =>
        Inverse(s, output) is { } uv && PolygonMath.Contains(ShapeUv(s), uv);

    private static Vec2? Barycentric(Vec2 p, Vec2 a, Vec2 b, Vec2 c)
    {
        double den = (b.Y - c.Y) * (a.X - c.X) + (c.X - b.X) * (a.Y - c.Y);
        if (Math.Abs(den) < 1e-15) return null;
        double w1 = ((b.Y - c.Y) * (p.X - c.X) + (c.X - b.X) * (p.Y - c.Y)) / den;
        double w2 = ((c.Y - a.Y) * (p.X - c.X) + (a.X - c.X) * (p.Y - c.Y)) / den;
        const double e = -1e-9;
        return w1 >= e && w2 >= e && 1 - w1 - w2 >= e ? new Vec2(w1, w2) : null;
    }

    // ----------------------------------------------------------------- editing

    private static IEnumerable<Vec2> AllPoints(Surface s) => s.Mesh is { } m ? m.Points : s.Corners;

    private static Surface MapPoints(Surface s, Func<Vec2, Vec2> f) => s with
    {
        Corners = s.Corners.Select(f).ToArray(),
        Mesh = s.Mesh is { } m ? m with { Points = m.Points.Select(f).ToArray() } : null,
    };

    public static Vec2 Center(Surface s) => Map(s, new Vec2(0.5, 0.5));

    public static Surface Translate(Surface s, Vec2 d) => s.Locked ? s : MapPoints(s, p => p + d);

    /// <summary>Uniform scale about the surface centre (in pixel space so proportions hold).</summary>
    public static Surface Scale(Surface s, double factor, double w, double h)
    {
        if (s.Locked || factor <= 0 || !double.IsFinite(factor)) return s;
        var c = Center(s);
        return MapPoints(s, p => c + (p - c) * factor);
    }

    public static Surface Rotate(Surface s, double degrees, double w, double h)
    {
        if (s.Locked || degrees == 0) return s;
        var cPx = Center(s).Scale(w, h);
        return MapPoints(s, p => p.Scale(w, h).RotateAround(cPx, degrees).Scale(1 / w, 1 / h));
    }

    /// <summary>Moves one corner (corner-pin mode). Returns the original if the result would fold over.</summary>
    public static Surface MoveCorner(Surface s, int index, Vec2 p)
    {
        if (s.Locked || s.Mesh != null || index is < 0 or > 3) return s;
        var c = s.Corners.ToArray();
        c[index] = p;
        return Homography.IsValidQuad(c) ? s with { Corners = c } : s;
    }

    public static Surface MoveMeshPoint(Surface s, int index, Vec2 p)
    {
        if (s.Locked || s.Mesh is not { } m || index < 0 || index >= m.Points.Count) return s;
        return s with { Mesh = m.WithPoint(index, p) };
    }

    /// <summary>Turns on mesh warping, starting from the current corner pin (picture does not jump).</summary>
    public static Surface EnableMesh(Surface s, int cols, int rows)
    {
        if (s.Locked) return s;
        var mesh = WarpMesh.FromHomography(CornerPin(s), cols, rows);
        return s with { Mesh = mesh };
    }

    /// <summary>Back to a plain corner pin, keeping the mesh's outer corners.</summary>
    public static Surface DisableMesh(Surface s)
    {
        if (s.Locked || s.Mesh is not { } m) return s;
        Vec2[] corners = [m.Points[m.Index(0, 0)], m.Points[m.Index(m.Cols, 0)], m.Points[m.Index(m.Cols, m.Rows)], m.Points[m.Index(0, m.Rows)]];
        return s with { Mesh = null, Corners = Homography.IsValidQuad(corners) ? corners : s.Corners };
    }

    /// <summary>Removes perspective/mesh: rectangle with the source aspect, same centre and area.</summary>
    public static Surface ResetWarp(Surface s, double sourceAspect, double w, double h)
    {
        if (s.Locked) return s;
        var outline = OutputOutline(s with { Shape = SurfaceShape.Quad }, 4).Select(p => p.Scale(w, h)).ToList();
        double area = Math.Max(PolygonMath.Area(outline), 16);
        double aspect = sourceAspect > 0 ? sourceAspect : 16.0 / 9;
        double hPx = Math.Sqrt(area / aspect), wPx = hPx * aspect;
        var c = Center(s);
        double hw = wPx / w / 2, hh = hPx / h / 2;
        return s with
        {
            Mesh = null,
            Corners = [new(c.X - hw, c.Y - hh), new(c.X + hw, c.Y - hh), new(c.X + hw, c.Y + hh), new(c.X - hw, c.Y + hh)],
        };
    }

    public static Surface Duplicate(Surface s) =>
        Translate(s with { Locked = false }, new Vec2(0.03, 0.03)) with { Id = Guid.NewGuid(), Name = s.Name + " copy", Locked = s.Locked };

    public static Surface Sanitized(Surface s) => s with
    {
        Opacity = double.IsFinite(s.Opacity) ? Math.Clamp(s.Opacity, 0, 1) : 1,
        Crop = s.Crop.Sanitized(),
        Name = string.IsNullOrWhiteSpace(s.Name) ? "Surface" : s.Name.Trim()[..Math.Min(s.Name.Trim().Length, 64)],
        Mesh = s.Mesh is { IsValid: true } ? s.Mesh : null,
        Frame = s.Frame?.Sanitized(),
        ShapePoints = s.ShapePoints.Where(p => p.IsFinite).Select(p => new Vec2(Math.Clamp(p.X, 0, 1), Math.Clamp(p.Y, 0, 1))).ToArray(),
    };

    /// <summary>Topmost visible surface whose shape contains the point.</summary>
    public static Surface? HitTest(IReadOnlyList<Surface> surfaces, Vec2 p)
    {
        for (int i = surfaces.Count - 1; i >= 0; i--)
            if (surfaces[i].Visible && IsValid(surfaces[i]) && Contains(surfaces[i], p)) return surfaces[i];
        return null;
    }

    public static Rect2 Bounds(Surface s) => Rect2.FromPoints(AllPoints(s));
}

/// <summary>Snapping with visible guides: display edges, centre lines and other surfaces' corners.</summary>
public static class Snapping
{
    public readonly record struct Result(Vec2 Point, double? GuideX, double? GuideY);

    /// <param name="thresholdX">Snap distance in normalized X units (e.g. 8 px / display width).</param>
    public static Result Snap(Vec2 p, double thresholdX, double thresholdY, IEnumerable<Vec2>? extraTargets = null)
    {
        var xs = new List<double> { 0, 0.5, 1 };
        var ys = new List<double> { 0, 0.5, 1 };
        if (extraTargets != null)
            foreach (var t in extraTargets) { xs.Add(t.X); ys.Add(t.Y); }
        double? gx = Nearest(p.X, xs, thresholdX), gy = Nearest(p.Y, ys, thresholdY);
        return new Result(new Vec2(gx ?? p.X, gy ?? p.Y), gx, gy);
    }

    private static double? Nearest(double v, List<double> targets, double th)
    {
        double? best = null; double bestD = th;
        foreach (var t in targets)
        {
            double d = Math.Abs(v - t);
            if (d <= bestD) { bestD = d; best = t; }
        }
        return best;
    }
}
