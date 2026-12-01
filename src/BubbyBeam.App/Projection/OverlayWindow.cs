using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using BubbyBeam.App.Native;
using BubbyBeam.Core.Displays;
using BubbyBeam.Core.Geometry;
using BubbyBeam.Core.Masks;
using BubbyBeam.Core.Studio;

namespace BubbyBeam.App.Projection;

/// <summary>
/// The projector output. A per-pixel-alpha layered, top-most, non-activating window that covers one display.
/// Transparent pixels show (and pass clicks to) the real desktop underneath; mask pixels are opaque black and,
/// unless pass-through is enabled, receive the clicks so they never reach hidden desktop items.
/// Content is retained geometry: nothing is redrawn unless masks or size change.
/// </summary>
public sealed class OverlayWindow : Window
{
    private const int WM_MOUSEACTIVATE = 0x0021;
    private const int MA_NOACTIVATE = 3;

    private readonly Canvas _maskLayer = new() { IsHitTestVisible = false };
    private readonly Canvas _highlightLayer = new() { IsHitTestVisible = false };
    private readonly Canvas _draftLayer = new() { IsHitTestVisible = false };
    private IReadOnlyList<Mask> _masks = Array.Empty<Mask>();
    private Guid? _highlightId;
    private DisplayInfo _display;
    private bool _blockInput = true;
    private bool _bypass;
    private HwndSource? _source;

    public OverlayWindow(DisplayInfo display)
    {
        _display = display;
        Title = "BubbyBeam Projection";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        // Fully transparent background: alpha 0 everywhere except masks → clicks pass through there.
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        Focusable = false;
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
        // Rough initial placement in DIPs; exact physical placement happens in SourceInitialized.
        Left = display.X / display.DpiScale;
        Top = display.Y / display.DpiScale;
        Width = Math.Max(1, display.Width / display.DpiScale);
        Height = Math.Max(1, display.Height / display.DpiScale);

        var root = new Grid { IsHitTestVisible = false };
        root.Children.Add(_maskLayer);
        root.Children.Add(_highlightLayer);
        root.Children.Add(_draftLayer);
        Content = root;

        SourceInitialized += OnSourceInitialized;
        SizeChanged += (_, _) => Rebuild();
    }

    public IntPtr Handle { get; private set; }
    public DisplayInfo Display => _display;
    public int RebuildCount { get; private set; }
    public bool IsBypassed => _bypass;
    public bool BlocksInput => _blockInput && !_bypass;

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        Handle = new WindowInteropHelper(this).Handle;
        _source = HwndSource.FromHwnd(Handle);
        _source?.AddHook(WndProc);
        long ex = Win32.GetExStyle(Handle);
        ex |= Win32.WS_EX_TOOLWINDOW | Win32.WS_EX_NOACTIVATE | Win32.WS_EX_LAYERED | Win32.WS_EX_TOPMOST;
        Win32.SetExStyle(Handle, ex);
        ApplyInputStyle();
        Place();
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_MOUSEACTIVATE)
        {
            // Clicking a mask must never steal focus from the user's app/game.
            handled = true;
            return new IntPtr(MA_NOACTIVATE);
        }
        return IntPtr.Zero;
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        // WPF applies the suggested rectangle; force our exact physical bounds again.
        Dispatcher.BeginInvoke(Place);
    }

    /// <summary>Moves the overlay to cover a display exactly (physical pixels).</summary>
    public void MoveTo(DisplayInfo display)
    {
        _display = display;
        Place();
    }

    private void Place()
    {
        if (Handle == IntPtr.Zero) return;
        Win32.SetWindowPos(Handle, Win32.HWND_TOPMOST, _display.X, _display.Y, _display.Width, _display.Height,
            Win32.SWP_NOACTIVATE | Win32.SWP_NOOWNERZORDER);
    }

    /// <summary>Re-asserts top-most z-order (called when another window takes the foreground).</summary>
    public void ReassertTopmost()
    {
        if (Handle == IntPtr.Zero) return;
        Win32.SetWindowPos(Handle, Win32.HWND_TOPMOST, 0, 0, 0, 0,
            Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE | Win32.SWP_NOOWNERZORDER);
    }

    /// <summary>All visible masks in drawing order (bottom first): cut-outs are drawn black, neon lights above a cut-out
    /// cut a thin gap into it so the higher light shows on top (the GPU window draws that glow over black).</summary>
    public void SetMasks(IReadOnlyList<Mask> masks)
    {
        _all = masks;
        _masks = masks.Where(m => m.IsCutout).ToList();
        Rebuild();
    }

    public void SetHighlight(Guid? id)
    {
        if (_highlightId == id) return;
        _highlightId = id;
        RebuildHighlight();
    }

    /// <summary>
    /// Live tracing preview: the outline being drawn in the editor (amber, dashed) and a crosshair where the editor's
    /// pointer is, so the user sees on the real wall exactly where they are tracing. Never blocks input.
    /// </summary>
    public void SetDraft(IReadOnlyList<Vec2>? points, Vec2? cursor)
    {
        _draftLayer.Children.Clear();
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0 || _bypass) return;
        var amber = new SolidColorBrush(Color.FromRgb(0xFF, 0xC1, 0x5C));
        amber.Freeze();
        if (points is { Count: > 1 })
        {
            var line = new Polyline { Stroke = amber, StrokeThickness = 3, StrokeDashArray = new DoubleCollection { 3, 2 } };
            foreach (var p in points) line.Points.Add(new Point(p.X * w, p.Y * h));
            _draftLayer.Children.Add(line);
            foreach (var p in points.Take(points.Count - 1))
            {
                var dot = new Ellipse { Width = 9, Height = 9, Fill = amber };
                Canvas.SetLeft(dot, p.X * w - 4.5); Canvas.SetTop(dot, p.Y * h - 4.5);
                _draftLayer.Children.Add(dot);
            }
        }
        if (cursor is { } c)
        {
            double x = c.X * w, y = c.Y * h, r = Math.Max(14, h * 0.025);
            var cyan = new SolidColorBrush(Color.FromRgb(0x3F, 0xD8, 0xFF));
            cyan.Freeze();
            _draftLayer.Children.Add(new Line { X1 = x - r * 1.6, X2 = x - r * 0.4, Y1 = y, Y2 = y, Stroke = cyan, StrokeThickness = 2.5 });
            _draftLayer.Children.Add(new Line { X1 = x + r * 0.4, X2 = x + r * 1.6, Y1 = y, Y2 = y, Stroke = cyan, StrokeThickness = 2.5 });
            _draftLayer.Children.Add(new Line { X1 = x, X2 = x, Y1 = y - r * 1.6, Y2 = y - r * 0.4, Stroke = cyan, StrokeThickness = 2.5 });
            _draftLayer.Children.Add(new Line { X1 = x, X2 = x, Y1 = y + r * 0.4, Y2 = y + r * 1.6, Stroke = cyan, StrokeThickness = 2.5 });
            var ring = new Ellipse { Width = r * 2, Height = r * 2, Stroke = cyan, StrokeThickness = 2 };
            Canvas.SetLeft(ring, x - r); Canvas.SetTop(ring, y - r);
            _draftLayer.Children.Add(ring);
        }
    }

    public int DraftElements => _draftLayer.Children.Count;

    public void SetBlockInput(bool block)
    {
        _blockInput = block;
        ApplyInputStyle();
    }

    /// <summary>Emergency bypass: hide every mask and let all input through.</summary>
    public void SetBypass(bool bypass)
    {
        _bypass = bypass;
        _maskLayer.Visibility = bypass ? Visibility.Collapsed : Visibility.Visible;
        _highlightLayer.Visibility = bypass ? Visibility.Collapsed : Visibility.Visible;
        _draftLayer.Visibility = bypass ? Visibility.Collapsed : Visibility.Visible;
        ApplyInputStyle();
    }

    private void ApplyInputStyle()
    {
        if (Handle == IntPtr.Zero) return;
        long ex = Win32.GetExStyle(Handle);
        ex = BlocksInput ? ex & ~Win32.WS_EX_TRANSPARENT : ex | Win32.WS_EX_TRANSPARENT;
        Win32.SetExStyle(Handle, ex);
    }

    private void Rebuild()
    {
        RebuildCount++;
        _maskLayer.Children.Clear();
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0) return;
        for (int idx = 0; idx < _all.Count; idx++)
        {
            var m = _all[idx];
            if (!m.Visible || !m.IsCutout) continue;
            Geometry? geo = BuildGeometry(m, w, h);
            if (geo == null) continue;
            for (int k = idx + 1; k < _all.Count; k++)
                if (_all[k] is { Visible: true, Neon: { } spec } light && NeonBand(light, spec, w, h) is { } band)
                    geo = Geometry.Combine(geo, band, GeometryCombineMode.Exclude, null);
            var path = new Path { Data = geo, Fill = Brushes.Black, SnapsToDevicePixels = true };
            double feather = MaskGeometry.FeatherPixels(m, h);
            if (feather >= 0.5)
                path.Effect = new BlurEffect { Radius = feather * 2, KernelType = KernelType.Gaussian, RenderingBias = RenderingBias.Performance };
            _maskLayer.Children.Add(path);
        }
        RebuildHighlight();
    }

    private void RebuildHighlight()
    {
        _highlightLayer.Children.Clear();
        if (_highlightId == null) return;
        var m = _masks.FirstOrDefault(x => x.Id == _highlightId);
        if (m == null || !m.Visible) return;
        var geo = BuildGeometry(m, ActualWidth, ActualHeight);
        if (geo == null) return;
        var cyan = new SolidColorBrush(Color.FromRgb(0x3F, 0xD8, 0xFF));
        cyan.Freeze();
        _highlightLayer.Children.Add(new Path { Data = geo, Stroke = cyan, StrokeThickness = 3, StrokeDashArray = new DoubleCollection { 4, 3 } });
    }

    private IReadOnlyList<Mask> _all = [];

    /// <summary>The area a neon light's line and glow cover (both sides of the outline).</summary>
    public static Geometry? NeonBand(Mask m, NeonSpec spec, double w, double h)
    {
        var geo = BuildGeometry(m, w, h);
        if (geo == null) return null;
        var sp = spec.Sanitized();
        double band = sp.Width * h / 2 + sp.Glow * h * 1.6;
        var g = geo.GetWidenedPathGeometry(new Pen(Brushes.Black, Math.Max(2, band * 2)) { LineJoin = PenLineJoin.Round });
        g.Freeze();
        return g;
    }

    /// <summary>Frozen StreamGeometry for a mask in this window's DIP space.</summary>
    public static Geometry? BuildGeometry(Mask m, double w, double h)
    {
        var pts = MaskGeometry.ToPixelPolygon(m, w, h);
        if (pts.Count < 3) return null;
        var g = new StreamGeometry { FillRule = FillRule.EvenOdd };
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(new Point(pts[0].X, pts[0].Y), true, true);
            var list = new List<Point>(pts.Count - 1);
            for (int i = 1; i < pts.Count; i++) list.Add(new Point(pts[i].X, pts[i].Y));
            ctx.PolyLineTo(list, true, true);
        }
        g.Freeze();
        return g;
    }

    protected override void OnClosed(EventArgs e)
    {
        _source?.RemoveHook(WndProc);
        _maskLayer.Children.Clear();
        _highlightLayer.Children.Clear();
        base.OnClosed(e);
    }
}
