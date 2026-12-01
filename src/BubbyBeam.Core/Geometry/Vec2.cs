using System.Text.Json.Serialization;

namespace BubbyBeam.Core.Geometry;

/// <summary>Immutable 2D vector / point. Used for both normalized (0..1) and pixel coordinates.</summary>
public readonly record struct Vec2(double X, double Y)
{
    public static readonly Vec2 Zero = new(0, 0);

    public static Vec2 operator +(Vec2 a, Vec2 b) => new(a.X + b.X, a.Y + b.Y);
    public static Vec2 operator -(Vec2 a, Vec2 b) => new(a.X - b.X, a.Y - b.Y);
    public static Vec2 operator *(Vec2 a, double s) => new(a.X * s, a.Y * s);
    public static Vec2 operator /(Vec2 a, double s) => new(a.X / s, a.Y / s);

    [JsonIgnore] public double Length => Math.Sqrt(X * X + Y * Y);
    [JsonIgnore] public double LengthSquared => X * X + Y * Y;
    [JsonIgnore] public bool IsFinite => double.IsFinite(X) && double.IsFinite(Y);

    public static double Dot(Vec2 a, Vec2 b) => a.X * b.X + a.Y * b.Y;
    public static double Cross(Vec2 a, Vec2 b) => a.X * b.Y - a.Y * b.X;
    public static double Distance(Vec2 a, Vec2 b) => (a - b).Length;
    public static Vec2 Lerp(Vec2 a, Vec2 b, double t) => new(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t);

    /// <summary>Component-wise multiply (e.g. normalized → pixel).</summary>
    public Vec2 Scale(double sx, double sy) => new(X * sx, Y * sy);

    /// <summary>Rotate around <paramref name="pivot"/> by <paramref name="degrees"/> (clockwise in screen space, Y down).</summary>
    public Vec2 RotateAround(Vec2 pivot, double degrees)
    {
        if (degrees == 0) return this;
        double r = degrees * Math.PI / 180.0;
        double c = Math.Cos(r), s = Math.Sin(r);
        double dx = X - pivot.X, dy = Y - pivot.Y;
        return new Vec2(pivot.X + dx * c - dy * s, pivot.Y + dx * s + dy * c);
    }

    public override string ToString() => $"({X:0.####}, {Y:0.####})";
}

/// <summary>Axis-aligned rectangle.</summary>
public readonly record struct Rect2(double X, double Y, double Width, double Height)
{
    [JsonIgnore] public double Right => X + Width;
    [JsonIgnore] public double Bottom => Y + Height;
    [JsonIgnore] public Vec2 Center => new(X + Width / 2, Y + Height / 2);
    [JsonIgnore] public bool IsEmpty => Width <= 0 || Height <= 0;
    public bool Contains(Vec2 p) => p.X >= X && p.X <= Right && p.Y >= Y && p.Y <= Bottom;
    public bool Intersects(Rect2 o) => X < o.Right && o.X < Right && Y < o.Bottom && o.Y < Bottom;

    public Rect2 Inflate(double d) => new(X - d, Y - d, Width + 2 * d, Height + 2 * d);

    public static Rect2 FromPoints(IEnumerable<Vec2> pts)
    {
        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        bool any = false;
        foreach (var p in pts)
        {
            any = true;
            if (p.X < minX) minX = p.X;
            if (p.Y < minY) minY = p.Y;
            if (p.X > maxX) maxX = p.X;
            if (p.Y > maxY) maxY = p.Y;
        }
        return any ? new Rect2(minX, minY, maxX - minX, maxY - minY) : default;
    }
}
