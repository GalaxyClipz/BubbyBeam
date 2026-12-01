using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using BubbyBeam.Core.Displays;

namespace BubbyBeam.App.Projection;

/// <summary>Briefly shows a big number and label on a display so the user can tell which screen is the projector.</summary>
public sealed class IdentifyWindow : Window
{
    public IdentifyWindow(DisplayInfo d, int number)
    {
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = new SolidColorBrush(Color.FromArgb(0xC8, 0x05, 0x0A, 0x14));
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        Left = d.X / d.DpiScale;
        Top = d.Y / d.DpiScale;
        Width = d.Width / d.DpiScale;
        Height = d.Height / d.DpiScale;
        var cyan = new SolidColorBrush(Color.FromRgb(0x3F, 0xD8, 0xFF));
        Content = new Border
        {
            BorderBrush = cyan,
            BorderThickness = new Thickness(12),
            Child = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                Children =
                {
                    new TextBlock { Text = number.ToString(), FontSize = 220, FontWeight = FontWeights.Bold, Foreground = cyan, HorizontalAlignment = HorizontalAlignment.Center },
                    new TextBlock { Text = d.DisplayLabel, FontSize = 36, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center },
                },
            },
        };
        var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
        t.Tick += (_, _) => { t.Stop(); Close(); };
        Loaded += (_, _) => t.Start();
    }
}
