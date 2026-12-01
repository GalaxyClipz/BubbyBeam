using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using BubbyBeam.App.Projection;
using BubbyBeam.App.UI.Pages;
using BubbyBeam.Core.Settings;

namespace BubbyBeam.App.UI;

/// <summary>Pages that own timers/resources implement this so they only run while visible.</summary>
public interface IPage
{
    void OnShown();
    void OnHidden();
}

public partial class MainWindow : Window
{
    private readonly ProjectionController _c;
    private readonly Dictionary<string, FrameworkElement> _pages = new();
    private bool _closingForExit;
    private bool _closed;
    private IPage? _current;

    public MainWindow(ProjectionController controller)
    {
        _c = controller;
        InitializeComponent();
        AdvancedSwitch.IsChecked = _c.Settings.Mode == UserMode.Advanced;
        _c.StateChanged += OnStateChanged;
        SourceInitialized += (_, _) => UseDarkTitleBar();
        StateChanged += (_, _) => { if (WindowState == WindowState.Minimized) _current?.OnHidden(); else _current?.OnShown(); };
        IsVisibleChanged += (_, _) => { if (IsVisible) _current?.OnShown(); else _current?.OnHidden(); };
        PreviewKeyDown += OnPreviewKeyDown;
        OnStateChanged(this, EventArgs.Empty);
        Navigate("home");
    }

    public void Navigate(string key)
    {
        _current?.OnHidden();
        if (!_pages.TryGetValue(key, out var page))
        {
            page = key switch
            {
                "mapping" => new MappingPage(_c),
                "studio" => new StudioPage(_c),
                "calibration" => new CalibrationPage(_c),
                "profiles" => new ProfilesPage(_c),
                "settings" => new SettingsPage(_c),
                "diagnostics" => new DiagnosticsPage(_c),
                _ => new HomePage(_c, this),
            };
            _pages[key] = page;
        }
        PageHost.Content = page;
        _current = page as IPage;
        if (IsVisible && WindowState != WindowState.Minimized) _current?.OnShown();
        foreach (var rb in Nav.Children.OfType<RadioButton>())
            if ((string)rb.Tag == key && rb.IsChecked != true) rb.IsChecked = true;
    }

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton { Tag: string key } && IsInitialized && PageHost != null) Navigate(key);
    }

    private void OnStateChanged(object? sender, EventArgs e)
    {
        bool on = _c.IsProjecting;
        bool waiting = _c.ProjectionRequested && !_c.IsProjecting;
        StatusText.Text = _c.IsBypassed ? "Cut-outs hidden" : on ? "On" : waiting ? "Waiting for projector" : "Off";
        StatusDot.Fill = (System.Windows.Media.Brush)FindResource(_c.IsBypassed ? "Danger" : on ? "Ok" : waiting ? "Warn" : "Muted");
        ProjectionButton.Content = _c.ProjectionRequested ? "Stop projection" : "Start projection";
        ProjectionButton.Style = (Style)FindResource(_c.ProjectionRequested ? typeof(Button) : "Primary");
        BypassBanner.Visibility = _c.IsBypassed ? Visibility.Visible : Visibility.Collapsed;
        WarningBanner.Visibility = string.IsNullOrEmpty(_c.Warning) ? Visibility.Collapsed : Visibility.Visible;
        WarningText.Text = _c.Warning ?? "";
    }

    private void ProjectionButton_Click(object sender, RoutedEventArgs e)
    {
        if (_c.ProjectionRequested) _c.StopProjection(); else _c.StartProjection();
    }

    private void Bypass_Click(object sender, RoutedEventArgs e) => _c.SetBypass(false);
    private void DismissWarning_Click(object sender, RoutedEventArgs e) => _c.ClearWarning();

    private void AdvancedSwitch_Changed(object sender, RoutedEventArgs e)
    {
        var mode = AdvancedSwitch.IsChecked == true ? UserMode.Advanced : UserMode.Beginner;
        if (_c.Settings.Mode != mode) _c.UpdateSettings(_c.Settings with { Mode = mode });
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.OriginalSource is TextBox) return; // let text boxes keep their own undo
        bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        bool shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        if (ctrl && e.Key == Key.Z && !shift) { _c.Undo(); e.Handled = true; }
        else if (ctrl && (e.Key == Key.Y || (e.Key == Key.Z && shift))) { _c.Redo(); e.Handled = true; }
        else if (ctrl && e.Key == Key.S) { _c.SaveNow(); e.Handled = true; }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_closingForExit && _c.Settings.MinimizeToTrayOnClose)
        {
            // Close button = hide to tray. Projection keeps running.
            e.Cancel = true;
            Hide();
            App.Current.OnEditorHiddenToTray();
            return;
        }
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        _c.StateChanged -= OnStateChanged;
        _current?.OnHidden();
        foreach (var p in _pages.Values.OfType<IDisposable>()) p.Dispose();
        _pages.Clear();
        base.OnClosed(e);
        // Close button with tray disabled = full exit.
        if (!_closingForExit) App.Current.ExitApplication();
    }

    public void CloseForExit()
    {
        if (_closed) return;
        _closingForExit = true;
        Close();
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    private void UseDarkTitleBar()
    {
        int on = 1;
        var hwnd = new WindowInteropHelper(this).Handle;
        DwmSetWindowAttribute(hwnd, 20 /* DWMWA_USE_IMMERSIVE_DARK_MODE */, ref on, sizeof(int));
    }
}
