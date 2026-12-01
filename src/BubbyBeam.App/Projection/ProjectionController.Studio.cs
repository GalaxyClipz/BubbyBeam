using System.Diagnostics;
using System.Windows.Threading;
using BubbyBeam.App.Rendering;
using BubbyBeam.Core.Geometry;
using BubbyBeam.Core.Mapping;
using BubbyBeam.Core.Masks;
using BubbyBeam.Core.Profiles;
using BubbyBeam.Core.Studio;

namespace BubbyBeam.App.Projection;

/// <summary>Wall Illusion Studio: wall, frames, decorations, free-spot placement and hanging animation.</summary>
public sealed partial class ProjectionController
{
    /// <summary>Roughly how wide the projected wall is, for physics (only affects how fast pictures swing).</summary>
    public const double WallWidthMetres = 2.5;

    private DispatcherTimer? _hangTimer;
    private readonly Dictionary<Guid, (IReadOnlyList<HangSample> Samples, Vec2[] Corners, Vec2 Nail, Stopwatch Clock)> _hanging = new();

    /// <summary>What the GPU window should draw under the pictures for the current mode.</summary>
    public WallScene Scene => Profile.Mode switch
    {
        ProjectionMode.WallIllusion => new WallScene(Profile.Wall, true, 1, Profile.Layers.Lighting, Profile.Layers.Decorations),
        ProjectionMode.Hybrid => new WallScene(Profile.Wall, Profile.Layers.WallMaterial, Profile.Wall.HybridOpacity, Profile.Layers.Lighting, Profile.Layers.Decorations),
        _ => new WallScene(Profile.Wall, false, 0, Profile.Layers.Lighting, true),
    };

    /// <summary>Number of pictures currently swinging (tests, UI).</summary>
    public int HangingCount => _hanging.Count;

    // ------------------------------------------------------------------ wall

    /// <summary>Live update while dragging a slider; nothing recorded.</summary>
    public void PreviewWall(WallSettings wall)
    {
        Profile = Profile with { Wall = wall.Sanitized() };
        SyncSurfaceWindow();
        ProfileChanged?.Invoke(this, EventArgs.Empty);
    }

    public void CommitWall(Profile before, WallSettings wall)
    {
        PushUndo(before);
        Profile = Profile with { Wall = wall.Sanitized() };
        MarkDirty();
        SyncSurfaceWindow();
        ProfileChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SetLayers(LayerToggles layers)
    {
        if (Profile.Layers == layers) return;
        PushUndo(Profile);
        Profile = Profile with { Layers = layers };
        MarkDirty();
        SyncSurfaceWindow();
        RaiseAll();
    }

    // ------------------------------------------------------------------ frames & decorations

    public void SetFrame(Guid surfaceId, FrameSpec? frame) =>
        CommitSurfaces(Profile, Profile.Surfaces.Select(s => s.Id == surfaceId ? s with { Frame = frame?.Sanitized() } : s).ToList());

    /// <summary>Areas a new picture must keep clear of: cut-outs, objects found by calibration, other pictures.</summary>
    public IReadOnlyList<IReadOnlyList<Vec2>> BlockedAreas(Guid? except = null)
    {
        var (w, h) = DisplaySize;
        var list = new List<IReadOnlyList<Vec2>>();
        foreach (var m in Profile.CutoutMasks())
            list.Add(MaskGeometry.ToPixelPolygon(m, w, h).Select(p => new Vec2(p.X / w, p.Y / h)).ToArray());
        foreach (var o in Profile.Calibration?.Obstacles ?? [])
            list.Add(o.Points);
        foreach (var s in Profile.Surfaces.Where(s => s.Visible && s.Id != except))
            list.Add(FrameGeometry.OuterCorners(s, w, h));
        return list;
    }

    /// <summary>Picture rectangle (inside the frame) at a free spot for a picture of this aspect with this frame; null if the wall is full.</summary>
    public Rect2? FindFreeSpot(double pictureAspect, FrameSpec? frame, Guid? except = null, double maxWidth = 0.32)
    {
        var (w, h) = DisplaySize;
        double b = frame?.Sanitized().Border ?? 0;
        double s = Math.Min(pictureAspect, 1);                         // shorter side when the picture is (aspect × 1)
        double outerAspect = (pictureAspect + 2 * b * s) / (1 + 2 * b * s);
        var spot = WallPlacement.FindSpot(outerAspect, w / h, BlockedAreas(except), maxWidth);
        return spot is { } r ? WallPlacement.Inset(r, b, w / h) : null;
    }

    /// <summary>Adds a picture (or GIF/video) in a frame at a free spot, then lets it swing onto its nail.</summary>
    public Surface AddFramed(ContentSource src, FrameSpec frame, double maxWidth = 0.32)
    {
        var spot = FindFreeSpot(src.Aspect, frame, null, maxWidth);
        var (w, h) = DisplaySize;
        if (spot == null)
        {
            Warning = "No free spot found on the wall — placed in the middle. Move it in Desktop Mapping › Content.";
            double pw = 0.2, ph = pw * (w / h) / src.Aspect;
            spot = new Rect2(0.5 - pw / 2, 0.45 - ph / 2, pw, ph);
        }
        // Real walls mix both: some pictures show their hanging wire, some hide it.
        bool wire = frame.Style is not (FrameStyle.None or FrameStyle.Shelf or FrameStyle.Canvas) && src.Kind != SourceKind.Clock && Random.Shared.Next(2) == 0;
        var surface = new Surface { Name = src.Name, SourceId = src.Id, Corners = WallPlacement.Corners(spot.Value), Frame = frame.Sanitized() with { Wire = wire } };
        CommitSurfaces(Profile, [.. Profile.Surfaces, surface], [.. Profile.Sources, src]);
        Hang(surface.Id, startAngle: 0.18);
        return surface;
    }

    public Surface AddFramedPicture(string path, FrameStyle style) => AddFramed(CreateMediaSource(path), FrameSpec.ForStyle(style));

    public Surface AddClock()
    {
        var src = new ContentSource { Name = "Clock", Kind = SourceKind.Clock, PixelWidth = ClockSource.Size, PixelHeight = ClockSource.Size };
        return AddFramed(src, FrameSpec.ForStyle(FrameStyle.None) with { Depth = 0.4 }, maxWidth: 0.14);
    }

    public Surface AddShelf()
    {
        var (w, h) = DisplaySize;
        var frame = FrameSpec.ForStyle(FrameStyle.Shelf);
        var spot = WallPlacement.FindSpot(14, w / h, BlockedAreas(), maxWidth: 0.34, minWidth: 0.12, eyeLevel: 0.62)
                   ?? new Rect2(0.33, 0.62, 0.34, 0.34 * (w / h) / 14);
        var surface = new Surface { Name = "Shelf", Corners = WallPlacement.Corners(spot), Frame = frame };
        CommitSurfaces(Profile, [.. Profile.Surfaces, surface]);
        return surface;
    }

    /// <summary>Moves an existing picture to a free spot (keeping its size if it fits) and hangs it again.</summary>
    public bool MoveToFreeSpot(Guid surfaceId)
    {
        var s = Profile.Surfaces.FirstOrDefault(x => x.Id == surfaceId);
        if (s == null || !FrameGeometry.CanFrame(s)) return false;
        var (w, h) = DisplaySize;
        var (pw, ph) = FrameGeometry.PixelSize(s, w, h);
        var spot = FindFreeSpot(pw / ph, s.Frame, s.Id, maxWidth: Math.Max(0.08, Rect2.FromPoints(FrameGeometry.OuterCorners(s, w, h)).Width));
        if (spot == null) return false;
        CommitSurfaces(Profile, Profile.Surfaces.Select(x => x.Id == surfaceId ? x with { Corners = WallPlacement.Corners(spot.Value), Mesh = null } : x).ToList());
        Hang(surfaceId, 0.12);
        return true;
    }

    // ------------------------------------------------------------------ hanging animation

    /// <summary>Swings a picture on its nail and lets it settle (physics precomputed with Aether.Physics2D).
    /// Only the projector picture moves; the saved corners stay exactly where they were.</summary>
    public void Hang(Guid surfaceId, double startAngle, double startSpin = 0)
    {
        var s = Profile.Surfaces.FirstOrDefault(x => x.Id == surfaceId);
        if (s == null || s.Corners.Count != 4 || s.Mesh != null) return;
        var (w, h) = DisplaySize;
        var outer = Rect2.FromPoints(FrameGeometry.OuterCorners(s, w, h));
        double metresPerUnitX = WallWidthMetres, metresPerUnitY = WallWidthMetres * h / w;
        double drop = FrameGeometry.NailDrop(s.Frame);
        var nail = new Vec2(outer.Center.X, outer.Y - drop * outer.Height);
        var samples = HangingSimulation.Simulate(outer.Width * metresPerUnitX, outer.Height * metresPerUnitY, drop * outer.Height * metresPerUnitY + 0.01, startAngle, startSpin);
        var baseCorners = _hanging.TryGetValue(surfaceId, out var running) ? running.Corners : s.Corners.ToArray();
        _hanging[surfaceId] = (samples, baseCorners, nail, Stopwatch.StartNew());
        if (_hangTimer == null)
        {
            _hangTimer = new DispatcherTimer(DispatcherPriority.Render, _dispatcher) { Interval = TimeSpan.FromMilliseconds(16) };
            _hangTimer.Tick += (_, _) => HangTick();
        }
        _hangTimer.Start();
    }

    /// <summary>Gives a picture a small push.</summary>
    public void Nudge(Guid surfaceId) => Hang(surfaceId, 0, startSpin: 1.1);

    private void HangTick()
    {
        var (w, h) = DisplaySize;
        var done = new List<Guid>();
        var surfaces = Profile.Surfaces.ToList();
        bool changed = false;
        foreach (var (id, a) in _hanging)
        {
            int idx = surfaces.FindIndex(x => x.Id == id);
            if (idx < 0) { done.Add(id); continue; }
            double t = a.Clock.Elapsed.TotalSeconds;
            var smp = a.Samples;
            int k = 0;
            while (k < smp.Count - 1 && smp[k + 1].Time <= t) k++;
            double angle = k >= smp.Count - 1 ? 0 : smp[k].Angle + (smp[k + 1].Angle - smp[k].Angle) * ((t - smp[k].Time) / Math.Max(1e-6, smp[k + 1].Time - smp[k].Time));
            bool end = k >= smp.Count - 1;
            surfaces[idx] = surfaces[idx] with { Corners = end ? a.Corners : HangingSimulation.Rotate(a.Corners, a.Nail, angle, w / h) };
            changed = true;
            if (end) done.Add(id);
        }
        foreach (var id in done) _hanging.Remove(id);
        if (changed)
        {
            Profile = Profile with { Surfaces = surfaces };
            SyncSurfaceWindow();
            ProfileChanged?.Invoke(this, EventArgs.Empty);
        }
        if (_hanging.Count == 0) _hangTimer?.Stop();
    }

    /// <summary>The same setup with every swinging picture put back straight (what undo should remember).</summary>
    private Profile Straight(Profile p) => _hanging.Count == 0 ? p
        : p with { Surfaces = p.Surfaces.Select(s => _hanging.TryGetValue(s.Id, out var a) ? s with { Corners = a.Corners } : s).ToList() };

    private void PushUndo(Profile p) => _undo.Push(Straight(p));

    /// <summary>Stops all swinging and puts pictures back exactly straight (before saving, undo, profile switch).</summary>
    private void FinishHanging()
    {
        if (_hanging.Count == 0) return;
        var map = _hanging.ToDictionary(k => k.Key, v => v.Value.Corners);
        _hanging.Clear();
        _hangTimer?.Stop();
        Profile = Profile with { Surfaces = Profile.Surfaces.Select(s => map.TryGetValue(s.Id, out var c) ? s with { Corners = c } : s).ToList() };
    }
}
