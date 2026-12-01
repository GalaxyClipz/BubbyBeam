using System.Text.Json.Serialization;
using BubbyBeam.Core.Geometry;

namespace BubbyBeam.Core.Masks;

[JsonConverter(typeof(JsonStringEnumConverter<MaskKind>))]
public enum MaskKind { Rectangle, Ellipse, Polygon, Freehand }

/// <summary>
/// A permanent black cut-out on the projector output.
/// All coordinates are normalized to the target display (0..1 on each axis) so that
/// a resolution change keeps the mask in the same physical place as long as the
/// projector image itself has not moved.
/// Rectangle/Ellipse use <see cref="Center"/>, <see cref="Size"/>, <see cref="RotationDegrees"/>.
/// Polygon/Freehand use <see cref="Points"/>.
/// </summary>
public sealed record Mask
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public string Name { get; init; } = "Cutout";
    public MaskKind Kind { get; init; }

    public Vec2 Center { get; init; }
    public Vec2 Size { get; init; }
    /// <summary>Rotation in pixel space around the centre. Rect/Ellipse only.</summary>
    public double RotationDegrees { get; init; }

    public IReadOnlyList<Vec2> Points { get; init; } = Array.Empty<Vec2>();

    /// <summary>Soft-edge width as a fraction of display height (0 = hard edge, max 0.1).</summary>
    public double Feather { get; init; }
    /// <summary>Corner smoothing passes (Chaikin), 0..4. Polygon/Freehand only.</summary>
    public int Smoothing { get; init; }

    public bool Locked { get; init; }
    public bool Visible { get; init; } = true;
    public Guid? GroupId { get; init; }
    /// <summary>Optional neon / LED light along the outline.</summary>
    public Studio.NeonSpec? Neon { get; init; }

    /// <summary>Drawn black and blocks clicks (false for a light-only neon line).</summary>
    [JsonIgnore] public bool IsCutout => Neon is not { LightOnly: true };

    public const double MaxFeather = 0.1;
    public const int MaxSmoothing = 4;

    public static Mask Rectangle(Vec2 center, Vec2 size, string name = "Rectangle") =>
        new() { Kind = MaskKind.Rectangle, Center = center, Size = size, Name = name };

    public static Mask Ellipse(Vec2 center, Vec2 size, string name = "Ellipse") =>
        new() { Kind = MaskKind.Ellipse, Center = center, Size = size, Name = name };

    public static Mask Polygon(IEnumerable<Vec2> points, string name = "Polygon") =>
        new() { Kind = MaskKind.Polygon, Points = points.ToArray(), Name = name };

    public static Mask Freehand(IEnumerable<Vec2> points, string name = "Freehand") =>
        new() { Kind = MaskKind.Freehand, Points = points.ToArray(), Name = name, Smoothing = 2 };

    [JsonIgnore] public bool IsParametric => Kind is MaskKind.Rectangle or MaskKind.Ellipse;

    /// <summary>Returns a copy with values clamped into their legal ranges.</summary>
    public Mask Sanitized() => this with
    {
        Feather = double.IsFinite(Feather) ? Math.Clamp(Feather, 0, MaxFeather) : 0,
        Smoothing = Math.Clamp(Smoothing, 0, MaxSmoothing),
        RotationDegrees = double.IsFinite(RotationDegrees) ? NormalizeAngle(RotationDegrees) : 0,
        Name = string.IsNullOrWhiteSpace(Name) ? "Cutout" : Name.Trim()[..Math.Min(Name.Trim().Length, 64)],
        Size = new Vec2(Math.Abs(Size.X), Math.Abs(Size.Y)),
        Neon = Neon?.Sanitized(),
    };

    public static double NormalizeAngle(double deg)
    {
        deg %= 360;
        if (deg < 0) deg += 360;
        return deg;
    }
}

public sealed record MaskGroup
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public string Name { get; init; } = "Group";
    public bool Visible { get; init; } = true;
    public bool Locked { get; init; }
}
