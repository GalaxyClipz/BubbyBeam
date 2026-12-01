using BubbyBeam.Core.Geometry;
using BubbyBeam.Core.Mapping;
using BubbyBeam.Core.Profiles;
using BubbyBeam.Core.Studio;

namespace BubbyBeam.Core.Tests;

public class WallPlacementTests
{
    private const double Aspect = 16.0 / 9.0;
    private static Vec2[] Box(double x, double y, double w, double h) => [new(x, y), new(x + w, y), new(x + w, y + h), new(x, y + h)];

    private static bool Overlaps(Rect2 r, IReadOnlyList<Vec2> poly) => r.Intersects(Rect2.FromPoints(poly));

    [Fact]
    public void Empty_wall_puts_a_big_picture_centred_at_eye_level_with_the_right_shape()
    {
        var r = WallPlacement.FindSpot(4.0 / 3.0, Aspect, [])!.Value;
        Assert.InRange(r.Width, 0.30, 0.321);
        Assert.Equal(4.0 / 3.0, r.Width * Aspect / r.Height, 3);           // picture keeps its aspect in pixels
        Assert.InRange(r.Center.X, 0.47, 0.53);
        Assert.InRange(r.Center.Y, 0.38, 0.46);
    }

    [Fact]
    public void Avoids_cutouts_objects_and_other_pictures_with_a_gap()
    {
        var tv = Box(0.3, 0.25, 0.4, 0.4);                                  // big object in the middle
        var other = Box(0.05, 0.1, 0.2, 0.25);
        var r = WallPlacement.FindSpot(1.0, Aspect, [tv, other])!.Value;
        Assert.False(Overlaps(r, tv));
        Assert.False(Overlaps(r, other));
        var grown = new Rect2(r.X - 0.015, r.Y - 0.015 * Aspect, r.Width + 0.03, r.Height + 0.03 * Aspect);
        Assert.False(Overlaps(grown, tv));                                  // keeps (most of) the margin
        Assert.True(r.X >= 0.029 && r.Right <= 0.971 && r.Y >= 0.029 && r.Bottom <= 0.971);
    }

    [Fact]
    public void Shrinks_to_fit_and_gives_up_when_nothing_fits()
    {
        var walls = new[] { Box(0, 0, 1, 0.38), Box(0, 0.68, 1, 0.32) };  // only a strip free
        var r = WallPlacement.FindSpot(1.5, Aspect, walls);
        Assert.NotNull(r);
        Assert.True(r!.Value.Height < 0.3 && r.Value.Y > 0.38 && r.Value.Bottom < 0.68);
        Assert.Null(WallPlacement.FindSpot(1.0, Aspect, [Box(0, 0, 1, 1)]));
        Assert.Null(WallPlacement.FindSpot(double.NaN, Aspect, []));
    }

    [Fact]
    public void Concave_cutouts_only_block_their_inside()
    {
        // L-shaped cut-out: the empty corner of the L stays usable.
        var l = new Vec2[] { new(0.05, 0.05), new(0.95, 0.05), new(0.95, 0.2), new(0.2, 0.2), new(0.2, 0.95), new(0.05, 0.95) };
        var occ = WallPlacement.Occupancy([l], 0, Aspect);
        Assert.True(occ[(int)(0.1 * WallPlacement.GridRows) * WallPlacement.GridCols + (int)(0.5 * WallPlacement.GridCols)]);
        Assert.False(occ[(int)(0.6 * WallPlacement.GridRows) * WallPlacement.GridCols + (int)(0.6 * WallPlacement.GridCols)]);
    }

    [Fact]
    public void Inset_removes_an_even_frame_border()
    {
        var outer = new Rect2(0.2, 0.2, 0.3, 0.3 * Aspect * 0.75);
        var inner = WallPlacement.Inset(outer, 0.1, Aspect);
        double dxPx = (inner.X - outer.X) * Aspect, dyPx = inner.Y - outer.Y;
        Assert.Equal(dxPx, dyPx, 6);                                        // same border on all sides in pixels
        double shortSide = Math.Min(inner.Width * Aspect, inner.Height);
        Assert.Equal(0.1 * shortSide, dyPx, 6);
    }
}

public class HangingSimulationTests
{
    [Fact]
    public void Tilted_picture_swings_through_and_settles_straight()
    {
        var s = HangingSimulation.Simulate(0.6, 0.4, 0.08, startAngle: 0.25);
        Assert.Equal(0.25, s[0].Angle, 6);
        Assert.True(s.Any(x => x.Angle < -0.02), "should swing past vertical");
        Assert.Equal(0, s[^1].Angle);
        Assert.InRange(s[^1].Time, 0.8, 6.1);
        // Amplitude decays: peaks after 1.5 s are much smaller than the start.
        Assert.True(s.Where(x => x.Time > 1.5).Max(x => Math.Abs(x.Angle)) < 0.1);
        // Smooth: no jumps between samples (except the final snap, which is tiny).
        for (int i = 1; i < s.Count - 1; i++) Assert.True(Math.Abs(s[i].Angle - s[i - 1].Angle) < 0.08);
        Assert.True(Math.Abs(s[^2].Angle) < 0.01);
    }

    [Fact]
    public void Straight_picture_stays_still_and_a_push_makes_it_swing()
    {
        var still = HangingSimulation.Simulate(0.5, 0.5, 0.05, 0);
        Assert.All(still, x => Assert.True(Math.Abs(x.Angle) < 1e-3));
        var pushed = HangingSimulation.Simulate(0.5, 0.5, 0.05, 0, startSpin: 1.2);
        Assert.True(pushed.Max(x => x.Angle) > 0.05);
    }

    [Fact]
    public void Rotation_about_the_nail_keeps_distances_in_pixels()
    {
        double aspect = 16.0 / 9.0;
        var pivot = new Vec2(0.5, 0.2);
        var pts = new[] { new Vec2(0.4, 0.3), new Vec2(0.6, 0.3) };
        var r = HangingSimulation.Rotate(pts, pivot, 0.3, aspect);
        static double D(Vec2 a, Vec2 b, double asp) => Math.Sqrt(Math.Pow((a.X - b.X) * asp, 2) + Math.Pow(a.Y - b.Y, 2));
        Assert.Equal(D(pts[0], pivot, aspect), D(r[0], pivot, aspect), 9);
        Assert.Equal(D(pts[0], pts[1], aspect), D(r[0], r[1], aspect), 9);
        Assert.True(r[0].Y < pts[0].Y && r[1].Y > pts[1].Y);               // positive = clockwise on screen
    }
}

public class StudioModelTests : IDisposable
{
    private readonly TempDir _dir = new();
    public void Dispose() => _dir.Dispose();

    [Fact]
    public void Wall_and_frames_round_trip_and_bad_values_are_repaired()
    {
        var store = new ProfileStore(_dir.Path);
        var src = new ContentSource { Kind = SourceKind.Clock, Name = "Clock" };
        var p = new Profile
        {
            Name = "Studio",
            Mode = ProjectionMode.WallIllusion,
            Wall = new WallSettings { Material = WallMaterial.Brick, Color = "#A4553F", Scale = 99, LightAngle = double.NaN, Warmth = 0.7 },
            Sources = [src],
            Surfaces =
            [
                new Surface { Name = "Clock", SourceId = src.Id, Corners = WallPlacement.Corners(new Rect2(0.4, 0.1, 0.1, 0.18)), Frame = new FrameSpec { Style = FrameStyle.Gold, Width = 5, Mat = -1, MatColor = "red" } },
                new Surface { Name = "Shelf", Corners = WallPlacement.Corners(new Rect2(0.2, 0.7, 0.3, 0.03)), Frame = FrameSpec.ForStyle(FrameStyle.Shelf) },
            ],
        };
        store.Save(p);
        var back = store.Load("Studio");
        Assert.Equal(WallMaterial.Brick, back.Wall.Material);
        Assert.Equal(4, back.Wall.Scale);
        Assert.Equal(-35, back.Wall.LightAngle);
        Assert.Equal(0.7, back.Wall.Warmth, 6);
        var f = back.Surfaces[0].Frame!;
        Assert.Equal(FrameStyle.Gold, f.Style);
        Assert.Equal(FrameSpec.MaxWidth, f.Width);
        Assert.Equal(0, f.Mat);
        Assert.Equal("#F3F0E8", f.MatColor);
        Assert.Equal(FrameStyle.Shelf, back.Surfaces[1].Frame!.Style);
        Assert.Null(back.Surfaces[1].SourceId);
        Assert.True(back.Sources[0].IsAnimated);
        Assert.Contains("\"Brick\"", File.ReadAllText(store.PathFor("Studio")));
    }

    [Fact]
    public void Old_profiles_without_wall_get_defaults()
    {
        var p = new ProfileStore(_dir.Path).Parse("""{ "schemaVersion": 2, "name": "Old", "masks": [] }""");
        Assert.Equal(WallMaterial.Plaster, p.Wall.Material);
        Assert.Null(p.Calibration);
    }

    [Fact]
    public void Colours_parse_strictly()
    {
        Assert.True(WallSettings.TryParseColor("#FF8000", out var c));
        Assert.Equal(1, c.R); Assert.Equal(128 / 255.0, c.G, 6); Assert.Equal(0, c.B);
        Assert.False(WallSettings.TryParseColor("FF8000", out _));
        Assert.False(WallSettings.TryParseColor("#GG0000", out _));
        Assert.All(WallSettings.Swatches, s => Assert.True(WallSettings.TryParseColor(s, out _)));
    }
}
