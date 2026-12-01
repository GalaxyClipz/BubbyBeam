using BubbyBeam.Core.Geometry;

namespace BubbyBeam.Core.Studio;

/// <summary>
/// "Bumping a picture with the mouse": the cursor's velocity at the contact point gives the picture a spin about its
/// nail (angular velocity = (r × v) / |r|², scaled by how much of the hit is passed on). Units: metres and seconds.
/// Screen axes (y down): positive spin = clockwise on screen, matching <see cref="HangingSimulation"/>.
/// Example: pushing the bottom of a picture to the right swings it anticlockwise (negative spin).
/// </summary>
public static class CursorPush
{
    /// <summary>Share of the cursor's motion passed on to the picture (the rest is absorbed by the "hit").</summary>
    public const double Transfer = 0.55;
    public const double MaxSpin = 6;

    public static double Spin(Vec2 contactFromNailM, Vec2 cursorVelocityMps)
    {
        double r2 = contactFromNailM.X * contactFromNailM.X + contactFromNailM.Y * contactFromNailM.Y;
        if (r2 < 1e-6 || !double.IsFinite(r2)) return 0;
        double cross = contactFromNailM.X * cursorVelocityMps.Y - contactFromNailM.Y * cursorVelocityMps.X;
        double w = cross / r2 * Transfer;
        return double.IsFinite(w) ? Math.Clamp(w, -MaxSpin, MaxSpin) : 0;
    }
}
