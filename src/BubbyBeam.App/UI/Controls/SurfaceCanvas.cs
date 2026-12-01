using System.Globalization;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BubbyBeam.App.Rendering;
using BubbyBeam.Core.Displays;
using BubbyBeam.Core.Geometry;
using BubbyBeam.Core.Mapping;
using BubbyBeam.Core.Masks;

namespace BubbyBeam.App.UI.Controls;

public enum CornerMode { Resize, Perspective }

/// <summary>
/// Editor for content surfaces over a preview of the projector. Shows each surface's content warped exactly like
/// the GPU output (textured triangles), plus handles: corners (resize or free perspective), mesh points,
/// shape points, rotation knob. Body drag moves; snapping shows guide lines.
/// </summary>
public sealed class SurfaceCanvas : FrameworkElement
{
    private enum Drag { None, Move, Corner, Rotate, MeshPoint, ShapePoint }

    private const double Pad = 14, HandleR = 8;
    private static readonly Brush Bg = Freeze(new SolidColorBrush(Color.FromRgb(5, 8, 16)));
    private static readonly Brush Screen = Freeze(new SolidColorBrush(Color.FromRgb(12, 20, 36)));
    private static readonly Brush Accent = Freeze(new SolidColorBrush(Color.FromRgb(0x3F, 0xD8, 0xFF)));
    private static readonly Brush Warn = Freeze(new SolidColorBrush(Color.FromRgb(0xFF, 0xC1, 0x5C)));
    private static readonly Brush Muted = Freeze(new SolidColorBrush(Color.FromRgb(0x9D, 0xB3, 0xCC)));
    private static readonly Brush Placeholder = Freeze(new SolidColorBrush(Color.FromArgb(0xC0, 0x14, 0x20, 0x36)));
    private static readonly Brush MaskFill = Freeze(new SolidColorBrush(Color.FromArgb(0xC0, 0, 0, 0)));
    private static readonly Pen ScreenPen = Freeze(new Pen(new SolidColorBrush(Color.FromRgb(0x1F, 0x35, 0x52)), 1));
    private static readonly Pen OutlinePen = Freeze(new Pen(new SolidColorBrush(Color.FromArgb(0xB0, 0x3F, 0xD8, 0xFF)), 1.5));
    private static readonly Pen SelectedPen = Freeze(new Pen(Accent, 2.5));
    private static readonly Pen MeshPen = Freeze(new Pen(new SolidColorBrush(Color.FromArgb(0x90, 0xFF, 0xFF, 0xFF)), 1));
    private static readonly Pen GuidePen = Freeze(new Pen(Warn, 1) { DashStyle = DashStyles.Dash });
    private static readonly Pen HandlePen = Freeze(new Pen(Brushes.Black, 1.5));
    private static readonly Typeface Face = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    private IReadOnlyList<Surface> _surfaces = Array.Empty<Surface>();
    private IReadOnlyList<ContentSource> _sources = Array.Empty<ContentSource>();
    private IReadOnlyList<Mask> _masks = Array.Empty<Mask>();
    private readonly Dictionary<Guid, BitmapSource?> _thumbs = new();
    private double _w = 1920, _h = 1080;
    private BitmapSource? _preview;

    private Drag _drag;
    private IReadOnlyList<Surface> _before = Array.Empty<Surface>();
    private Surface? _start;
    private Vec2 _startN;
    private int _index;
    private bool _changed;
    private Snapping.Result? _guide;

    public SurfaceCanvas()
    {
        Focusable = true;
        FocusVisualStyle = null;
        ClipToBounds = true;
    }

    public Guid? SelectedId { get; private set; }
    public CornerMode CornerMode { get; set; } = CornerMode.Resize;
    public bool AdvancedMode { get; set; }
    public bool IsDragging => _drag != Drag.None;

    public event Action<IReadOnlyList<Surface>>? LiveEdit;
    public event Action<IReadOnlyList<Surface>, IReadOnlyList<Surface>>? Committed;
    public event Action<Guid?>? SelectionChanged;
    public event Action<string>? HintChanged;

    private static T Freeze<T>(T f) where T : Freezable { f.Freeze(); return f; }

    // ---------------------------------------------------------------- inputs

    public void SetDisplaySize(double w, double h) { if (w > 0 && h > 0) { _w = w; _h = h; InvalidateVisual(); } }

    public void SetContent(IReadOnlyList<Surface> surfaces, IReadOnlyList<ContentSource> sources, IReadOnlyList<Mask> masks)
    {
        if (_drag != Drag.None) return;
        _surfaces = surfaces;
        _sources = sources;
        _masks = masks;
        foreach (var gone in _thumbs.Keys.Where(k => sources.All(s => s.Id != k)).ToList()) _thumbs.Remove(gone);
        if (SelectedId is Guid id && surfaces.All(s => s.Id != id)) Select(null);
        InvalidateVisual();
    }

    public void SetPreview(BitmapSource? bmp) { _preview = bmp; InvalidateVisual(); }

    /// <summary>Drops cached thumbnails of live windows so the next draw takes a fresh snapshot.</summary>
    public void RefreshLiveThumbnails()
    {
        foreach (var id in _sources.Where(s => s.Kind == SourceKind.Window).Select(s => s.Id)) _thumbs.Remove(id);
        InvalidateVisual();
    }

    public void Select(Guid? id)
    {
        if (SelectedId == id) return;
        SelectedId = id;
        SelectionChanged?.Invoke(id);
        InvalidateVisual();
    }

    private Surface? Selected => SelectedId is Guid id ? _surfaces.FirstOrDefault(s => s.Id == id) : null;

    // ---------------------------------------------------------------- mapping

    private readonly ZoomPan _zp = new();
    private static readonly Pen FramePen = Freeze(new Pen(new SolidColorBrush(Color.FromArgb(0xD0, 0xE8, 0xC0, 0x6A)), 1.5) { DashStyle = DashStyles.Dash });

    private PreviewMapping Map => _zp.Apply(PreviewMapping.Fit(_w, _h, Math.Max(1, ActualWidth - 2 * Pad), Math.Max(1, ActualHeight - 2 * Pad)));

    /// <summary>Current zoom (1 = whole projector visible).</summary>
    public double Zoom => _zp.Zoom;

    /// <summary>Topmost framed surface whose frame (not only the picture) contains the point.</summary>
    private Surface? HitFrame(Vec2 n)
    {
        for (int i = _surfaces.Count - 1; i >= 0; i--)
        {
            var s = _surfaces[i];
            if (!s.Visible || s.Frame == null || !BubbyBeam.Core.Studio.FrameGeometry.CanFrame(s)) continue;
            if (PolygonMath.Contains(BubbyBeam.Core.Studio.FrameGeometry.OuterCorners(s, _w, _h), n)) return s;
        }
        return null;
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        var p = e.GetPosition(this);
        _zp.Wheel(new Point(p.X - Pad, p.Y - Pad), e.Delta);
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.ChangedButton != MouseButton.Middle) return;
        _zp.BeginPan(e.GetPosition(this));
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        base.OnMouseUp(e);
        if (_zp.IsPanning && e.ChangedButton == MouseButton.Middle) { _zp.EndPan(); ReleaseMouseCapture(); e.Handled = true; }
    }
    private Point V(Vec2 n) { var p = Map.ToPreview(n); return new Point(p.X + Pad, p.Y + Pad); }
    private Vec2 N(Point p) => Map.ToNormalized(new Vec2(p.X - Pad, p.Y - Pad));
    private static bool Near(Point a, Point b, double r = HandleR + 3) => (a - b).LengthSquared <= r * r;

    private Point RotateKnob(Surface s)
    {
        var top = SurfaceGeometry.Map(s, new Vec2(0.5, 0));
        var c = SurfaceGeometry.Center(s);
        var dir = (top - c);
        double len = Math.Max(dir.Length, 1e-9);
        var v = V(top);
        var vc = V(c);
        var d = new Vector(v.X - vc.X, v.Y - vc.Y);
        if (d.Length < 1e-6) d = new Vector(0, -1);
        d.Normalize();
        _ = len;
        return v + d * 28;
    }

    private IEnumerable<(int Index, Point P)> Corners(Surface s) => s.Corners.Select((c, i) => (i, V(c)));

    private bool ShowShapePoints(Surface s) => AdvancedMode && s.Shape is SurfaceShape.Freeform or SurfaceShape.Triangle && s.Mesh == null;

    // ---------------------------------------------------------------- mouse

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Focus();
        var p = e.GetPosition(this);
        if (ZoomPan.WantsPan(e)) { _zp.BeginPan(p); CaptureMouse(); e.Handled = true; return; }
        var n = N(p);
        _before = _surfaces;
        _startN = n;
        _changed = false;
        _guide = null;

        var sel = Selected;
        if (sel != null && !sel.Locked)
        {
            if (Near(p, RotateKnob(sel))) { Start(Drag.Rotate, sel); return; }
            if (sel.Mesh is { } mesh)
            {
                for (int i = 0; i < mesh.Points.Count; i++)
                    if (Near(p, V(mesh.Points[i]))) { _index = i; Start(Drag.MeshPoint, sel); return; }
            }
            else
            {
                if (ShowShapePoints(sel))
                {
                    var pts = sel.ShapePoints.Count >= 3 ? sel.ShapePoints : SurfaceGeometry.ShapeUv(sel);
                    for (int i = 0; i < pts.Count; i++)
                    {
                        if (!Near(p, V(SurfaceGeometry.Map(sel, pts[i])))) continue;
                        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Alt) && pts.Count > 3)
                        {
                            var list = pts.ToList(); list.RemoveAt(i);
                            CommitOne(sel with { ShapePoints = list });
                            return;
                        }
                        _index = i;
                        Start(Drag.ShapePoint, sel with { ShapePoints = pts });
                        return;
                    }
                    if (e.ClickCount == 2 && SurfaceGeometry.Inverse(sel, n) is { } uvNew)
                    {
                        var list = pts.ToList();
                        int at = NearestEdge(pts, uvNew);
                        list.Insert(at + 1, uvNew);
                        CommitOne(sel with { ShapePoints = list });
                        return;
                    }
                }
                foreach (var (i, cp) in Corners(sel))
                    if (Near(p, cp)) { _index = i; Start(Drag.Corner, sel); return; }
            }
        }

        var hit = SurfaceGeometry.HitTest(_surfaces, n) ?? HitFrame(n);
        Select(hit?.Id);
        if (hit != null && !hit.Locked) Start(Drag.Move, hit);
        e.Handled = true;
    }

    private static int NearestEdge(IReadOnlyList<Vec2> pts, Vec2 uv)
    {
        int best = 0; double bd = double.MaxValue;
        for (int i = 0; i < pts.Count; i++)
        {
            double d = PolygonMath.DistanceToSegment(uv, pts[i], pts[(i + 1) % pts.Count]);
            if (d < bd) { bd = d; best = i; }
        }
        return best;
    }

    private void Start(Drag d, Surface s)
    {
        _drag = d;
        _start = s;
        CaptureMouse();
    }

    private IEnumerable<Vec2> SnapTargets(Guid exclude) =>
        _surfaces.Where(s => s.Id != exclude && s.Visible).SelectMany(s => s.Corners.Append(SurfaceGeometry.Center(s)));

    private (double X, double Y) SnapThreshold => (Map.Content.Width > 0 ? 8 / Map.Content.Width : 0, Map.Content.Height > 0 ? 8 / Map.Content.Height : 0);

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var p = e.GetPosition(this);
        if (_zp.IsPanning) { _zp.MovePan(p); InvalidateVisual(); return; }
        var n = N(p);
        if (_drag == Drag.None || _start == null) { UpdateCursor(p, n); return; }
        bool snap = !Keyboard.Modifiers.HasFlag(ModifierKeys.Alt); // Alt = no snapping
        var (tx, ty) = SnapThreshold;
        Surface s = _start;
        _guide = null;
        switch (_drag)
        {
            case Drag.Move:
            {
                var moved = SurfaceGeometry.Translate(_start, n - _startN);
                if (snap)
                {
                    // Snap the centre or any corner (whichever is closest to a target).
                    var candidates = moved.Corners.Append(SurfaceGeometry.Center(moved));
                    foreach (var c in candidates)
                    {
                        var r = Snapping.Snap(c, tx, ty, SnapTargets(_start.Id));
                        if (r.GuideX != null || r.GuideY != null)
                        {
                            moved = SurfaceGeometry.Translate(moved, r.Point - c);
                            _guide = r;
                            break;
                        }
                    }
                }
                s = moved;
                break;
            }
            case Drag.Corner:
            {
                var target = n;
                if (snap) { var r = Snapping.Snap(n, tx, ty, SnapTargets(_start.Id)); target = r.Point; if (r.GuideX != null || r.GuideY != null) _guide = r; }
                bool perspective = CornerMode == CornerMode.Perspective ^ Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
                if (perspective) s = SurfaceGeometry.MoveCorner(_start, _index, target);
                else
                {
                    // Uniform resize about the centre: keeps the shape (and any perspective) intact.
                    var c = SurfaceGeometry.Center(_start);
                    double d0 = Vec2.Distance(_start.Corners[_index].Scale(_w, _h), c.Scale(_w, _h));
                    double d1 = Vec2.Distance(target.Scale(_w, _h), c.Scale(_w, _h));
                    if (d0 > 1) s = SurfaceGeometry.Scale(_start, Math.Max(0.02, d1 / d0), _w, _h);
                }
                break;
            }
            case Drag.Rotate:
            {
                var c = SurfaceGeometry.Center(_start).Scale(_w, _h);
                var a0 = _startN.Scale(_w, _h) - c; var a1 = n.Scale(_w, _h) - c;
                double deg = (Math.Atan2(a1.Y, a1.X) - Math.Atan2(a0.Y, a0.X)) * 180 / Math.PI;
                if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) deg = Math.Round(deg / 15) * 15;
                s = SurfaceGeometry.Rotate(_start, deg, _w, _h);
                break;
            }
            case Drag.MeshPoint:
            {
                var target = snap ? Snapping.Snap(n, tx, ty).Point : n;
                s = SurfaceGeometry.MoveMeshPoint(_start, _index, target);
                break;
            }
            case Drag.ShapePoint:
            {
                // Pointer → UV through the inverse warp so the shape point stays on the content.
                var uv = SurfaceGeometry.Inverse(_start with { Shape = SurfaceShape.Quad }, n) ?? ClampToUv(_start, n);
                var pts = _start.ShapePoints.ToArray();
                pts[_index] = new Vec2(Math.Clamp(uv.X, 0, 1), Math.Clamp(uv.Y, 0, 1));
                s = _start with { ShapePoints = pts };
                break;
            }
        }
        _changed = true;
        _surfaces = _before.Select(x => x.Id == s.Id ? s : x).ToList();
        LiveEdit?.Invoke(_surfaces);
        InvalidateVisual();
    }

    private static Vec2 ClampToUv(Surface s, Vec2 n)
    {
        try { var uv = SurfaceGeometry.CornerPin(s).Inverse().Map(n); return new Vec2(Math.Clamp(uv.X, 0, 1), Math.Clamp(uv.Y, 0, 1)); }
        catch (InvalidOperationException) { return new Vec2(0.5, 0.5); }
    }

    /// <summary>Raised after a drag of a framed picture ends (to let it swing on its nail).</summary>
    public event Action<Guid, double>? Dropped;

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (_zp.IsPanning) { _zp.EndPan(); ReleaseMouseCapture(); return; }
        if (_drag == Drag.Move && _changed && _start is { Frame: not null } moved)
        {
            // Swing a little in the direction it was moved, like a picture lifted and hung again.
            var after = _surfaces.FirstOrDefault(x => x.Id == moved.Id);
            double dx = after != null ? SurfaceGeometry.Center(after).X - SurfaceGeometry.Center(moved).X : 0;
            Dispatcher.BeginInvoke(() => Dropped?.Invoke(moved.Id, Math.Clamp(-dx * 3, -0.25, 0.25)));
        }
        var was = _drag;
        _drag = Drag.None;
        ReleaseMouseCapture();
        if (was != Drag.None && _changed) Committed?.Invoke(_before, _surfaces);
        _changed = false;
        _guide = null;
        _start = null;
        InvalidateVisual();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        _zp.EndPan();
        if (_drag != Drag.None)
        {
            _drag = Drag.None;
            if (_changed) Committed?.Invoke(_before, _surfaces);
            _changed = false;
            _guide = null;
            InvalidateVisual();
        }
    }

    private void UpdateCursor(Point p, Vec2 n)
    {
        var sel = Selected;
        if (sel != null && !sel.Locked && (Near(p, RotateKnob(sel)) ||
            (sel.Mesh is { } m ? m.Points.Any(x => Near(p, V(x))) : sel.Corners.Any(c => Near(p, V(c))))))
        { Cursor = Cursors.Hand; return; }
        var hit = SurfaceGeometry.HitTest(_surfaces, n);
        Cursor = hit == null ? Cursors.Arrow : hit.Locked ? Cursors.No : Cursors.SizeAll;
    }

    // ---------------------------------------------------------------- keyboard + commands

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        var sel = Selected;
        bool shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        switch (e.Key)
        {
            case Key.Escape: Select(null); e.Handled = true; break;
            case Key.D0 or Key.NumPad0 or Key.Home: _zp.Reset(); InvalidateVisual(); e.Handled = true; break;
            case Key.Delete: DeleteSelected(); e.Handled = true; break;
            case Key.D when Keyboard.Modifiers.HasFlag(ModifierKeys.Control): DuplicateSelected(); e.Handled = true; break;
            case Key.PageUp: MoveLayer(+1); e.Handled = true; break;
            case Key.PageDown: MoveLayer(-1); e.Handled = true; break;
            case Key.Left or Key.Right or Key.Up or Key.Down when sel != null && !sel.Locked:
            {
                double step = shift ? 10 : 1;
                var d = e.Key switch
                {
                    Key.Left => new Vec2(-step / _w, 0), Key.Right => new Vec2(step / _w, 0),
                    Key.Up => new Vec2(0, -step / _h), _ => new Vec2(0, step / _h),
                };
                _before = _surfaces;
                CommitOne(SurfaceGeometry.Translate(sel, d));
                e.Handled = true;
                break;
            }
        }
    }

    private void CommitOne(Surface updated)
    {
        var before = _surfaces;
        _surfaces = _surfaces.Select(x => x.Id == updated.Id ? updated : x).ToList();
        Committed?.Invoke(before, _surfaces);
        InvalidateVisual();
    }

    public void DeleteSelected()
    {
        if (Selected is not { } s) return;
        if (s.Locked) { HintChanged?.Invoke("This content is locked. Unlock it first."); return; }
        var before = _surfaces;
        _surfaces = _surfaces.Where(x => x.Id != s.Id).ToList();
        Select(null);
        Committed?.Invoke(before, _surfaces);
    }

    public void DuplicateSelected()
    {
        if (Selected is not { } s) return;
        var before = _surfaces;
        var copy = SurfaceGeometry.Duplicate(s);
        _surfaces = [.. _surfaces, copy];
        Committed?.Invoke(before, _surfaces);
        Select(copy.Id);
    }

    /// <summary>+1 = bring forward, -1 = send backward.</summary>
    public void MoveLayer(int delta)
    {
        if (Selected is not { } s) return;
        var list = _surfaces.ToList();
        int i = list.FindIndex(x => x.Id == s.Id), j = Math.Clamp(i + delta, 0, list.Count - 1);
        if (i == j) return;
        var before = _surfaces;
        list.RemoveAt(i); list.Insert(j, s);
        _surfaces = list;
        Committed?.Invoke(before, _surfaces);
        InvalidateVisual();
    }

    // ---------------------------------------------------------------- rendering

    private BitmapSource? Thumb(ContentSource src)
    {
        if (_thumbs.TryGetValue(src.Id, out var t)) return t;
        try
        {
            BitmapSource? special = src.Kind switch
            {
                SourceKind.Video => src.FilePath != null ? MediaInfo.VideoThumbnail(src.FilePath) : null,
                SourceKind.Window => src.Window != null && WindowMatcher.Find(src.Window, WindowList.Capturable()) is { } c ? MediaInfo.WindowSnapshot(new IntPtr(c.Handle)) : null,
                _ => null,
            };
            if (src.Kind is SourceKind.Video or SourceKind.Window) { _thumbs[src.Id] = special; return special; }
            var px = src.Kind is SourceKind.Image or SourceKind.Gif
                ? SourcePixels.LoadImage(src.FilePath!)
                : SourcePixels.TestPattern(src.Pattern, 640, (int)Math.Round(640 / src.Aspect));
            var bmp = BitmapSource.Create(px.Width, px.Height, 96, 96, PixelFormats.Pbgra32, null, px.Bgra, px.Stride);
            if (bmp.PixelWidth > 512) bmp = new TransformedBitmap(bmp, new ScaleTransform(512.0 / bmp.PixelWidth, 512.0 / bmp.PixelWidth));
            bmp.Freeze();
            t = bmp;
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or NotSupportedException or InvalidOperationException or ArgumentException)
        {
            t = null;
        }
        _thumbs[src.Id] = t;
        return t;
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Bg, null, new Rect(0, 0, ActualWidth, ActualHeight));
        var c = Map.Content;
        var screen = new Rect(c.X + Pad, c.Y + Pad, c.Width, c.Height);
        if (screen.Width < 2 || screen.Height < 2) return;
        if (_preview != null) dc.DrawImage(_preview, screen); else dc.DrawRectangle(Screen, null, screen);
        dc.DrawRectangle(null, ScreenPen, screen);
        dc.PushClip(new RectangleGeometry(screen));

        foreach (var s in _surfaces)
        {
            if (!SurfaceGeometry.IsValid(s)) continue;
            var outline = SurfaceGeometry.OutputOutline(s).Select(V).ToList();
            var outlineGeo = Poly(outline);
            var src = _sources.FirstOrDefault(x => x.Id == s.SourceId);
            if (s.Visible && src != null && Thumb(src) is { } img) DrawWarped(dc, s, img, outlineGeo);
            else if (s.Visible && src != null)
            {
                // No still picture available (e.g. a closed app): placeholder so the surface is still visible.
                dc.DrawGeometry(Placeholder, null, outlineGeo);
                var kind = new FormattedText(src.Kind == SourceKind.Window ? "Live window" : src.Kind.ToString(), CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Face, 14, Muted,
                    VisualTreeHelper.GetDpi(this).PixelsPerDip);
                var cb = outlineGeo.Bounds;
                dc.DrawText(kind, new Point(cb.X + (cb.Width - kind.Width) / 2, cb.Y + (cb.Height - kind.Height) / 2));
            }
            if (s.Visible && s.Frame != null && BubbyBeam.Core.Studio.FrameGeometry.CanFrame(s))
            {
                var outer = BubbyBeam.Core.Studio.FrameGeometry.OuterCorners(s, _w, _h).Select(V).ToList();
                dc.DrawGeometry(null, FramePen, Poly(outer));
            }
            bool selected = s.Id == SelectedId;
            dc.DrawGeometry(null, selected ? SelectedPen : s.Visible ? OutlinePen : new Pen(Muted, 1) { DashStyle = DashStyles.Dash }, outlineGeo);
            var label = new FormattedText(s.Name + (s.Locked ? "  (locked)" : ""), CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Face, 12,
                selected ? Accent : Muted, VisualTreeHelper.GetDpi(this).PixelsPerDip);
            var b = outlineGeo.Bounds;
            dc.DrawRectangle(MaskFill, null, new Rect(b.X + 4, b.Y + 4, label.Width + 8, label.Height + 2));
            dc.DrawText(label, new Point(b.X + 8, b.Y + 5));
        }

        // Cut-outs always sit on top of content: show them that way.
        foreach (var m in _masks.Where(m => m.Visible))
        {
            var pts = MaskGeometry.ToPixelPolygon(m, _w, _h).Select(p => V(p.Scale(1 / _w, 1 / _h))).ToList();
            if (pts.Count >= 3) dc.DrawGeometry(MaskFill, null, Poly(pts));
        }

        if (Selected is { } sel && !sel.Locked) DrawHandles(dc, sel);
        if (_guide is { } g)
        {
            if (g.GuideX is double gx) dc.DrawLine(GuidePen, V(new Vec2(gx, 0)), V(new Vec2(gx, 1)));
            if (g.GuideY is double gy) dc.DrawLine(GuidePen, V(new Vec2(0, gy)), V(new Vec2(1, gy)));
        }
        dc.Pop();
        _zp.DrawBadge(dc, ActualWidth, this);
    }

    /// <summary>Draws the content as textured triangles (affine per small triangle ≈ exact perspective).</summary>
    private void DrawWarped(DrawingContext dc, Surface s, BitmapSource img, Geometry clip)
    {
        var mesh = SurfaceGeometry.Tessellate(s, 10);
        var crop = s.Crop.Sanitized();
        dc.PushClip(clip);
        dc.PushOpacity(s.Opacity);
        double iw = img.PixelWidth, ih = img.PixelHeight;
        for (int t = 0; t < mesh.Indices.Length; t += 3)
        {
            int a = mesh.Indices[t], b = mesh.Indices[t + 1], cc = mesh.Indices[t + 2];
            Point pa = V(mesh.Positions[a]), pb = V(mesh.Positions[b]), pc = V(mesh.Positions[cc]);
            Vec2 ua = crop.Apply(mesh.Uvs[a]).Scale(iw, ih), ub = crop.Apply(mesh.Uvs[b]).Scale(iw, ih), uc = crop.Apply(mesh.Uvs[cc]).Scale(iw, ih);
            if (!TryAffine(ua, ub, uc, pa, pb, pc, out var m)) continue;
            // Expand the clip triangle a hair to hide hairline seams between neighbouring triangles.
            var centre = new Point((pa.X + pb.X + pc.X) / 3, (pa.Y + pb.Y + pc.Y) / 3);
            Point Grow(Point p) { var d = p - centre; return d.Length < 1e-6 ? p : p + d / d.Length * 1.1; }
            dc.PushClip(Poly([Grow(pa), Grow(pb), Grow(pc)]));
            dc.PushTransform(new MatrixTransform(m));
            dc.DrawImage(img, new Rect(0, 0, iw, ih));
            dc.Pop();
            dc.Pop();
        }
        dc.Pop();
        dc.Pop();
    }

    /// <summary>Affine matrix taking triangle (u0,u1,u2) in image pixels to (p0,p1,p2) on screen.</summary>
    private static bool TryAffine(Vec2 u0, Vec2 u1, Vec2 u2, Point p0, Point p1, Point p2, out Matrix m)
    {
        double det = (u1.X - u0.X) * (u2.Y - u0.Y) - (u2.X - u0.X) * (u1.Y - u0.Y);
        m = Matrix.Identity;
        if (Math.Abs(det) < 1e-9) return false;
        double a = ((p1.X - p0.X) * (u2.Y - u0.Y) - (p2.X - p0.X) * (u1.Y - u0.Y)) / det;
        double c = ((p2.X - p0.X) * (u1.X - u0.X) - (p1.X - p0.X) * (u2.X - u0.X)) / det;
        double b = ((p1.Y - p0.Y) * (u2.Y - u0.Y) - (p2.Y - p0.Y) * (u1.Y - u0.Y)) / det;
        double d = ((p2.Y - p0.Y) * (u1.X - u0.X) - (p1.Y - p0.Y) * (u2.X - u0.X)) / det;
        double ox = p0.X - a * u0.X - c * u0.Y, oy = p0.Y - b * u0.X - d * u0.Y;
        m = new Matrix(a, b, c, d, ox, oy);
        return true;
    }

    private void DrawHandles(DrawingContext dc, Surface s)
    {
        var knob = RotateKnob(s);
        dc.DrawLine(SelectedPen, V(SurfaceGeometry.Map(s, new Vec2(0.5, 0))), knob);
        dc.DrawEllipse(Accent, HandlePen, knob, HandleR, HandleR);
        if (s.Mesh is { } m)
        {
            for (int r = 0; r <= m.Rows; r++)
                for (int col = 0; col < m.Cols; col++) dc.DrawLine(MeshPen, V(m.Points[m.Index(col, r)]), V(m.Points[m.Index(col + 1, r)]));
            for (int col = 0; col <= m.Cols; col++)
                for (int r = 0; r < m.Rows; r++) dc.DrawLine(MeshPen, V(m.Points[m.Index(col, r)]), V(m.Points[m.Index(col, r + 1)]));
            foreach (var p in m.Points) dc.DrawEllipse(Brushes.White, HandlePen, V(p), 5.5, 5.5);
            return;
        }
        foreach (var (_, p) in Corners(s))
            dc.DrawRectangle(CornerMode == CornerMode.Perspective ? Warn : Accent, HandlePen, new Rect(p.X - HandleR + 1, p.Y - HandleR + 1, 2 * HandleR - 2, 2 * HandleR - 2));
        if (ShowShapePoints(s))
        {
            var pts = s.ShapePoints.Count >= 3 ? s.ShapePoints : SurfaceGeometry.ShapeUv(s);
            foreach (var uv in pts) dc.DrawEllipse(Warn, HandlePen, V(SurfaceGeometry.Map(s, uv)), 5, 5);
        }
    }

    private static Geometry Poly(IReadOnlyList<Point> pts)
    {
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(pts[0], true, true);
            ctx.PolyLineTo(pts.Skip(1).ToList(), true, true);
        }
        g.Freeze();
        return g;
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    private sealed class Peer(SurfaceCanvas owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Custom;
        protected override string GetClassNameCore() => nameof(SurfaceCanvas);
        protected override bool IsControlElementCore() => true;
        protected override bool IsKeyboardFocusableCore() => true;
        protected override string GetHelpTextCore() =>
            $"Content editor with {owner._surfaces.Count} items. Drag to move; corners resize or set perspective; the round knob rotates.";
    }
}
