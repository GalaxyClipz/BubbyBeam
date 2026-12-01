using System.Text.Json.Serialization;

namespace BubbyBeam.Core.Studio;

/// <summary>Built-in generative effects (drawn live on the GPU; no files needed). The name is saved, so never rename.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<EffectKind>))]
public enum EffectKind
{
    Plasma, Aurora, Starfield, Nebula, Fire, Ocean, LavaLamp, Kaleidoscope, Tunnel, DigitalRain,
    Fireflies, Bokeh, Snow, Clouds, GradientFlow, HexGlow, Synthwave, Julia, Equalizer, RadialSpectrum,
    PulseRings, Lightning, Rain, Caustics,
}

/// <summary>Settings of one generative effect.</summary>
public sealed record EffectSpec
{
    public EffectKind Kind { get; init; } = EffectKind.Plasma;
    public string Color { get; init; } = "#FF2BD6";
    public string Color2 { get; init; } = "#2BD9FF";
    public double Speed { get; init; } = 1.0;
    /// <summary>Pattern size multiplier.</summary>
    public double Scale { get; init; } = 1.0;
    /// <summary>React to the music playing on the PC (0 = off, 1 = strong).</summary>
    public double MusicReact { get; init; }

    public EffectSpec Sanitized() => this with
    {
        Kind = Enum.IsDefined(Kind) ? Kind : EffectKind.Plasma,
        Color = WallSettings.TryParseColor(Color, out _) ? Color : "#FF2BD6",
        Color2 = WallSettings.TryParseColor(Color2, out _) ? Color2 : "#2BD9FF",
        Speed = WallSettings.Clamp(Speed, 0, 4, 1),
        Scale = WallSettings.Clamp(Scale, 0.25, 4, 1),
        MusicReact = WallSettings.Clamp(MusicReact, 0, 1, 0),
    };
}

public sealed record EffectInfo(EffectKind Kind, string Name, string Description, bool NeedsMusic, string Color, string Color2);

/// <summary>Names and good default colours for the effect picker.</summary>
public static class EffectCatalog
{
    public static readonly IReadOnlyList<EffectInfo> All =
    [
        new(EffectKind.Plasma, "Plasma", "Soft flowing colour blobs.", false, "#FF2BD6", "#2BD9FF"),
        new(EffectKind.Aurora, "Aurora", "Northern lights over a night sky.", false, "#38FFB0", "#7B3CFF"),
        new(EffectKind.Starfield, "Starfield", "Flying through stars.", false, "#FFFFFF", "#8AB4FF"),
        new(EffectKind.Nebula, "Nebula", "Slow space clouds with stars.", false, "#B03CFF", "#2B8CFF"),
        new(EffectKind.Fire, "Fire", "Flames rising from the bottom.", false, "#FF6A00", "#FFD23C"),
        new(EffectKind.Ocean, "Ocean", "Underwater light rays.", false, "#0A5CFF", "#38E1FF"),
        new(EffectKind.LavaLamp, "Lava lamp", "Big blobs that merge and split.", false, "#FF3C3C", "#FFB13C"),
        new(EffectKind.Kaleidoscope, "Kaleidoscope", "Mirrored turning patterns.", false, "#FF2BD6", "#FFE23C"),
        new(EffectKind.Tunnel, "Tunnel", "Endless glowing tunnel.", false, "#2BD9FF", "#FF2BD6"),
        new(EffectKind.DigitalRain, "Digital rain", "Falling glowing code.", false, "#39FF6A", "#C8FFD0"),
        new(EffectKind.Fireflies, "Fireflies", "Drifting glowing dots.", false, "#FFE23C", "#9CFF3C"),
        new(EffectKind.Bokeh, "Bokeh", "Blurry city lights.", false, "#FF9A3C", "#3CB4FF"),
        new(EffectKind.Snow, "Snow", "Gentle falling snow.", false, "#FFFFFF", "#9FC4FF"),
        new(EffectKind.Clouds, "Clouds", "Sky with drifting clouds.", false, "#4A90E2", "#FFFFFF"),
        new(EffectKind.GradientFlow, "Gradient flow", "Calm moving colour gradient.", false, "#FF5F6D", "#3C8CFF"),
        new(EffectKind.HexGlow, "Hex glow", "Hexagon grid with light waves.", false, "#2BD9FF", "#FF2BD6"),
        new(EffectKind.Synthwave, "Synthwave", "Retro sun and neon grid.", false, "#FF2BD6", "#FFB13C"),
        new(EffectKind.Julia, "Fractal", "Morphing Julia fractal.", false, "#3C8CFF", "#FF3CA0"),
        new(EffectKind.Equalizer, "Equalizer", "Bars that dance to your music.", true, "#39FF6A", "#FF2BD6"),
        new(EffectKind.RadialSpectrum, "Music ring", "A ring that pulses with your music.", true, "#2BD9FF", "#FF2BD6"),
        new(EffectKind.PulseRings, "Pulse rings", "Rings sent out on every beat.", true, "#FF2BD6", "#2BD9FF"),
        new(EffectKind.Lightning, "Lightning", "Electric arcs and flashes.", false, "#9CC8FF", "#FFFFFF"),
        new(EffectKind.Rain, "Rain", "Rain streaks in the dark.", false, "#9FC4FF", "#2B3A55"),
        new(EffectKind.Caustics, "Pool light", "Light from a swimming pool.", false, "#38E1FF", "#0A5CFF"),
    ];

    public static EffectInfo Info(EffectKind k) => All.FirstOrDefault(e => e.Kind == k) ?? All[0];

    public static EffectSpec Default(EffectKind k)
    {
        var i = Info(k);
        return new EffectSpec { Kind = k, Color = i.Color, Color2 = i.Color2, MusicReact = i.NeedsMusic ? 1 : 0 };
    }
}
