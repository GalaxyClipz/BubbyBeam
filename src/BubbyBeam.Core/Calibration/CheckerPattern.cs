namespace BubbyBeam.Core.Calibration;

/// <summary>
/// A projected checkerboard, in projector-normalized coordinates (u,v ∈ [0,1]). Calibration shows each pattern and its
/// inverse: the two pictures have the same average brightness, so the phone's auto-exposure stays put, and their
/// difference is strong exactly where the projector lights the wall — and has the expected sign only where the wall
/// is flat (objects in front shift or swallow the pattern).
/// </summary>
public sealed record CheckerPattern(int Cols, int Rows, double OffsetX = 0, double OffsetY = 0, bool Inverted = false)
{
    /// <summary>16×9 squares: square on a 16:9 projector. Even columns and odd rows make it look different after a 180° turn,
    /// so the detector can tell which way up the phone was held.</summary>
    public static readonly CheckerPattern Primary = new(16, 9);
    /// <summary>Shifted by a third and two thirds of a square (diagonally): together with <see cref="Primary"/>, every spot on
    /// the wall is at least 1/6 of a square away from an edge in one of the three, so a slightly off corner or a blurry
    /// camera never decides the result.</summary>
    public static readonly CheckerPattern ShiftedThird = new(16, 9, 1.0 / 3, 1.0 / 3);
    public static readonly CheckerPattern ShiftedTwoThirds = new(16, 9, 2.0 / 3, 2.0 / 3);

    /// <summary>The captures calibration takes, in order: each pattern followed by its inverse.</summary>
    public static IReadOnlyList<CheckerPattern> Sequence { get; } =
        [Primary, Primary.Invert(), ShiftedThird, ShiftedThird.Invert(), ShiftedTwoThirds, ShiftedTwoThirds.Invert()];

    public CheckerPattern Invert() => this with { Inverted = !Inverted };

    public bool IsWhite(double u, double v)
    {
        double cx = u * Cols + OffsetX, cy = v * Rows + OffsetY;
        long ix = (long)Math.Floor(cx), iy = (long)Math.Floor(cy);
        bool white = ((ix + iy) & 1) == 0;
        return white ^ Inverted;
    }

    /// <summary>Distance to the nearest square edge, in square widths (0 on an edge, 0.5 in the middle).</summary>
    public double EdgeDistance(double u, double v)
    {
        double cx = u * Cols + OffsetX, cy = v * Rows + OffsetY;
        double fx = cx - Math.Floor(cx), fy = cy - Math.Floor(cy);
        return Math.Min(Math.Min(fx, 1 - fx), Math.Min(fy, 1 - fy));
    }
}
