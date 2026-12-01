using System.Windows.Controls;
using BubbyBeam.App.Projection;
using BubbyBeam.App.Services;
using BubbyBeam.Core.Settings;

namespace BubbyBeam.App.UI.Pages;

public sealed class SettingsPage : UserControl, IPage
{
    private readonly ProjectionController _c;
    private readonly StackPanel _body = new();

    public SettingsPage(ProjectionController c)
    {
        _c = c;
        Content = Ui.PageRoot(Ui.H1("Settings"), _body);
        Build();
    }

    public void OnShown() => Build();
    public void OnHidden() { }

    private void Set(Func<AppSettings, AppSettings> f) => _c.UpdateSettings(f(_c.Settings));

    private void Build()
    {
        var s = _c.Settings;
        _body.Children.Clear();
        _body.Children.Add(Ui.Card(
            Ui.Label("Projection"),
            Ui.Switch("Block clicks inside cut-outs", s.BlockMouseInMasks, v => Set(x => x with { BlockMouseInMasks = v }),
                "On: clicking a black cut-out does nothing, so you can't click hidden desktop items. Off: clicks go straight through."),
            Ui.Switch("Pictures are solid (the mouse bumps them)", s.SolidDecorations, v => Set(x => x with { SolidDecorations = v }),
                "On: the pointer stops at framed pictures, clocks and shelves like at a real object, and gives them a push so they swing. Holding a mouse button always lets it through. Off: the pointer passes over them (they still swing)."),
            Ui.Switch("Control apps in frames (like a second monitor)", s.ControlAppsInFrames, v => Set(x => x with { ControlAppsInFrames = v }),
                "On: point at a live app window on the wall to click, scroll and type in it. Those frames are then not solid. Works with most apps (browsers, Explorer); a few ignore it."),
            Ui.Switch("Start projection when BubbyBeam opens", s.StartProjectionOnLaunch, v => Set(x => x with { StartProjectionOnLaunch = v })),
            Ui.Muted($"Emergency hotkey: {HotkeyService.EmergencyHotkeyText} hides all cut-outs and lets the mouse through everywhere." +
                     (App.Current.Hotkeys?.IsRegistered == false ? "  ⚠ Another program already uses this key — use the tray menu instead." : ""), 0)));
        _body.Children.Add(Ui.Card(
            Ui.Label("Window"),
            Ui.Switch("Closing the window keeps BubbyBeam in the tray", s.MinimizeToTrayOnClose, v => Set(x => x with { MinimizeToTrayOnClose = v }),
                "On: the X button hides the window and projection continues. Off: the X button quits BubbyBeam completely."),
            Ui.Switch("Start with Windows", s.LaunchAtStartup, v => Set(x => x with { LaunchAtStartup = v }),
                "Adds BubbyBeam to your personal sign-in list (no service, no scheduled task). It starts in the tray."),
            Ui.Switch("Show beginner guidance", s.ShowGuidance, v => Set(x => x with { ShowGuidance = v }))));
        _body.Children.Add(Ui.Card(
            Ui.Label("Browsers on the projector"),
            Ui.Muted("Browsers stop drawing a window that is fully covered, so a projected video freezes when another app is on top. BubbyBeam can switch that off for Firefox (it asks first and changes one line in Firefox's user.js).", 8),
            Ui.Row(
                Ui.Button("Fix for Firefox…", (_, _) => Services.BrowserFix.AskAndApply(System.Windows.Window.GetWindow(this)), "Small"),
                Ui.Button("Undo the Firefox change", (_, _) =>
                {
                    int n = 0;
                    try { n = Services.BrowserFix.UndoFirefox(); }
                    catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) { Services.Log.Warn("Undo Firefox fix: " + ex.Message); }
                    System.Windows.MessageBox.Show(System.Windows.Window.GetWindow(this)!, n > 0 ? "Removed. Restart Firefox." : "Nothing to undo.", "BubbyBeam");
                }, "Small"))));
        var fps = new ComboBox { Margin = new System.Windows.Thickness(0, 4, 0, 10), Width = 260, HorizontalAlignment = System.Windows.HorizontalAlignment.Left };
        System.Windows.Automation.AutomationProperties.SetName(fps, "Media frame rate");
        int[] rates = [15, 30, 60];
        foreach (var r in rates) fps.Items.Add(r switch { 15 => "15 fps — lightest", 30 => "30 fps — recommended", _ => "60 fps — smoothest, more GPU" });
        fps.SelectedIndex = Math.Max(0, Array.IndexOf(rates, s.MediaFrameRate));
        fps.SelectionChanged += (_, _) => Set(x => x with { MediaFrameRate = rates[fps.SelectedIndex] });
        ComboBox Limit(string name, int value, Func<AppSettings, int, AppSettings> f)
        {
            var cb = new ComboBox { Margin = new System.Windows.Thickness(0, 4, 0, 10), Width = 120, HorizontalAlignment = System.Windows.HorizontalAlignment.Left };
            System.Windows.Automation.AutomationProperties.SetName(cb, name);
            for (int i = 1; i <= 8; i++) cb.Items.Add(i.ToString());
            cb.SelectedIndex = Math.Clamp(value, 1, 8) - 1;
            cb.SelectionChanged += (_, _) => Set(x => f(x, cb.SelectedIndex + 1));
            return cb;
        }
        var quality = new ComboBox { Margin = new System.Windows.Thickness(0, 4, 0, 10), Width = 320, HorizontalAlignment = System.Windows.HorizontalAlignment.Left };
        System.Windows.Automation.AutomationProperties.SetName(quality, "Quality preset");
        quality.Items.Add("Light — 15 fps, half-size wall (lightest)");
        quality.Items.Add("Balanced — 30 fps (recommended)");
        quality.Items.Add("High — 60 fps, full-size wall on 4K");
        quality.SelectedIndex = (int)s.Quality;
        quality.SelectionChanged += (_, _) =>
        {
            var q = (RenderQuality)quality.SelectedIndex;
            Set(x => x with { Quality = q, MediaFrameRate = q.FrameRate() });
            fps.SelectedIndex = Math.Max(0, Array.IndexOf(rates, q.FrameRate()));
        };
        _body.Children.Add(Ui.Card(
            Ui.Label("Quality"),
            Ui.Muted("How much work the projector picture may cost. If frames get slow, BubbyBeam lowers the frame rate by itself " +
                     "and raises it again later (adaptive quality), so your desktop stays smooth.", 4),
            quality));
        _body.Children.Add(Ui.Card(
            Ui.Label("Videos, GIFs and live windows"),
            Ui.Muted("Highest frame rate used for moving content on the projector. Lower = less work for your PC and graphics card.", 4),
            fps,
            Ui.Muted("Most live app windows at once", 0), Limit("Live window limit", s.MaxLiveWindows, (x, v) => x with { MaxLiveWindows = v }),
            Ui.Muted("Most videos at once", 0), Limit("Video limit", s.MaxVideos, (x, v) => x with { MaxVideos = v }),
            Ui.Muted("Defaults (4 + 4) suit a 4 GB graphics card such as a GTX 1650 Super.", 0)));
        _body.Children.Add(Ui.Card(
            Ui.Label("Mode"),
            Ui.Switch("Advanced mode", s.Mode == UserMode.Advanced, v => Set(x => x with { Mode = v ? UserMode.Advanced : UserMode.Beginner }),
                "Shows groups, point editing and detailed controls. Switching never loses your work.")));
    }
}
