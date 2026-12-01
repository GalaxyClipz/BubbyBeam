using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using BubbyBeam.Core.Calibration;
using BubbyBeam.Core.Displays;

namespace BubbyBeam.App.Calibration;

/// <summary>Full-screen calibration patterns on the projector, drawn pixel-exact at the display's native size. Esc closes it.</summary>
public sealed class PatternWindowDisplay : IPatternDisplay
{
    private readonly Dispatcher _dispatcher;
    private readonly DisplayInfo _display;
    private Window? _window;
    private Image? _image;

    public PatternWindowDisplay(Dispatcher dispatcher, DisplayInfo display)
    {
        _dispatcher = dispatcher;
        _display = display;
    }

    /// <summary>Raised (UI thread) when the user closes the pattern with Esc.</summary>
    public event EventHandler? ClosedByUser;

    public async Task ShowAsync(CheckerPattern? pattern)
    {
        await _dispatcher.InvokeAsync(() =>
        {
            if (_window == null)
            {
                var d = _display;
                _image = new Image { Stretch = Stretch.Fill };
                RenderOptions.SetBitmapScalingMode(_image, BitmapScalingMode.NearestNeighbor);
                _window = new Window
                {
                    WindowStyle = WindowStyle.None,
                    ResizeMode = ResizeMode.NoResize,
                    Background = Brushes.Black,
                    Topmost = true,
                    ShowInTaskbar = false,
                    ShowActivated = false,
                    Left = d.X / d.DpiScale,
                    Top = d.Y / d.DpiScale,
                    Width = d.Width / d.DpiScale,
                    Height = d.Height / d.DpiScale,
                    Content = _image,
                    Cursor = Cursors.None,
                    Title = "BubbyBeam calibration pattern",
                };
                _window.KeyDown += (_, e) => { if (e.Key == Key.Escape) { Hide(); ClosedByUser?.Invoke(this, EventArgs.Empty); } };
                _window.Show();
            }
            _image!.Source = Render(pattern, Math.Max(1, _display.Width), Math.Max(1, _display.Height));
        });
        // Let WPF actually put the new picture on screen before the camera is asked.
        await _dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
    }

    public void Hide()
    {
        if (!_dispatcher.CheckAccess()) { _dispatcher.BeginInvoke(Hide); return; }   // never block: exit may be waiting on the UI thread
        _window?.Close();
        _window = null;
        _image = null;
    }

    internal static BitmapSource Render(CheckerPattern? p, int w, int h)
    {
        var px = new byte[w * h];
        if (p != null)
        {
            var row = new byte[w];
            for (int y = 0; y < h; y++)
            {
                double v = (y + 0.5) / h;
                for (int x = 0; x < w; x++) row[x] = p.IsWhite((x + 0.5) / w, v) ? (byte)255 : (byte)0;
                Buffer.BlockCopy(row, 0, px, y * w, w);
            }
        }
        var bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Gray8, null, px, w);
        bmp.Freeze();
        return bmp;
    }
}
