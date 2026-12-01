using System.Text.Json;
using System.Text.Json.Nodes;
using BubbyBeam.Core.Mapping;
using BubbyBeam.Core.Masks;

namespace BubbyBeam.Core.Profiles;

public sealed class ProfileLoadException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// One JSON file per profile. Writes are atomic (temp file + File.Replace) and keep a .bak of the
/// previous version, which is used automatically if the main file is corrupt.
/// </summary>
public sealed class ProfileStore
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    private readonly ProfileMigrator _migrator;

    public ProfileStore(string directory, ProfileMigrator? migrator = null)
    {
        Directory = directory;
        _migrator = migrator ?? ProfileMigrator.Default;
        System.IO.Directory.CreateDirectory(directory);
    }

    public string Directory { get; }

    public static string DefaultDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BubbyBeam", "profiles");

    public string PathFor(string profileName) => Path.Combine(Directory, SafeFileName(profileName) + ".json");

    public IReadOnlyList<string> ListNames()
    {
        var names = new List<string>();
        foreach (var file in System.IO.Directory.EnumerateFiles(Directory, "*.json"))
        {
            try
            {
                var node = JsonNode.Parse(File.ReadAllText(file));
                var name = node?["name"]?.GetValue<string>();
                if (!string.IsNullOrWhiteSpace(name)) names.Add(name);
            }
            catch (Exception) { /* corrupt file: skipped from list; Load() reports it */ }
        }
        names.Sort(StringComparer.CurrentCultureIgnoreCase);
        return names;
    }

    public bool Exists(string profileName) => File.Exists(PathFor(profileName)) || File.Exists(PathFor(profileName) + ".bak");

    public void Save(Profile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var toWrite = profile with
        {
            SchemaVersion = Profile.CurrentSchemaVersion,
            ModifiedUtc = DateTimeOffset.UtcNow,
            Masks = profile.Masks.Select(m => m.Sanitized()).ToArray(),
            Wall = (profile.Wall ?? new BubbyBeam.Core.Studio.WallSettings()).Sanitized(),
            Surfaces = profile.Surfaces.Select(SurfaceGeometry.Sanitized).ToArray(),
        };
        string path = PathFor(profile.Name);
        string tmp = path + ".tmp";
        string json = JsonSerializer.Serialize(toWrite, JsonOptions);
        File.WriteAllText(tmp, json);
        if (File.Exists(path))
            File.Replace(tmp, path, path + ".bak", ignoreMetadataErrors: true);
        else
            File.Move(tmp, path);
    }

    /// <summary>Loads a profile, migrating older schemas. Falls back to the .bak copy if the main file is unreadable.</summary>
    public Profile Load(string profileName)
    {
        string path = PathFor(profileName);
        Exception? firstError = null;
        foreach (var candidate in new[] { path, path + ".bak" })
        {
            if (!File.Exists(candidate)) continue;
            try
            {
                return Parse(File.ReadAllText(candidate));
            }
            catch (ProfileLoadException ex) when (ex.Message.StartsWith("newer", StringComparison.Ordinal))
            {
                throw; // never fall back to an old backup over a file written by a newer app
            }
            catch (Exception ex)
            {
                firstError ??= ex;
            }
        }
        if (firstError != null)
            throw new ProfileLoadException($"Profile \"{profileName}\" could not be read.", firstError);
        throw new FileNotFoundException($"Profile \"{profileName}\" does not exist.", path);
    }

    public Profile Parse(string json)
    {
        var node = JsonNode.Parse(json) as JsonObject ?? throw new ProfileLoadException("Profile file is not a JSON object.");
        node = _migrator.Migrate(node);
        var profile = node.Deserialize<Profile>(JsonOptions) ?? throw new ProfileLoadException("Profile file is empty.");
        return profile with
        {
            Masks = (profile.Masks ?? Array.Empty<Mask>()).Select(m => m.Sanitized()).Where(MaskGeometry.IsValid).ToArray(),
            Groups = profile.Groups ?? Array.Empty<MaskGroup>(),
            Sources = (profile.Sources ?? Array.Empty<ContentSource>()).Select(x => x.Sanitized()).ToArray(),
            Surfaces = (profile.Surfaces ?? Array.Empty<Surface>()).Select(SurfaceGeometry.Sanitized).Where(SurfaceGeometry.IsValid).ToArray(),
            Calibration = profile.Calibration is { IsValid: true } cal ? cal : null,
            Layers = profile.Layers ?? new LayerToggles(),
            Wall = (profile.Wall ?? new BubbyBeam.Core.Studio.WallSettings()).Sanitized(),
        };
    }

    public void Delete(string profileName)
    {
        string path = PathFor(profileName);
        foreach (var p in new[] { path, path + ".bak", path + ".tmp" })
            if (File.Exists(p)) File.Delete(p);
    }

    public static string SafeFileName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) name = "profile";
        var invalid = Path.GetInvalidFileNameChars();
        var chars = name.Trim().Select(c => invalid.Contains(c) ? '_' : c).ToArray();
        var s = new string(chars).TrimEnd('.', ' ');
        if (s.Length > 80) s = s[..80];
        // Reserved device names (CON, NUL, COM1 ...) are not valid file names on Windows.
        string[] reserved = ["CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
            "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"];
        if (reserved.Contains(s, StringComparer.OrdinalIgnoreCase)) s = "_" + s;
        return s.Length == 0 ? "profile" : s;
    }
}

/// <summary>Upgrades profile JSON from older schema versions, one step at a time.</summary>
public sealed class ProfileMigrator
{
    private readonly Dictionary<int, Func<JsonObject, JsonObject>> _steps = new();

    public ProfileMigrator(int currentVersion = Profile.CurrentSchemaVersion) => CurrentVersion = currentVersion;

    public int CurrentVersion { get; }

    /// <summary>All released migration steps.</summary>
    public static ProfileMigrator Default { get; } = new ProfileMigrator()
        .AddStep(1, n =>
        {
            // v1 → v2: surfaces and content sources introduced. Existing masks are unchanged.
            n["sources"] ??= new JsonArray();
            n["surfaces"] ??= new JsonArray();
            return n;
        });

    /// <summary>Registers a step that converts version <paramref name="fromVersion"/> to fromVersion+1.</summary>
    public ProfileMigrator AddStep(int fromVersion, Func<JsonObject, JsonObject> step)
    {
        _steps[fromVersion] = step;
        return this;
    }

    public JsonObject Migrate(JsonObject node)
    {
        // Files without a version are treated as version 1 (the first released schema).
        int version = node["schemaVersion"]?.GetValue<int>() ?? 1;
        if (version > CurrentVersion)
            throw new ProfileLoadException($"newer schema {version}: this profile was saved by a newer BubbyBeam (supports up to {CurrentVersion}).");
        while (version < CurrentVersion)
        {
            if (!_steps.TryGetValue(version, out var step))
                throw new ProfileLoadException($"No migration from schema {version}.");
            node = step(node);
            version++;
            node["schemaVersion"] = version;
        }
        return node;
    }
}
