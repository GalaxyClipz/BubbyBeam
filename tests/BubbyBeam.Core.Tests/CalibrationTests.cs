using BubbyBeam.Core.Calibration;
using BubbyBeam.Core.Geometry;
using BubbyBeam.Core.Mapping;
using BubbyBeam.Core.Profiles;

namespace BubbyBeam.Core.Tests;

/// <summary>
/// Synthetic phone camera: renders what a camera would see when the projector shows a checker pattern on a wall
/// (perspective, room light, sensor noise, auto-exposure drift, objects in front of the wall).
/// </summary>
internal sealed class FakeCamera
{
    public int W = 640, H = 480;
    /// <summary>Where projector corners TL,TR,BR,BL land in the camera image.</summary>
    public Vec2[] Corners = [new(120, 90), new(540, 110), new(520, 400), new(100, 380)];
    public double Ambient = 25, White = 200, Black = 12, Noise = 6;
    /// <summary>Dark/absorbing objects (projector-normalized rect, reflectance).</summary>
    public List<(Rect2 R, double Reflectance)> Dark = new();
    /// <summary>Objects in front of the wall: the pattern on them appears shifted (u by this amount).</summary>
    public List<(Rect2 R, double ShiftU)> Raised = new();
    public int Seed = 1;

    public GrayImage Render(CheckerPattern? p, double gain = 1.0)
    {
        var img = new GrayImage(W, H);
        var inv = Homography.SquareToQuad(Corners).Inverse();
        var rnd = new Random(Seed++);
        for (int y = 0; y < H; y++)
            for (int x = 0; x < W; x++)
            {
                double v = Ambient + 10.0 * x / W;
                var uv = inv.Map(new Vec2(x, y));
                if (p != null && uv.X >= 0 && uv.Y >= 0 && uv.X <= 1 && uv.Y <= 1)
                {
                    double refl = 1, su = uv.X;
                    foreach (var (r, rf) in Dark) if (r.Contains(uv)) refl = rf;
                    foreach (var (r, s) in Raised) if (r.Contains(uv)) su = uv.X + s;
                    v += refl * (p.IsWhite(su, uv.Y) ? White : Black);
                }
                v = v * gain + (rnd.NextDouble() * 2 - 1) * Noise;
                img[x, y] = (byte)Math.Clamp(Math.Round(v), 0, 255);
            }
        return img;
    }

    public (GrayImage[] Frames, QuadDetection Quad) Capture()
    {
        var seq = CheckerPattern.Sequence;
        var gains = new[] { 1.0, 0.94, 1.03, 0.97, 0.99, 1.05 };
        var frames = seq.Select((p, i) => Render(p, gains[i])).ToArray();
        return (frames, PatternDetector.DetectQuad(frames[0], frames[1]));
    }

    public static (GrayImage, GrayImage, CheckerPattern)[] Pairs(GrayImage[] f) =>
        [(f[0], f[1], CheckerPattern.Sequence[0]), (f[2], f[3], CheckerPattern.Sequence[2]), (f[4], f[5], CheckerPattern.Sequence[4])];
}

public class PatternDetectorTests
{
    private static void AssertCorners(IReadOnlyList<Vec2> expected, IReadOnlyList<Vec2> actual, double tol)
    {
        Assert.Equal(4, actual.Count);
        for (int i = 0; i < 4; i++)
            Assert.True(Vec2.Distance(expected[i], actual[i]) <= tol, $"corner {i}: expected {expected[i]}, got {actual[i]}");
    }

    [Fact]
    public void Finds_perspective_quad_to_about_a_pixel()
    {
        var cam = new FakeCamera();
        var (_, q) = cam.Capture();
        Assert.True(q.Success, q.Message);
        AssertCorners(cam.Corners, q.Corners, 2.0);
        Assert.InRange(q.Contrast, 100, 255);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Knows_which_corner_is_which_when_phone_is_turned(int quarterTurns)
    {
        // Rotate the camera picture: projector TL appears at a different image corner.
        var cam = new FakeCamera { W = 560, H = 560, Corners = [new(130, 110), new(450, 125), new(440, 430), new(115, 420)] };
        var c = cam.Corners.Select(p => p - new Vec2(280, 280)).ToArray();
        for (int k = 0; k < quarterTurns; k++) c = c.Select(p => new Vec2(-p.Y, p.X)).ToArray();   // 90° clockwise on screen (y down)
        cam.Corners = c.Select(p => p + new Vec2(280, 280)).ToArray();
        var (_, q) = cam.Capture();
        Assert.True(q.Success, q.Message);
        AssertCorners(cam.Corners, q.Corners, 2.5);
    }

    [Fact]
    public void Fails_clearly_when_no_pattern_visible()
    {
        var cam = new FakeCamera();
        var q = PatternDetector.DetectQuad(cam.Render(null), cam.Render(null));
        Assert.False(q.Success);
        Assert.Contains("cannot see", q.Message);
    }

    [Fact]
    public void Fails_clearly_when_projection_runs_off_the_camera_view()
    {
        var cam = new FakeCamera { Corners = [new(-40, 60), new(560, 70), new(560, 420), new(-40, 400)] };
        var (_, q) = cam.Capture();
        Assert.False(q.Success);
        Assert.Contains("outside the camera view", q.Message);
    }

    [Fact]
    public void Survives_auto_exposure_drift_and_dim_projector()
    {
        var cam = new FakeCamera { White = 70, Black = 8, Ambient = 40, Noise = 8 };
        var (_, q) = cam.Capture();
        Assert.True(q.Success, q.Message);
        AssertCorners(cam.Corners, q.Corners, 2.5);
    }

    [Fact]
    public void Flat_wall_has_no_obstacles()
    {
        var cam = new FakeCamera();
        var (f, q) = cam.Capture();
        var o = PatternDetector.FindObstacles(FakeCamera.Pairs(f), q.Corners);
        Assert.True(o.Reliable);
        Assert.Empty(o.Obstacles);
        Assert.True(o.FlatFraction > 0.97, $"flat {o.FlatFraction}");
    }

    [Fact]
    public void Finds_a_dark_object_like_a_tv()
    {
        var cam = new FakeCamera();
        cam.Dark.Add((new Rect2(0.55, 0.45, 0.25, 0.3), 0.08));
        var (f, q) = cam.Capture();
        Assert.True(q.Success, q.Message);
        var o = PatternDetector.FindObstacles(FakeCamera.Pairs(f), q.Corners);
        var tv = Assert.Single(o.Obstacles);
        var c = PolygonMath.Centroid(tv.Polygon);
        Assert.InRange(c.X, 0.64, 0.71);
        Assert.InRange(c.Y, 0.55, 0.65);
        Assert.InRange(tv.AreaFraction, 0.25 * 0.3 * 0.7, 0.25 * 0.3 * 1.3);
    }

    [Fact]
    public void Finds_an_object_standing_in_front_of_the_wall_by_parallax()
    {
        var cam = new FakeCamera();
        cam.Raised.Add((new Rect2(0.15, 0.2, 0.2, 0.35), 0.5 / 16));      // pattern shifted by half a square
        var (f, q) = cam.Capture();
        var o = PatternDetector.FindObstacles(FakeCamera.Pairs(f), q.Corners);
        Assert.NotEmpty(o.Obstacles);
        var big = o.Obstacles[0];
        var c = PolygonMath.Centroid(big.Polygon);
        Assert.InRange(c.X, 0.2, 0.3);
        Assert.InRange(c.Y, 0.3, 0.45);
        Assert.InRange(big.AreaFraction, 0.2 * 0.35 * 0.5, 0.2 * 0.35 * 1.3);
    }

    [Fact]
    public void Detects_phone_movement_between_captures()
    {
        var cam = new FakeCamera();
        var (f, q) = cam.Capture();
        var again = cam.Render(CheckerPattern.Primary);
        Assert.True(PatternDetector.ChangeBetween(f[0], again, q.Corners, q.Contrast) < 0.1);
        cam.Corners = cam.Corners.Select(p => p + new Vec2(14, 9)).ToArray();
        var moved = cam.Render(CheckerPattern.Primary);
        Assert.True(PatternDetector.ChangeBetween(f[0], moved, q.Corners, q.Contrast) > 0.25);
    }

    [Fact]
    public void Checker_looks_inverted_after_half_turn_so_orientation_is_unambiguous()
    {
        var p = CheckerPattern.Primary;
        for (int j = 0; j < p.Rows; j++)
            for (int i = 0; i < p.Cols; i++)
            {
                double u = (i + 0.5) / p.Cols, v = (j + 0.5) / p.Rows;
                Assert.NotEqual(p.IsWhite(u, v), p.IsWhite(1 - u, 1 - v));
            }
    }

    [Fact]
    public void Every_wall_spot_is_far_from_an_edge_in_at_least_one_pattern()
    {
        int good = 0, n = 0;
        for (double v = 0.001; v < 1; v += 0.0037)
            for (double u = 0.001; u < 1; u += 0.0029)
            {
                n++;
                double best = new[] { CheckerPattern.Primary, CheckerPattern.ShiftedThird, CheckerPattern.ShiftedTwoThirds }.Max(p => p.EdgeDistance(u, v));
                if (best > 0.16) good++;
            }
        Assert.Equal(n, good);
    }

    [Fact]
    public void Convex_hull_is_correct()
    {
        var hull = PatternDetector.ConvexHull([new(0, 0), new(1, 0), new(1, 1), new(0, 1), new(0.5, 0.5), new(0.2, 0.8)]);
        Assert.Equal(4, hull.Count);
        Assert.Equal(1.0, PolygonMath.Area(hull), 6);
    }
}

public class PairingSessionTests
{
    private sealed class ManualTime : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public void Token_is_long_random_and_url_safe()
    {
        var a = new PairingSession(); var b = new PairingSession();
        Assert.NotEqual(a.Token, b.Token);
        Assert.True(a.Token.Length >= 32);
        Assert.Matches("^[A-Za-z0-9_-]+$", a.Token);
    }

    [Fact]
    public void First_correct_claim_wins_and_later_ones_are_refused()
    {
        var s = new PairingSession(new ManualTime());
        Assert.Equal(ClaimResult.WrongToken, s.TryClaim("nope"));
        Assert.Equal(ClaimResult.WrongToken, s.TryClaim(null));
        Assert.Equal(ClaimResult.WrongToken, s.TryClaim(s.Token[..^1]));
        Assert.False(s.IsClaimed);
        Assert.Equal(ClaimResult.Accepted, s.TryClaim(s.Token));
        Assert.Equal(ClaimResult.AlreadyClaimed, s.TryClaim(s.Token));
        Assert.True(s.IsClaimed);
        Assert.NotNull(s.ResumeKey);
        Assert.Equal(ClaimResult.Accepted, s.TryResume(s.ResumeKey));
        Assert.Equal(ClaimResult.WrongToken, s.TryResume(s.Token));
        Assert.Equal(ClaimResult.WrongToken, s.TryResume(null));
        s.End();
        Assert.Equal(ClaimResult.Ended, s.TryResume(s.ResumeKey));
    }

    [Fact]
    public void Resume_is_impossible_before_anyone_claimed()
    {
        var s = new PairingSession(new ManualTime());
        Assert.Null(s.ResumeKey);
        Assert.Equal(ClaimResult.WrongToken, s.TryResume(""));
    }

    [Fact]
    public void Unclaimed_token_expires()
    {
        var t = new ManualTime();
        var s = new PairingSession(t, TimeSpan.FromMinutes(10));
        t.Now += TimeSpan.FromMinutes(10.5);
        Assert.True(s.IsOver);
        Assert.Equal(ClaimResult.Expired, s.TryClaim(s.Token));
    }

    [Fact]
    public void Claimed_session_still_has_a_hard_limit_and_can_be_ended()
    {
        var t = new ManualTime();
        var s = new PairingSession(t, TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(30));
        Assert.Equal(ClaimResult.Accepted, s.TryClaim(s.Token));
        t.Now += TimeSpan.FromMinutes(20);
        Assert.False(s.IsOver);
        t.Now += TimeSpan.FromMinutes(11);
        Assert.True(s.IsOver);
        var s2 = new PairingSession(t);
        s2.End();
        Assert.True(s2.IsOver);
        Assert.Equal(ClaimResult.Ended, s2.TryClaim(s2.Token));
    }
}

public class CalibrationPersistenceTests : IDisposable
{
    private readonly TempDir _dir = new();
    public void Dispose() => _dir.Dispose();

    [Fact]
    public void Calibration_round_trips_and_invalid_data_is_dropped()
    {
        var store = new ProfileStore(_dir.Path);
        var cal = new CalibrationData
        {
            CameraWidth = 960, CameraHeight = 720,
            CameraCorners = [new(100, 100), new(800, 120), new(780, 600), new(90, 590)],
            Obstacles = [new CalibrationObstacle { Points = [new(0.1, 0.1), new(0.2, 0.1), new(0.15, 0.2)], AreaFraction = 0.01, MaskId = Guid.NewGuid() }],
            FlatWallFraction = 0.93,
        };
        store.Save(new Profile { Name = "Cal", Calibration = cal });
        var back = store.Load("Cal").Calibration;
        Assert.NotNull(back);
        Assert.Equal(cal.CameraCorners, back!.CameraCorners);
        Assert.Equal(cal.Obstacles[0].MaskId, back.Obstacles[0].MaskId);
        Assert.Equal(0.93, back.FlatWallFraction, 6);
        Assert.DoesNotContain("png", File.ReadAllText(store.PathFor("Cal")), StringComparison.OrdinalIgnoreCase);

        store.Save(new Profile { Name = "Bad", Calibration = cal with { CameraCorners = [new(0, 0), new(1, 1)] } });
        Assert.Null(store.Load("Bad").Calibration);
    }
}
