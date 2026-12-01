using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using BubbyBeam.Core.Displays;
using BubbyBeam.Core.Geometry;

namespace BubbyBeam.App.UI.Controls;

/// <summary>
/// Zoom and pan for the editor canvases: mouse wheel zooms around the pointer, middle-button drag or Space + drag pans,
/// 0 / Home resets. Everything else in the canvas keeps working in display-normalized coordinates.
/// </summary>
internal sealed class ZoomPan
{
    public const double MaxZoom = 12;
    private Point _last;

    public double Zoom { get; private set; } = 1;
    public Vec2 Pan { get; private set; }
    public bool IsPanning { get; private set; }
    public bool IsZoomed => Zoom > 1.0001;

    public PreviewMapping Apply(PreviewMapping m) => IsZoomed ? m.Zoomed(Zoom, Pan) : m;

    /// <param name="anchor">Pointer position relative to the canvas content origin (after padding).</param>
    public void Wheel(Point anchor, int delta)
    {
        double nz = Math.Clamp(Zoom * (delta > 0 ? 1.25 : 0.8), 1, MaxZoom);
        if (nz <= 1.0001) { Reset(); return; }
        Pan = PreviewMapping.PanForZoom(Zoom, Pan, nz, new Vec2(anchor.X, anchor.Y));
        Zoom = nz;
    }

    public void Reset() { Zoom = 1; Pan = default; }

    public static bool WantsPan(MouseButtonEventArgs e) =>
        e.ChangedButton == MouseButton.Middle || (e.ChangedButton == MouseButton.Left && Keyboard.IsKeyDown(Key.Space));

    public void BeginPan(Point p) { IsPanning = true; _last = p; }

    public void MovePan(Point p)
    {
        if (!IsPanning || !IsZoomed) return;
        Pan = new Vec2(Pan.X + p.X - _last.X, Pan.Y + p.Y - _last.Y);
        _last = p;
    }

    public void EndPan() => IsPanning = false;

    /// <summary>Small "250 %" badge in the top-right corner while zoomed.</summary>
    public void DrawBadge(DrawingContext dc, double width, Visual v)
    {
        if (!IsZoomed) return;
        var t = new FormattedText($"{Zoom * 100:0} %  ·  0 = fit", CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface("Segoe UI"), 12, Brushes.White, VisualTreeHelper.GetDpi(v).PixelsPerDip);
        var r = new Rect(width - t.Width - 22, 8, t.Width + 12, t.Height + 4);
        dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(0xC0, 0, 0, 0)), null, r, 4, 4);
        dc.DrawText(t, new Point(r.X + 6, r.Y + 2));
    }
}
