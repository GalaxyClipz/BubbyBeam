using System.IO;
using System.Net.Sockets;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using BubbyBeam.App.Calibration;
using BubbyBeam.App.Projection;
using BubbyBeam.App.Services;
using BubbyBeam.Core.Calibration;
using BubbyBeam.Core.Geometry;
using BubbyBeam.Core.Mapping;
using QRCoder;

namespace BubbyBeam.App.UI.Pages;

/// <summary>
/// iPhone calibration: explain → start private server + QR → phone connects (live preview) → project patterns and
/// photograph them → review and correct → apply or cancel. The server only exists between Start and the end of the
/// review; leaving with Cancel, Apply, an error or app exit always tears it down and wipes the pictures.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "Session and token are released in EndSessionAsync on every exit path; app exit uses CalibrationSession.StopAll.")]
public sealed class CalibrationPage : UserControl, IPage
{
    private readonly ProjectionController _c;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private CalibrationSession? _session;
    private CertificateAuthority? _ca;
    private PatternWindowDisplay? _display;
    private CancellationTokenSource? _cts;
    private IReadOnlyList<LanAddress> _addresses = Array.Empty<LanAddress>();
    private LanAddress? _chosen;
    private string? _notice;
    private bool _previewBusy, _visible, _capturing;
    private Image? _preview;
    private TextBlock? _previewNote, _countdown;
    private Vec2[] _corners = Array.Empty<Vec2>();
    private readonly HashSet<int> _selected = new();
    private int _lastAdded;

    public CalibrationPage(ProjectionController c)
    {
        _c = c;
        _timer.Tick += (_, _) => Tick();
        ShowIntro();
    }

    public void OnShown() { _visible = true; if (_session != null) _timer.Start(); }
    public void OnHidden() { _visible = false; _timer.Stop(); }

    private static T R<T>(string key) => (T)Application.Current.FindResource(key);

    // ------------------------------------------------------------------ 1. intro

    private void ShowIntro()
    {
        _addresses = LanAddress.Find();
        if (_chosen == null || !_addresses.Contains(_chosen)) _chosen = _addresses.Count > 0 ? _addresses[0] : null;
        var items = new List<UIElement>
        {
            Ui.H1("Calibration"),
            Ui.Badge("NEW IN 0.5 — NOT YET TESTED WITH A REAL IPHONE", "Warn"),
            Ui.Muted("Use your iPhone camera to find the projected picture on the wall and objects in front of it (TV, shelf, door frame). BubbyBeam suggests cut-outs; you check them before anything is saved."),
        };
        if (_notice != null) items.Add(Ui.Card(new TextBlock { Text = _notice, Foreground = R<Brush>("Warn"), TextWrapping = TextWrapping.Wrap }));
        items.Add(Ui.Card(
            Ui.Label("What happens"),
            Ui.Bullet("Start: BubbyBeam starts a small private server on this PC (home network only) and shows a QR code."),
            Ui.Bullet("Scan it with the iPhone Camera app. Safari opens a page that asks for the camera."),
            Ui.Bullet("BubbyBeam shows 7 black-and-white test patterns on the projector (about 8 seconds) while the phone takes pictures."),
            Ui.Bullet("This PC analyses the pictures. Nothing is uploaded anywhere; pictures are never saved and are wiped when you leave the result screen."),
            Ui.Bullet("You check the outline and the suggested cut-outs, then Apply or Cancel. Either way the camera page stops and the server shuts down.")));
        items.Add(Ui.Card(
            Ui.Label("Two one-time steps you should know about"),
            Ui.Text("1. iPhone certificate. Safari only allows the camera on secure (HTTPS) pages and refuses home-made certificates unless you trust them. The first time, the phone shows you how to:"),
            Ui.Bullet("download and install a small BubbyBeam certificate profile, and"),
            Ui.Bullet("switch it on in Settings › General › About › Certificate Trust Settings."),
            Ui.Muted("The certificate is made on this PC, can only vouch for home-network addresses (10.x, 172.16–31.x, 192.168.x) — never for a real website — and its key never leaves this PC (stored encrypted for your Windows account). Remove it any time on the phone in Settings › General › VPN & Device Management.", 10),
            Ui.Text("2. Windows Firewall. The first time, Windows may ask whether BubbyBeam may communicate on networks. Allow it on Private networks only. BubbyBeam does not change firewall settings by itself; if you choose Cancel, the phone cannot connect.")));
        items.Add(Ui.Card(
            Ui.Label("For a good result"),
            Ui.Bullet("Make the room fairly dark and keep the projector on."),
            Ui.Bullet("Stand about 1 m to the side of the projector (not right next to it) so objects in front of the wall show up."),
            Ui.Bullet("The whole projected picture plus a little wall around it must be visible on the phone. Hold the phone still while the patterns run.")));

        var start = Ui.Button("Start calibration", async (_, _) => await StartAsync(), "Primary");
        AutomationProperties.SetName(start, "Start calibration");
        string? blocker = null;
        if (_c.TargetDisplay == null) blocker = "Choose and connect the projector first (Desktop Mapping).";
        else if (_addresses.Count == 0) blocker = "No home network found. Connect this PC to the same Wi-Fi/router as the iPhone.";
        start.IsEnabled = blocker == null;
        var startCard = new List<UIElement> { Ui.Label("Start") };
        if (_c.TargetDisplay != null) startCard.Add(Ui.Text($"Projector: {_c.TargetDisplay.DisplayLabel}"));
        if (_addresses.Count > 1)
        {
            var combo = new ComboBox { ItemsSource = _addresses, SelectedItem = _chosen, MinWidth = 320, Margin = new Thickness(0, 0, 0, 10), ToolTip = "The network the iPhone is on" };
            AutomationProperties.SetName(combo, "Home network address");
            combo.SelectionChanged += (_, _) => _chosen = combo.SelectedItem as LanAddress;
            startCard.Add(new TextBlock { Text = "Network the iPhone is on:", Margin = new Thickness(0, 0, 0, 4) });
            startCard.Add(combo);
        }
        else if (_chosen != null) startCard.Add(Ui.Muted($"Network address: {_chosen}", 10));
        if (blocker != null) startCard.Add(new TextBlock { Text = blocker, Foreground = R<Brush>("Warn"), Margin = new Thickness(0, 0, 0, 10), TextWrapping = TextWrapping.Wrap });
        if (_c.Profile.Calibration is { } last)
            startCard.Add(Ui.Muted($"Last calibration: {last.CapturedUtc.ToLocalTime():g} — {last.Obstacles.Count} object(s) found, {last.FlatWallFraction:P0} flat wall.", 10));
        startCard.Add(Ui.Row(start));
        items.Add(Ui.Card(startCard.ToArray()));

        bool hasCa = File.Exists(System.IO.Path.Combine(AppPaths.Root, CertificateAuthority.FileName));
        items.Add(Ui.Card(
            Ui.Label("Certificate on this PC"),
            Ui.Muted(hasCa ? "A BubbyBeam calibration certificate exists. Resetting makes a new one; the iPhone then needs the one-time setup again (remove the old profile there)." : "Not created yet — it is made when you first start calibration.", 10),
            Ui.Row(Ui.Button("Reset certificate", (_, _) => ResetCertificate(), "DangerButton", "Delete the stored calibration certificate and its key"))));
        Content = Ui.PageRoot(items.ToArray());
        if (_notice != null) _notice = null;
    }

    private void ResetCertificate()
    {
        if (_session != null) return;
        if (MessageBox.Show(Window.GetWindow(this), "Delete BubbyBeam's calibration certificate and its key on this PC?\n\nThe iPhone will need the one-time certificate setup again, and you should remove the old BubbyBeam profile on the phone (Settings › General › VPN & Device Management).",
                "Reset certificate", MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK) return;
        _ca?.Dispose();
        _ca = null;
        _notice = CertificateAuthority.Delete(AppPaths.Root) ? "Certificate deleted. A new one is made at the next calibration." : "There was no certificate to delete.";
        ShowIntro();
    }

    // ------------------------------------------------------------------ 2. waiting for the phone

    private async Task StartAsync()
    {
        if (_session != null || _chosen == null || _c.TargetDisplay == null) return;
        Content = Ui.PageRoot(Ui.H1("Calibration"), Ui.Muted("Starting the private server…"));
        try
        {
            _ca ??= await Task.Run(() => CertificateAuthority.LoadOrCreate(AppPaths.Root));
            _display = new PatternWindowDisplay(Dispatcher, _c.TargetDisplay);
            _display.ClosedByUser += (_, _) => _cts?.Cancel();
            _session = new CalibrationSession(_ca, _chosen.Address, _display);
            _session.Server.StateChanged += (_, _) => Dispatcher.BeginInvoke(OnPhoneStateChanged);
            await _session.StartAsync();
        }
        catch (Exception ex) when (ex is IOException or SocketException or InvalidOperationException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
        {
            Log.Error("Calibration start failed", ex);
            await EndSessionAsync();
            _notice = "Could not start calibration: " + ex.Message;
            ShowIntro();
            return;
        }
        ShowWaiting();
        if (_visible) _timer.Start();
    }

    private void ShowWaiting()
    {
        var s = _session!.Server;
        var qr = new Image { Source = Qr(s.SetupUrl), Width = 280, Height = 280, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 12) };
        RenderOptions.SetBitmapScalingMode(qr, BitmapScalingMode.NearestNeighbor);
        AutomationProperties.SetName(qr, "QR code to open the calibration page on the iPhone");
        _countdown = Ui.Muted("", 10);
        var url = new TextBox { Text = s.HttpOrigin + "/", IsReadOnly = true, BorderThickness = new Thickness(0), Background = Brushes.Transparent, Foreground = R<Brush>("Muted"), Margin = new Thickness(0, 0, 0, 8) };
        AutomationProperties.SetName(url, "Setup page address");
        AutomationProperties.SetName(url, "Calibration address");
        Content = Ui.PageRoot(
            Ui.H1("Calibration"),
            Ui.Badge("WAITING FOR THE IPHONE", "Accent"),
            Ui.Card(
                Ui.Label("Scan with the iPhone Camera app"),
                qr,
                Ui.Text("Tap the yellow link that appears. The first time, the page walks you through the certificate step, then opens the camera."),
                url,
                _countdown,
                Ui.Muted("Certificate fingerprint (the phone shows the same): " + _ca!.Fingerprint, 10),
                Ui.Row(Ui.Button("Cancel", async (_, _) => await CancelAsync()))));
        Tick();
    }

    private void OnPhoneStateChanged()
    {
        if (_session == null || _capturing) return;
        var st = _session.Server.State;
        if (st == PhoneState.Connected && _preview == null) ShowConnected();
        else if (st == PhoneState.Disconnected && _preview != null && _previewNote != null)
            _previewNote.Text = "The phone disconnected (screen locked or Safari closed?). Open Safari again — it reconnects by itself.";
        else if (st == PhoneState.Connected && _previewNote != null)
            _previewNote.Text = $"{_session.Server.PhoneDescription} connected.";
    }

    // ------------------------------------------------------------------ 3. phone connected, live preview

    private void ShowConnected()
    {
        _preview = new Image { Height = 300, HorizontalAlignment = HorizontalAlignment.Left, Stretch = Stretch.Uniform, Margin = new Thickness(0, 4, 0, 10) };
        AutomationProperties.SetName(_preview, "Live picture from the phone");
        _previewNote = Ui.Text($"{_session!.Server.PhoneDescription} connected. Tap \"Start camera\" on the phone.");
        var take = Ui.Button("Take calibration pictures", async (_, _) => await CaptureAsync(), "Primary");
        Content = Ui.PageRoot(
            Ui.H1("Calibration"),
            Ui.Badge("PHONE CONNECTED", "Ok"),
            Ui.Card(
                Ui.Label("Phone camera"),
                _previewNote,
                _preview,
                Ui.Muted("Aim so the whole projected picture and a little wall around it are visible, then hold still. The projector shows test patterns for about 8 seconds; your cut-outs and content are paused meanwhile (Esc on the projector stops).", 10),
                Ui.Row(take, Ui.Button("Cancel", async (_, _) => await CancelAsync()))));
    }

    private void Tick()
    {
        if (_session == null) { _timer.Stop(); return; }
        var p = _session.Server.Pairing;
        if (p.IsOver && !_capturing)
        {
            _ = EndWithNoticeAsync(p.IsClaimed ? "Calibration ended after 30 minutes. Start again when ready." : "The QR code expired (10 minutes). Start again when ready.");
            return;
        }
        if (_countdown != null && !p.IsClaimed)
        {
            var left = p.ClaimWindow - (DateTimeOffset.UtcNow - p.CreatedUtc);
            _countdown.Text = $"Code valid for about {Math.Max(0, (int)Math.Ceiling(left.TotalMinutes))} more minute(s). Only the first phone that scans it can connect.";
        }
        if (_preview != null && !_previewBusy && !_capturing && _session.Server.State == PhoneState.Connected) _ = PollPreviewAsync();
    }

    private async Task PollPreviewAsync()
    {
        var s = _session;
        if (s == null) return;
        _previewBusy = true;
        try
        {
            var jpeg = await s.Server.RequestFrameAsync(480, CancellationToken.None, TimeSpan.FromSeconds(4));
            var img = Jpeg.ToGray(jpeg);
            Array.Clear(jpeg);
            if (_preview != null && !_capturing) _preview.Source = Jpeg.ToBitmap(img);
            if (_previewNote != null) _previewNote.Text = $"{s.Server.PhoneDescription} connected — camera on.";
            img.Clear();
        }
        catch (InvalidOperationException ex) when (_previewNote != null) { _previewNote.Text = ex.Message; }
        catch (Exception ex) when (ex is TimeoutException or IOException or InvalidDataException or OperationCanceledException) { }
        finally { _previewBusy = false; }
    }

    // ------------------------------------------------------------------ 4. capture

    private async Task CaptureAsync()
    {
        if (_session == null || _capturing) return;
        _capturing = true;
        _cts = new CancellationTokenSource();
        var status = Ui.Text("Preparing…");
        Content = Ui.PageRoot(
            Ui.H1("Calibration"),
            Ui.Badge("TAKING PICTURES — HOLD THE PHONE STILL", "Accent"),
            Ui.Card(status, Ui.Row(Ui.Button("Cancel", (_, _) => _cts?.Cancel()))));
        bool resume = _c.ProjectionRequested;
        CalibrationCapture? cap = null;
        string? error = null;
        while (_previewBusy) await Task.Delay(50);
        try
        {
            if (resume) _c.StopProjection();
            cap = await _session.CaptureAsync(new Progress<string>(t => status.Text = t), _cts.Token);
        }
        catch (OperationCanceledException) { error = "Stopped."; }
        catch (Exception ex) when (ex is TimeoutException or IOException or InvalidOperationException or InvalidDataException)
        {
            error = ex.Message;
            Log.Warn("Calibration capture failed: " + ex.Message);
        }
        finally
        {
            _capturing = false;
            if (resume) _c.StartProjection();
        }
        if (_session == null) return;                                   // cancelled meanwhile
        if (cap == null) { ShowFailed(error ?? "Unknown problem."); return; }
        if (!cap.Quad.Success) { ShowFailed(cap.Quad.Message); return; }
        _corners = cap.Quad.Corners.ToArray();
        _selected.Clear();
        for (int i = 0; i < (cap.Obstacles?.Obstacles.Count ?? 0); i++) _selected.Add(i);
        ShowReview(cap);
    }

    private void ShowFailed(string message)
    {
        _preview = null;
        Content = Ui.PageRoot(
            Ui.H1("Calibration"),
            Ui.Badge("DID NOT WORK THIS TIME", "Warn"),
            Ui.Card(Ui.Text(message), Ui.Row(
                Ui.Button("Try again", (_, _) => { ShowConnected(); }, "Primary"),
                Ui.Button("Cancel", async (_, _) => await CancelAsync()))));
    }

    // ------------------------------------------------------------------ 5. review

    private void ShowReview(CalibrationCapture cap)
    {
        _preview = null;
        _previewNote = null;
        var canvas = new Canvas { Width = cap.Width, Height = cap.Height };
        var grid = new Grid { Width = cap.Width, Height = cap.Height };
        grid.Children.Add(new Image { Source = Jpeg.ToBitmap(cap.Frames[0]), Width = cap.Width, Height = cap.Height });
        grid.Children.Add(canvas);
        var view = new Viewbox { Child = grid, MaxHeight = 470, MaxWidth = 640, HorizontalAlignment = HorizontalAlignment.Left, Stretch = Stretch.Uniform };
        AutomationProperties.SetName(view, "Camera picture with the detected outline");

        var list = new StackPanel();
        void Redraw()
        {
            canvas.Children.Clear();
            var H = Homography.IsValidQuad(_corners) ? Homography.SquareToQuad(_corners) : (Homography?)null;
            var obs = cap.Obstacles?.Obstacles ?? Array.Empty<Obstacle>();
            for (int i = 0; H != null && i < obs.Count; i++)
            {
                bool on = _selected.Contains(i);
                var poly = new Polygon
                {
                    Points = new PointCollection(obs[i].Polygon.Select(p => { var q = H.Value.Map(p); return new Point(q.X, q.Y); })),
                    Stroke = R<Brush>("Warn"), StrokeThickness = on ? 2.5 : 1, StrokeDashArray = on ? null : new DoubleCollection { 3, 3 },
                    Fill = on ? new SolidColorBrush(Color.FromArgb(0x55, 0xFF, 0xB0, 0x40)) : Brushes.Transparent,
                };
                canvas.Children.Add(poly);
            }
            canvas.Children.Add(new Polygon { Points = new PointCollection(_corners.Select(p => new Point(p.X, p.Y))), Stroke = R<Brush>("Accent"), StrokeThickness = 2 });
            string[] names = ["top-left", "top-right", "bottom-right", "bottom-left"];
            for (int i = 0; i < 4; i++)
            {
                int idx = i;
                var thumb = new Thumb { Width = 16, Height = 16, Cursor = System.Windows.Input.Cursors.SizeAll, ToolTip = $"Drag: projector {names[i]} corner" };
                thumb.Template = CornerTemplate(i + 1);
                AutomationProperties.SetName(thumb, $"Projector {names[i]} corner");
                Canvas.SetLeft(thumb, _corners[i].X - 8);
                Canvas.SetTop(thumb, _corners[i].Y - 8);
                thumb.DragDelta += (_, e) =>
                {
                    var moved = _corners.ToArray();
                    moved[idx] = new Vec2(Math.Clamp(moved[idx].X + e.HorizontalChange, 0, cap.Width - 1), Math.Clamp(moved[idx].Y + e.VerticalChange, 0, cap.Height - 1));
                    if (!Homography.IsValidQuad(moved)) return;
                    _corners = moved;
                    Canvas.SetLeft(thumb, moved[idx].X - 8);
                    Canvas.SetTop(thumb, moved[idx].Y - 8);
                    if (canvas.Children.OfType<Polygon>().LastOrDefault() is { } outline)
                        outline.Points = new PointCollection(_corners.Select(p => new Point(p.X, p.Y)));
                };
                thumb.DragCompleted += (_, _) => Redraw();
                canvas.Children.Add(thumb);
            }
        }
        void FillList()
        {
            list.Children.Clear();
            var obs = cap.Obstacles?.Obstacles ?? Array.Empty<Obstacle>();
            if (obs.Count == 0) list.Children.Add(Ui.Text("No objects found in front of the wall."));
            for (int i = 0; i < obs.Count; i++)
            {
                int idx = i;
                var cb = new CheckBox { Content = $"Cut-out {i + 1} — {obs[i].AreaFraction:P1} of the picture", IsChecked = _selected.Contains(i), Margin = new Thickness(0, 0, 0, 6) };
                cb.Click += (_, _) => { if (cb.IsChecked == true) _selected.Add(idx); else _selected.Remove(idx); Redraw(); };
                list.Children.Add(cb);
            }
            if (cap.Obstacles is { Reliable: true } o) list.Children.Add(Ui.Muted($"Flat, evenly lit wall: {o.FlatFraction:P0} of the picture.", 4));
        }
        FillList();
        Redraw();

        var side = new StackPanel { Margin = new Thickness(20, 0, 0, 0), MaxWidth = 380 };
        side.Children.Add(Ui.Label("Check the result"));
        side.Children.Add(Ui.Muted("The cyan outline should sit on the edges of the projected picture. Drag the numbered dots if it doesn't, then press Re-check.", 10));
        if (cap.Warning != null) side.Children.Add(new TextBlock { Text = cap.Warning, Foreground = R<Brush>("Warn"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) });
        side.Children.Add(Ui.Label("Suggested cut-outs"));
        side.Children.Add(list);
        side.Children.Add(Ui.Muted("Ticked suggestions become normal cut-outs you can edit in Desktop Mapping. Only shapes are saved; the camera pictures are wiped when you leave this screen.", 10));
        var apply = Ui.Button("Apply", async (_, _) => await ApplyAsync(cap), "Primary");
        var recheck = Ui.Button("Re-check with these corners", (_, _) =>
        {
            CalibrationSession.Reanalyse(cap, _corners);
            _selected.Clear();
            for (int i = 0; i < (cap.Obstacles?.Obstacles.Count ?? 0); i++) _selected.Add(i);
            FillList();
            Redraw();
        });
        side.Children.Add(Ui.Row(apply, recheck));
        side.Children.Add(Ui.Row(Ui.Button("Retake", (_, _) => { cap.Wipe(); ShowConnected(); }), Ui.Button("Cancel", async (_, _) => await CancelAsync())));

        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.Children.Add(view);
        Grid.SetColumn(side, 1);
        row.Children.Add(side);
        Content = Ui.PageRoot(Ui.H1("Calibration"), Ui.Badge("REVIEW", "Accent"), Ui.Card(row));
    }

    private ControlTemplate CornerTemplate(int number)
    {
        var f = new FrameworkElementFactory(typeof(Grid));
        var e = new FrameworkElementFactory(typeof(Ellipse));
        e.SetValue(Shape.FillProperty, R<Brush>("Accent"));
        e.SetValue(Shape.StrokeProperty, Brushes.Black);
        e.SetValue(Shape.StrokeThicknessProperty, 1.5);
        f.AppendChild(e);
        var t = new FrameworkElementFactory(typeof(TextBlock));
        t.SetValue(TextBlock.TextProperty, number.ToString());
        t.SetValue(TextBlock.FontSizeProperty, 10.0);
        t.SetValue(TextBlock.ForegroundProperty, Brushes.Black);
        t.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        t.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        f.AppendChild(t);
        return new ControlTemplate(typeof(Thumb)) { VisualTree = f };
    }

    private async Task ApplyAsync(CalibrationCapture cap)
    {
        if (!Homography.IsValidQuad(_corners)) return;
        var (data, masks) = CalibrationSession.BuildResult(cap.Width, cap.Height, _corners, cap.Obstacles, _selected, _c.Profile.Masks.Count);
        _c.ApplyCalibration(data, masks);
        _lastAdded = masks.Count;
        await EndSessionAsync();
        Content = Ui.PageRoot(
            Ui.H1("Calibration"),
            Ui.Badge("SAVED", "Ok"),
            Ui.Card(
                Ui.Text(_lastAdded == 0 ? $"Calibration saved in \"{_c.Profile.Name}\". No cut-outs were added." : $"Calibration saved. {_lastAdded} cut-out(s) added to \"{_c.Profile.Name}\" — fine-tune them in Desktop Mapping (Undo works there too)."),
                Ui.Muted("The phone page has stopped its camera and the private server is shut down. The pictures were wiped.", 10),
                Ui.Row(Ui.Button("Done", (_, _) => ShowIntro(), "Primary"))));
    }

    // ------------------------------------------------------------------ teardown

    private async Task CancelAsync()
    {
        await EndSessionAsync();
        ShowIntro();
    }

    private async Task EndWithNoticeAsync(string notice)
    {
        await EndSessionAsync();
        _notice = notice;
        ShowIntro();
    }

    private async Task EndSessionAsync()
    {
        _timer.Stop();
        _cts?.Cancel();
        _cts = null;
        var s = _session;
        _session = null;
        _preview = null;
        _previewNote = null;
        _countdown = null;
        if (s != null) await s.DisposeAsync();
        _display?.Hide();
        _display = null;
    }

    private static BitmapSource Qr(string text)
    {
        using var gen = new QRCodeGenerator();
        using var data = gen.CreateQrCode(text, QRCodeGenerator.ECCLevel.M);
        var png = new PngByteQRCode(data).GetGraphic(8);
        using var ms = new MemoryStream(png);
        var dec = BitmapDecoder.Create(ms, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        var f = dec.Frames[0];
        f.Freeze();
        return f;
    }
}
