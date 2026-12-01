using System.Diagnostics;
using System.Windows.Threading;
using BubbyBeam.App.Projection;
using BubbyBeam.App.Services;
using BubbyBeam.Core.Displays;
using BubbyBeam.Core.Geometry;
using BubbyBeam.Core.Mapping;
using BubbyBeam.Core.Masks;
using BubbyBeam.Core.Profiles;
using BubbyBeam.Core.Settings;
using BubbyBeam.Core.Studio;

namespace BubbyBeam.App.Tests;

/// <summary>Studio behaviour through the real controller (GPU window included) on the primary display.</summary>
public class StudioControllerTests
{
    private static DisplayInfo Primary => DisplayService.Enumerate().First(d => d.IsPrimary);

    private sealed class Rig : IDisposable
    {
        public readonly TempDataDir Dir = new();
        public readonly DisplayService Service;
        public readonly ProjectionController C;
        public Rig()
        {
            Service = new DisplayService(Dispatcher.CurrentDispatcher, () => [Primary]);
            C = new ProjectionController(Dispatcher.CurrentDispatcher, Service, new ProfileStore(Path.Combine(Dir.Path, "profiles")), new SettingsStore(Path.Combine(Dir.Path, "settings.json")));
        }
        public void Dispose() { C.Dispose(); Service.Dispose(); Dir.Dispose(); }
    }

    private static bool PumpUntil(Func<bool> cond, int ms = 8000)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < ms) { if (cond()) return true; Sta.Pump(30); }
        return cond();
    }

    private static ContentSource Pattern => new() { Name = "pattern", Kind = SourceKind.TestPattern, Pattern = TestPatternKind.Corners, PixelWidth = 800, PixelHeight = 600 };

    [Fact]
    public void Wall_illusion_shows_the_wall_even_without_pictures_and_desktop_mode_does_not()
    {
        Sta.Run(() =>
        {
            using var r = new Rig();
            r.C.StartProjection();
            Assert.Null(r.C.SurfaceWindow);                                   // Desktop Mapping, nothing to draw
            r.C.SetMode(ProjectionMode.WallIllusion);
            Assert.NotNull(r.C.SurfaceWindow);
            Assert.True(r.C.Scene.DrawWall);
            Assert.True(PumpUntil(() => r.C.SurfaceWindow!.WallRenders >= 1, 10000), "wall drawn (shader may compile in the background first)");
            r.C.SetMode(ProjectionMode.Hybrid);
            Assert.False(r.C.Scene.DrawWall && r.C.Scene.WallOpacity >= 1);
            r.C.SetLayers(r.C.Profile.Layers with { WallMaterial = false });
            Assert.Null(r.C.SurfaceWindow);                                   // hybrid without wall layer and no pictures
            r.C.SetMode(ProjectionMode.DesktopMapping);
            Assert.Null(r.C.SurfaceWindow);
        });
    }

    [Fact]
    public void Framed_picture_goes_to_a_free_spot_away_from_cutouts_and_swings_then_hangs_straight()
    {
        Sta.Run(() =>
        {
            using var r = new Rig();
            r.C.UpdateMasks(_ => [Mask.Rectangle(new Vec2(0.5, 0.45), new Vec2(0.5, 0.4), "TV")]);
            r.C.StartProjection();
            var s = r.C.AddFramed(Pattern, FrameSpec.ForStyle(FrameStyle.Wood));
            var placed = r.C.Profile.Surfaces.Single(x => x.Id == s.Id);
            var (w, h) = r.C.DisplaySize;
            var outer = Rect2.FromPoints(FrameGeometry.OuterCorners(placed, w, h));
            Assert.False(outer.Intersects(new Rect2(0.25, 0.25, 0.5, 0.4)), $"frame {outer} overlaps the cut-out");
            Assert.Equal(1, r.C.HangingCount);
            // Mid-swing the projector shows it tilted …
            Assert.True(PumpUntil(() => !r.C.Profile.Surfaces.Single(x => x.Id == s.Id).Corners.SequenceEqual(s.Corners), 2000), "should swing");
            // … and it ends exactly where it was placed.
            Assert.True(PumpUntil(() => r.C.HangingCount == 0, 9000), "should settle");
            Assert.Equal(s.Corners, r.C.Profile.Surfaces.Single(x => x.Id == s.Id).Corners);
            Assert.NotNull(r.C.SurfaceWindow);
        });
    }

    [Fact]
    public void Saving_or_undoing_mid_swing_keeps_the_picture_straight()
    {
        Sta.Run(() =>
        {
            using var r = new Rig();
            var s = r.C.AddFramed(Pattern, FrameSpec.ForStyle(FrameStyle.Gold));
            Sta.Pump(250);
            r.C.SaveNow();
            Assert.Equal(1, r.C.HangingCount);                               // saving does not stop the swing …
            var saved = r.C.Profiles.Load(r.C.Profile.Name).Surfaces.Single(x => x.Id == s.Id);
            Assert.Equal(s.Corners, saved.Corners);                          // … but the file has it straight

            r.C.Nudge(s.Id);
            Sta.Pump(200);
            r.C.CommitWall(r.C.Profile, r.C.Profile.Wall with { Color = "#112233" });   // undo snapshot taken mid-swing
            r.C.Undo();
            Assert.Equal(s.Corners, r.C.Profile.Surfaces.Single(x => x.Id == s.Id).Corners);
            Assert.Equal(new WallSettings().Color, r.C.Profile.Wall.Color);
        });
    }

    [Fact]
    public void Clock_and_shelf_and_full_wall()
    {
        Sta.Run(() =>
        {
            using var r = new Rig();
            r.C.SetMode(ProjectionMode.WallIllusion);
            r.C.StartProjection();
            var clock = r.C.AddClock();
            var shelf = r.C.AddShelf();
            Assert.Equal(SourceKind.Clock, r.C.Profile.SourceFor(clock)!.Kind);
            Assert.Equal(FrameStyle.Shelf, r.C.Profile.Surfaces.Single(x => x.Id == shelf.Id).Frame!.Style);
            Assert.True(PumpUntil(() => r.C.SurfaceWindow?.IsTicking == true, 3000), "clock ticks");
            int frames = r.C.Live(clock.SourceId!.Value)!.FramesShown;
            Assert.True(PumpUntil(() => r.C.Live(clock.SourceId!.Value)!.FramesShown > frames, 2500), "clock redraws every second");

            // Fill the wall: eventually no free spot → still added, in the middle, with a clear warning.
            for (int i = 0; i < 25 && r.C.Warning == null; i++) r.C.AddFramed(Pattern, FrameSpec.ForStyle(FrameStyle.Black));
            Assert.Contains("No free spot", r.C.Warning);
        });
    }

    [Fact]
    public void Free_spot_moves_an_overlapping_picture_and_frames_can_be_changed_or_removed()
    {
        Sta.Run(() =>
        {
            using var r = new Rig();
            var a = r.C.AddFramed(Pattern, FrameSpec.ForStyle(FrameStyle.Wood));
            var b = r.C.AddFramed(Pattern, FrameSpec.ForStyle(FrameStyle.Wood));
            r.C.UpdateSurfaces(list => list.Select(x => x.Id == b.Id ? x with { Corners = a.Corners } : x).ToList());  // put b on top of a
            Assert.True(r.C.MoveToFreeSpot(b.Id));
            var (w, h) = r.C.DisplaySize;
            var ra = Rect2.FromPoints(FrameGeometry.OuterCorners(r.C.Profile.Surfaces.Single(x => x.Id == a.Id), w, h));
            var rb = Rect2.FromPoints(FrameGeometry.OuterCorners(r.C.Profile.Surfaces.Single(x => x.Id == b.Id), w, h));
            Assert.False(ra.Intersects(rb));
            r.C.SetFrame(a.Id, FrameSpec.ForStyle(FrameStyle.Metal));
            Assert.Equal(FrameStyle.Metal, r.C.Profile.Surfaces.Single(x => x.Id == a.Id).Frame!.Style);
            r.C.SetFrame(a.Id, null);
            Assert.Null(r.C.Profile.Surfaces.Single(x => x.Id == a.Id).Frame);
            r.C.Undo();
            Assert.Equal(FrameStyle.Metal, r.C.Profile.Surfaces.Single(x => x.Id == a.Id).Frame!.Style);
        });
    }
}
