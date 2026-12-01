using BubbyBeam.Core.Geometry;
using nkast.Aether.Physics2D.Dynamics;
using nkast.Aether.Physics2D.Dynamics.Joints;
using AVec = nkast.Aether.Physics2D.Common.Vector2;

namespace BubbyBeam.Core.Studio;

/// <summary>One moment of a hanging picture: rotation (radians, positive = clockwise on screen) about its nail.</summary>
public readonly record struct HangSample(double Time, double Angle);

/// <summary>
/// "Hang it on a nail": a picture swings on its wire and settles, simulated with the Aether.Physics2D rigid-body engine
/// (MIT, a port of Box2D/Farseer). The picture is a box hanging from a fixed nail through a revolute joint, with gravity
/// and a little air/wall friction. The result is precomputed once (≈ 2–4 s at 60 samples/s), so playback costs nothing.
/// </summary>
public static class HangingSimulation
{
    /// <param name="widthM">Picture width in metres (the wall is about 2.5 m wide on a typical projector).</param>
    /// <param name="heightM">Picture height in metres.</param>
    /// <param name="wireDropM">Nail height above the picture's top edge.</param>
    /// <param name="startAngle">Initial tilt (radians), e.g. from how fast it was dropped.</param>
    /// <param name="startSpin">Initial angular velocity (rad/s).</param>
    public static IReadOnlyList<HangSample> Simulate(double widthM, double heightM, double wireDropM, double startAngle, double startSpin = 0,
        double damping = 4.5, double maxSeconds = 6)
    {
        widthM = Math.Clamp(widthM, 0.05, 5);
        heightM = Math.Clamp(heightM, 0.05, 5);
        wireDropM = Math.Clamp(wireDropM, 0.005, 1);
        var world = new World(new AVec(0, 9.81f));                    // y points down, like the screen
        var nail = world.CreateBody(new AVec(0, 0), 0, BodyType.Static);
        // Picture centre hangs below the nail; then the whole picture is turned about the nail by startAngle.
        var centre = new AVec(0, (float)(wireDropM + heightM / 2));
        var pic = world.CreateRectangle((float)widthM, (float)heightM, 20f, centre, 0, BodyType.Dynamic);
        pic.AngularDamping = (float)damping;
        pic.LinearDamping = 0.5f;
        pic.SleepingAllowed = false;
        world.Add(new RevoluteJoint(nail, pic, new AVec(0, 0), true));
        float c = (float)Math.Cos(startAngle), s = (float)Math.Sin(startAngle);
        // Screen rotation with y down: (x, y) → (x·c − y·s, x·s + y·c) turns clockwise for positive angles.
        pic.Position = new AVec(centre.X * c - centre.Y * s, centre.X * s + centre.Y * c);
        pic.Rotation = (float)startAngle;
        pic.AngularVelocity = (float)startSpin;

        const float dt = 1f / 120f;
        var samples = new List<HangSample> { new(0, startAngle) };
        int quiet = 0;
        for (int i = 1; i <= maxSeconds / dt; i++)
        {
            world.Step(dt);
            if (i % 2 == 0) samples.Add(new HangSample(i * dt, pic.Rotation));
            // Settled when both the tilt and the swing speed are tiny for a quarter second.
            quiet = Math.Abs(pic.Rotation) < 0.0015 && Math.Abs(pic.AngularVelocity) < 0.01 ? quiet + 1 : 0;
            if (quiet > 30) break;
        }
        samples.Add(new HangSample(samples[^1].Time + dt * 2, 0));      // end exactly straight
        return samples;
    }

    /// <summary>Turns display-normalized points about a pivot by an angle in real (pixel) space.</summary>
    public static Vec2[] Rotate(IReadOnlyList<Vec2> pts, Vec2 pivot, double angle, double displayAspect)
    {
        double c = Math.Cos(angle), s = Math.Sin(angle);
        var outp = new Vec2[pts.Count];
        for (int i = 0; i < pts.Count; i++)
        {
            double x = (pts[i].X - pivot.X) * displayAspect, y = pts[i].Y - pivot.Y;   // to square units
            outp[i] = new Vec2(pivot.X + (x * c - y * s) / displayAspect, pivot.Y + x * s + y * c);
        }
        return outp;
    }
}
