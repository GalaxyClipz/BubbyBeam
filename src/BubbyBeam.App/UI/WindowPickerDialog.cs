using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using BubbyBeam.App.Rendering;
using BubbyBeam.App.UI.Pages;
using BubbyBeam.Core.Mapping;

namespace BubbyBeam.App.UI;

/// <summary>Pick an open application window to show live on the projector. Display-only.</summary>
public sealed class WindowPickerDialog : Window
{
    private readonly ListBox _list = new() { MinHeight = 320 };
    private readonly Image _preview = new() { Stretch = Stretch.Uniform, MaxHeight = 300 };
    private readonly TextBlock _previewNote;
    private readonly Button _ok;

    public WindowPickerDialog()
    {
        Title = "Choose an app window";
        Width = 900; Height = 600; MinWidth = 700; MinHeight = 460;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = (Brush)FindResource("WindowBg");
        Foreground = (Brush)FindResource("Text");
        FontFamily = (FontFamily)FindResource("UiFont");
        FontSize = 15;
        ShowInTaskbar = false;

        _previewNote = Ui.Muted("Pick a window on the left to see a preview.", 0);
        _ok = Ui.Button("Show this window", (_, _) => { DialogResult = true; }, "Primary");
        _ok.IsEnabled = false;
        var cancel = Ui.Button("Cancel", (_, _) => { DialogResult = false; });
        var refresh = Ui.Button("Refresh list", (_, _) => Fill(), "Small");
        AutomationProperties.SetName(_list, "Open windows");

        var left = new DockPanel { Margin = new Thickness(0, 0, 16, 0) };
        var leftTop = Ui.Row(refresh);
        DockPanel.SetDock(leftTop, Dock.Bottom);
        left.Children.Add(leftTop);
        left.Children.Add(_list);

        var right = new StackPanel();
        right.Children.Add(Ui.Label("Preview"));
        right.Children.Add(new Border { BorderBrush = (Brush)FindResource("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(6), Child = _preview, MinHeight = 160 });
        right.Children.Add(_previewNote);
        right.Children.Add(Ui.Muted("The real app keeps running where it is — the projector shows a live copy. Clicks on the projected copy do not reach the app. " +
                                    "Some apps (e.g. streaming services with protected video) do not allow capture; BubbyBeam will say so.", 0));

        var grid = new Grid { Margin = new Thickness(20) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var header = new StackPanel { Children = { Ui.H2("Show an app window on the projector"), Ui.Muted("Choose a window. It does not need to be on the projector screen.", 10) } };
        Grid.SetColumnSpan(header, 2);
        grid.Children.Add(header);
        Grid.SetRow(left, 1); grid.Children.Add(left);
        Grid.SetRow(right, 1); Grid.SetColumn(right, 1); grid.Children.Add(right);
        var buttons = Ui.Row(_ok, cancel);
        buttons.HorizontalAlignment = HorizontalAlignment.Right;
        Grid.SetRow(buttons, 2); Grid.SetColumnSpan(buttons, 2); grid.Children.Add(buttons);
        Content = grid;

        _list.SelectionChanged += (_, _) => OnSelected();
        _list.MouseDoubleClick += (_, _) => { if (Selected != IntPtr.Zero) DialogResult = true; };
        Fill();
    }

    public IntPtr Selected => _list.SelectedItem is ListBoxItem { Tag: WindowCandidate c } ? new IntPtr(c.Handle) : IntPtr.Zero;

    private void Fill()
    {
        _list.Items.Clear();
        foreach (var c in WindowList.Capturable().OrderBy(c => c.ProcessName, StringComparer.CurrentCultureIgnoreCase).ThenBy(c => c.Title))
        {
            var item = new ListBoxItem
            {
                Tag = c,
                Content = new StackPanel
                {
                    Children =
                    {
                        new TextBlock { Text = c.Title, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap },
                        new TextBlock { Text = c.ProcessName, FontSize = 12, Foreground = (Brush)FindResource("Muted") },
                    },
                },
            };
            AutomationProperties.SetName(item, c.Title);
            _list.Items.Add(item);
        }
        if (_list.Items.Count == 0) _previewNote.Text = "No other app windows are open.";
    }

    private void OnSelected()
    {
        var h = Selected;
        _ok.IsEnabled = h != IntPtr.Zero;
        if (h == IntPtr.Zero) return;
        bool protectedWin = WindowList.GetWindowDisplayAffinity(h, out uint a) && a != 0;
        _preview.Source = protectedWin ? null : MediaInfo.WindowSnapshot(h);
        _previewNote.Text = protectedWin ? "This app does not allow capture. It would show as nothing on the projector."
            : WindowList.IsIconic(h) ? "This window is minimised; restore it to show it live."
            : _preview.Source == null ? "No preview available, but it can still be captured." : "";
    }
}
