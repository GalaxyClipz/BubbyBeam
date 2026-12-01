using System.Globalization;
using System.Text.Json.Serialization;

namespace BubbyBeam.Core.Studio;

[JsonConverter(typeof(JsonStringEnumConverter<WallMaterial>))]
public enum WallMaterial { Plaster, Paint, Wallpaper, Brick, Wood, Stone, Concrete, Metal, Marble, Tile, Glass }

[JsonConverter(typeof(JsonStringEnumConverter<FrameStyle>))]
public enum FrameStyle
{
    /// <summary>No frame: a poster/print straight on the wall (still casts a small shadow).</summary>
    None,
    Wood,
    Black,
    White,
    Gold,
    Metal,
    /// <summary>Stretched canvas: the picture wraps around a deep edge.</summary>
    Canvas,
    /// <summary>A wooden shelf board; content is ignored.</summary>
    Shelf,
}

/// <summary>The rendered wall (Wall Illusion mode, and Hybrid when the wall layer is on).</summary>
public sealed record WallSettings
{
    public WallMaterial Material { get; init; } = WallMaterial.Plaster;
    /// <summary>Base colour, "#RRGGBB".</summary>
    public string Color { get; init; } = "#D8D0C2";
    /// <summary>Pattern size multiplier (bricks, planks, stripes…).</summary>
    public double Scale { get; init; } = 1.0;
    /// <summary>Direction the light comes from, degrees clockwise from straight above.</summary>
    public double LightAngle { get; init; } = -35;
    /// <summary>0 = flat, 1 = strong raking light.</summary>
    public double LightStrength { get; init; } = 0.6;
    /// <summary>0 = neutral white light, 1 = warm lamp light.</summary>
    public double Warmth { get; init; } = 0.3;
    /// <summary>How much the wall covers the desktop in Hybrid mode when the wall layer is on.</summary>
    public double HybridOpacity { get; init; } = 0.35;

    public static readonly string[] Swatches = ["#D8D0C2", "#F2EFE8", "#B9C4C9", "#8FA38A", "#C9A27E", "#6E7B8B", "#3C3F45", "#A4553F"];

    public WallSettings Sanitized() => this with
    {
        Color = TryParseColor(Color, out _) ? Color : "#D8D0C2",
        Scale = Clamp(Scale, 0.25, 4, 1),
        LightAngle = Clamp(LightAngle, -180, 180, -35),
        LightStrength = Clamp(LightStrength, 0, 1, 0.6),
        Warmth = Clamp(Warmth, 0, 1, 0.3),
        HybridOpacity = Clamp(HybridOpacity, 0, 1, 0.35),
    };

    internal static double Clamp(double v, double lo, double hi, double fallback) => double.IsFinite(v) ? Math.Clamp(v, lo, hi) : fallback;

    public static bool TryParseColor(string? s, out (double R, double G, double B) rgb)
    {
        rgb = default;
        if (s is not { Length: 7 } || s[0] != '#' || !int.TryParse(s.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int v)) return false;
        rgb = (((v >> 16) & 0xFF) / 255.0, ((v >> 8) & 0xFF) / 255.0, (v & 0xFF) / 255.0);
        return true;
    }
}

/// <summary>A frame (or shelf) around a projection surface. Sizes are fractions of the surface's shorter side.</summary>
public sealed record FrameSpec
{
    public FrameStyle Style { get; init; } = FrameStyle.Wood;
    public double Width { get; init; } = 0.08;
    /// <summary>Passe-partout (mat) between frame and picture; 0 = none.</summary>
    public double Mat { get; init; }
    public string MatColor { get; init; } = "#F3F0E8";
    /// <summary>Glass in front of the picture: a faint reflection sheen.</summary>
    public bool Glass { get; init; } = true;
    /// <summary>How far the frame stands off the wall (shadow length), 0..1.</summary>
    public double Depth { get; init; } = 0.5;
    /// <summary>Show the hanging wire from the nail to the frame's top corners.</summary>
    public bool Wire { get; init; }

    public const double MaxWidth = 0.4, MaxMat = 0.4;

    public FrameSpec Sanitized() => this with
    {
        Width = Style is FrameStyle.None or FrameStyle.Shelf ? 0 : WallSettings.Clamp(Width, 0, MaxWidth, 0.08),
        Mat = Style == FrameStyle.Shelf ? 0 : WallSettings.Clamp(Mat, 0, MaxMat, 0),
        MatColor = WallSettings.TryParseColor(MatColor, out _) ? MatColor : "#F3F0E8",
        Depth = WallSettings.Clamp(Depth, 0, 1, 0.5),
    };

    /// <summary>Total border (frame + mat) as a fraction of the shorter side.</summary>
    [JsonIgnore] public double Border => Width + Mat;

    public static FrameSpec ForStyle(FrameStyle s) => s switch
    {
        FrameStyle.None => new() { Style = s, Width = 0, Glass = false, Depth = 0.15 },
        FrameStyle.Canvas => new() { Style = s, Width = 0, Glass = false, Depth = 0.7 },
        FrameStyle.Shelf => new() { Style = s, Width = 0, Glass = false, Depth = 0.9 },
        FrameStyle.Gold => new() { Style = s, Width = 0.12, Mat = 0.08 },
        FrameStyle.White => new() { Style = s, Width = 0.06, Mat = 0.12 },
        FrameStyle.Black => new() { Style = s, Width = 0.05, Mat = 0.1 },
        FrameStyle.Metal => new() { Style = s, Width = 0.03 },
        _ => new() { Style = s },
    };
}
