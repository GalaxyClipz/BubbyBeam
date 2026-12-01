using System.Text.Json.Nodes;
using BubbyBeam.Core.Geometry;
using BubbyBeam.Core.Mapping;
using BubbyBeam.Core.Masks;
using BubbyBeam.Core.Profiles;

namespace BubbyBeam.Core.Tests;

public class HomographyTests
{
    private static readonly Vec2[] Skewed = [new(0.1, 0.2), new(0.8, 0.1), new(0.9, 0.9), new(0.2, 0.7)];

    private static void Near(Vec2 expected, Vec2 actual, double tol = 1e-9)
    {
        Assert.True(Math.Abs(expected.X - actual.X) < tol && Math.Abs(expected.Y - actual.Y) < tol, $"expected {expected}, got {actual}");
    }

    [Fact]
    public void Maps_unit_square_corners_exactly()
    {
        var h = Homography.SquareToQuad(Skewed);
        Near(Skewed[0], h.Map(new Vec2(0, 0)));
        Near(Skewed[1], h.Map(new Vec2(1, 0)));
        Near(Skewed[2], h.Map(new Vec2(1, 1)));
        Near(Skewed[3], h.Map(new Vec2(0, 1)));
    }

    [Fact]
    public void Parallelogram_is_affine()
    {
        Vec2[] p = [new(0, 0), new(2, 0), new(3, 1), new(1, 1)];
        var h = Homography.SquareToQuad(p);
        var m = h.ToArray();
        Assert.Equal(0, m[6], 12);
        Assert.Equal(0, m[7], 12);
        Near(new Vec2(1.5, 0.5), h.Map(new Vec2(0.5, 0.5)));
    }

    [Fact]
    public void Perspective_center_is_diagonal_intersection_not_vertex_average()
    {
        // Under a true perspective map, the centre of the square lands on the intersection of the quad's diagonals.
        var h = Homography.SquareToQuad(Skewed);
        var c = h.Map(new Vec2(0.5, 0.5));
        Assert.True(PolygonMath.DistanceToSegment(c, Skewed[0], Skewed[2]) < 1e-9);
        Assert.True(PolygonMath.DistanceToSegment(c, Skewed[1], Skewed[3]) < 1e-9);
    }

    [Fact]
    public void Straight_lines_stay_straight()
    {
        var h = Homography.SquareToQuad(Skewed);
        var a = h.Map(new Vec2(0.1, 0.3)); var b = h.Map(new Vec2(0.5, 0.3)); var c = h.Map(new Vec2(0.9, 0.3));
        Assert.True(Math.Abs(Vec2.Cross(b - a, c - a)) < 1e-12);
    }

    [Fact]
    public void Inverse_round_trips()
    {
        var h = Homography.SquareToQuad(Skewed);
        var inv = h.Inverse();
        foreach (var uv in new[] { new Vec2(0.3, 0.7), new Vec2(0.95, 0.05), new Vec2(0.5, 0.5) })
            Near(uv, inv.Map(h.Map(uv)));
        Near(new Vec2(0.3, 0.6), h.Compose(inv).Map(new Vec2(0.3, 0.6)));
    }

    [Fact]
    public void Degenerate_quad_throws()
    {
        Assert.Throws<ArgumentException>(() => Homography.SquareToQuad(new(0, 0), new(1, 0), new(2, 0), new(3, 0)));
    }

    [Theory]
    [InlineData(false, 0, 0, 1, 0, 1, 1, 0, 1, true)]          // square
    [InlineData(false, 0, 0, 1, 0, 0, 1, 1, 1, false)]         // bow-tie (self-crossing)
    [InlineData(false, 0, 0, 1, 0, 0.2, 0.2, 0, 1, false)]     // concave
    [InlineData(false, 0, 0, 1e-4, 0, 1e-4, 1e-4, 0, 1e-4, false)] // tiny
    public void Quad_validity(bool _, double x0, double y0, double x1, double y1, double x2, double y2, double x3, double y3, bool valid) =>
        Assert.Equal(valid, Homography.IsValidQuad([new(x0, y0), new(x1, y1), new(x2, y2), new(x3, y3)]));
}

public class SurfaceGeometryTests
{
    private const double W = 1920, H = 1080;

    private static Surface Pinned => new()
    {
        Name = "s",
        Corners = [new(0.1, 0.2), new(0.8, 0.1), new(0.9, 0.9), new(0.2, 0.7)],
    };

    [Fact]
    public void Create_keeps_source_aspect_in_pixels()
    {
        var s = SurfaceGeometry.Create("pic", null, 4.0 / 3, W, H, heightFraction: 0.5);
        double wPx = (s.Corners[1].X - s.Corners[0].X) * W, hPx = (s.Corners[3].Y - s.Corners[0].Y) * H;
        Assert.Equal(4.0 / 3, wPx / hPx, 9);
        Assert.Equal(540, hPx, 6);
        Assert.Equal(new Vec2(0.5, 0.5), SurfaceGeometry.Center(s));
    }

    [Fact]
    public void Create_clamps_too_wide_sources_to_display()
    {
        var s = SurfaceGeometry.Create("pano", null, 10, W, H, heightFraction: 0.9);
        Assert.True(s.Corners[1].X - s.Corners[0].X <= 0.95 + 1e-9);
    }

    [Fact]
    public void Tessellation_vertices_lie_exactly_on_perspective_map()
    {
        var mesh = SurfaceGeometry.Tessellate(Pinned, 8);
        Assert.Equal(81, mesh.Positions.Length);
        Assert.Equal(8 * 8 * 6, mesh.Indices.Length);
        var h = SurfaceGeometry.CornerPin(Pinned);
        for (int i = 0; i < mesh.Positions.Length; i++)
            Assert.True(Vec2.Distance(h.Map(mesh.Uvs[i]), mesh.Positions[i]) < 1e-12);
        Assert.All(mesh.Indices, i => Assert.InRange(i, 0, 80));
    }

    [Fact]
    public void Inverse_finds_uv_for_corner_pin_and_rejects_outside()
    {
        var uv = new Vec2(0.25, 0.75);
        var p = SurfaceGeometry.Map(Pinned, uv);
        var back = SurfaceGeometry.Inverse(Pinned, p);
        Assert.NotNull(back);
        Assert.Equal(uv.X, back!.Value.X, 9);
        Assert.Null(SurfaceGeometry.Inverse(Pinned, new Vec2(0.01, 0.01)));
    }

    [Fact]
    public void Mesh_from_homography_matches_corner_pin_at_control_points()
    {
        var s = SurfaceGeometry.EnableMesh(Pinned, 4, 3);
        Assert.NotNull(s.Mesh);
        Assert.Equal(20, s.Mesh!.Points.Count);
        var h = SurfaceGeometry.CornerPin(Pinned);
        for (int r = 0; r <= 3; r++)
            for (int c = 0; c <= 4; c++)
                Assert.True(Vec2.Distance(h.Map(new Vec2(c / 4.0, r / 3.0)), s.Mesh.Points[s.Mesh.Index(c, r)]) < 1e-12);
    }

    [Fact]
    public void Mesh_point_drag_bends_only_nearby_cells()
    {
        var s = SurfaceGeometry.EnableMesh(Pinned, 4, 4);
        int mid = s.Mesh!.Index(2, 2);
        var moved = SurfaceGeometry.MoveMeshPoint(s, mid, s.Mesh.Points[mid] + new Vec2(0.05, 0));
        Assert.Equal(s.Mesh.Points[mid].X + 0.05, SurfaceGeometry.Map(moved, new Vec2(0.5, 0.5)).X, 9);
        // A far corner cell is untouched.
        Assert.Equal(SurfaceGeometry.Map(s, new Vec2(0.1, 0.1)), SurfaceGeometry.Map(moved, new Vec2(0.1, 0.1)));
    }

    [Fact]
    public void Mesh_inverse_works_after_bending()
    {
        var s = SurfaceGeometry.EnableMesh(Pinned, 3, 3);
        s = SurfaceGeometry.MoveMeshPoint(s, s.Mesh!.Index(1, 1), s.Mesh.Points[s.Mesh.Index(1, 1)] + new Vec2(0.03, 0.02));
        var uv = new Vec2(0.4, 0.45);
        var back = SurfaceGeometry.Inverse(s, SurfaceGeometry.Map(s, uv));
        Assert.NotNull(back);
        Assert.True(Vec2.Distance(uv, back!.Value) < 0.01, $"{uv} vs {back}");
    }

    [Fact]
    public void Disable_mesh_keeps_outer_corners()
    {
        var s = SurfaceGeometry.EnableMesh(Pinned, 2, 2);
        var back = SurfaceGeometry.DisableMesh(s);
        Assert.Null(back.Mesh);
        for (int i = 0; i < 4; i++) Assert.True(Vec2.Distance(Pinned.Corners[i], back.Corners[i]) < 1e-12);
    }

    [Fact]
    public void Move_corner_rejects_folding()
    {
        var s = SurfaceGeometry.Create("q", null, 1, W, H);
        var folded = SurfaceGeometry.MoveCorner(s, 0, new Vec2(0.9, 0.9)); // past the opposite corner
        Assert.Same(s, folded);
        var ok = SurfaceGeometry.MoveCorner(s, 0, s.Corners[0] + new Vec2(0.02, 0.03));
        Assert.NotSame(s, ok);
    }

    [Fact]
    public void Translate_scale_rotate_and_lock()
    {
        var s = SurfaceGeometry.Create("q", null, 16.0 / 9, W, H);
        var t = SurfaceGeometry.Translate(s, new Vec2(0.1, 0));
        Assert.Equal(0.6, SurfaceGeometry.Center(t).X, 9);
        var sc = SurfaceGeometry.Scale(s, 2, W, H);
        Assert.Equal((s.Corners[1].X - s.Corners[0].X) * 2, sc.Corners[1].X - sc.Corners[0].X, 9);
        var r = SurfaceGeometry.Rotate(s, 90, W, H);
        // 90° in pixel space: the top edge becomes vertical, length preserved in pixels.
        double before = Vec2.Distance(s.Corners[0].Scale(W, H), s.Corners[1].Scale(W, H));
        double after = Vec2.Distance(r.Corners[0].Scale(W, H), r.Corners[1].Scale(W, H));
        Assert.Equal(before, after, 6);
        Assert.Equal(r.Corners[0].X, r.Corners[1].X, 9);
        var locked = s with { Locked = true };
        Assert.Same(locked, SurfaceGeometry.Translate(locked, new Vec2(0.1, 0.1)));
        Assert.Same(locked, SurfaceGeometry.MoveCorner(locked, 0, new Vec2(0.31, 0.3)));
    }

    [Fact]
    public void Reset_warp_restores_rectangle_with_same_centre()
    {
        var meshed = SurfaceGeometry.EnableMesh(Pinned, 3, 3);
        var reset = SurfaceGeometry.ResetWarp(meshed, 2, W, H);
        Assert.Null(reset.Mesh);
        double wPx = (reset.Corners[1].X - reset.Corners[0].X) * W, hPx = (reset.Corners[3].Y - reset.Corners[0].Y) * H;
        Assert.Equal(2, wPx / hPx, 6);
        // Keeps the visible centre of what was on screen (the mesh), so the picture doesn't jump.
        Assert.True(Vec2.Distance(SurfaceGeometry.Center(meshed), SurfaceGeometry.Center(reset)) < 1e-9);
    }

    [Fact]
    public void Shapes_contain_correct_points()
    {
        var quad = SurfaceGeometry.Create("q", null, 1, 1000, 1000, heightFraction: 0.5); // 0.25..0.75 square
        var circle = quad with { Shape = SurfaceShape.Circle };
        var tri = quad with { Shape = SurfaceShape.Triangle };
        var corner = new Vec2(0.27, 0.27);
        Assert.True(SurfaceGeometry.Contains(quad, corner));
        Assert.False(SurfaceGeometry.Contains(circle, corner));
        Assert.True(SurfaceGeometry.Contains(circle, new Vec2(0.5, 0.5)));
        Assert.False(SurfaceGeometry.Contains(tri, new Vec2(0.27, 0.3)));  // top-left is outside the default triangle
        Assert.True(SurfaceGeometry.Contains(tri, new Vec2(0.5, 0.7)));
        var free = quad with { Shape = SurfaceShape.Freeform, ShapePoints = [new(0, 0), new(1, 0), new(0, 1)] };
        Assert.True(SurfaceGeometry.Contains(free, new Vec2(0.3, 0.3)));
        Assert.False(SurfaceGeometry.Contains(free, new Vec2(0.7, 0.7)));
    }

    [Fact]
    public void Output_outline_follows_shape()
    {
        var circle = SurfaceGeometry.Create("c", null, 1, 1000, 1000, heightFraction: 0.5) with { Shape = SurfaceShape.Circle };
        var outline = SurfaceGeometry.OutputOutline(circle);
        Assert.Equal(64, outline.Count);
        Assert.All(outline, p => Assert.Equal(0.25, Vec2.Distance(p, new Vec2(0.5, 0.5)), 6));
    }

    [Fact]
    public void Hit_test_prefers_top_surface()
    {
        var a = SurfaceGeometry.Create("a", null, 1, W, H) with { Name = "a" };
        var b = SurfaceGeometry.Create("b", null, 1, W, H, heightFraction: 0.2) with { Name = "b" };
        Assert.Equal("b", SurfaceGeometry.HitTest([a, b], new Vec2(0.5, 0.5))!.Name);
        Assert.Equal("a", SurfaceGeometry.HitTest([a, b with { Visible = false }], new Vec2(0.5, 0.5))!.Name);
        Assert.Null(SurfaceGeometry.HitTest([a, b], new Vec2(0.01, 0.01)));
    }

    [Fact]
    public void Crop_maps_uv_and_sanitizes()
    {
        var c = new Crop(0.1, 0.2, 0.1, 0.2);
        Assert.Equal(new Vec2(0.1, 0.2), c.Apply(new Vec2(0, 0)));
        var br = c.Apply(new Vec2(1, 1));
        Assert.Equal(0.9, br.X, 12);
        Assert.Equal(0.8, br.Y, 12);
        var bad = new Crop(0.9, double.NaN, 0.9, -1).Sanitized();
        Assert.True(bad.Left + bad.Right <= Crop.MaxTotal + 1e-12);
        Assert.Equal(0, bad.Top);
        Assert.Equal(0, bad.Bottom);
    }

    [Fact]
    public void Duplicate_offsets_and_renames()
    {
        var s = SurfaceGeometry.Create("pic", null, 1, W, H);
        var d = SurfaceGeometry.Duplicate(s);
        Assert.NotEqual(s.Id, d.Id);
        Assert.Equal("pic copy", d.Name);
        Assert.NotEqual(SurfaceGeometry.Center(s), SurfaceGeometry.Center(d));
    }

    [Fact]
    public void Snapping_to_edges_center_and_targets()
    {
        var r = Snapping.Snap(new Vec2(0.497, 0.004), 0.005, 0.005);
        Assert.Equal(new Vec2(0.5, 0), r.Point);
        Assert.Equal(0.5, r.GuideX);
        var none = Snapping.Snap(new Vec2(0.3, 0.3), 0.005, 0.005);
        Assert.Null(none.GuideX);
        var t = Snapping.Snap(new Vec2(0.302, 0.7), 0.005, 0.005, [new Vec2(0.3, 0.2)]);
        Assert.Equal(0.3, t.Point.X);
    }
}

public class ProfileV2Tests : IDisposable
{
    private readonly TempDir _dir = new();
    public void Dispose() => _dir.Dispose();

    [Fact]
    public void V1_profile_migrates_to_v2_without_losing_masks()
    {
        var v1 = """{ "schemaVersion": 1, "name": "Old", "masks": [ { "kind": "Rectangle", "center": {"x":0.5,"y":0.5}, "size": {"x":0.2,"y":0.2} } ] }""";
        var p = new ProfileStore(_dir.Path).Parse(v1);
        Assert.Equal(2, p.SchemaVersion);
        Assert.Single(p.Masks);
        Assert.Empty(p.Surfaces);
        Assert.Empty(p.Sources);
    }

    [Fact]
    public void Surfaces_and_sources_round_trip()
    {
        var store = new ProfileStore(_dir.Path);
        var src = new ContentSource { Name = "Pattern", Kind = SourceKind.TestPattern, Pattern = TestPatternKind.Checker, PixelWidth = 1920, PixelHeight = 1080 };
        var s1 = SurfaceGeometry.Create("A", src.Id, src.Aspect, 1920, 1080) with { Crop = new Crop(0.1, 0, 0, 0.05), Opacity = 0.8 };
        var s2 = SurfaceGeometry.EnableMesh(SurfaceGeometry.Create("B", src.Id, 1, 1920, 1080) with { Shape = SurfaceShape.Circle }, 3, 2);
        store.Save(new Profile { Name = "M", Sources = [src], Surfaces = [s1, s2] });
        var p = store.Load("M");
        Assert.Equal(2, p.SchemaVersion);
        Assert.Equal(TestPatternKind.Checker, p.Sources[0].Pattern);
        Assert.Equal(s1.Corners, p.Surfaces[0].Corners);
        Assert.Equal(0.8, p.Surfaces[0].Opacity);
        Assert.Equal(0.1, p.Surfaces[0].Crop.Left);
        Assert.Equal(SurfaceShape.Circle, p.Surfaces[1].Shape);
        Assert.Equal(s2.Mesh!.Points, p.Surfaces[1].Mesh!.Points);
        Assert.Same(p.Sources[0], p.SourceFor(p.Surfaces[0]));
        string json = File.ReadAllText(store.PathFor("M"));
        Assert.Contains("\"Circle\"", json);
        Assert.DoesNotContain("isValid", json);
    }

    [Fact]
    public void Invalid_surfaces_are_dropped_and_values_clamped()
    {
        var json = """
        { "schemaVersion": 2, "name": "X", "surfaces": [
          { "name": "folded", "corners": [ {"x":0,"y":0}, {"x":1,"y":1}, {"x":1,"y":0}, {"x":0,"y":1} ] },
          { "name": "three", "corners": [ {"x":0,"y":0}, {"x":1,"y":0}, {"x":1,"y":1} ] },
          { "name": "ok", "opacity": 7, "corners": [ {"x":0.1,"y":0.1}, {"x":0.5,"y":0.1}, {"x":0.5,"y":0.5}, {"x":0.1,"y":0.5} ],
            "mesh": { "cols": 2, "rows": 2, "points": [ {"x":0,"y":0} ] } }
        ] }
        """;
        var p = new ProfileStore(_dir.Path).Parse(json);
        var s = Assert.Single(p.Surfaces);
        Assert.Equal("ok", s.Name);
        Assert.Equal(1, s.Opacity);
        Assert.Null(s.Mesh); // broken mesh discarded, corner pin kept
    }

    [Fact]
    public void Masks_still_validate_alongside_surfaces()
    {
        Assert.True(MaskGeometry.IsValid(Mask.Rectangle(new(0.5, 0.5), new(0.1, 0.1))));
    }
}
