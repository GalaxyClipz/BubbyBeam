using System.Windows;
using System.Windows.Controls;
using BubbyBeam.App.Projection;
using BubbyBeam.App.Services;
using BubbyBeam.Core.Profiles;

namespace BubbyBeam.App.UI.Pages;

public sealed class HomePage : UserControl, IDisposable
{
    private readonly ProjectionController _c;
    private readonly TextBlock _projector = Ui.Text("");
    private readonly TextBlock _profile = Ui.Text("");
    private readonly TextBlock _masks = Ui.Text("");
    private readonly TextBlock _status = Ui.Text("");
    private readonly StackPanel _modes = new();

    public HomePage(ProjectionController c, MainWindow shell)
    {
        _c = c;
        var safe = new Border();
        if (App.Current?.SafeStartReason is string why)
        {
            var start = Ui.Button("Start projection", (_, _) => { _c.StartProjection(); safe.Visibility = Visibility.Collapsed; }, "Primary");
            safe.Child = Ui.Card(Ui.Badge("SAFE START", "Warn"), Ui.Text(why), Ui.Row(start, Ui.Button("Open Diagnostics", (_, _) => shell.Navigate("diagnostics"))));
        }
        Content = Ui.PageRoot(
            Ui.H1("Welcome to BubbyBeam"),
            Ui.Muted("Project your normal Windows desktop onto a wall and cut out the desk, monitors and furniture so nothing is projected onto them."),
            safe,
            Ui.Card(
                Ui.Label("Status"),
                _status, _projector, _profile, _masks,
                Ui.Row(
                    Ui.Button("Set up my cut-outs", (_, _) => shell.Navigate("mapping"), "Primary", "Opens the step-by-step cut-out editor."),
                    Ui.Button("Choose a saved setup", (_, _) => shell.Navigate("profiles")))),
            Ui.Card(
                Ui.Label("Projection mode"),
                Ui.Muted("What appears on the projector. Cut-outs always stay on top in every mode.", 8),
                _modes),
            Ui.Card(
                Ui.Label("Good to know"),
                Ui.Bullet("Closing this window keeps the projection running. Use the tray icon (bottom-right, near the clock) to reopen or to exit completely."),
                Ui.Bullet($"Emergency: press {HotkeyService.EmergencyHotkeyText} at any time to hide all cut-outs and let the mouse through everywhere. Press again to bring them back."),
                Ui.Bullet("Clicks inside a cut-out are blocked so you don't click hidden things by accident. You can turn that off in Settings."),
                Ui.Bullet("Games: borderless or windowed games show the cut-outs. Exclusive full-screen games take over the display and Windows does not show any overlay on top — switch the game to borderless.")));
        _c.StateChanged += Refresh;
        Refresh(this, EventArgs.Empty);
    }

    private void Refresh(object? sender, EventArgs e)
    {
        _status.Text = _c.IsBypassed ? "Cut-outs are hidden (emergency mode)." :
            _c.IsProjecting ? "Projection is ON." : _c.ProjectionRequested ? "Waiting for the projector to be connected…" : "Projection is off.";
        _projector.Text = "Projector: " + (_c.TargetDisplay?.DisplayLabel ?? "not selected");
        _profile.Text = "Setup: " + _c.Profile.Name;
        _masks.Text = $"Cut-outs: {_c.Profile.Masks.Count}";

        _modes.Children.Clear();
        AddMode(ProjectionMode.DesktopMapping, "Desktop Mapping", "Your real desktop with cut-outs. Lightest on your PC.", available: true);
        AddMode(ProjectionMode.WallIllusion, "Wall Illusion", "A rendered wall with framed pictures, clock and shelf fills the projector.", available: true);
        AddMode(ProjectionMode.Hybrid, "Hybrid", "Your desktop stays; framed pictures and shadows are added on top.", available: true);
    }

    private void AddMode(ProjectionMode mode, string title, string desc, bool available)
    {
        var rb = new RadioButton
        {
            GroupName = "mode",
            IsChecked = _c.Profile.Mode == mode,
            IsEnabled = available,
            Style = (Style)FindResource("Nav"),
            Height = double.NaN,
            Margin = new Thickness(0, 0, 0, 6),
            Content = new StackPanel
            {
                Margin = new Thickness(0, 8, 0, 8),
                Children =
                {
                    new TextBlock { Text = title, FontWeight = FontWeights.SemiBold },
                    new TextBlock { Text = desc, FontSize = 13, Style = (Style)FindResource("MutedText") },
                },
            },
        };
        System.Windows.Automation.AutomationProperties.SetName(rb, title);
        System.Windows.Automation.AutomationProperties.SetHelpText(rb, desc);
        rb.Checked += (_, _) => _c.SetMode(mode);
        _modes.Children.Add(rb);
    }

    public void Dispose() => _c.StateChanged -= Refresh;
}
