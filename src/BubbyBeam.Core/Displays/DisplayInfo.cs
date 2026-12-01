using BubbyBeam.Core.Geometry;

namespace BubbyBeam.Core.Displays;

/// <summary>A connected display as reported by Windows (physical pixels, virtual-desktop coordinates).</summary>
public sealed record DisplayInfo
{
    /// <summary>Stable monitor device interface path from QueryDisplayConfig; empty if unavailable.</summary>
    public string DevicePath { get; init; } = "";
    /// <summary>GDI device name, e.g. \\.\DISPLAY2. Can change between boots.</summary>
    public string GdiName { get; init; } = "";
    public string FriendlyName { get; init; } = "";
    public int X { get; init; }
    public int Y { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
    public bool IsPrimary { get; init; }
    /// <summary>0, 90, 180 or 270.</summary>
    public int RotationDegrees { get; init; }
    /// <summary>Effective DPI scale (1.0 = 96 DPI).</summary>
    public double DpiScale { get; init; } = 1.0;
    public int RefreshHz { get; init; }

    public Rect2 Bounds => new(X, Y, Width, Height);
    public double Aspect => Height == 0 ? 0 : (double)Width / Height;

    public string DisplayLabel =>
        $"{(string.IsNullOrWhiteSpace(FriendlyName) ? GdiName : FriendlyName)} — {Width}×{Height}{(IsPrimary ? " (main screen)" : "")}";

    public override string ToString() => DisplayLabel;

    public DisplayRef ToRef() => new()
    {
        DevicePath = DevicePath,
        GdiName = GdiName,
        FriendlyName = FriendlyName,
        Width = Width,
        Height = Height,
        RotationDegrees = RotationDegrees,
    };
}

/// <summary>What a profile remembers about its projector.</summary>
public sealed record DisplayRef
{
    public string DevicePath { get; init; } = "";
    public string GdiName { get; init; } = "";
    public string FriendlyName { get; init; } = "";
    public int Width { get; init; }
    public int Height { get; init; }
    public int RotationDegrees { get; init; }
}

public enum DisplayMatchQuality { None, ByGdiName, ByFriendlyName, ByDevicePath }

public sealed record DisplayMatch(DisplayInfo? Display, DisplayMatchQuality Quality, bool GeometryWarning, string? Warning);

public static class DisplayMatcher
{
    /// <summary>Aspect change above this ratio means saved masks may no longer line up.</summary>
    public const double AspectTolerance = 0.01;

    public static DisplayMatch Match(DisplayRef saved, IReadOnlyList<DisplayInfo> current)
    {
        DisplayInfo? found = null;
        var quality = DisplayMatchQuality.None;

        if (!string.IsNullOrEmpty(saved.DevicePath))
        {
            found = current.FirstOrDefault(d => string.Equals(d.DevicePath, saved.DevicePath, StringComparison.OrdinalIgnoreCase));
            if (found != null) quality = DisplayMatchQuality.ByDevicePath;
        }
        if (found == null && !string.IsNullOrWhiteSpace(saved.FriendlyName))
        {
            var byName = current.Where(d => string.Equals(d.FriendlyName, saved.FriendlyName, StringComparison.OrdinalIgnoreCase)).ToList();
            if (byName.Count == 1) { found = byName[0]; quality = DisplayMatchQuality.ByFriendlyName; }
        }
        if (found == null && !string.IsNullOrEmpty(saved.GdiName))
        {
            found = current.FirstOrDefault(d => string.Equals(d.GdiName, saved.GdiName, StringComparison.OrdinalIgnoreCase));
            if (found != null) quality = DisplayMatchQuality.ByGdiName;
        }

        if (found == null)
            return new DisplayMatch(null, DisplayMatchQuality.None, false,
                $"The saved projector \"{Label(saved)}\" is not connected.");

        var warnings = new List<string>();
        if (quality == DisplayMatchQuality.ByGdiName)
            warnings.Add("The projector was found by its Windows slot only; check that it is the right screen.");

        bool geometryWarning = false;
        if (saved.Width > 0 && saved.Height > 0)
        {
            double savedAspect = (double)saved.Width / saved.Height;
            if (Math.Abs(savedAspect - found.Aspect) / savedAspect > AspectTolerance || saved.RotationDegrees != found.RotationDegrees)
            {
                geometryWarning = true;
                warnings.Add($"The projector shape changed ({saved.Width}×{saved.Height} → {found.Width}×{found.Height}). Cutouts may be in the wrong place — please review them.");
            }
        }
        return new DisplayMatch(found, quality, geometryWarning, warnings.Count == 0 ? null : string.Join(" ", warnings));
    }

    private static string Label(DisplayRef r) => string.IsNullOrWhiteSpace(r.FriendlyName) ? r.GdiName : r.FriendlyName;
}

/// <summary>
/// Maps between a display (normalized 0..1) and a preview area that letterboxes it
/// (e.g. the editor canvas).
/// </summary>
public readonly record struct PreviewMapping(Rect2 Content)
{
    public static PreviewMapping Fit(double displayWidth, double displayHeight, double areaWidth, double areaHeight)
    {
        if (displayWidth <= 0 || displayHeight <= 0 || areaWidth <= 0 || areaHeight <= 0)
            return new PreviewMapping(default);
        double scale = Math.Min(areaWidth / displayWidth, areaHeight / displayHeight);
        double w = displayWidth * scale, h = displayHeight * scale;
        return new PreviewMapping(new Rect2((areaWidth - w) / 2, (areaHeight - h) / 2, w, h));
    }

    public Vec2 ToNormalized(Vec2 previewPoint) =>
        Content.IsEmpty ? Vec2.Zero : new((previewPoint.X - Content.X) / Content.Width, (previewPoint.Y - Content.Y) / Content.Height);

    public Vec2 ToPreview(Vec2 normalized) =>
        new(Content.X + normalized.X * Content.Width, Content.Y + normalized.Y * Content.Height);

    /// <summary>The same mapping magnified by <paramref name="zoom"/> and moved by <paramref name="pan"/> (preview pixels).</summary>
    public PreviewMapping Zoomed(double zoom, Vec2 pan) =>
        new(new Rect2(Content.X * zoom + pan.X, Content.Y * zoom + pan.Y, Content.Width * zoom, Content.Height * zoom));

    /// <summary>New pan for a zoom change that keeps the preview point <paramref name="anchor"/> fixed on screen.</summary>
    public static Vec2 PanForZoom(double oldZoom, Vec2 oldPan, double newZoom, Vec2 anchor) =>
        new(anchor.X - (anchor.X - oldPan.X) * newZoom / oldZoom, anchor.Y - (anchor.Y - oldPan.Y) * newZoom / oldZoom);

    public static Vec2 ClampNormalized(Vec2 p) => new(Math.Clamp(p.X, 0, 1), Math.Clamp(p.Y, 0, 1));
}
