using BubbyBeam.Core.Geometry;
using BubbyBeam.Core.Mapping;

namespace BubbyBeam.Core.Calibration;

/// <summary>What a confirmed calibration leaves in the setup. No pictures are stored — only geometry.</summary>
public sealed record CalibrationData
{
    public DateTimeOffset CapturedUtc { get; init; } = DateTimeOffset.UtcNow;
    public int CameraWidth { get; init; }
    public int CameraHeight { get; init; }
    /// <summary>Projector corners as seen by the phone camera (camera pixels), order TL, TR, BR, BL.</summary>
    public IReadOnlyList<Vec2> CameraCorners { get; init; } = Array.Empty<Vec2>();
    /// <summary>Areas found not to be flat wall (projector-normalized polygons), whether or not they became cut-outs.</summary>
    public IReadOnlyList<CalibrationObstacle> Obstacles { get; init; } = Array.Empty<CalibrationObstacle>();
    /// <summary>Share of the projected picture that landed on flat, evenly lit wall (used later for picture placement).</summary>
    public double FlatWallFraction { get; init; }

    public bool IsValid =>
        CameraWidth > 0 && CameraHeight > 0 && Homography.IsValidQuad(CameraCorners) &&
        double.IsFinite(FlatWallFraction) && Obstacles.All(o => o.Points.Count >= 3 && o.Points.All(p => p.IsFinite));
}

public sealed record CalibrationObstacle
{
    public IReadOnlyList<Vec2> Points { get; init; } = Array.Empty<Vec2>();
    public double AreaFraction { get; init; }
    /// <summary>The cut-out created from it, if the user chose to.</summary>
    public Guid? MaskId { get; init; }
}
