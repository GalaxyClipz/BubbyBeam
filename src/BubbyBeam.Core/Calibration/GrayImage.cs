namespace BubbyBeam.Core.Calibration;

/// <summary>8-bit grayscale image, row-major. Camera frames live only in memory as these and are cleared after use.</summary>
public sealed class GrayImage
{
    public GrayImage(int width, int height, byte[]? pixels = null)
    {
        if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        if (pixels != null && pixels.Length != width * height) throw new ArgumentException("Pixel count does not match size.", nameof(pixels));
        Width = width;
        Height = height;
        Pixels = pixels ?? new byte[width * height];
    }

    public int Width { get; }
    public int Height { get; }
    public byte[] Pixels { get; }

    public byte this[int x, int y]
    {
        get => Pixels[y * Width + x];
        set => Pixels[y * Width + x] = value;
    }

    public bool Contains(double x, double y) => x >= 0 && y >= 0 && x <= Width - 1 && y <= Height - 1;

    /// <summary>Bilinear sample at pixel coordinates (pixel centres at integers); clamped at the borders.</summary>
    public double Sample(double x, double y)
    {
        x = Math.Clamp(x, 0, Width - 1);
        y = Math.Clamp(y, 0, Height - 1);
        int x0 = (int)x, y0 = (int)y;
        int x1 = Math.Min(x0 + 1, Width - 1), y1 = Math.Min(y0 + 1, Height - 1);
        double fx = x - x0, fy = y - y0;
        double top = this[x0, y0] * (1 - fx) + this[x1, y0] * fx;
        double bot = this[x0, y1] * (1 - fx) + this[x1, y1] * fx;
        return top * (1 - fy) + bot * fy;
    }

    /// <summary>Mean of a (2r+1)² block around a point (reduces JPEG and sensor noise).</summary>
    public double MeanAround(double x, double y, int r)
    {
        int cx = (int)Math.Round(x), cy = (int)Math.Round(y);
        double sum = 0;
        int n = 0;
        for (int yy = Math.Max(0, cy - r); yy <= Math.Min(Height - 1, cy + r); yy++)
            for (int xx = Math.Max(0, cx - r); xx <= Math.Min(Width - 1, cx + r); xx++) { sum += Pixels[yy * Width + xx]; n++; }
        return n == 0 ? 0 : sum / n;
    }

    /// <summary>Wipes the pixels (calibration footage is not kept).</summary>
    public void Clear() => Array.Clear(Pixels);
}
