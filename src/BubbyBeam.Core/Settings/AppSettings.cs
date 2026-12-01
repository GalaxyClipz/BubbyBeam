using System.Text.Json;
using System.Text.Json.Serialization;
using BubbyBeam.Core.Profiles;

namespace BubbyBeam.Core.Settings;

[JsonConverter(typeof(JsonStringEnumConverter<UserMode>))]
public enum UserMode { Beginner, Advanced }

public sealed record AppSettings
{
    public string? ActiveProfile { get; init; }
    public UserMode Mode { get; init; } = UserMode.Beginner;
    /// <summary>Clicks inside cut-outs are swallowed so they don't hit hidden desktop items.</summary>
    public bool BlockMouseInMasks { get; init; } = true;
    /// <summary>Framed pictures, clocks and shelves are solid: the mouse bumps them (they swing) instead of passing over them.</summary>
    public bool SolidDecorations { get; init; } = true;
    /// <summary>Off by default. Live app windows on the wall take clicks, scrolling and typing (like a second monitor).</summary>
    public bool ControlAppsInFrames { get; init; }
    /// <summary>Off by default. Only a per-user Run registry value, never a service or task.</summary>
    public bool LaunchAtStartup { get; init; }
    public bool StartProjectionOnLaunch { get; init; } = true;
    public bool MinimizeToTrayOnClose { get; init; } = true;
    public bool ShowGuidance { get; init; } = true;
    /// <summary>Frame-rate cap for live windows, GIFs and video on the projector (15/30/60). Default favours a smooth desktop.</summary>
    public int MediaFrameRate { get; init; } = 30;
    /// <summary>Quality preset (sets the frame rate above and the wall texture size). Adaptive quality runs in every preset.</summary>
    public RenderQuality Quality { get; init; } = RenderQuality.Balanced;
    /// <summary>Limits sized for a 4 GB GPU (GTX 1650 Super class).</summary>
    public int MaxLiveWindows { get; init; } = 4;
    public int MaxVideos { get; init; } = 4;
}

/// <summary>Atomic JSON persistence for <see cref="AppSettings"/>. A corrupt file yields defaults (and is kept as .corrupt).</summary>
public sealed class SettingsStore(string path)
{
    public string Path { get; } = path;

    public static string DefaultPath =>
        System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BubbyBeam", "settings.json");

    public AppSettings Load()
    {
        if (!File.Exists(Path)) return new AppSettings();
        try
        {
            return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(Path), ProfileStore.JsonOptions) ?? new AppSettings();
        }
        catch (JsonException)
        {
            File.Copy(Path, Path + ".corrupt", overwrite: true);
            return new AppSettings();
        }
    }

    public void Save(AppSettings s)
    {
        System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
        string tmp = Path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(s, ProfileStore.JsonOptions));
        File.Move(tmp, Path, overwrite: true);
    }
}
