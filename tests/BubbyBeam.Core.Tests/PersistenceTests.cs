using System.Text.Json.Nodes;
using BubbyBeam.Core.Displays;
using BubbyBeam.Core.Editing;
using BubbyBeam.Core.Geometry;
using BubbyBeam.Core.Masks;
using BubbyBeam.Core.Profiles;
using BubbyBeam.Core.Settings;

namespace BubbyBeam.Core.Tests;

public sealed class TempDir : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "bubbybeam-tests", Guid.NewGuid().ToString("N"));
    public TempDir() => Directory.CreateDirectory(Path);
    public void Dispose() { try { Directory.Delete(Path, true); } catch (IOException) { } }
}

public class ProfileStoreTests : IDisposable
{
    private readonly TempDir _dir = new();
    private ProfileStore Store => new(_dir.Path);
    public void Dispose() => _dir.Dispose();

    private static Profile Sample(string name = "Living Room") => new()
    {
        Name = name,
        Display = new DisplayRef { DevicePath = "p", FriendlyName = "EPSON", GdiName = @"\\.\DISPLAY2", Width = 1920, Height = 1080 },
        Masks =
        [
            Mask.Rectangle(new(0.5, 0.8), new(0.6, 0.3), "Desk") with { Feather = 0.01, Locked = true },
            Mask.Ellipse(new(0.2, 0.2), new(0.1, 0.1), "Lamp") with { RotationDegrees = 15 },
            Mask.Polygon([new(0.7, 0.1), new(0.9, 0.1), new(0.8, 0.3)], "Shelf") with { Smoothing = 1 },
            Mask.Freehand([new(0.1, 0.5), new(0.2, 0.55), new(0.15, 0.65)], "Plant"),
        ],
        Mode = ProjectionMode.Hybrid,
    };

    [Fact]
    public void Save_then_load_round_trips()
    {
        var p = Sample();
        Store.Save(p);
        var l = Store.Load(p.Name);
        Assert.Equal(p.Name, l.Name);
        Assert.Equal(p.Display, l.Display);
        Assert.Equal(ProjectionMode.Hybrid, l.Mode);
        Assert.Equal(4, l.Masks.Count);
        for (int i = 0; i < 4; i++)
        {
            Assert.Equal(p.Masks[i].Id, l.Masks[i].Id);
            Assert.Equal(p.Masks[i].Kind, l.Masks[i].Kind);
            Assert.Equal(p.Masks[i].Name, l.Masks[i].Name);
            Assert.Equal(p.Masks[i].Center, l.Masks[i].Center);
            Assert.Equal(p.Masks[i].Points, l.Masks[i].Points);
            Assert.Equal(p.Masks[i].Locked, l.Masks[i].Locked);
            Assert.Equal(p.Masks[i].Feather, l.Masks[i].Feather);
        }
    }

    [Fact]
    public void Json_is_human_readable_with_string_enums_and_no_computed_fields()
    {
        Store.Save(Sample());
        string json = File.ReadAllText(Store.PathFor("Living Room"));
        Assert.Contains("\"Rectangle\"", json);
        Assert.Contains("\"Hybrid\"", json);
        Assert.DoesNotContain("lengthSquared", json);
        Assert.DoesNotContain("isParametric", json);
    }

    [Fact]
    public void Second_save_keeps_backup()
    {
        var p = Sample();
        Store.Save(p);
        Store.Save(p with { Masks = [] });
        Assert.True(File.Exists(Store.PathFor(p.Name) + ".bak"));
        Assert.Empty(Store.Load(p.Name).Masks);
    }

    [Fact]
    public void Corrupt_main_file_falls_back_to_backup()
    {
        var p = Sample();
        Store.Save(p);
        Store.Save(p);
        File.WriteAllText(Store.PathFor(p.Name), "{ this is not json");
        Assert.Equal(4, Store.Load(p.Name).Masks.Count);
    }

    [Fact]
    public void Corrupt_without_backup_throws_clear_error()
    {
        File.WriteAllText(Store.PathFor("Broken"), "garbage");
        var ex = Assert.Throws<ProfileLoadException>(() => Store.Load("Broken"));
        Assert.Contains("Broken", ex.Message);
    }

    [Fact]
    public void Missing_profile_throws_FileNotFound() =>
        Assert.Throws<FileNotFoundException>(() => Store.Load("nope"));

    [Fact]
    public void Newer_schema_is_refused_not_downgraded()
    {
        var p = Sample();
        Store.Save(p);
        Store.Save(p); // creates .bak with valid v1
        var node = JsonNode.Parse(File.ReadAllText(Store.PathFor(p.Name)))!;
        node["schemaVersion"] = 99;
        File.WriteAllText(Store.PathFor(p.Name), node.ToJsonString());
        var ex = Assert.Throws<ProfileLoadException>(() => Store.Load(p.Name));
        Assert.Contains("newer", ex.Message);
    }

    [Fact]
    public void Missing_version_is_treated_as_v1()
    {
        var json = """{ "name": "Old", "masks": [ { "kind": "Rectangle", "center": {"x":0.5,"y":0.5}, "size": {"x":0.2,"y":0.2} } ] }""";
        var p = Store.Parse(json);
        Assert.Single(p.Masks);
        Assert.Equal(Profile.CurrentSchemaVersion, p.SchemaVersion);
    }

    [Fact]
    public void Invalid_masks_are_dropped_on_load_and_values_clamped()
    {
        var json = """
        { "schemaVersion": 1, "name": "X", "masks": [
          { "kind": "Rectangle", "center": {"x":0.5,"y":0.5}, "size": {"x":0,"y":0.2} },
          { "kind": "Polygon", "points": [ {"x":0,"y":0}, {"x":1,"y":1} ] },
          { "kind": "Ellipse", "center": {"x":0.5,"y":0.5}, "size": {"x":0.1,"y":0.1}, "feather": 9 }
        ] }
        """;
        var p = Store.Parse(json);
        Assert.Single(p.Masks);
        Assert.Equal(Mask.MaxFeather, p.Masks[0].Feather);
    }

    [Fact]
    public void Migrator_runs_steps_in_order()
    {
        var mig = new ProfileMigrator(currentVersion: 3)
            .AddStep(1, n => { n["step1"] = true; return n; })
            .AddStep(2, n => { n["step2"] = n["step1"]!.GetValue<bool>(); return n; });
        var result = mig.Migrate(new JsonObject { ["schemaVersion"] = 1 });
        Assert.Equal(3, result["schemaVersion"]!.GetValue<int>());
        Assert.True(result["step2"]!.GetValue<bool>());
    }

    [Fact]
    public void Migrator_missing_step_throws() =>
        Assert.Throws<ProfileLoadException>(() => new ProfileMigrator(2).Migrate(new JsonObject { ["schemaVersion"] = 1 }));

    [Fact]
    public void ListNames_skips_corrupt_files()
    {
        Store.Save(Sample("A"));
        Store.Save(Sample("B"));
        File.WriteAllText(Path.Combine(_dir.Path, "junk.json"), "{{{");
        Assert.Equal(["A", "B"], Store.ListNames());
    }

    [Fact]
    public void Delete_removes_all_copies()
    {
        Store.Save(Sample());
        Store.Save(Sample());
        Store.Delete("Living Room");
        Assert.False(Store.Exists("Living Room"));
    }

    [Theory]
    [InlineData("a/b\\c:d", "a_b_c_d")]
    [InlineData("CON", "_CON")]
    [InlineData("   ", "profile")]
    [InlineData("trailing. ", "trailing")]
    public void SafeFileName_cases(string input, string expected) => Assert.Equal(expected, ProfileStore.SafeFileName(input));

    [Fact]
    public void Repeated_save_load_is_stable()
    {
        var p = Sample();
        for (int i = 0; i < 200; i++)
        {
            Store.Save(p);
            p = Store.Load(p.Name);
        }
        Assert.Equal(4, p.Masks.Count);
        Assert.Equal(2, Directory.GetFiles(_dir.Path).Length); // .json + .bak, no stray .tmp
    }
}

public class SettingsStoreTests : IDisposable
{
    private readonly TempDir _dir = new();
    public void Dispose() => _dir.Dispose();

    [Fact]
    public void Defaults_are_safe()
    {
        var s = new SettingsStore(Path.Combine(_dir.Path, "s.json")).Load();
        Assert.False(s.LaunchAtStartup);
        Assert.True(s.BlockMouseInMasks);
        Assert.Equal(UserMode.Beginner, s.Mode);
    }

    [Fact]
    public void Round_trip()
    {
        var store = new SettingsStore(Path.Combine(_dir.Path, "s.json"));
        store.Save(new AppSettings { Mode = UserMode.Advanced, ActiveProfile = "X" });
        var s = store.Load();
        Assert.Equal(UserMode.Advanced, s.Mode);
        Assert.Equal("X", s.ActiveProfile);
    }

    [Fact]
    public void Corrupt_settings_give_defaults_and_keep_copy()
    {
        var path = Path.Combine(_dir.Path, "s.json");
        File.WriteAllText(path, "{oops");
        var s = new SettingsStore(path).Load();
        Assert.Equal(UserMode.Beginner, s.Mode);
        Assert.True(File.Exists(path + ".corrupt"));
    }
}

public class UndoStackTests
{
    private sealed record S(int V);

    [Fact]
    public void Undo_redo_sequence()
    {
        var u = new UndoStack<S>();
        var cur = new S(0);
        u.Push(cur); cur = new S(1);
        u.Push(cur); cur = new S(2);
        cur = u.Undo(cur)!; Assert.Equal(1, cur.V);
        cur = u.Undo(cur)!; Assert.Equal(0, cur.V);
        Assert.Null(u.Undo(cur));
        cur = u.Redo(cur)!; Assert.Equal(1, cur.V);
        cur = u.Redo(cur)!; Assert.Equal(2, cur.V);
        Assert.Null(u.Redo(cur));
    }

    [Fact]
    public void New_push_clears_redo()
    {
        var u = new UndoStack<S>();
        u.Push(new S(0));
        u.Undo(new S(1));
        Assert.True(u.CanRedo);
        u.Push(new S(5));
        Assert.False(u.CanRedo);
    }

    [Fact]
    public void Capacity_bounds_memory()
    {
        var u = new UndoStack<S>(capacity: 10);
        for (int i = 0; i < 1000; i++) u.Push(new S(i));
        Assert.Equal(10, u.UndoCount);
        var cur = new S(1000);
        for (int i = 0; i < 10; i++) cur = u.Undo(cur)!;
        Assert.Equal(990, cur.V);
    }

    [Fact]
    public void Changed_event_fires()
    {
        var u = new UndoStack<S>();
        int n = 0;
        u.Changed += (_, _) => n++;
        u.Push(new S(0));
        u.Undo(new S(1));
        u.Redo(new S(0));
        u.Clear();
        Assert.Equal(4, n);
    }
}

public class ProfileTests
{
    [Fact]
    public void EffectiveMasks_respects_mask_and_group_visibility()
    {
        var g = new MaskGroup { Name = "Hidden", Visible = false };
        var p = new Profile
        {
            Groups = [g],
            Masks =
            [
                Mask.Rectangle(new(0.5, 0.5), new(0.1, 0.1), "a"),
                Mask.Rectangle(new(0.5, 0.5), new(0.1, 0.1), "b") with { Visible = false },
                Mask.Rectangle(new(0.5, 0.5), new(0.1, 0.1), "c") with { GroupId = g.Id },
            ],
        };
        Assert.Equal(["a"], p.EffectiveMasks().Select(m => m.Name));
    }
}
