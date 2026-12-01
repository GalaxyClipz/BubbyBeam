using System.Windows.Threading;
using BubbyBeam.App.Native;
using BubbyBeam.App.Projection;
using BubbyBeam.App.Services;
using BubbyBeam.Core.Displays;
using BubbyBeam.Core.Geometry;
using BubbyBeam.Core.Masks;
using BubbyBeam.Core.Profiles;
using BubbyBeam.Core.Settings;

namespace BubbyBeam.App.Tests;

public class DisplayServiceTests
{
    [Fact]
    public void Enumerates_real_displays_consistently()
    {
        var ds = DisplayService.Enumerate();
        Assert.NotEmpty(ds);
        Assert.Single(ds, d => d.IsPrimary);
        Assert.All(ds, d => { Assert.True(d.Width > 0 && d.Height > 0); Assert.False(string.IsNullOrWhiteSpace(d.GdiName)); });
        Assert.Equal(ds.Count, ds.Select(d => d.GdiName).Distinct().Count());
        var primary = ds.First(d => d.IsPrimary);
        Assert.Equal(0, primary.X);
        Assert.Equal(0, primary.Y);
        Assert.Same(primary, ds[0]); // primary is listed first
    }

    [Fact]
    public void Friendly_name_and_device_path_are_reported()
    {
        // QueryDisplayConfig should resolve at least the device path on any WDDM driver.
        var ds = DisplayService.Enumerate();
        Assert.Contains(ds, d => !string.IsNullOrEmpty(d.DevicePath));
        Assert.All(ds, d => Assert.False(string.IsNullOrWhiteSpace(d.FriendlyName)));
    }
}

public class OverlayWindowTests
{
    private static DisplayInfo Primary => DisplayService.Enumerate().First(d => d.IsPrimary);

    private static Mask TopLeftBox => Mask.Rectangle(new Vec2(0.25, 0.25), new Vec2(0.3, 0.3), "box");

    [Fact]
    public void Overlay_covers_display_with_correct_styles_and_blocks_only_inside_masks()
    {
        Sta.Run(() =>
        {
            var d = Primary;
            var w = new OverlayWindow(d);
            w.SetMasks([TopLeftBox]);
            w.Show();
            Sta.Pump(400);
            try
            {
                long ex = Win32.GetExStyle(w.Handle);
                Assert.True((ex & Win32.WS_EX_LAYERED) != 0, "layered");
                Assert.True((ex & Win32.WS_EX_TOPMOST) != 0, "topmost");
                Assert.True((ex & Win32.WS_EX_TOOLWINDOW) != 0, "toolwindow (no Alt+Tab)");
                Assert.True((ex & Win32.WS_EX_NOACTIVATE) != 0, "noactivate");
                Assert.True((ex & Win32.WS_EX_TRANSPARENT) == 0, "should receive clicks on masks");

                Win32.GetWindowRect(w.Handle, out var r);
                Assert.Equal((d.X, d.Y, d.X + d.Width, d.Y + d.Height), (r.Left, r.Top, r.Right, r.Bottom));

                int insideX = d.X + (int)(d.Width * 0.25), insideY = d.Y + (int)(d.Height * 0.25);
                int outsideX = d.X + (int)(d.Width * 0.75), outsideY = d.Y + (int)(d.Height * 0.75);
                Assert.Equal(w.Handle, NativeTest.RootAt(insideX, insideY));      // mask pixel: overlay gets the click
                Assert.NotEqual(w.Handle, NativeTest.RootAt(outsideX, outsideY)); // transparent pixel: passes through

                w.SetBlockInput(false);
                Assert.True((Win32.GetExStyle(w.Handle) & Win32.WS_EX_TRANSPARENT) != 0);
                Assert.NotEqual(w.Handle, NativeTest.RootAt(insideX, insideY));

                w.SetBlockInput(true);
                w.SetBypass(true);
                Assert.True((Win32.GetExStyle(w.Handle) & Win32.WS_EX_TRANSPARENT) != 0, "bypass lets everything through");
                Assert.NotEqual(w.Handle, NativeTest.RootAt(insideX, insideY));
                w.SetBypass(false);
                Assert.True((Win32.GetExStyle(w.Handle) & Win32.WS_EX_TRANSPARENT) == 0);
            }
            finally
            {
                var h = w.Handle;
                w.Close();
                Sta.Pump(100);
                Assert.False(Win32.IsWindow(h), "overlay window must be destroyed on close");
            }
        });
    }

    [Fact]
    public void Hidden_masks_do_not_block()
    {
        Sta.Run(() =>
        {
            var d = Primary;
            var w = new OverlayWindow(d);
            w.SetMasks([TopLeftBox with { Visible = false }]);
            w.Show();
            Sta.Pump(300);
            Assert.NotEqual(w.Handle, NativeTest.RootAt(d.X + (int)(d.Width * 0.25), d.Y + (int)(d.Height * 0.25)));
            w.Close();
        });
    }

    [Fact]
    public void Idle_overlay_does_not_redraw()
    {
        Sta.Run(() =>
        {
            var w = new OverlayWindow(Primary);
            w.SetMasks([TopLeftBox]);
            w.Show();
            Sta.Pump(300);
            int before = w.RebuildCount;
            Sta.Pump(1000);
            Assert.Equal(before, w.RebuildCount);
            w.Close();
        });
    }

    [Fact]
    public void Repeated_overlay_create_close_does_not_leak_handles()
    {
        Sta.Run(() =>
        {
            var d = Primary;
            // Warm up (first window loads WPF resources).
            for (int i = 0; i < 5; i++) { var w0 = new OverlayWindow(d); w0.SetMasks([TopLeftBox]); w0.Show(); Sta.Pump(30); w0.Close(); }
            Sta.Pump(200);
            GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
            var start = NativeTest.Resources();
            for (int i = 0; i < 100; i++)
            {
                var w = new OverlayWindow(d);
                w.SetMasks([TopLeftBox with { Feather = 0.02 }]);
                w.Show();
                Sta.Pump(15);
                w.Close();
            }
            Sta.Pump(300);
            GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
            var end = NativeTest.Resources();
            // Small tolerance for lazily created caches; a real leak would be ~100+ per resource type.
            Assert.InRange((int)end.gdi - (int)start.gdi, -1000, 15);
            Assert.InRange((int)end.user - (int)start.user, -1000, 15);
            Assert.InRange(end.handles - start.handles, -1000, 40);
        });
    }
}

public class ProjectionControllerTests
{
    private static DisplayInfo Fake(string path, int x, bool primary = false) => new()
    {
        DevicePath = path, GdiName = @"\\.\DISPLAY" + path, FriendlyName = "Projector " + path,
        X = x, Y = 0, Width = 640, Height = 360, IsPrimary = primary, DpiScale = 1,
    };

    private sealed class Rig : IDisposable
    {
        public readonly TempDataDir Dir = new();
        public List<DisplayInfo> Displays;
        public readonly DisplayService Service;
        public readonly ProjectionController C;

        public Rig(List<DisplayInfo> displays)
        {
            Displays = displays;
            Service = new DisplayService(Dispatcher.CurrentDispatcher, () => Displays.ToList());
            C = new ProjectionController(Dispatcher.CurrentDispatcher, Service,
                new ProfileStore(Path.Combine(Dir.Path, "profiles")), new SettingsStore(Path.Combine(Dir.Path, "settings.json")));
        }

        public void Dispose()
        {
            C.Dispose();
            Service.Dispose();
            Dir.Dispose();
        }
    }

    [Fact]
    public void New_setup_prefers_secondary_display()
    {
        Sta.Run(() =>
        {
            using var r = new Rig([Fake("1", 0, primary: true), Fake("2", 640)]);
            Assert.Equal("2", r.C.TargetDisplay!.DevicePath);
        });
    }

    [Fact]
    public void Start_stop_projection_creates_and_destroys_overlay()
    {
        Sta.Run(() =>
        {
            using var r = new Rig([Fake("1", 0, primary: true)]);
            r.C.StartProjection();
            Assert.True(r.C.IsProjecting);
            var h = r.C.Overlay!.Handle;
            Assert.True(Win32.IsWindow(h));
            r.C.StopProjection();
            Sta.Pump(50);
            Assert.False(r.C.IsProjecting);
            Assert.Null(r.C.Overlay);
            Assert.False(Win32.IsWindow(h));
        });
    }

    [Fact]
    public void Projector_disconnect_and_reconnect_restores_overlay()
    {
        Sta.Run(() =>
        {
            var proj = Fake("P", 0, primary: true);
            using var r = new Rig([proj]);
            r.C.UpdateMasks(_ => [Mask.Rectangle(new Vec2(0.5, 0.5), new Vec2(0.2, 0.2))]);
            r.C.StartProjection();
            Assert.True(r.C.IsProjecting);

            r.Displays = [];
            r.Service.Refresh();
            Assert.False(r.C.IsProjecting);
            Assert.True(r.C.ProjectionRequested, "user intent is kept while unplugged");
            Assert.Contains("not connected", r.C.Warning);

            r.Displays = [proj with { GdiName = @"\\.\DISPLAY9" }]; // came back on a different Windows slot
            r.Service.Refresh();
            Assert.True(r.C.IsProjecting);
            Assert.Single(r.C.Profile.Masks);
            r.C.StopProjection();
        });
    }

    [Fact]
    public void Resolution_change_with_same_aspect_moves_overlay_without_warning()
    {
        Sta.Run(() =>
        {
            var proj = Fake("P", 0, primary: true);
            using var r = new Rig([proj]);
            r.C.StartProjection();
            r.Displays = [proj with { Width = 1280, Height = 720 }];
            r.Service.Refresh();
            Sta.Pump(100);
            Assert.False(r.C.GeometryWarning);
            Win32.GetWindowRect(r.C.Overlay!.Handle, out var rect);
            Assert.Equal(1280, rect.Right - rect.Left);
            r.C.StopProjection();
        });
    }

    [Fact]
    public void Aspect_change_raises_geometry_warning()
    {
        Sta.Run(() =>
        {
            var proj = Fake("P", 0, primary: true);
            using var r = new Rig([proj]);
            r.C.UpdateMasks(_ => [Mask.Rectangle(new Vec2(0.5, 0.5), new Vec2(0.2, 0.2))]);
            r.Displays = [proj with { Width = 800, Height = 600 }];
            r.Service.Refresh();
            Assert.True(r.C.GeometryWarning);
        });
    }

    [Fact]
    public void Undo_redo_and_autosave_persist_masks()
    {
        Sta.Run(() =>
        {
            using var r = new Rig([Fake("1", 0, primary: true)]);
            var a = Mask.Rectangle(new Vec2(0.5, 0.5), new Vec2(0.2, 0.2), "a");
            var b = Mask.Ellipse(new Vec2(0.2, 0.2), new Vec2(0.1, 0.1), "b");
            r.C.UpdateMasks(m => [.. m, a]);
            r.C.UpdateMasks(m => [.. m, b]);
            Assert.Equal(2, r.C.Profile.Masks.Count);
            r.C.Undo();
            Assert.Equal(["a"], r.C.Profile.Masks.Select(m => m.Name));
            r.C.Redo();
            Assert.Equal(2, r.C.Profile.Masks.Count);
            Sta.Pump(1200); // autosave debounce is 800 ms
            Assert.False(r.C.HasUnsavedChanges);
            var loaded = r.C.Profiles.Load(r.C.Profile.Name);
            Assert.Equal(2, loaded.Masks.Count);
        });
    }

    [Fact]
    public void Preview_edits_update_overlay_live_but_add_no_undo_steps()
    {
        Sta.Run(() =>
        {
            using var r = new Rig([Fake("1", 0, primary: true)]);
            r.C.StartProjection();
            int before = r.C.Overlay!.RebuildCount;
            for (int i = 0; i < 20; i++)
                r.C.PreviewMasks([Mask.Rectangle(new Vec2(0.1 + i * 0.01, 0.5), new Vec2(0.1, 0.1))]);
            Sta.Pump(100);
            Assert.False(r.C.CanUndo);
            // 20 preview calls inside one frame are coalesced into very few overlay rebuilds.
            Assert.InRange(r.C.Overlay!.RebuildCount - before, 1, 3);
            r.C.StopProjection();
        });
    }

    [Fact]
    public void Bypass_and_block_input_reach_overlay()
    {
        Sta.Run(() =>
        {
            using var r = new Rig([Fake("1", 0, primary: true)]);
            r.C.StartProjection();
            r.C.SetBypass(true);
            Assert.True(r.C.Overlay!.IsBypassed);
            Assert.False(r.C.Overlay.BlocksInput);
            r.C.SetBypass(false);
            r.C.UpdateSettings(r.C.Settings with { BlockMouseInMasks = false });
            Assert.False(r.C.Overlay.BlocksInput);
            r.C.StopProjection();
        });
    }

    [Fact]
    public void Profiles_new_rename_duplicate_delete()
    {
        Sta.Run(() =>
        {
            using var r = new Rig([Fake("1", 0, primary: true)]);
            r.C.UpdateMasks(_ => [Mask.Rectangle(new Vec2(0.5, 0.5), new Vec2(0.2, 0.2))]);
            r.C.SaveNow();
            string first = r.C.Profile.Name;
            r.C.RenameProfile("Living Room");
            Assert.False(r.C.Profiles.Exists(first));
            r.C.DuplicateProfile();
            Assert.Equal("Living Room copy", r.C.Profile.Name);
            Assert.Single(r.C.Profile.Masks);
            Assert.Throws<InvalidOperationException>(() => r.C.RenameProfile("Living Room"));
            r.C.NewProfile("Office");
            Assert.Empty(r.C.Profile.Masks);
            r.C.LoadProfile("Living Room");
            Assert.Single(r.C.Profile.Masks);
            r.C.DeleteProfile("Living Room");
            Assert.NotEqual("Living Room", r.C.Profile.Name);
            Assert.Equal(["Living Room copy", "Office"], r.C.Profiles.ListNames());
        });
    }

    [Fact]
    public void Corrupt_active_profile_does_not_crash_and_is_reported()
    {
        Sta.Run(() =>
        {
            using var dir = new TempDataDir();
            Directory.CreateDirectory(Path.Combine(dir.Path, "profiles"));
            File.WriteAllText(Path.Combine(dir.Path, "profiles", "Bad.json"), "{{{ nope");
            new SettingsStore(Path.Combine(dir.Path, "settings.json")).Save(new AppSettings { ActiveProfile = "Bad" });
            using var svc = new DisplayService(Dispatcher.CurrentDispatcher, () => [Fake("1", 0, true)]);
            using var c = new ProjectionController(Dispatcher.CurrentDispatcher, svc,
                new ProfileStore(Path.Combine(dir.Path, "profiles")), new SettingsStore(Path.Combine(dir.Path, "settings.json")));
            Assert.Contains("could not be opened", c.Warning);
            Assert.Equal("{{{ nope", File.ReadAllText(Path.Combine(dir.Path, "profiles", "Bad.json"))); // left untouched
        });
    }
}
