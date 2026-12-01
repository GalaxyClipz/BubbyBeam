using System.Text.Json.Serialization;

namespace BubbyBeam.Core.Studio;

[JsonConverter(typeof(JsonStringEnumConverter<NeonEffect>))]
public enum NeonEffect
{
    /// <summary>Steady glow in the first colour.</summary>
    Solid,
    /// <summary>Slowly fades between the two colours.</summary>
    Breathe,
    /// <summary>RGB rainbow running along the line.</summary>
    Rainbow,
    /// <summary>Bright pulses chasing along the line (two colours).</summary>
    Chase,
    /// <summary>Brightness and colour follow the music playing on the PC.</summary>
    Music,
}

/// <summary>
/// A neon / LED strip light along the outline of a cut-out (e.g. around a desk, TV or shelf).
/// Sizes are fractions of the display height.
/// </summary>
public sealed record NeonSpec
{
    public string Color { get; init; } = "#FF2BD6";
    public string Color2 { get; init; } = "#2BD9FF";
    public NeonEffect Effect { get; init; } = NeonEffect.Rainbow;
    /// <summary>Bright core line width (fraction of display height).</summary>
    public double Width { get; init; } = 0.004;
    /// <summary>How far the soft glow reaches (fraction of display height).</summary>
    public double Glow { get; init; } = 0.035;
    public double Brightness { get; init; } = 1.0;
    /// <summary>Animation speed multiplier.</summary>
    public double Speed { get; init; } = 1.0;
    /// <summary>True = only the light is shown (the shape is not a black cut-out and does not block clicks).</summary>
    public bool LightOnly { get; init; }

    public const double MaxWidth = 0.03, MaxGlow = 0.15;

    public NeonSpec Sanitized() => this with
    {
        Color = WallSettings.TryParseColor(Color, out _) ? Color : "#FF2BD6",
        Color2 = WallSettings.TryParseColor(Color2, out _) ? Color2 : "#2BD9FF",
        Effect = Enum.IsDefined(Effect) ? Effect : NeonEffect.Rainbow,
        Width = WallSettings.Clamp(Width, 0.0005, MaxWidth, 0.004),
        Glow = WallSettings.Clamp(Glow, 0, MaxGlow, 0.035),
        Brightness = WallSettings.Clamp(Brightness, 0, 2, 1),
        Speed = WallSettings.Clamp(Speed, 0, 5, 1),
    };

    /// <summary>True when the light changes over time (needs animation frames).</summary>
    [JsonIgnore] public bool IsAnimated => Effect == NeonEffect.Music || (Effect != NeonEffect.Solid && Speed > 0);
}
