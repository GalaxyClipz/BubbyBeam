using System.Diagnostics;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using BubbyBeam.App.Native;
using BubbyBeam.App.Projection;
using BubbyBeam.App.Services;

namespace BubbyBeam.App.UI.Pages;

/// <summary>Live resource numbers (refreshed every 2 s only while visible), display info and recent log.</summary>
public sealed class DiagnosticsPage : UserControl, IPage
{
    private readonly ProjectionController _c;
    private readonly DispatcherTimer _timer;
    private readonly TextBlock _stats = new() { FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 13 };
    private readonly TextBlock _displays = new() { FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 13 };
    private readonly TextBox _log = new() { IsReadOnly = true, Height = 260, FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 12,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, TextWrapping = TextWrapping.NoWrap, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto };
    private TimeSpan _lastCpu;
    private DateTime _lastWall;

    public DiagnosticsPage(ProjectionController c)
    {
        _c = c;
        System.Windows.Automation.AutomationProperties.SetName(_log, "Recent log");
        Content = Ui.PageRoot(
            Ui.H1("Diagnostics"),
            Ui.Muted("Numbers measured from this running copy of BubbyBeam. Useful when something seems slow or wrong."),
            Ui.Card(Ui.Label("This process"), _stats),
            Ui.Card(Ui.Label("Displays"), _displays),
            Ui.Card(Ui.Label("Recent log"), _log,
                Ui.Row(
                    Ui.Button("Open log folder", (_, _) => Process.Start(new ProcessStartInfo("explorer.exe", $"\"{AppPaths.Logs}\"") { UseShellExecute = true }), "Small"),
                    Ui.Button("Copy report", (_, _) => Clipboard.SetText(_stats.Text + "\n\n" + _displays.Text + "\n\n" + _log.Text), "Small"))));
        _timer = new DispatcherTimer(TimeSpan.FromSeconds(2), DispatcherPriority.Background, (_, _) => Refresh(), Dispatcher);
        _timer.Stop();
    }

    public void OnShown()
    {
        using var p = Process.GetCurrentProcess();
        _lastCpu = p.TotalProcessorTime;
        _lastWall = DateTime.UtcNow;
        Refresh();
        _timer.Start();
    }

    public void OnHidden() => _timer.Stop();

    private void Refresh()
    {
        using var p = Process.GetCurrentProcess();
        p.Refresh();
        var now = DateTime.UtcNow;
        var cpu = p.TotalProcessorTime;
        double cpuPct = (cpu - _lastCpu).TotalMilliseconds / Math.Max(1, (now - _lastWall).TotalMilliseconds) / Environment.ProcessorCount * 100;
        _lastCpu = cpu; _lastWall = now;
        uint gdi = Win32.GetGuiResources(p.Handle, 0), user = Win32.GetGuiResources(p.Handle, 1);
        var ov = _c.Overlay;
        var sb = new StringBuilder();
        sb.AppendLine($"Version          {typeof(App).Assembly.GetName().Version}");
        sb.AppendLine($"Uptime           {now - App.Current.StartedUtc:hh\\:mm\\:ss}");
        sb.AppendLine($"CPU (avg 2 s)    {cpuPct:0.0} % of all cores (includes this page's own refresh)");
        sb.AppendLine($"Working set      {p.WorkingSet64 / 1048576.0:0.0} MB");
        sb.AppendLine($"Private memory   {p.PrivateMemorySize64 / 1048576.0:0.0} MB");
        sb.AppendLine($"Managed heap     {GC.GetTotalMemory(false) / 1048576.0:0.0} MB");
        sb.AppendLine($"Handles          {p.HandleCount}    GDI {gdi}    USER {user}    Threads {p.Threads.Count}");
        sb.AppendLine($"Projection       {(_c.IsProjecting ? "on" : _c.ProjectionRequested ? "waiting for projector" : "off")}{(_c.IsBypassed ? " (bypass)" : "")}");
        sb.AppendLine($"Overlay          {(ov == null ? "none" : $"hwnd 0x{ov.Handle.ToInt64():X}, redraws {ov.RebuildCount}, blocks input {ov.BlocksInput}")}");
        var gpu = _c.SurfaceWindow;
        sb.AppendLine($"GPU content      {(gpu == null ? "none (no visible content)" : $"renders {gpu.RenderCount} (+{gpu.TickRenders} animated), last {gpu.LastRenderMs:0.0} ms, textures {gpu.TextureBytes / 1024} KB, animating {(gpu.IsTicking ? $"yes @ ≤{gpu.EffectiveFrameRate} fps{(gpu.FrameRateReduced ? $" (adaptive: reduced from {gpu.FrameRate}, frames were slow)" : "")}" : "no")}, wall texture {gpu.WallTextureBytes / 1048576.0:0.0} MB")}");
        if (gpu != null)
            foreach (var d in gpu.DynamicSources)
            {
                var name = _c.Profile.Sources.FirstOrDefault(x => x.Id == d.Id)?.Name ?? d.Id.ToString();
                sb.AppendLine($"  • {name,-28} {d.State,-12} frames {d.FramesShown}");
            }
        sb.AppendLine($"Shader cache     {Rendering.ShaderCache.CompileCount} compiled this run, {Rendering.ShaderCache.DiskHits} loaded from disk");
        sb.AppendLine($"Quality preset   {_c.Settings.Quality} (media ≤ {_c.Settings.MediaFrameRate} fps)");
        sb.AppendLine($"Render tier      {RenderCapability.Tier >> 16} (2 = full GPU acceleration)");
        sb.AppendLine($"Emergency hotkey {(App.Current.Hotkeys?.IsRegistered == true ? "registered" : "NOT registered (in use by another app)")}");
        sb.Append($"Data folder      {AppPaths.Root}");
        _stats.Text = sb.ToString();

        var ds = new StringBuilder();
        foreach (var d in _c.Displays.Current)
        {
            bool target = _c.TargetDisplay?.GdiName == d.GdiName;
            ds.AppendLine($"{(target ? "▶" : " ")} {d.GdiName,-14} {d.FriendlyName,-24} {d.Width}x{d.Height} @({d.X},{d.Y}) scale {d.DpiScale * 100:0}% rot {d.RotationDegrees}° {d.RefreshHz}Hz{(d.IsPrimary ? " primary" : "")}");
        }
        ds.Append($"Display changes seen: {_c.Displays.ChangeCount}");
        _displays.Text = ds.ToString();

        var tail = Log.Tail();
        _log.Text = string.Join(Environment.NewLine, tail.Skip(Math.Max(0, tail.Count - 80)));
        _log.ScrollToEnd();
    }
}
