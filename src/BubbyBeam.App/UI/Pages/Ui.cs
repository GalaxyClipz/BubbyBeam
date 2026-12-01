using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace BubbyBeam.App.UI.Pages;

/// <summary>Tiny builders so code-built pages use the same HUD styles as XAML.</summary>
internal static class Ui
{
    private static T R<T>(string key) => (T)Application.Current.FindResource(key);

    public static ScrollViewer PageRoot(params UIElement[] children)
    {
        var sp = new StackPanel { Margin = new Thickness(28, 22, 28, 22), MaxWidth = 1100, HorizontalAlignment = HorizontalAlignment.Left };
        foreach (var c in children) sp.Children.Add(c);
        return new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = sp };
    }

    public static TextBlock H1(string t) => new() { Text = t, Style = R<Style>("H1") };
    public static TextBlock H2(string t) => new() { Text = t, Style = R<Style>("H2") };
    public static TextBlock Label(string t) => new() { Text = t.ToUpperInvariant(), Style = R<Style>("Label") };
    public static TextBlock Muted(string t, double bottom = 12) => new() { Text = t, Style = R<Style>("MutedText"), Margin = new Thickness(0, 0, 0, bottom) };
    public static TextBlock Text(string t, double bottom = 8) => new() { Text = t, Margin = new Thickness(0, 0, 0, bottom) };

    public static Border Card(params UIElement[] children)
    {
        var sp = new StackPanel();
        foreach (var c in children) sp.Children.Add(c);
        return new Border { Style = R<Style>("Card"), Child = sp };
    }

    public static Button Button(string text, RoutedEventHandler click, string? style = null, string? tip = null)
    {
        var b = new Button { Content = text, Margin = new Thickness(0, 0, 8, 8), ToolTip = tip };
        if (style != null) b.Style = R<Style>(style);
        b.Click += click;
        return b;
    }

    public static CheckBox Switch(string text, bool value, Action<bool> changed, string? tip = null)
    {
        var cb = new CheckBox { Content = text, IsChecked = value, Style = R<Style>("Switch"), ToolTip = tip };
        cb.Click += (_, _) => changed(cb.IsChecked == true);
        return cb;
    }

    public static WrapPanel Row(params UIElement[] children)
    {
        var w = new WrapPanel();
        foreach (var c in children) w.Children.Add(c);
        return w;
    }

    public static Border Badge(string text, string brushKey) => new()
    {
        BorderBrush = R<Brush>(brushKey),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(10),
        Padding = new Thickness(10, 2, 10, 3),
        Margin = new Thickness(0, 0, 0, 10),
        HorizontalAlignment = HorizontalAlignment.Left,
        Child = new TextBlock { Text = text, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = R<Brush>(brushKey) },
    };

    public static TextBlock Bullet(string t) => new() { Text = "•  " + t, Margin = new Thickness(4, 0, 0, 6) };
}
