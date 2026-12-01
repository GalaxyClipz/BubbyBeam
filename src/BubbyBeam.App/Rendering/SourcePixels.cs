using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BubbyBeam.App.Services;
using BubbyBeam.Core.Mapping;

namespace BubbyBeam.App.Rendering;

/// <summary>Premultiplied BGRA pixels ready for a GPU texture.</summary>
public sealed record PixelData(int Width, int Height, byte[] Bgra)
{
    public int Stride => Width * 4;
}

/// <summary>
/// Turns content sources into pixels. Images are decoded once and downscaled so no texture exceeds
/// <see cref="MaxTextureSize"/> (keeps VRAM low on a 4 GB card). Must run on a WPF (STA) thread.
/// </summary>
public static class SourcePixels
{
    public const int MaxTextureSize = 2048;
    public static readonly string[] ImageExtensions = [".png", ".jpg", ".jpeg", ".bmp", ".gif", ".tif", ".tiff", ".webp", ".heic"];

    public static PixelData Load(ContentSource src) => src.Kind switch
    {
        SourceKind.Image => LoadImage(src.FilePath ?? throw new InvalidOperationException("Image source without file.")),
        _ => TestPattern(src.Pattern, Math.Max(src.PixelWidth, 640), Math.Max(src.PixelHeight, 360)),
    };

    public static PixelData LoadImage(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var decoder = BitmapDecoder.Create(fs, BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
        BitmapSource frame = decoder.Frames[0];
        double scale = Math.Min(1.0, (double)MaxTextureSize / Math.Max(frame.PixelWidth, frame.PixelHeight));
        if (scale < 1) frame = new TransformedBitmap(frame, new ScaleTransform(scale, scale));
        return ToPixels(frame);
    }

    public static (int W, int H) ProbeSize(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var decoder = BitmapDecoder.Create(fs, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
        return (decoder.Frames[0].PixelWidth, decoder.Frames[0].PixelHeight);
    }

    private static PixelData ToPixels(BitmapSource src)
    {
        var conv = new FormatConvertedBitmap(src, PixelFormats.Pbgra32, null, 0);
        int w = conv.PixelWidth, h = conv.PixelHeight;
        var bytes = new byte[w * h * 4];
        conv.CopyPixels(bytes, w * 4, 0);
        return new PixelData(w, h, bytes);
    }

    /// <summary>
    /// Copies an image into BubbyBeam's media folder (content-addressed) so the setup keeps working if the
    /// original is moved or deleted.
    /// </summary>
    public static ContentSource ImportImage(string originalPath, string mediaFolder)
    {
        Directory.CreateDirectory(mediaFolder);
        string hash;
        using (var fs = File.OpenRead(originalPath)) hash = Convert.ToHexString(SHA256.HashData(fs))[..16];
        string dest = Path.Combine(mediaFolder, hash + Path.GetExtension(originalPath).ToLowerInvariant());
        if (!File.Exists(dest)) File.Copy(originalPath, dest);
        var (w, h) = ProbeSize(dest);
        return new ContentSource
        {
            Kind = SourceKind.Image,
            Name = Path.GetFileNameWithoutExtension(originalPath),
            FilePath = dest,
            OriginalPath = originalPath,
            PixelWidth = w,
            PixelHeight = h,
        };
    }

    /// <summary>Calibration/alignment patterns, drawn with WPF so they include labels.</summary>
    public static PixelData TestPattern(TestPatternKind kind, int w, int h)
    {
        w = Math.Min(w, MaxTextureSize); h = Math.Min(h, MaxTextureSize);
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            var rect = new Rect(0, 0, w, h);
            switch (kind)
            {
                case TestPatternKind.Checker:
                {
                    dc.DrawRectangle(Brushes.White, null, rect);
                    int n = 8;
                    double cw = (double)w / n, ch = (double)h / n;
                    for (int y = 0; y < n; y++)
                        for (int x = 0; x < n; x++)
                            if ((x + y) % 2 == 0) dc.DrawRectangle(Brushes.Black, null, new Rect(x * cw, y * ch, cw, ch));
                    break;
                }
                case TestPatternKind.ColorBars:
                {
                    Color[] bars = [Colors.White, Colors.Yellow, Colors.Cyan, Colors.Lime, Colors.Magenta, Colors.Red, Colors.Blue, Colors.Black];
                    double bw = (double)w / bars.Length;
                    for (int i = 0; i < bars.Length; i++) dc.DrawRectangle(new SolidColorBrush(bars[i]), null, new Rect(i * bw, 0, bw + 1, h));
                    break;
                }
                case TestPatternKind.Corners:
                {
                    // Four solid quadrants: red TL, green TR, blue BR, yellow BL. Used by automated warp tests too.
                    dc.DrawRectangle(Brushes.Red, null, new Rect(0, 0, w / 2.0, h / 2.0));
                    dc.DrawRectangle(Brushes.Lime, null, new Rect(w / 2.0, 0, w / 2.0, h / 2.0));
                    dc.DrawRectangle(Brushes.Blue, null, new Rect(w / 2.0, h / 2.0, w / 2.0, h / 2.0));
                    dc.DrawRectangle(Brushes.Yellow, null, new Rect(0, h / 2.0, w / 2.0, h / 2.0));
                    break;
                }
                default:
                {
                    dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(8, 14, 26)), null, rect);
                    var thin = new Pen(new SolidColorBrush(Color.FromRgb(0x3F, 0xD8, 0xFF)), Math.Max(1, w / 640.0));
                    for (int i = 0; i <= 16; i++) dc.DrawLine(thin, new Point(w * i / 16.0, 0), new Point(w * i / 16.0, h));
                    for (int i = 0; i <= 9; i++) dc.DrawLine(thin, new Point(0, h * i / 9.0), new Point(w, h * i / 9.0));
                    var bold = new Pen(Brushes.White, Math.Max(2, w / 320.0));
                    dc.DrawRectangle(null, bold, new Rect(bold.Thickness / 2, bold.Thickness / 2, w - bold.Thickness, h - bold.Thickness));
                    dc.DrawLine(bold, new Point(0, 0), new Point(w, h));
                    dc.DrawLine(bold, new Point(w, 0), new Point(0, h));
                    dc.DrawEllipse(null, bold, new Point(w / 2.0, h / 2.0), h * 0.4, h * 0.4);
                    var ft = new FormattedText("BubbyBeam", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                        new Typeface("Segoe UI Semibold"), h / 12.0, Brushes.White, 1.0);
                    dc.DrawText(ft, new Point((w - ft.Width) / 2, h * 0.08));
                    break;
                }
            }
        }
        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        var bytes = new byte[w * h * 4];
        rtb.CopyPixels(bytes, w * 4, 0);
        return new PixelData(w, h, bytes);
    }

    /// <summary>
    /// Rasterizes a surface's shape (in UV space) into an alpha mask with 4× supersampling. Null for a plain quad
    /// (no mask needed).
    /// </summary>
    public static byte[]? ShapeMask(Surface s, int size)
    {
        if (s.Shape == SurfaceShape.Quad) return null;
        var poly = SurfaceGeometry.ShapeUv(s, 96);
        var mask = new byte[size * size];
        // Scanline fill per sub-row: much faster than point-in-polygon per pixel.
        const int ss = 4;
        var acc = new int[size];
        var xs = new List<double>(16);
        for (int y = 0; y < size; y++)
        {
            Array.Clear(acc);
            for (int sy = 0; sy < ss; sy++)
            {
                double v = (y + (sy + 0.5) / ss) / size;
                xs.Clear();
                for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
                {
                    var a = poly[i]; var b = poly[j];
                    if ((a.Y > v) != (b.Y > v)) xs.Add(a.X + (v - a.Y) * (b.X - a.X) / (b.Y - a.Y));
                }
                xs.Sort();
                for (int k = 0; k + 1 < xs.Count; k += 2)
                {
                    double x0 = xs[k] * size * ss, x1 = xs[k + 1] * size * ss;
                    int s0 = Math.Max(0, (int)Math.Ceiling(x0 - 0.5)), s1 = Math.Min(size * ss - 1, (int)Math.Floor(x1 - 0.5));
                    for (int sx = s0; sx <= s1; sx++) acc[sx / ss]++;
                }
            }
            for (int x = 0; x < size; x++) mask[y * size + x] = (byte)(acc[x] * 255 / (ss * ss));
        }
        return mask;
    }

    internal static void LogLoadFailure(ContentSource s, Exception ex) => Log.Warn($"Could not load content \"{s.Name}\": {ex.Message}");
}
