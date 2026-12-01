using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Windows.Threading;
using BubbyBeam.App.Rendering;
using BubbyBeam.App.Services;
using BubbyBeam.Core.Geometry;
using BubbyBeam.Core.Mapping;
using BubbyBeam.Core.Models;
using BubbyBeam.Core.Studio;

namespace BubbyBeam.App.Projection;

/// <summary>Effects, 3D models, neon, live tracing preview and "solid" pictures the mouse can bump.</summary>
public sealed partial class ProjectionController
{
    [StructLayout(LayoutKind.Sequential)] internal struct PT { public int X, Y; }
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out PT p);
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);

    // ------------------------------------------------------------------ effects & models

    public static ContentSource CreateEffectSource(EffectKind kind) => new()
    {
        Name = EffectCatalog.Info(kind).Name,
        Kind = SourceKind.Effect,
        PixelWidth = 1280, PixelHeight = 720,
        Effect = EffectCatalog.Default(kind),
    };

    /// <summary>Adds a generative effect in the middle of the projector (Desktop Mapping) — move/resize it like a picture.</summary>
    public Surface AddEffect(EffectKind kind) => AddSource(CreateEffectSource(kind));

    /// <summary>Adds a generative effect in a frame at a free spot on the wall (Wall Illusion Studio).</summary>
    public Surface AddFramedEffect(EffectKind kind, FrameStyle style) => AddFramed(CreateEffectSource(kind), FrameSpec.ForStyle(style));

    /// <summary>Makes an effect fill the whole projector (behind everything else).</summary>
    public Surface AddFullScreenEffect(EffectKind kind)
    {
        var (w, h) = DisplaySize;
        var src = CreateEffectSource(kind) with { PixelWidth = (int)w, PixelHeight = (int)h };
        var surface = new Surface { Name = src.Name, SourceId = src.Id, Corners = [new(0, 0), new(1, 0), new(1, 1), new(0, 1)] };
        CommitSurfaces(Profile, [surface, .. Profile.Surfaces], [.. Profile.Sources, src]);
        return surface;
    }

    /// <summary>Copies a 3D model into the media folder (checked by loading it once) and returns its source.</summary>
    public ContentSource CreateModelSource(string path)
    {
        if (!ModelLoader.IsSupported(path)) throw new NotSupportedException("BubbyBeam can show .obj, .stl and .glb 3D models.");
        var mesh = ModelLoader.Load(path);        // fails early with a clear message for broken files
        Directory.CreateDirectory(_mediaFolder);
        string hash;
        using (var fs = File.OpenRead(path)) hash = Convert.ToHexString(SHA256.HashData(fs))[..24];
        string dest = Path.Combine(_mediaFolder, hash + Path.GetExtension(path).ToLowerInvariant());
        if (!File.Exists(dest)) File.Copy(path, dest);
        Log.Info($"3D model added: {Path.GetFileName(path)} ({mesh.TriangleCount:N0} triangles).");
        return new ContentSource
        {
            Name = Path.GetFileNameWithoutExtension(path), Kind = SourceKind.Model, FilePath = dest, OriginalPath = path,
            PixelWidth = ModelSource.Size, PixelHeight = ModelSource.Size, Model = new ModelSpec(),
        };
    }

    public Surface AddModel(string path) => AddSource(CreateModelSource(path));

    /// <summary>Removes a picture/clock/shelf/effect and its content (if nothing else uses it). One undo step.</summary>
    public void RemoveSurface(Guid surfaceId)
    {
        var s = Profile.Surfaces.FirstOrDefault(x => x.Id == surfaceId);
        if (s == null) return;
        _hanging.Remove(surfaceId);
        var surfaces = Profile.Surfaces.Where(x => x.Id != surfaceId).ToList();
        var sources = s.SourceId is Guid sid && surfaces.All(x => x.SourceId != sid)
            ? Profile.Sources.Where(x => x.Id != sid).ToList() : Profile.Sources;
        CommitSurfaces(Profile, surfaces, sources);
    }

    /// <summary>True when something shown needs the music levels.</summary>
    private bool NeedsMusic()
    {
        if (Profile.NeonMasks().Any(m => m.Neon!.Effect == NeonEffect.Music)) return true;
        var used = Profile.Surfaces.Where(s => s.Visible && s.SourceId != null).Select(s => s.SourceId!.Value).ToHashSet();
        return Profile.Sources.Any(src => used.Contains(src.Id) && src.Kind == SourceKind.Effect && src.Effect is { } e
                                          && (EffectCatalog.Info(e.Kind).NeedsMusic || e.MusicReact > 0));
    }

    // ------------------------------------------------------------------ live tracing on the projector

    /// <summary>Shows what the user is tracing in the editor (and a crosshair at the pointer) on the real projector.</summary>
    public void SetDraft(IReadOnlyList<Vec2>? points, Vec2? cursor) => _overlay?.SetDraft(IsBypassed ? null : points, IsBypassed ? null : cursor);

    // ------------------------------------------------------------------ solid pictures

    private DispatcherTimer? _cursorTimer;
    private PT _lastCursor;
    private bool _lastInside;
    private readonly Stopwatch _cursorClock = Stopwatch.StartNew();
    private double _lastCursorS;
    private readonly Dictionary<Guid, double> _lastBump = new();

    /// <summary>Pictures hit by the mouse (tests, diagnostics).</summary>
    public int Bumps { get; private set; }

    private void UpdateCursorWatch()
    {
        bool want = IsProjecting && !IsBypassed && TargetDisplay != null && Scene.Decorations
                    && Profile.Surfaces.Any(s => s.Visible && s.Frame != null && FrameGeometry.CanFrame(s));
        if (want && _cursorTimer == null)
        {
            _cursorTimer = new DispatcherTimer(DispatcherPriority.Input, _dispatcher) { Interval = TimeSpan.FromMilliseconds(15) };
            _cursorTimer.Tick += (_, _) => CursorTick();
            GetCursorPos(out _lastCursor);
            _lastCursorS = _cursorClock.Elapsed.TotalSeconds;
            _cursorTimer.Start();
        }
        else if (!want && _cursorTimer != null) { _cursorTimer.Stop(); _cursorTimer = null; }
    }

    private void CursorTick()
    {
        if (!GetCursorPos(out var c) || TargetDisplay is not { } d) return;
        double now = _cursorClock.Elapsed.TotalSeconds, dt = Math.Max(1e-3, now - _lastCursorS);
        var prev = _lastCursor;
        _lastCursor = c; _lastCursorS = now;
        if (c.X == prev.X && c.Y == prev.Y) return;
        ProcessCursor(new Vec2(prev.X, prev.Y), new Vec2(c.X, c.Y), dt, d.X, d.Y, d.Width, d.Height,
            mouseDown: (GetAsyncKeyState(0x01) & 0x8000) != 0 || (GetAsyncKeyState(0x02) & 0x8000) != 0);
    }

    /// <summary>
    /// One mouse move in physical screen pixels. If the pointer runs into a framed picture it gets a push (it swings on
    /// its nail); with <see cref="Core.Settings.AppSettings.SolidDecorations"/> the pointer is stopped at the frame
    /// like at a real object (except while a mouse button is held, so window drags are never trapped).
    /// Returns true when the pointer was held back. Internal for tests.
    /// </summary>
    internal bool ProcessCursor(Vec2 prev, Vec2 cur, double dt, int dx, int dy, int dw, int dh, bool mouseDown, bool moveCursor = true)
    {
        var n = new Vec2((cur.X - dx) / dw, (cur.Y - dy) / dh);
        if (n.X < 0 || n.Y < 0 || n.X > 1 || n.Y > 1) { _lastInside = false; return false; }
        var (w, h) = DisplaySize;
        Surface? hit = null;
        for (int i = Profile.Surfaces.Count - 1; i >= 0; i--)
        {
            var s = Profile.Surfaces[i];
            if (!s.Visible || s.Frame == null || !FrameGeometry.CanFrame(s)) continue;
            if (PolygonMath.Contains(FrameGeometry.OuterCorners(s, w, h), n))
            {
                // A live app you can use is not solid and does not swing (you are clicking in it).
                if (!(Settings.ControlAppsInFrames && IsControllable(s))) hit = s;
                break;
            }
        }
        bool wasInside = _lastInside;
        _lastInside = hit != null;
        if (hit == null) return false;

        double now = _cursorClock.Elapsed.TotalSeconds;
        // Pushing against a solid frame keeps re-hitting it every tick: wait a bit longer between pushes then, so the
        // swing builds smoothly instead of being kicked again and again.
        double gap = Settings.SolidDecorations && !mouseDown ? 0.35 : 0.18;
        if (!_lastBump.TryGetValue(hit.Id, out var last) || now - last > gap)
        {
            var outer = Rect2.FromPoints(FrameGeometry.OuterCorners(hit, w, h));
            var nail = new Vec2(outer.Center.X, outer.Y - FrameGeometry.NailDrop(hit.Frame) * outer.Height);
            double mpp = WallWidthMetres / dw;                                         // metres per pixel
            var r = new Vec2((n.X - nail.X) * dw * mpp, (n.Y - nail.Y) * dh * mpp);
            var v = new Vec2((cur.X - prev.X) / dt * mpp, (cur.Y - prev.Y) / dt * mpp);
            double spin = CursorPush.Spin(r, v);
            if (hit.Frame!.Style == FrameStyle.Shelf) spin = 0;                     // shelves are screwed to the wall
            if (Math.Abs(spin) > 0.05)
            {
                _lastBump[hit.Id] = now;
                Bump(hit.Id, spin);
                Bumps++;
            }
        }
        // Solid: stop at the edge when coming from outside (never trap a pointer that starts inside or drags).
        if (Settings.SolidDecorations && !wasInside && !mouseDown)
        {
            // Stop right at the edge (not back where the pointer was): feels like touching a real object, no jump back.
            var poly = FrameGeometry.OuterCorners(hit, w, h);
            var stop = prev;
            for (int k = 1; k <= 24; k++)
            {
                var q = new Vec2(prev.X + (cur.X - prev.X) * k / 24.0, prev.Y + (cur.Y - prev.Y) * k / 24.0);
                if (PolygonMath.Contains(poly, new Vec2((q.X - dx) / dw, (q.Y - dy) / dh))) break;
                stop = q;
            }
            int sx = (int)Math.Round(stop.X), sy = (int)Math.Round(stop.Y);
            if (moveCursor) SetCursorPos(sx, sy);
            _lastCursor = new PT { X = sx, Y = sy };
            _lastInside = false;
            return true;
        }
        return false;
    }

    /// <summary>Adds a spin to a picture, continuing any swing it already has.</summary>
    public void Bump(Guid surfaceId, double spin)
    {
        double angle = 0, vel = 0;
        if (_hanging.TryGetValue(surfaceId, out var a))
        {
            double t = a.Clock.Elapsed.TotalSeconds;
            var smp = a.Samples;
            int k = 0;
            while (k < smp.Count - 1 && smp[k + 1].Time <= t) k++;
            if (k < smp.Count - 1)
            {
                double span = Math.Max(1e-6, smp[k + 1].Time - smp[k].Time);
                angle = smp[k].Angle + (smp[k + 1].Angle - smp[k].Angle) * ((t - smp[k].Time) / span);
                vel = (smp[k + 1].Angle - smp[k].Angle) / span;
            }
        }
        // A picture already swinging fast takes less from a new push in the same direction (no wild over-spin when
        // bumped again and again); a push against the swing still slows it down fully.
        if (Math.Sign(spin) == Math.Sign(vel)) spin *= Math.Max(0, 1 - Math.Abs(vel) / CursorPush.MaxSpin);
        Hang(surfaceId, angle, Math.Clamp(vel + spin, -CursorPush.MaxSpin, CursorPush.MaxSpin));
    }
}
