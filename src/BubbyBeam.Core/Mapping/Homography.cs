using BubbyBeam.Core.Geometry;

namespace BubbyBeam.Core.Mapping;

/// <summary>
/// 2D projective transform (3×3 matrix, h33 normalized to 1). Maps the unit square onto any convex quad so that
/// a flat picture looks perspective-correct (as if mounted at an angle). This is 2D projective mapping, not 3D rendering.
/// </summary>
public readonly struct Homography
{
    private readonly double _a, _b, _c, _d, _e, _f, _g, _h, _i;

    private Homography(double a, double b, double c, double d, double e, double f, double g, double h, double i)
    {
        _a = a; _b = b; _c = c; _d = d; _e = e; _f = f; _g = g; _h = h; _i = i;
    }

    public static Homography Identity => new(1, 0, 0, 0, 1, 0, 0, 0, 1);

    /// <summary>Row-major matrix elements.</summary>
    public double[] ToArray() => [_a, _b, _c, _d, _e, _f, _g, _h, _i];

    /// <summary>
    /// Unit square → quad. Corners in order: (0,0)→p0 top-left, (1,0)→p1 top-right, (1,1)→p2 bottom-right, (0,1)→p3 bottom-left.
    /// (Heckbert, "Fundamentals of Texture Mapping and Image Warping", 1989.)
    /// </summary>
    public static Homography SquareToQuad(Vec2 p0, Vec2 p1, Vec2 p2, Vec2 p3)
    {
        double sx = p0.X - p1.X + p2.X - p3.X;
        double sy = p0.Y - p1.Y + p2.Y - p3.Y;
        if (Math.Abs(sx) < 1e-12 && Math.Abs(sy) < 1e-12)
        {
            // Parallelogram: affine.
            return new Homography(p1.X - p0.X, p3.X - p0.X, p0.X, p1.Y - p0.Y, p3.Y - p0.Y, p0.Y, 0, 0, 1);
        }
        double dx1 = p1.X - p2.X, dx2 = p3.X - p2.X, dy1 = p1.Y - p2.Y, dy2 = p3.Y - p2.Y;
        double den = dx1 * dy2 - dx2 * dy1;
        if (Math.Abs(den) < 1e-15) throw new ArgumentException("Degenerate quad (three corners in a line).");
        double g = (sx * dy2 - dx2 * sy) / den;
        double h = (dx1 * sy - sx * dy1) / den;
        return new Homography(
            p1.X - p0.X + g * p1.X, p3.X - p0.X + h * p3.X, p0.X,
            p1.Y - p0.Y + g * p1.Y, p3.Y - p0.Y + h * p3.Y, p0.Y,
            g, h, 1);
    }

    public static Homography SquareToQuad(IReadOnlyList<Vec2> c) => SquareToQuad(c[0], c[1], c[2], c[3]);

    public Vec2 Map(Vec2 p)
    {
        double w = _g * p.X + _h * p.Y + _i;
        return new Vec2((_a * p.X + _b * p.Y + _c) / w, (_d * p.X + _e * p.Y + _f) / w);
    }

    public Homography Inverse()
    {
        double A = _e * _i - _f * _h, B = _c * _h - _b * _i, C = _b * _f - _c * _e;
        double D = _f * _g - _d * _i, E = _a * _i - _c * _g, F = _c * _d - _a * _f;
        double G = _d * _h - _e * _g, H = _b * _g - _a * _h, I = _a * _e - _b * _d;
        double det = _a * A + _b * D + _c * G;
        if (Math.Abs(det) < 1e-18) throw new InvalidOperationException("Homography is not invertible.");
        return new Homography(A / det, B / det, C / det, D / det, E / det, F / det, G / det, H / det, I / det);
    }

    /// <summary>this ∘ other (apply other first).</summary>
    public Homography Compose(Homography o) => new(
        _a * o._a + _b * o._d + _c * o._g, _a * o._b + _b * o._e + _c * o._h, _a * o._c + _b * o._f + _c * o._i,
        _d * o._a + _e * o._d + _f * o._g, _d * o._b + _e * o._e + _f * o._h, _d * o._c + _e * o._f + _f * o._i,
        _g * o._a + _h * o._d + _i * o._g, _g * o._b + _h * o._e + _i * o._h, _g * o._c + _h * o._f + _i * o._i);

    /// <summary>
    /// A quad is usable for corner pinning when it is strictly convex and not tiny. Concave/self-crossing quads
    /// would fold the picture over itself.
    /// </summary>
    public static bool IsValidQuad(IReadOnlyList<Vec2> q, double minArea = 1e-6)
    {
        if (q.Count != 4 || q.Any(p => !p.IsFinite)) return false;
        int sign = 0;
        for (int i = 0; i < 4; i++)
        {
            var a = q[i]; var b = q[(i + 1) % 4]; var c = q[(i + 2) % 4];
            double cr = Vec2.Cross(b - a, c - b);
            if (Math.Abs(cr) < 1e-12) return false;
            int s = Math.Sign(cr);
            if (sign == 0) sign = s;
            else if (s != sign) return false;
        }
        return PolygonMath.Area(q) >= minArea;
    }
}
