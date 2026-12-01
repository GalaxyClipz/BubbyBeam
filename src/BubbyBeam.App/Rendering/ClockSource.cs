using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BubbyBeam.Core.Mapping;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace BubbyBeam.App.Rendering;

/// <summary>
/// A live analogue wall clock. Redrawn with WPF once per second into a 512×512 premultiplied BGRA texture
/// (the face is transparent outside the dial, so it can hang in any frame or straight on the wall).
/// </summary>
public sealed class ClockSource : IDynamicSource
{
    public const int Size = 512;
    private readonly MipTexture _texture;
    private readonly Func<DateTime> _now;
    private long _shownSecond = -1;

    public ClockSource(ID3D11Device device, ContentSource src, Func<DateTime>? now = null)
    {
        Id = src.Id;
        _now = now ?? (() => DateTime.Now);
        _texture = new MipTexture(device, Size, Size);
        View = _texture.View;
    }

    public Guid Id { get; }
    public ID3D11ShaderResourceView? View { get; }
    public SourceState State => SourceState.Playing;
    public string Status => "Showing the time";
    public int FramesShown { get; private set; }

    public void Apply(ContentSource settings) { }

    public unsafe bool Advance(ID3D11DeviceContext context)
    {
        var t = _now();
        long sec = t.Ticks / TimeSpan.TicksPerSecond;
        if (sec == _shownSecond) return false;
        _shownSecond = sec;
        var px = Draw(t);
        _texture.Upload(context, px);
        FramesShown++;
        return true;
    }

    /// <summary>Draws the dial (public for tests).</summary>
    public static byte[] Draw(DateTime t)
    {
        var dv = new DrawingVisual();
        using (var g = dv.RenderOpen())
        {
            var c = new Point(Size / 2.0, Size / 2.0);
            double r = Size / 2.0 - 6;
            g.DrawEllipse(new SolidColorBrush(Color.FromRgb(0xF7, 0xF4, 0xEC)), new Pen(new SolidColorBrush(Color.FromRgb(0x2B, 0x2B, 0x2B)), 10), c, r, r);
            var tick = new Pen(new SolidColorBrush(Color.FromRgb(0x30, 0x30, 0x30)), 3);
            var bold = new Pen(new SolidColorBrush(Color.FromRgb(0x20, 0x20, 0x20)), 9);
            for (int i = 0; i < 60; i++)
            {
                double a = i * Math.PI / 30;
                bool hour = i % 5 == 0;
                double r0 = r - (hour ? 46 : 26), r1 = r - 14;
                g.DrawLine(hour ? bold : tick, new Point(c.X + Math.Sin(a) * r0, c.Y - Math.Cos(a) * r0), new Point(c.X + Math.Sin(a) * r1, c.Y - Math.Cos(a) * r1));
            }
            void Hand(double frac, double len, double width, Color col)
            {
                double a = frac * 2 * Math.PI;
                var pen = new Pen(new SolidColorBrush(col), width) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
                g.DrawLine(pen, new Point(c.X - Math.Sin(a) * len * 0.15, c.Y + Math.Cos(a) * len * 0.15), new Point(c.X + Math.Sin(a) * len, c.Y - Math.Cos(a) * len));
            }
            double s = t.Second, m = t.Minute + s / 60, h = t.Hour % 12 + m / 60;
            Hand(h / 12, r * 0.52, 16, Color.FromRgb(0x1E, 0x1E, 0x1E));
            Hand(m / 60, r * 0.78, 10, Color.FromRgb(0x1E, 0x1E, 0x1E));
            Hand(s / 60, r * 0.86, 4, Color.FromRgb(0xC0, 0x30, 0x20));
            g.DrawEllipse(new SolidColorBrush(Color.FromRgb(0xC0, 0x30, 0x20)), null, c, 11, 11);
        }
        var rtb = new RenderTargetBitmap(Size, Size, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        var px = new byte[Size * Size * 4];
        rtb.CopyPixels(px, Size * 4, 0);
        return px;
    }

    public void Dispose()
    {
        _texture.Dispose();
    }
}
