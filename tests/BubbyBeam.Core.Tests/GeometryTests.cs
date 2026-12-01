using BubbyBeam.Core.Displays;
using BubbyBeam.Core.Geometry;
using BubbyBeam.Core.Masks;

namespace BubbyBeam.Core.Tests;

public class PolygonMathTests
{
    private static readonly Vec2[] Square = [new(0, 0), new(10, 0), new(10, 10), new(0, 10)];

    [Fact]
    public void Area_of_square() => Assert.Equal(100, PolygonMath.Area(Square), 9);

    [Fact]
    public void Area_is_orientation_independent() =>
        Assert.Equal(PolygonMath.Area(Square), PolygonMath.Area(Square.Reverse().ToArray()), 9);

    [Fact]
    public void Area_degenerate_is_zero() => Assert.Equal(0, PolygonMath.Area([new(0, 0), new(1, 1)]));

    [Theory]
    [InlineData(5, 5, true)]
    [InlineData(0.1, 9.9, true)]
    [InlineData(-1, 5, false)]
    [InlineData(11, 5, false)]
    [InlineData(5, 10.5, false)]
    public void Contains_square(double x, double y, bool expected) =>
        Assert.Equal(expected, PolygonMath.Contains(Square, new Vec2(x, y)));

    [Fact]
    public void Contains_concave_L_shape()
    {
        Vec2[] l = [new(0, 0), new(10, 0), new(10, 4), new(4, 4), new(4, 10), new(0, 10)];
        Assert.True(PolygonMath.Contains(l, new Vec2(2, 8)));
        Assert.False(PolygonMath.Contains(l, new Vec2(8, 8))); // the notch
    }

    [Fact]
    public void Centroid_of_square() => Assert.Equal(new Vec2(5, 5), PolygonMath.Centroid(Square));

    [Fact]
    public void Chaikin_doubles_vertices_and_stays_inside_hull()
    {
        var s = PolygonMath.ChaikinClosed(Square, 2);
        Assert.Equal(16, s.Count);
        Assert.All(s, p => Assert.True(p.X >= 0 && p.X <= 10 && p.Y >= 0 && p.Y <= 10));
        Assert.True(PolygonMath.Area(s) < 100);
    }

    [Fact]
    public void Chaikin_iterations_are_capped() => Assert.Equal(4 * 32, PolygonMath.ChaikinClosed(Square, 50).Count);

    [Fact]
    public void Simplify_removes_collinear_points()
    {
        var line = Enumerable.Range(0, 100).Select(i => new Vec2(i, 0)).ToList();
        var s = PolygonMath.Simplify(line, 0.5);
        Assert.Equal(2, s.Count);
    }

    [Fact]
    public void Simplify_keeps_corners()
    {
        var pts = new List<Vec2>();
        for (int i = 0; i <= 10; i++) pts.Add(new(i, 0));
        for (int i = 1; i <= 10; i++) pts.Add(new(10, i));
        var s = PolygonMath.Simplify(pts, 0.5);
        Assert.Equal(3, s.Count);
        Assert.Contains(new Vec2(10, 0), s);
    }

    [Fact]
    public void Self_intersection_detected_for_bowtie()
    {
        Vec2[] bowtie = [new(0, 0), new(10, 10), new(10, 0), new(0, 10)];
        Assert.True(PolygonMath.IsSelfIntersecting(bowtie));
        Assert.False(PolygonMath.IsSelfIntersecting(Square));
    }

    [Fact]
    public void Rotate_90_around_origin()
    {
        var r = new Vec2(1, 0).RotateAround(Vec2.Zero, 90);
        Assert.Equal(0, r.X, 9);
        Assert.Equal(1, r.Y, 9);
    }
}

public class MaskGeometryTests
{
    private const double W = 1920, H = 1080;

    [Fact]
    public void Rectangle_to_pixels()
    {
        var m = Mask.Rectangle(new Vec2(0.5, 0.5), new Vec2(0.5, 0.5));
        var px = MaskGeometry.ToPixelPolygon(m, W, H);
        var b = Rect2.FromPoints(px);
        Assert.Equal(480, b.X, 6);
        Assert.Equal(270, b.Y, 6);
        Assert.Equal(960, b.Width, 6);
        Assert.Equal(540, b.Height, 6);
    }

    [Fact]
    public void Rotation_happens_in_pixel_space_preserving_shape()
    {
        // A pixel-square mask rotated 45° must stay a square (diagonals equal) on a 16:9 display.
        var m = Mask.Rectangle(new Vec2(0.5, 0.5), new Vec2(100 / W, 100 / H)) with { RotationDegrees = 45 };
        var px = MaskGeometry.ToPixelPolygon(m, W, H);
        Assert.Equal(Vec2.Distance(px[0], px[2]), Vec2.Distance(px[1], px[3]), 6);
        Assert.Equal(100, Vec2.Distance(px[0], px[1]), 6);
    }

    [Fact]
    public void Ellipse_contains_center_not_corner()
    {
        var m = Mask.Ellipse(new Vec2(0.5, 0.5), new Vec2(0.4, 0.4));
        Assert.True(MaskGeometry.Contains(m, new Vec2(0.5, 0.5), W, H));
        Assert.False(MaskGeometry.Contains(m, new Vec2(0.31, 0.31), W, H)); // inside bounds, outside ellipse
    }

    [Fact]
    public void Ellipse_area_close_to_analytic()
    {
        var m = Mask.Ellipse(new Vec2(0.5, 0.5), new Vec2(0.5, 0.5));
        double expected = Math.PI * (0.25 * W) * (0.25 * H);
        Assert.InRange(PolygonMath.Area(MaskGeometry.ToPixelPolygon(m, W, H)), expected * 0.995, expected);
    }

    [Fact]
    public void Normalized_masks_survive_resolution_change()
    {
        var m = Mask.Polygon([new(0.1, 0.1), new(0.4, 0.1), new(0.4, 0.3)]);
        var a = MaskGeometry.NormalizedBounds(m, 1920, 1080);
        var b = MaskGeometry.NormalizedBounds(m, 1280, 720);
        Assert.Equal(a.X, b.X, 9);
        Assert.Equal(a.Width, b.Width, 9);
    }

    [Fact]
    public void Translate_moves_polygon_and_param()
    {
        var p = MaskGeometry.Translate(Mask.Polygon([new(0, 0), new(0.1, 0), new(0, 0.1)]), new Vec2(0.5, 0.5));
        Assert.Equal(new Vec2(0.5, 0.5), p.Points[0]);
        var r = MaskGeometry.Translate(Mask.Rectangle(new(0.2, 0.2), new(0.1, 0.1)), new Vec2(0.1, 0));
        Assert.Equal(0.3, r.Center.X, 9);
    }

    [Fact]
    public void Locked_masks_do_not_move_scale_or_rotate()
    {
        var m = Mask.Rectangle(new(0.2, 0.2), new(0.1, 0.1)) with { Locked = true };
        Assert.Same(m, MaskGeometry.Translate(m, new Vec2(0.1, 0.1)));
        Assert.Same(m, MaskGeometry.Scale(m, 2, W, H));
        Assert.Same(m, MaskGeometry.Rotate(m, 30, W, H));
    }

    [Fact]
    public void Scale_polygon_about_centroid()
    {
        var m = Mask.Polygon([new(0.4, 0.4), new(0.6, 0.4), new(0.6, 0.6), new(0.4, 0.6)]);
        var s = MaskGeometry.Scale(m, 2, W, H);
        var b = MaskGeometry.NormalizedBounds(s, W, H);
        Assert.Equal(0.3, b.X, 9);
        Assert.Equal(0.4, b.Width, 9);
    }

    [Fact]
    public void Scale_rejects_invalid_factor()
    {
        var m = Mask.Rectangle(new(0.2, 0.2), new(0.1, 0.1));
        Assert.Same(m, MaskGeometry.Scale(m, 0, W, H));
        Assert.Same(m, MaskGeometry.Scale(m, double.NaN, W, H));
    }

    [Fact]
    public void Rotate_polygon_preserves_area_in_pixels()
    {
        var m = Mask.Polygon([new(0.4, 0.4), new(0.6, 0.4), new(0.6, 0.5)]);
        double before = PolygonMath.Area(MaskGeometry.ToPixelPolygon(m, W, H));
        var r = MaskGeometry.Rotate(m, 33, W, H);
        Assert.Equal(before, PolygonMath.Area(MaskGeometry.ToPixelPolygon(r, W, H)), 6);
    }

    [Fact]
    public void Duplicate_has_new_id_and_offset()
    {
        var m = Mask.Rectangle(new(0.2, 0.2), new(0.1, 0.1), "Desk");
        var d = MaskGeometry.Duplicate(m);
        Assert.NotEqual(m.Id, d.Id);
        Assert.Equal("Desk copy", d.Name);
        Assert.NotEqual(m.Center, d.Center);
    }

    [Fact]
    public void Duplicate_of_locked_mask_is_offset_and_stays_locked()
    {
        var m = Mask.Rectangle(new(0.2, 0.2), new(0.1, 0.1)) with { Locked = true };
        var d = MaskGeometry.Duplicate(m);
        Assert.True(d.Locked);
        Assert.NotEqual(m.Center, d.Center);
    }

    [Fact]
    public void ToPolygon_converts_rectangle_with_same_bounds()
    {
        var m = Mask.Rectangle(new(0.5, 0.5), new(0.2, 0.2)) with { RotationDegrees = 0 };
        var p = MaskGeometry.ToPolygon(m, W, H);
        Assert.Equal(MaskKind.Polygon, p.Kind);
        Assert.Equal(4, p.Points.Count);
        var b = MaskGeometry.NormalizedBounds(p, W, H);
        Assert.Equal(0.4, b.X, 9);
    }

    [Fact]
    public void Freehand_stroke_too_small_is_rejected()
    {
        Assert.Null(MaskGeometry.FromFreehandStroke([new(0.5, 0.5), new(0.5001, 0.5), new(0.5, 0.5001)], W, H));
    }

    [Fact]
    public void Freehand_circle_stroke_becomes_simplified_mask()
    {
        var stroke = Enumerable.Range(0, 400).Select(i =>
        {
            double t = i * 2 * Math.PI / 400;
            return new Vec2(0.5 + 0.1 * Math.Cos(t), 0.5 + 0.1 * Math.Sin(t));
        }).ToList();
        var m = MaskGeometry.FromFreehandStroke(stroke, W, H);
        Assert.NotNull(m);
        Assert.Equal(MaskKind.Freehand, m!.Kind);
        Assert.InRange(m.Points.Count, 8, 399);
        Assert.True(MaskGeometry.IsValid(m));
    }

    [Fact]
    public void Validity_checks()
    {
        Assert.False(MaskGeometry.IsValid(Mask.Rectangle(new(0.5, 0.5), new(0, 0.1))));
        Assert.False(MaskGeometry.IsValid(Mask.Polygon([new(0, 0), new(1, 1)])));
        Assert.False(MaskGeometry.IsValid(Mask.Polygon([new(0, 0), new(double.NaN, 1), new(1, 0)])));
        Assert.True(MaskGeometry.IsValid(Mask.Polygon([new(0, 0), new(0.1, 0), new(0, 0.1)])));
    }

    [Fact]
    public void HitTest_returns_topmost_visible()
    {
        var bottom = Mask.Rectangle(new(0.5, 0.5), new(0.5, 0.5), "bottom");
        var top = Mask.Rectangle(new(0.5, 0.5), new(0.2, 0.2), "top");
        var hidden = Mask.Rectangle(new(0.5, 0.5), new(0.1, 0.1), "hidden") with { Visible = false };
        var hit = MaskGeometry.HitTest([bottom, top, hidden], new Vec2(0.5, 0.5), W, H);
        Assert.Equal("top", hit!.Name);
        Assert.Null(MaskGeometry.HitTest([bottom], new Vec2(0.01, 0.01), W, H));
    }

    [Fact]
    public void Sanitized_clamps_values()
    {
        var m = new Mask { Feather = 5, Smoothing = 99, RotationDegrees = -90, Name = "  ", Size = new(-0.2, 0.1) }.Sanitized();
        Assert.Equal(Mask.MaxFeather, m.Feather);
        Assert.Equal(Mask.MaxSmoothing, m.Smoothing);
        Assert.Equal(270, m.RotationDegrees);
        Assert.Equal("Cutout", m.Name);
        Assert.Equal(0.2, m.Size.X);
    }

    [Fact]
    public void Feather_pixels_scale_with_height()
    {
        var m = Mask.Rectangle(new(0.5, 0.5), new(0.1, 0.1)) with { Feather = 0.01 };
        Assert.Equal(10.8, MaskGeometry.FeatherPixels(m, 1080), 9);
        Assert.Equal(7.2, MaskGeometry.FeatherPixels(m, 720), 9);
    }

    [Fact]
    public void Zero_size_display_gives_empty_polygon() =>
        Assert.Empty(MaskGeometry.ToPixelPolygon(Mask.Rectangle(new(0.5, 0.5), new(0.1, 0.1)), 0, 0));
}

public class CoordinateTests
{
    [Fact]
    public void Preview_letterboxes_wide_display_in_square_area()
    {
        var map = PreviewMapping.Fit(1920, 1080, 1000, 1000);
        Assert.Equal(0, map.Content.X, 9);
        Assert.Equal(1000, map.Content.Width, 9);
        Assert.Equal(562.5, map.Content.Height, 9);
        Assert.Equal(218.75, map.Content.Y, 9);
    }

    [Fact]
    public void Preview_round_trip()
    {
        var map = PreviewMapping.Fit(1280, 1024, 640, 360);
        var n = new Vec2(0.3, 0.7);
        var back = map.ToNormalized(map.ToPreview(n));
        Assert.Equal(n.X, back.X, 9);
        Assert.Equal(n.Y, back.Y, 9);
    }

    [Fact]
    public void Preview_with_empty_area_is_safe()
    {
        var map = PreviewMapping.Fit(1920, 1080, 0, 0);
        Assert.Equal(Vec2.Zero, map.ToNormalized(new Vec2(10, 10)));
    }

    [Fact]
    public void Clamp_normalized() => Assert.Equal(new Vec2(1, 0), PreviewMapping.ClampNormalized(new Vec2(1.5, -2)));
}

public class DisplayMatcherTests
{
    private static DisplayInfo D(string path, string name, string gdi, int w, int h, int rot = 0) =>
        new() { DevicePath = path, FriendlyName = name, GdiName = gdi, Width = w, Height = h, RotationDegrees = rot };

    [Fact]
    public void Matches_by_device_path_even_if_gdi_name_changed()
    {
        var saved = D("path-A", "EPSON", @"\\.\DISPLAY2", 1920, 1080).ToRef();
        var now = new[] { D("path-B", "Dell", @"\\.\DISPLAY2", 1920, 1080), D("path-A", "EPSON", @"\\.\DISPLAY3", 1920, 1080) };
        var m = DisplayMatcher.Match(saved, now);
        Assert.Equal(DisplayMatchQuality.ByDevicePath, m.Quality);
        Assert.Equal(@"\\.\DISPLAY3", m.Display!.GdiName);
        Assert.False(m.GeometryWarning);
        Assert.Null(m.Warning);
    }

    [Fact]
    public void Falls_back_to_unique_friendly_name()
    {
        var saved = D("old", "EPSON", @"\\.\DISPLAY9", 1920, 1080).ToRef();
        var m = DisplayMatcher.Match(saved, [D("new", "EPSON", @"\\.\DISPLAY2", 1920, 1080)]);
        Assert.Equal(DisplayMatchQuality.ByFriendlyName, m.Quality);
    }

    [Fact]
    public void Ambiguous_friendly_name_does_not_match_by_name()
    {
        var saved = D("old", "Generic", @"\\.\DISPLAY9", 1920, 1080).ToRef();
        var m = DisplayMatcher.Match(saved, [D("a", "Generic", @"\\.\DISPLAY1", 1920, 1080), D("b", "Generic", @"\\.\DISPLAY2", 1920, 1080)]);
        Assert.Equal(DisplayMatchQuality.None, m.Quality);
    }

    [Fact]
    public void Gdi_name_match_warns()
    {
        var saved = D("", "", @"\\.\DISPLAY2", 1920, 1080).ToRef();
        var m = DisplayMatcher.Match(saved, [D("x", "Other", @"\\.\DISPLAY2", 1920, 1080)]);
        Assert.Equal(DisplayMatchQuality.ByGdiName, m.Quality);
        Assert.NotNull(m.Warning);
    }

    [Fact]
    public void Same_aspect_resolution_change_is_fine()
    {
        var saved = D("p", "EPSON", "g", 1920, 1080).ToRef();
        var m = DisplayMatcher.Match(saved, [D("p", "EPSON", "g", 1280, 720)]);
        Assert.False(m.GeometryWarning);
    }

    [Fact]
    public void Aspect_change_warns()
    {
        var saved = D("p", "EPSON", "g", 1920, 1080).ToRef();
        var m = DisplayMatcher.Match(saved, [D("p", "EPSON", "g", 1024, 768)]);
        Assert.True(m.GeometryWarning);
        Assert.Contains("review", m.Warning);
    }

    [Fact]
    public void Rotation_change_warns()
    {
        var saved = D("p", "EPSON", "g", 1920, 1080).ToRef();
        var m = DisplayMatcher.Match(saved, [D("p", "EPSON", "g", 1920, 1080, 180)]);
        Assert.True(m.GeometryWarning);
    }

    [Fact]
    public void Disconnected_projector_reports_none()
    {
        var m = DisplayMatcher.Match(D("p", "EPSON", "g", 1920, 1080).ToRef(), []);
        Assert.Null(m.Display);
        Assert.Contains("not connected", m.Warning);
    }
}
