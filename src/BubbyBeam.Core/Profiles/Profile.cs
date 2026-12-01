using System.Text.Json.Serialization;
using BubbyBeam.Core.Calibration;
using BubbyBeam.Core.Displays;
using BubbyBeam.Core.Mapping;
using BubbyBeam.Core.Masks;

namespace BubbyBeam.Core.Profiles;

[JsonConverter(typeof(JsonStringEnumConverter<ProjectionMode>))]
public enum ProjectionMode
{
    /// <summary>Real desktop + masks. Lightweight default.</summary>
    DesktopMapping,
    /// <summary>Rendered wall fills the projector; masks on top.</summary>
    WallIllusion,
    /// <summary>Real desktop + selected wall layers/decorations; masks on top.</summary>
    Hybrid,
}

public sealed record LayerToggles
{
    public bool WallMaterial { get; init; } = true;
    public bool Decorations { get; init; } = true;
    public bool Lighting { get; init; } = true;
}

/// <summary>A saved mapping setup: which projector, which cut-outs, which mode.</summary>
public sealed record Profile
{
    /// <summary>v1: masks. v2: + content sources and projection surfaces.</summary>
    public const int CurrentSchemaVersion = 2;

    public int SchemaVersion { get; init; } = CurrentSchemaVersion;
    public string Name { get; init; } = "My Setup";
    public DisplayRef? Display { get; init; }
    public IReadOnlyList<Mask> Masks { get; init; } = Array.Empty<Mask>();
    public IReadOnlyList<MaskGroup> Groups { get; init; } = Array.Empty<MaskGroup>();
    /// <summary>Content (pictures, test patterns; later video and live windows). Surfaces reference these by id.</summary>
    public IReadOnlyList<ContentSource> Sources { get; init; } = Array.Empty<ContentSource>();
    /// <summary>Projection surfaces, bottom to top. Always drawn under the masks.</summary>
    public IReadOnlyList<Surface> Surfaces { get; init; } = Array.Empty<Surface>();
    /// <summary>Last confirmed camera calibration (geometry only). Null until the user calibrates.</summary>
    public CalibrationData? Calibration { get; init; }
    public ProjectionMode Mode { get; init; } = ProjectionMode.DesktopMapping;
    public LayerToggles Layers { get; init; } = new();
    /// <summary>The rendered wall for Wall Illusion / Hybrid modes.</summary>
    public BubbyBeam.Core.Studio.WallSettings Wall { get; init; } = new();
    public DateTimeOffset ModifiedUtc { get; init; } = DateTimeOffset.UtcNow;

    public ContentSource? SourceFor(Surface s) => s.SourceId is Guid id ? Sources.FirstOrDefault(x => x.Id == id) : null;

    /// <summary>Masks that should actually be drawn (visible and in a visible group).</summary>
    public IEnumerable<Mask> EffectiveMasks()
    {
        var hiddenGroups = Groups.Where(g => !g.Visible).Select(g => g.Id).ToHashSet();
        return Masks.Where(m => m.Visible && (m.GroupId is null || !hiddenGroups.Contains(m.GroupId.Value)));
    }

    /// <summary>Visible masks that are real black cut-outs (not light-only neon lines).</summary>
    public IEnumerable<Mask> CutoutMasks() => EffectiveMasks().Where(m => m.IsCutout);

    /// <summary>Visible masks that carry a neon light.</summary>
    public IEnumerable<Mask> NeonMasks() => EffectiveMasks().Where(m => m.Neon != null);
}
