using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using BubbyBeam.Core.Displays;
using Drawing = System.Drawing;
using Imaging = System.Drawing.Imaging;

namespace BubbyBeam.App.Services;

/// <summary>
/// Low-rate thumbnail of a display for the editor preview only (never part of the projection output).
/// Runs only while the editor page is visible; buffers are reused so it does not churn memory.
/// </summary>
public sealed class ScreenPreview : IDisposable
{
    public const int MaxWidth = 640;
    private readonly DispatcherTimer _timer;
    private DisplayInfo? _display;
    private Drawing.Bitmap? _full;
    private Drawing.Bitmap? _small;
    private WriteableBitmap? _output;

    public ScreenPreview(Dispatcher dispatcher, TimeSpan interval)
    {
        _timer = new DispatcherTimer(interval, DispatcherPriority.Background, (_, _) => Capture(), dispatcher);
        _timer.Stop();
    }

    public event Action<BitmapSource?>? FrameReady;

    public int FramesCaptured { get; private set; }
    public bool IsRunning => _timer.IsEnabled;

    public void Start(DisplayInfo? display)
    {
        if (display != _display) ReleaseBuffers();
        _display = display;
        if (display == null) { Stop(); FrameReady?.Invoke(null); return; }
        Capture();
        _timer.Start();
    }

    public void Stop() => _timer.Stop();

    private void Capture()
    {
        var d = _display;
        if (d == null || d.Width <= 0 || d.Height <= 0) return;
        try
        {
            int sw = Math.Min(MaxWidth, d.Width);
            int sh = Math.Max(1, (int)Math.Round((double)d.Height * sw / d.Width));
            if (_full == null || _full.Width != d.Width || _full.Height != d.Height)
            {
                _full?.Dispose();
                _full = new Drawing.Bitmap(d.Width, d.Height, Imaging.PixelFormat.Format32bppRgb);
            }
            if (_small == null || _small.Width != sw || _small.Height != sh)
            {
                _small?.Dispose();
                _small = new Drawing.Bitmap(sw, sh, Imaging.PixelFormat.Format32bppRgb);
                _output = new WriteableBitmap(sw, sh, 96, 96, PixelFormats.Bgr32, null);
            }
            using (var g = Drawing.Graphics.FromImage(_full))
                g.CopyFromScreen(d.X, d.Y, 0, 0, new Drawing.Size(d.Width, d.Height), Drawing.CopyPixelOperation.SourceCopy);
            using (var g = Drawing.Graphics.FromImage(_small))
            {
                g.InterpolationMode = Drawing.Drawing2D.InterpolationMode.Bilinear;
                g.DrawImage(_full, 0, 0, sw, sh);
            }
            var data = _small.LockBits(new Drawing.Rectangle(0, 0, sw, sh), Imaging.ImageLockMode.ReadOnly, Imaging.PixelFormat.Format32bppRgb);
            try
            {
                _output!.WritePixels(new Int32Rect(0, 0, sw, sh), data.Scan0, data.Stride * sh, data.Stride);
            }
            finally
            {
                _small.UnlockBits(data);
            }
            FramesCaptured++;
            FrameReady?.Invoke(_output);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or ArgumentException or InvalidOperationException)
        {
            // Secure desktop (UAC / lock screen) or display mid-change: skip this frame.
            Log.Warn($"Preview capture skipped: {ex.Message}");
        }
    }

    private void ReleaseBuffers()
    {
        _full?.Dispose(); _full = null;
        _small?.Dispose(); _small = null;
        _output = null;
    }

    public void Dispose()
    {
        _timer.Stop();
        ReleaseBuffers();
    }
}
