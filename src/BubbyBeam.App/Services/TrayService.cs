using System.Windows;
using BubbyBeam.App.Projection;
using WinForms = System.Windows.Forms;

namespace BubbyBeam.App.Services;

/// <summary>Notification-area icon and menu. Disposed on exit so no ghost icon remains.</summary>
public sealed class TrayService : IDisposable
{
    private readonly WinForms.NotifyIcon _icon;
    private readonly ProjectionController _controller;
    private readonly WinForms.ToolStripMenuItem _projection;
    private readonly WinForms.ToolStripMenuItem _bypass;
    private readonly WinForms.ToolStripMenuItem _passThrough;
    private readonly System.Drawing.Icon _iconImage;
    private bool _balloonShown;

    public TrayService(ProjectionController controller, Action showEditor, Action exit)
    {
        _controller = controller;
        var res = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/BubbyBeam.ico"))
                  ?? throw new InvalidOperationException("Tray icon resource missing.");
        using (var s = res.Stream) _iconImage = new System.Drawing.Icon(s, 32, 32);

        var menu = new WinForms.ContextMenuStrip();
        var open = new WinForms.ToolStripMenuItem("Open BubbyBeam", null, (_, _) => showEditor()) { Font = new System.Drawing.Font(WinForms.Control.DefaultFont, System.Drawing.FontStyle.Bold) };
        _projection = new WinForms.ToolStripMenuItem("Projection on", null, (_, _) =>
        {
            if (_controller.ProjectionRequested) _controller.StopProjection(); else _controller.StartProjection();
        });
        _bypass = new WinForms.ToolStripMenuItem($"Hide cut-outs (emergency)    {HotkeyService.EmergencyHotkeyText}", null, (_, _) => _controller.ToggleBypass());
        _passThrough = new WinForms.ToolStripMenuItem("Let clicks through cut-outs", null, (_, _) =>
            _controller.UpdateSettings(_controller.Settings with { BlockMouseInMasks = !_controller.Settings.BlockMouseInMasks }));
        var exitItem = new WinForms.ToolStripMenuItem("Exit BubbyBeam", null, (_, _) => exit());
        menu.Items.AddRange([open, new WinForms.ToolStripSeparator(), _projection, _bypass, _passThrough, new WinForms.ToolStripSeparator(), exitItem]);

        _icon = new WinForms.NotifyIcon
        {
            Icon = _iconImage,
            Text = "BubbyBeam",
            ContextMenuStrip = menu,
            Visible = true,
        };
        _icon.MouseClick += (_, e) => { if (e.Button == WinForms.MouseButtons.Left) showEditor(); };
        _controller.StateChanged += OnStateChanged;
        OnStateChanged(this, EventArgs.Empty);
    }

    private void OnStateChanged(object? sender, EventArgs e)
    {
        _projection.Checked = _controller.ProjectionRequested;
        _bypass.Checked = _controller.IsBypassed;
        _passThrough.Checked = !_controller.Settings.BlockMouseInMasks;
        string state = _controller.IsBypassed ? "cut-outs hidden" : _controller.IsProjecting ? "projecting" : _controller.ProjectionRequested ? "waiting for projector" : "off";
        string text = $"BubbyBeam — {state}";
        _icon.Text = text.Length > 63 ? text[..63] : text;
    }

    /// <summary>One-time hint when the editor is closed to the tray.</summary>
    public void ShowStillRunningHint()
    {
        if (_balloonShown) return;
        _balloonShown = true;
        _icon.ShowBalloonTip(4000, "BubbyBeam is still running",
            "Projection keeps going. Click the tray icon to open BubbyBeam, or right-click → Exit to quit completely.", WinForms.ToolTipIcon.Info);
    }

    public void Dispose()
    {
        _controller.StateChanged -= OnStateChanged;
        _icon.Visible = false;
        _icon.ContextMenuStrip?.Dispose();
        _icon.Dispose();
        _iconImage.Dispose();
    }
}
