using System.Globalization;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BubbyBeam.Core.Displays;
using BubbyBeam.Core.Geometry;
using BubbyBeam.Core.Masks;

namespace BubbyBeam.App.UI.Controls;

public enum EditorTool { Select, Rectangle, Ellipse, Polygon, Freehand }

/// <summary>
/// Interactive editor for cut-outs, drawn over a scaled preview of the projector screen.
/// Works in normalized display coordinates; pixel-space math (rotation, resizing) uses the real display size
/// so shapes keep their proportions. Raises <see cref="LiveEdit"/> while dragging (overlay follows live) and
/// <see cref="Committed"/> once per finished gesture (one undo step).
/// </summary>
public sealed class MaskCanvas : FrameworkElement
{
    private enum DragKind { None, Create, Move, Corner, Rotate, Vertex, ScaleBox, Freehand }

    private const double HandleRadius = 8;
    private const double Pad = 14;

    private static readonly Brush BgBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x05, 0x08, 0x10)));
    private static readonly Brush ScreenBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x0C, 0x14, 0x24)));
    private static readonly Brush MaskFill = Freeze(new SolidColorBrush(Color.FromArgb(0xD8, 0, 0, 0)));
    private static readonly Brush AccentBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x3F, 0xD8, 0xFF)));
    private static readonly Brush AccentGlass = Freeze(new SolidColorBrush(Color.FromArgb(0x30, 0x3F, 0xD8, 0xFF)));
    private static readonly Brush MutedBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x9D, 0xB3, 0xCC)));
    private static readonly Brush WarnBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xFF, 0xC1, 0x5C)));
    private static readonly Pen ScreenPen = Freeze(new Pen(new SolidColorBrush(Color.FromRgb(0x1F, 0x35, 0x52)), 1));
    private static readonly Pen GridPen = Freeze(new Pen(new SolidColorBrush(Color.FromArgb(0x22, 0x3F, 0xD8, 0xFF)), 1));
    private static readonly Pen MaskPen = Freeze(new Pen(new SolidColorBrush(Color.FromArgb(0xB0, 0x3F, 0xD8, 0xFF)), 1.5));
    private static readonly Pen SelectedPen = Freeze(new Pen(AccentBrush, 2.5));
    private static readonly Pen HiddenPen = Freeze(new Pen(MutedBrush, 1.2) { DashStyle = DashStyles.Dash });
    private static readonly Pen DraftPen = Freeze(new Pen(WarnBrush, 2) { DashStyle = DashStyles.Dash });
    private static readonly Pen HandlePen = Freeze(new Pen(Brushes.Black, 1.5));
    private static readonly Typeface LabelFace = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    private static readonly Typeface IconFace = new(new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

    private IReadOnlyList<Mask> _masks = Array.Empty<Mask>();
    private HashSet<Guid> _lockedGroups = new();
    private double _dispW = 1920, _dispH = 1080;
    private BitmapSource? _preview;

    // gesture state
    private DragKind _drag;
    private IReadOnlyList<Mask> _before = Array.Empty<Mask>();
    private Mask? _startMask;
    private Vec2 _startN;
    private Vec2 _curN;
    private int _cornerIndex;
    private int _vertexIndex;
    private readonly List<Vec2> _polyDraft = new();
    private readonly List<Vec2> _stroke = new();
    private bool _changed;

    public MaskCanvas()
    {
        Focusable = true;
        FocusVisualStyle = null;
        ClipToBounds = true;
        SnapsToDevicePixels = true;
    }

    public Guid? SelectedId { get; private set; }
    public EditorTool Tool { get; private set; } = EditorTool.Select;
    public bool AdvancedMode { get; set; }
    public bool IsDrafting => _polyDraft.Count > 0 || _drag != DragKind.None;

    public event Action<IReadOnlyList<Mask>>? LiveEdit;
    /// <summary>(before, after) for one gesture.</summary>
    public event Action<IReadOnlyList<Mask>, IReadOnlyList<Mask>>? Committed;
    public event Action<Guid?>? SelectionChanged;
    public event Action<string>? HintChanged;

    private static T Freeze<T>(T f) where T : Freezable { f.Freeze(); return f; }

    // ------------------------------------------------------------ inputs

    public void SetDisplaySize(double w, double h)
    {
        if (w <= 0 || h <= 0) return;
        _dispW = w; _dispH = h;
        InvalidateVisual();
    }

    public void SetMasks(IReadOnlyList<Mask> masks, IReadOnlyList<MaskGroup> groups)
    {
        if (_drag != DragKind.None) return; // our own live edit echoing back
        _masks = masks;
        _lockedGroups = groups.Where(g => g.Locked).Select(g => g.Id).ToHashSet();
        if (SelectedId != null && masks.All(m => m.Id != SelectedId)) Select(null);
        InvalidateVisual();
    }

    public void SetPreview(BitmapSource? bmp)
    {
        _preview = bmp;
        InvalidateVisual();
    }

    public void SetTool(EditorTool tool)
    {
        CancelDraft();
        Tool = tool;
        Cursor = tool == EditorTool.Select ? Cursors.Arrow : Cursors.Cross;
        HintChanged?.Invoke(tool switch
        {
            EditorTool.Rectangle => "Drag a box over the object. Hold Shift for a square.",
            EditorTool.Ellipse => "Drag to draw an oval around the object. Hold Shift for a circle.",
            EditorTool.Polygon => "Click around the object's corners. Click the first point, double-click, or press Enter to finish. Backspace removes the last point.",
            EditorTool.Freehand => "Hold the mouse button and trace around the object, then let go.",
            _ => AdvancedMode
                ? "Click a cut-out to select it. Drag to move, corners to resize, the round knob to rotate. Double-click an edge to add a point; Alt+click a point to remove it."
                : "Click a cut-out to select it. Drag to move it, drag the corners to resize, the round knob to rotate.",
        });
        InvalidateVisual();
    }

    public void Select(Guid? id)
    {
        if (SelectedId == id) return;
        SelectedId = id;
        SelectionChanged?.Invoke(id);
        InvalidateVisual();
    }

    public void CancelDraft()
    {
        _polyDraft.Clear();
        _stroke.Clear();
        if (_drag != DragKind.None)
        {
            if (_changed) LiveEdit?.Invoke(_before);
            _masks = _before;
            _drag = DragKind.None;
            ReleaseMouseCapture();
        }
        InvalidateVisual();
    }

    // ------------------------------------------------------------ mapping

    private readonly ZoomPan _zp = new();

    private PreviewMapping Map => _zp.Apply(PreviewMapping.Fit(_dispW, _dispH, Math.Max(1, ActualWidth - 2 * Pad), Math.Max(1, ActualHeight - 2 * Pad)));

    /// <summary>Current zoom (1 = whole projector visible).</summary>
    public double Zoom => _zp.Zoom;

    /// <summary>
    /// What is being traced right now (normalized outline, may be open) and where the pointer is — so the projector can
    /// show the same line and a crosshair on the real wall. (null, null) when the pointer leaves the editor.
    /// </summary>
    public event Action<IReadOnlyList<Vec2>?, Vec2?>? DraftChanged;

    private void RaiseDraft()
    {
        if (DraftChanged == null) return;
        IReadOnlyList<Vec2>? pts = null;
        if (_drag == DragKind.Create)
        {
            var a = _startN; var b = _curN;
            if (Tool == EditorTool.Ellipse)
            {
                var c = new Vec2((a.X + b.X) / 2, (a.Y + b.Y) / 2); double rx = Math.Abs(b.X - a.X) / 2, ry = Math.Abs(b.Y - a.Y) / 2;
                pts = Enumerable.Range(0, 49).Select(i => new Vec2(c.X + rx * Math.Cos(i * Math.PI / 24), c.Y + ry * Math.Sin(i * Math.PI / 24))).ToArray();
            }
            else pts = [a, new Vec2(b.X, a.Y), b, new Vec2(a.X, b.Y), a];
        }
        else if (_stroke.Count > 1) pts = _stroke.ToArray();
        else if (_polyDraft.Count > 0) pts = [.. _polyDraft, PreviewMapping.ClampNormalized(_curN)];
        DraftChanged(pts, PreviewMapping.ClampNormalized(_curN));
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        if (_drag == DragKind.None && _polyDraft.Count == 0) DraftChanged?.Invoke(null, null);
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

    private Point ToView(Vec2 n)
    {
        var v = Map.ToPreview(n);
        return new Point(v.X + Pad, v.Y + Pad);
    }

    private Vec2 ToNorm(Point p) => Map.ToNormalized(new Vec2(p.X - Pad, p.Y - Pad));

    /// <summary>Pixel → view scale factor (view px per display px).</summary>
    private double ViewScale => Map.Content.Width / _dispW;

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        _zp.EndPan();
        LostCapture(e);
    }

    private Vec2 Snap(Vec2 n)
    {
        var c = Map.Content;
        double tx = c.Width > 0 ? 8 / c.Width : 0, ty = c.Height > 0 ? 8 / c.Height : 0;
        double x = Math.Clamp(n.X, 0, 1), y = Math.Clamp(n.Y, 0, 1);
        if (x < tx) x = 0; else if (x > 1 - tx) x = 1;
        if (y < ty) y = 0; else if (y > 1 - ty) y = 1;
        return new Vec2(x, y);
    }

    private Vec2 PxOf(Vec2 n) => n.Scale(_dispW, _dispH);
    private Vec2 NOfPx(Vec2 px) => px.Scale(1 / _dispW, 1 / _dispH);

    private bool IsEditable(Mask m) => !m.Locked && !(m.GroupId is Guid g && _lockedGroups.Contains(g));

    private Mask? Selected => SelectedId == null ? null : _masks.FirstOrDefault(m => m.Id == SelectedId);

    private IReadOnlyList<Point> ViewPolygon(Mask m) =>
        MaskGeometry.ToPixelPolygon(m, _dispW, _dispH).Select(p => ToView(NOfPx(p))).ToList();

    // ------------------------------------------------------------ handles

    private IReadOnlyList<Vec2> CornerPx(Mask m)
    {
        var c = PxOf(m.Center);
        double hw = m.Size.X * _dispW / 2, hh = m.Size.Y * _dispH / 2;
        return new[]
        {
            new Vec2(c.X - hw, c.Y - hh).RotateAround(c, m.RotationDegrees),
            new Vec2(c.X + hw, c.Y - hh).RotateAround(c, m.RotationDegrees),
            new Vec2(c.X + hw, c.Y + hh).RotateAround(c, m.RotationDegrees),
            new Vec2(c.X - hw, c.Y + hh).RotateAround(c, m.RotationDegrees),
        };
    }

    private Point RotateHandleView(Mask m)
    {
        var c = PxOf(m.Center);
        double hh = m.Size.Y * _dispH / 2;
        double offset = 28 / Math.Max(ViewScale, 1e-6);
        var p = new Vec2(c.X, c.Y - hh - offset).RotateAround(c, m.RotationDegrees);
        return ToView(NOfPx(p));
    }

    private Point ScaleHandleView(Mask m)
    {
        var b = MaskGeometry.NormalizedBounds(m, _dispW, _dispH);
        return ToView(new Vec2(b.Right, b.Bottom));
    }

    private bool ShowVertexHandles(Mask m) => m.Kind == MaskKind.Polygon || (m.Kind == MaskKind.Freehand && AdvancedMode);

    private static bool Near(Point a, Point b, double r = HandleRadius + 3) => (a - b).LengthSquared <= r * r;

    // ------------------------------------------------------------ mouse

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Focus();
        var p = e.GetPosition(this);
        if (ZoomPan.WantsPan(e)) { _zp.BeginPan(p); CaptureMouse(); e.Handled = true; return; }
        var n = ToNorm(p);
        _before = _masks;
        _changed = false;
        _startN = n;
        _curN = n;

        switch (Tool)
        {
            case EditorTool.Select:
                BeginSelectGesture(p, n, e);
                break;
            case EditorTool.Rectangle:
            case EditorTool.Ellipse:
                _drag = DragKind.Create;
                _startN = Snap(n);
                _curN = _startN;
                CaptureMouse();
                break;
            case EditorTool.Polygon:
                if (e.ClickCount >= 2 || (_polyDraft.Count >= 3 && Near(p, ToView(_polyDraft[0]), 12)))
                    FinishPolygon();
                else
                    _polyDraft.Add(Snap(n));
                break;
            case EditorTool.Freehand:
                _drag = DragKind.Freehand;
                _stroke.Clear();
                _stroke.Add(PreviewMapping.ClampNormalized(n));
                CaptureMouse();
                break;
        }
        InvalidateVisual();
        e.Handled = true;
    }

    private void BeginSelectGesture(Point p, Vec2 n, MouseButtonEventArgs e)
    {
        var sel = Selected;
        if (sel != null && IsEditable(sel))
        {
            if (sel.IsParametric)
            {
                if (Near(p, RotateHandleView(sel))) { StartDrag(DragKind.Rotate, sel); return; }
                var corners = CornerPx(sel);
                for (int i = 0; i < 4; i++)
                    if (Near(p, ToView(NOfPx(corners[i])))) { _cornerIndex = i; StartDrag(DragKind.Corner, sel); return; }
            }
            else
            {
                if (ShowVertexHandles(sel))
                {
                    for (int i = 0; i < sel.Points.Count; i++)
                    {
                        if (!Near(p, ToView(sel.Points[i]))) continue;
                        if (AdvancedMode && Keyboard.Modifiers.HasFlag(ModifierKeys.Alt) && sel.Points.Count > 3)
                        {
                            var pts = sel.Points.ToList();
                            pts.RemoveAt(i);
                            CommitReplace(sel with { Points = pts });
                            return;
                        }
                        _vertexIndex = i;
                        StartDrag(DragKind.Vertex, sel);
                        return;
                    }
                }
                if (Near(p, ScaleHandleView(sel))) { StartDrag(DragKind.ScaleBox, sel); return; }

                if (AdvancedMode && e.ClickCount == 2 && sel.Kind is MaskKind.Polygon or MaskKind.Freehand)
                {
                    int edge = NearestEdge(sel, p);
                    if (edge >= 0)
                    {
                        var pts = sel.Points.ToList();
                        pts.Insert(edge + 1, PreviewMapping.ClampNormalized(n));
                        CommitReplace(sel with { Points = pts });
                        return;
                    }
                }
            }
        }

        var hit = MaskGeometry.HitTest(_masks, n, _dispW, _dispH);
        Select(hit?.Id);
        if (hit != null && IsEditable(hit)) StartDrag(DragKind.Move, hit);
    }

    private int NearestEdge(Mask m, Point p)
    {
        int best = -1;
        double bestD = 10;
        for (int i = 0; i < m.Points.Count; i++)
        {
            var a = ToView(m.Points[i]);
            var b = ToView(m.Points[(i + 1) % m.Points.Count]);
            double d = PolygonMath.DistanceToSegment(new Vec2(p.X, p.Y), new Vec2(a.X, a.Y), new Vec2(b.X, b.Y));
            if (d < bestD) { bestD = d; best = i; }
        }
        return best;
    }

    private void StartDrag(DragKind kind, Mask m)
    {
        _drag = kind;
        _startMask = m;
        CaptureMouse();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var p = e.GetPosition(this);
        if (_zp.IsPanning) { _zp.MovePan(p); InvalidateVisual(); return; }
        var n = ToNorm(p);
        _curN = n;
        RaiseDraft();
        if (_drag == DragKind.None)
        {
            UpdateHoverCursor(p, n);
            if (Tool == EditorTool.Polygon && _polyDraft.Count > 0) InvalidateVisual();
            return;
        }

        switch (_drag)
        {
            case DragKind.Create:
                _curN = Snap(n);
                InvalidateVisual();
                return;
            case DragKind.Freehand:
            {
                var c = PreviewMapping.ClampNormalized(n);
                if (_stroke.Count == 0 || (ToView(c) - ToView(_stroke[^1])).LengthSquared > 4) _stroke.Add(c);
                InvalidateVisual();
                return;
            }
        }

        if (_startMask == null) return;
        Mask updated = _drag switch
        {
            DragKind.Move => MaskGeometry.Translate(_startMask, n - _startN),
            DragKind.Corner => ResizeCorner(_startMask, PxOf(n), Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)),
            DragKind.Rotate => RotateTo(_startMask, PxOf(n), Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)),
            DragKind.Vertex => _startMask with { Points = ReplaceAt(_startMask.Points, _vertexIndex, Snap(n)) },
            DragKind.ScaleBox => ScaleFromBox(_startMask, n),
            _ => _startMask,
        };
        _changed = true;
        _masks = _before.Select(m => m.Id == updated.Id ? updated : m).ToList();
        LiveEdit?.Invoke(_masks);
        InvalidateVisual();
    }

    private static Vec2[] ReplaceAt(IReadOnlyList<Vec2> pts, int i, Vec2 v)
    {
        var arr = pts.ToArray();
        arr[i] = v;
        return arr;
    }

    private Mask ResizeCorner(Mask m, Vec2 pointerPx, bool keepSquare)
    {
        var corners = CornerPx(m);
        var opp = corners[(_cornerIndex + 2) % 4];
        var d = (pointerPx - opp).RotateAround(Vec2.Zero, -m.RotationDegrees);
        double w = Math.Max(4, Math.Abs(d.X)), h = Math.Max(4, Math.Abs(d.Y));
        if (keepSquare) w = h = Math.Max(w, h);
        var local = new Vec2(Math.Sign(d.X == 0 ? 1 : d.X) * w / 2, Math.Sign(d.Y == 0 ? 1 : d.Y) * h / 2);
        var centerPx = opp + local.RotateAround(Vec2.Zero, m.RotationDegrees);
        return m with { Center = NOfPx(centerPx), Size = new Vec2(w / _dispW, h / _dispH) };
    }

    private Mask RotateTo(Mask m, Vec2 pointerPx, bool snap)
    {
        var c = PxOf(m.Center);
        double ang = Math.Atan2(pointerPx.Y - c.Y, pointerPx.X - c.X) * 180 / Math.PI + 90;
        if (snap) ang = Math.Round(ang / 15) * 15;
        return m with { RotationDegrees = Mask.NormalizeAngle(ang) };
    }

    private Mask ScaleFromBox(Mask m, Vec2 n)
    {
        var c = PxOf(PolygonMath.Centroid(m.Points));
        double d0 = Vec2.Distance(PxOf(_startN), c), d1 = Vec2.Distance(PxOf(n), c);
        if (d0 < 1) return m;
        return MaskGeometry.Scale(m, Math.Max(0.05, d1 / d0), _dispW, _dispH);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (_zp.IsPanning) { _zp.EndPan(); ReleaseMouseCapture(); return; }
        var kind = _drag;
        _drag = DragKind.None;
        ReleaseMouseCapture();
        Dispatcher.BeginInvoke(RaiseDraft);

        switch (kind)
        {
            case DragKind.Create:
            {
                var a = PxOf(_startN);
                var b = PxOf(_curN);
                double w = Math.Abs(b.X - a.X), h = Math.Abs(b.Y - a.Y);
                if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
                {
                    w = h = Math.Max(w, h);
                    b = new Vec2(a.X + Math.Sign(b.X - a.X) * w, a.Y + Math.Sign(b.Y - a.Y) * h);
                }
                if (w * ViewScale < 6 || h * ViewScale < 6) { HintChanged?.Invoke("That shape was too small. Drag a bigger box."); break; }
                var center = NOfPx((a + b) / 2);
                var size = new Vec2(w / _dispW, h / _dispH);
                var mask = Tool == EditorTool.Ellipse
                    ? Mask.Ellipse(center, size, NextName("Oval"))
                    : Mask.Rectangle(center, size, NextName("Box"));
                AddMask(mask);
                break;
            }
            case DragKind.Freehand:
            {
                var mask = MaskGeometry.FromFreehandStroke(_stroke, _dispW, _dispH);
                _stroke.Clear();
                if (mask == null) { HintChanged?.Invoke("That outline was too small. Trace all the way around the object."); break; }
                AddMask(mask with { Name = NextName("Outline") });
                break;
            }
            case DragKind.None:
                break;
            default:
                if (_changed) Committed?.Invoke(_before, _masks);
                break;
        }
        _startMask = null;
        _changed = false;
        InvalidateVisual();
    }

    private void LostCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (_drag is DragKind.Move or DragKind.Corner or DragKind.Rotate or DragKind.Vertex or DragKind.ScaleBox && _changed)
        {
            // Capture lost mid-drag (e.g. Alt+Tab): keep what the user did as a normal edit.
            _drag = DragKind.None;
            Committed?.Invoke(_before, _masks);
            _changed = false;
        }
        else if (_drag is DragKind.Create or DragKind.Freehand)
        {
            _drag = DragKind.None;
            _stroke.Clear();
            InvalidateVisual();
        }
    }

    private void UpdateHoverCursor(Point p, Vec2 n)
    {
        if (Tool != EditorTool.Select) { Cursor = Cursors.Cross; return; }
        var sel = Selected;
        if (sel != null && IsEditable(sel))
        {
            if (sel.IsParametric && (Near(p, RotateHandleView(sel)) || CornerPx(sel).Any(c => Near(p, ToView(NOfPx(c)))))) { Cursor = Cursors.Hand; return; }
            if (!sel.IsParametric && (Near(p, ScaleHandleView(sel)) || (ShowVertexHandles(sel) && sel.Points.Any(v => Near(p, ToView(v)))))) { Cursor = Cursors.Hand; return; }
        }
        var hit = MaskGeometry.HitTest(_masks, n, _dispW, _dispH);
        Cursor = hit == null ? Cursors.Arrow : IsEditable(hit) ? Cursors.SizeAll : Cursors.No;
    }

    // ------------------------------------------------------------ keyboard

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        bool shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        switch (e.Key)
        {
            case Key.Escape:
                if (IsDrafting) CancelDraft(); else Select(null);
                RaiseDraft();
                e.Handled = true;
                break;
            case Key.D0 or Key.NumPad0 or Key.Home when !ctrl:
                _zp.Reset(); InvalidateVisual(); e.Handled = true;
                break;
            case Key.Enter when _polyDraft.Count > 0:
                FinishPolygon();
                e.Handled = true;
                break;
            case Key.Back when _polyDraft.Count > 0:
                _polyDraft.RemoveAt(_polyDraft.Count - 1);
                InvalidateVisual();
                e.Handled = true;
                break;
            case Key.Delete:
            case Key.Back:
                DeleteSelected();
                e.Handled = true;
                break;
            case Key.D when ctrl:
                DuplicateSelected();
                e.Handled = true;
                break;
            case Key.Left or Key.Right or Key.Up or Key.Down:
            {
                var sel = Selected;
                if (sel == null || !IsEditable(sel)) break;
                double step = shift ? 10 : 1;
                var d = e.Key switch
                {
                    Key.Left => new Vec2(-step / _dispW, 0),
                    Key.Right => new Vec2(step / _dispW, 0),
                    Key.Up => new Vec2(0, -step / _dispH),
                    _ => new Vec2(0, step / _dispH),
                };
                _before = _masks;
                CommitReplace(MaskGeometry.Translate(sel, d));
                e.Handled = true;
                break;
            }
        }
    }

    // ------------------------------------------------------------ edits

    private void FinishPolygon()
    {
        if (_polyDraft.Count < 3)
        {
            HintChanged?.Invoke("A cut-out needs at least 3 points.");
            return;
        }
        var mask = Mask.Polygon(_polyDraft, NextName("Shape"));
        _polyDraft.Clear();
        if (!MaskGeometry.IsValid(mask)) { HintChanged?.Invoke("Those points don't make an area. Try again."); InvalidateVisual(); return; }
        _before = _masks;
        AddMask(mask);
    }

    private void AddMask(Mask m)
    {
        var after = _masks.Append(m).ToList();
        var before = _before;
        _masks = after;
        Committed?.Invoke(before, after);
        Select(m.Id);
    }

    private void CommitReplace(Mask updated)
    {
        var before = _before;
        _masks = _masks.Select(m => m.Id == updated.Id ? updated : m).ToList();
        Committed?.Invoke(before, _masks);
        InvalidateVisual();
    }

    public void DeleteSelected()
    {
        var sel = Selected;
        if (sel == null) return;
        if (!IsEditable(sel)) { HintChanged?.Invoke("This cut-out is locked. Unlock it first."); return; }
        var before = _masks;
        _masks = _masks.Where(m => m.Id != sel.Id).ToList();
        Select(null);
        Committed?.Invoke(before, _masks);
        InvalidateVisual();
    }

    public void DuplicateSelected()
    {
        var sel = Selected;
        if (sel == null) return;
        var before = _masks;
        var copy = MaskGeometry.Duplicate(sel);
        _masks = _masks.Append(copy).ToList();
        Committed?.Invoke(before, _masks);
        Select(copy.Id);
    }

    private string NextName(string prefix)
    {
        for (int i = 1; ; i++)
        {
            string name = $"{prefix} {i}";
            if (_masks.All(m => m.Name != name)) return name;
        }
    }

    // ------------------------------------------------------------ rendering

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(BgBrush, null, new Rect(0, 0, ActualWidth, ActualHeight));
        var c = Map.Content;
        var screen = new Rect(c.X + Pad, c.Y + Pad, c.Width, c.Height);
        if (screen.Width < 2 || screen.Height < 2) return;

        if (_preview != null)
        {
            dc.DrawImage(_preview, screen);
        }
        else
        {
            dc.DrawRectangle(ScreenBrush, null, screen);
            for (int i = 1; i < 8; i++)
            {
                double x = screen.X + screen.Width * i / 8, y = screen.Y + screen.Height * i / 8;
                dc.DrawLine(GridPen, new Point(x, screen.Y), new Point(x, screen.Bottom));
                dc.DrawLine(GridPen, new Point(screen.X, y), new Point(screen.Right, y));
            }
        }
        dc.DrawRectangle(null, ScreenPen, screen);
        dc.PushClip(new RectangleGeometry(Rect.Intersect(screen, new Rect(0, 0, ActualWidth, ActualHeight))));

        foreach (var m in _masks)
        {
            var poly = ViewPolygon(m);
            if (poly.Count < 3) continue;
            var geo = ToGeometry(poly);
            bool selected = m.Id == SelectedId;
            dc.DrawGeometry(m.Visible ? MaskFill : null, m.Visible ? (selected ? SelectedPen : MaskPen) : HiddenPen, geo);
            if (selected) dc.DrawGeometry(AccentGlass, null, geo);
            var b = geo.Bounds;
            DrawLabel(dc, m.Name, new Point(b.X + 6, b.Y + 4), selected ? AccentBrush : MutedBrush);
            if (!IsEditable(m)) DrawIcon(dc, "", new Point(b.X + b.Width / 2 - 8, b.Y + b.Height / 2 - 10));
        }

        var sel = Selected;
        if (sel != null && Tool == EditorTool.Select && IsEditable(sel)) DrawHandles(dc, sel);
        DrawDrafts(dc);
        dc.Pop();
        _zp.DrawBadge(dc, ActualWidth, this);
    }

    private void DrawHandles(DrawingContext dc, Mask m)
    {
        if (m.IsParametric)
        {
            var corners = CornerPx(m).Select(p => ToView(NOfPx(p))).ToList();
            var rot = RotateHandleView(m);
            var topMid = new Point((corners[0].X + corners[1].X) / 2, (corners[0].Y + corners[1].Y) / 2);
            dc.DrawLine(SelectedPen, topMid, rot);
            dc.DrawEllipse(AccentBrush, HandlePen, rot, HandleRadius, HandleRadius);
            foreach (var p in corners) DrawSquareHandle(dc, p);
        }
        else
        {
            if (ShowVertexHandles(m))
                foreach (var v in m.Points) dc.DrawEllipse(Brushes.White, HandlePen, ToView(v), 5, 5);
            DrawSquareHandle(dc, ScaleHandleView(m));
        }
    }

    private static void DrawSquareHandle(DrawingContext dc, Point p) =>
        dc.DrawRectangle(AccentBrush, HandlePen, new Rect(p.X - HandleRadius + 1, p.Y - HandleRadius + 1, 2 * HandleRadius - 2, 2 * HandleRadius - 2));

    private void DrawDrafts(DrawingContext dc)
    {
        if (_drag == DragKind.Create)
        {
            var a = ToView(_startN);
            var b = ToView(_curN);
            var r = new Rect(a, b);
            if (Tool == EditorTool.Ellipse)
                dc.DrawEllipse(MaskFill, DraftPen, new Point(r.X + r.Width / 2, r.Y + r.Height / 2), r.Width / 2, r.Height / 2);
            else
                dc.DrawRectangle(MaskFill, DraftPen, r);
        }
        if (_stroke.Count > 1)
        {
            var g = new StreamGeometry();
            using (var ctx = g.Open())
            {
                ctx.BeginFigure(ToView(_stroke[0]), false, false);
                ctx.PolyLineTo(_stroke.Skip(1).Select(ToView).ToList(), true, true);
            }
            g.Freeze();
            dc.DrawGeometry(null, DraftPen, g);
        }
        if (_polyDraft.Count > 0)
        {
            var pts = _polyDraft.Select(ToView).ToList();
            for (int i = 1; i < pts.Count; i++) dc.DrawLine(DraftPen, pts[i - 1], pts[i]);
            dc.DrawLine(DraftPen, pts[^1], ToView(PreviewMapping.ClampNormalized(_curN)));
            foreach (var p in pts) dc.DrawEllipse(WarnBrush, HandlePen, p, 5, 5);
            if (pts.Count >= 3) dc.DrawEllipse(null, new Pen(WarnBrush, 2), pts[0], 11, 11);
        }
    }

    private void DrawLabel(DrawingContext dc, string text, Point at, Brush brush)
    {
        var ft = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, LabelFace, 12, brush,
            VisualTreeHelper.GetDpi(this).PixelsPerDip);
        dc.DrawText(ft, at);
    }

    private void DrawIcon(DrawingContext dc, string glyph, Point at)
    {
        var ft = new FormattedText(glyph, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, IconFace, 18, WarnBrush,
            VisualTreeHelper.GetDpi(this).PixelsPerDip);
        dc.DrawText(ft, at);
    }

    private static Geometry ToGeometry(IReadOnlyList<Point> pts)
    {
        var g = new StreamGeometry { FillRule = FillRule.EvenOdd };
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(pts[0], true, true);
            ctx.PolyLineTo(pts.Skip(1).ToList(), true, true);
        }
        g.Freeze();
        return g;
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new MaskCanvasAutomationPeer(this);

    /// <summary>Makes the editor visible to screen readers and UI Automation (it is a custom-drawn element).</summary>
    private sealed class MaskCanvasAutomationPeer(MaskCanvas owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Custom;
        protected override string GetClassNameCore() => nameof(MaskCanvas);
        protected override bool IsControlElementCore() => true;
        protected override bool IsContentElementCore() => true;
        protected override bool IsKeyboardFocusableCore() => true;
        protected override string GetHelpTextCore() =>
            $"Cut-out editor with {owner._masks.Count} cut-outs. Use the tools to draw; Delete removes the selected cut-out; arrow keys nudge it.";
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        InvalidateVisual();
    }
}
