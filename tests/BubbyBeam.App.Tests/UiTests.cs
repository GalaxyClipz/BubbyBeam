using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using System.Windows.Automation;

namespace BubbyBeam.App.Tests;

/// <summary>Drives the real app through UI Automation (keyboard/mouse-free where possible).</summary>
public class UiTests
{
    internal static AutomationElement WaitWindow(AppProcess app)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < 15000)
        {
            var cond = new AndCondition(
                new PropertyCondition(AutomationElement.ProcessIdProperty, app.Process.Id),
                new PropertyCondition(AutomationElement.NameProperty, "BubbyBeam"));
            var w = AutomationElement.RootElement.FindFirst(TreeScope.Children, cond);
            if (w != null) return w;
            Thread.Sleep(100);
        }
        throw new TimeoutException("Main window not found");
    }

    internal static AutomationElement Find(AutomationElement root, string name, int timeoutMs = 5000)
    {
        var sw = Stopwatch.StartNew();
        while (true)
        {
            var el = root.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.NameProperty, name));
            if (el != null) return el;
            if (sw.ElapsedMilliseconds > timeoutMs) throw new InvalidOperationException($"'{name}' not found");
            Thread.Sleep(100);
        }
    }

    internal static bool Exists(AutomationElement root, string name) =>
        root.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.NameProperty, name)) != null;

    internal static void Activate(AutomationElement root, string name)
    {
        var el = Find(root, name);
        if (el.TryGetCurrentPattern(SelectionItemPattern.Pattern, out var sel)) ((SelectionItemPattern)sel).Select();
        else if (el.TryGetCurrentPattern(InvokePattern.Pattern, out var inv)) ((InvokePattern)inv).Invoke();
        else if (el.TryGetCurrentPattern(TogglePattern.Pattern, out var tog)) ((TogglePattern)tog).Toggle();
        else throw new InvalidOperationException($"'{name}' is not actionable");
        Thread.Sleep(300);
    }

    [Fact]
    public void Every_navigation_section_opens_and_is_accessible()
    {
        using var dir = new TempDataDir();
        using var app = new AppProcess(dir.Path);
        var w = WaitWindow(app);
        var pages = new (string Nav, string Heading)[]
        {
            ("Desktop Mapping", "Choose projector"),
            ("Wall Illusion Studio", "PICTURES AND DECORATIONS"),
            ("Calibration", "TWO ONE-TIME STEPS YOU SHOULD KNOW ABOUT"),
            ("Profiles", "All setups".ToUpperInvariant()),
            ("Settings", "Block clicks inside cut-outs"),
            ("Diagnostics", "THIS PROCESS"),
            ("Home", "Welcome to BubbyBeam"),
        };
        foreach (var (nav, heading) in pages)
        {
            Activate(w, nav);
            Assert.True(Exists(w, heading) || Find(w, heading) != null, $"page {nav} did not show '{heading}'");
        }
    }

    [Fact]
    public void Advanced_mode_reveals_groups_and_persists_and_beginner_hides_them()
    {
        using var dir = new TempDataDir();
        using var app = new AppProcess(dir.Path);
        var w = WaitWindow(app);
        Activate(w, "Desktop Mapping");
        Assert.True(Exists(w, "Choose projector"));       // beginner steps
        Activate(w, "Advanced mode");
        Assert.NotNull(Find(w, "GROUPS"));
        Assert.False(Exists(w, "Choose projector"));
        var settings = JsonNode.Parse(File.ReadAllText(Path.Combine(dir.Path, "settings.json")))!;
        Assert.Equal("Advanced", settings["mode"]!.GetValue<string>());
        Activate(w, "Advanced mode");
        Assert.NotNull(Find(w, "Choose projector"));
    }

    [Fact]
    public void Calibration_start_shows_qr_serves_setup_page_and_cancel_closes_the_port()
    {
        using var dir = new TempDataDir();
        using var app = new AppProcess(dir.Path, [("BUBBYBEAM_CALIBRATION_ADDRESS", "127.0.0.1")]);
        var w = WaitWindow(app);
        Activate(w, "Calibration");
        Activate(w, "Start calibration");
        Assert.True(app.WaitForLog("Calibration server started on 127.0.0.1"), app.LogText);
        var m = System.Text.RegularExpressions.Regex.Match(app.LogText, @"Calibration server started on 127\.0\.0\.1 \(setup (\d+), secure (\d+)\)");
        Assert.True(m.Success);
        int setup = int.Parse(m.Groups[1].Value), secure = int.Parse(m.Groups[2].Value);
        var until = DateTime.UtcNow.AddSeconds(10);
        while (!Exists(w, "QR code to open the calibration page on the iPhone") && DateTime.UtcNow < until) Thread.Sleep(100);
        Assert.True(Exists(w, "QR code to open the calibration page on the iPhone"));
        using (var http = new System.Net.Http.HttpClient())
        {
            using var res = http.Send(new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Get, $"http://127.0.0.1:{setup}/"));
            using var reader = new StreamReader(res.Content.ReadAsStream());
            string html = reader.ReadToEnd();
            Assert.Contains("Certificate Trust Settings", html);
        }
        Activate(w, "Cancel");
        Assert.True(app.WaitForLog("Calibration server stopped."));
        foreach (int port in new[] { setup, secure })
        {
            using var t = new System.Net.Sockets.TcpClient();
            Assert.Throws<System.Net.Sockets.SocketException>(() => t.Connect(System.Net.IPAddress.Loopback, port));
        }
    }

    [Fact]
    public void Projection_button_toggles_state()
    {
        using var dir = new TempDataDir();
        using var app = new AppProcess(dir.Path);
        var w = WaitWindow(app);
        Activate(w, "Start projection");
        Assert.True(app.WaitForLog("Projection started"));
        Activate(w, "Stop projection");
        Assert.True(app.WaitForLog("Projection stopped."));
    }
}

/// <summary>
/// Real mouse/keyboard input against the cut-out editor. Moves the actual cursor, so it needs an
/// unlocked interactive desktop. Filter with: dotnet test --filter Category!=Interactive to skip.
/// </summary>
[Trait("Category", "Interactive")]
public class DrawingUiTests
{
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern void mouse_event(uint flags, int dx, int dy, uint data, UIntPtr extra);
    [DllImport("user32.dll")] private static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr h);
    private const uint LDOWN = 0x2, LUP = 0x4, KEYUP = 0x2;

    private static void Move(int x, int y) { SetCursorPos(x, y); Thread.Sleep(15); }
    private static void Down() { mouse_event(LDOWN, 0, 0, 0, UIntPtr.Zero); Thread.Sleep(30); }
    private static void Up() { mouse_event(LUP, 0, 0, 0, UIntPtr.Zero); Thread.Sleep(60); }
    private static void Click(int x, int y) { Move(x, y); Down(); Up(); Thread.Sleep(150); }

    private static void Drag(int x0, int y0, int x1, int y1, int steps = 12)
    {
        Move(x0, y0); Down();
        for (int i = 1; i <= steps; i++) Move(x0 + (x1 - x0) * i / steps, y0 + (y1 - y0) * i / steps);
        Up();
    }

    private static void Key(byte vk, bool ctrl = false)
    {
        if (ctrl) keybd_event(0x11, 0, 0, UIntPtr.Zero);
        keybd_event(vk, 0, 0, UIntPtr.Zero);
        keybd_event(vk, 0, KEYUP, UIntPtr.Zero);
        if (ctrl) keybd_event(0x11, 0, KEYUP, UIntPtr.Zero);
        Thread.Sleep(200);
    }

    private static JsonArray SavedMasks(string dir, int expected)
    {
        var sw = Stopwatch.StartNew();
        JsonArray? last = null;
        while (sw.ElapsedMilliseconds < 5000)
        {
            var file = Directory.GetFiles(Path.Combine(dir, "profiles"), "*.json").FirstOrDefault();
            if (file != null)
            {
                try
                {
                    last = JsonNode.Parse(File.ReadAllText(file))!["masks"]!.AsArray();
                    if (last.Count == expected) return last;
                }
                catch (Exception) { /* mid-write */ }
            }
            Thread.Sleep(150);
        }
        throw new Xunit.Sdk.XunitException($"expected {expected} saved masks, found {last?.Count.ToString() ?? "no file"}");
    }

    [Fact]
    public void Draw_box_oval_points_trace_then_undo_redo_delete()
    {
        using var dir = new TempDataDir();
        using var app = new AppProcess(dir.Path);
        var w = UiTests.WaitWindow(app);
        UiTests.Activate(w, "Desktop Mapping");
        UiTests.Activate(w, "Live preview"); // turn preview off: keeps the canvas deterministic
        var editor = UiTests.Find(w, "Cut-out editor");
        SetForegroundWindow(app.Process.MainWindowHandle);
        var r = editor.Current.BoundingRectangle;
        int X(double f) => (int)(r.Left + r.Width * f);
        int Y(double f) => (int)(r.Top + r.Height * f);

        UiTests.Activate(w, "Box tool");
        Drag(X(0.30), Y(0.55), X(0.55), Y(0.75));
        SavedMasks(dir.Path, 1);

        UiTests.Activate(w, "Oval tool");
        Drag(X(0.62), Y(0.25), X(0.72), Y(0.45));
        SavedMasks(dir.Path, 2);

        UiTests.Activate(w, "Points tool");
        Click(X(0.25), Y(0.25));
        Click(X(0.40), Y(0.22));
        Click(X(0.35), Y(0.40));
        Key(0x0D); // Enter finishes
        SavedMasks(dir.Path, 3);

        UiTests.Activate(w, "Trace tool");
        int cx = X(0.80), cy = Y(0.65), rad = (int)(Math.Min(r.Width, r.Height) * 0.08);
        Move(cx + rad, cy); Down();
        for (int i = 1; i <= 48; i++) Move(cx + (int)(rad * Math.Cos(i * Math.PI / 24)), cy + (int)(rad * Math.Sin(i * Math.PI / 24)));
        Up();
        var masks = SavedMasks(dir.Path, 4);
        Assert.Equal(["Rectangle", "Ellipse", "Polygon", "Freehand"], masks.Select(m => m!["kind"]!.GetValue<string>()));

        // Undo / redo through the window's shortcuts.
        Key(0x5A, ctrl: true); // Ctrl+Z
        SavedMasks(dir.Path, 3);
        Key(0x59, ctrl: true); // Ctrl+Y
        SavedMasks(dir.Path, 4);

        // Select the box with the Select tool, move it, then delete it.
        UiTests.Activate(w, "Select tool");
        var before = SavedMasks(dir.Path, 4)[0]!["center"]!["x"]!.GetValue<double>();
        Drag(X(0.42), Y(0.65), X(0.47), Y(0.65));
        var sw = Stopwatch.StartNew();
        double after = before;
        while (sw.ElapsedMilliseconds < 4000 && Math.Abs(after - before) < 1e-6)
        {
            Thread.Sleep(200);
            after = SavedMasks(dir.Path, 4)[0]!["center"]!["x"]!.GetValue<double>();
        }
        Assert.True(after > before, $"box should have moved right ({before} → {after})");
        Key(0x2E); // Delete
        var left = SavedMasks(dir.Path, 3);
        Assert.DoesNotContain(left, m => m!["kind"]!.GetValue<string>() == "Rectangle");
    }
}

/// <summary>Playback controls in the real app (UI Automation only, no mouse).</summary>
public class PlaybackUiTests
{
    [Fact]
    public void Video_play_pause_and_status_in_content_editor()
    {
        using var dir = new TempDataDir();
        Directory.CreateDirectory(Path.Combine(dir.Path, "profiles"));
        string video = MediaSourceTests.Fixture("colors.mp4").Replace("\\", "\\\\");
        File.WriteAllText(Path.Combine(dir.Path, "profiles", "V.json"), $$"""
            { "schemaVersion": 2, "name": "V",
              "sources": [ { "id": "aaaaaaaa-0000-0000-0000-000000000009", "name": "Clip", "kind": "Video", "filePath": "{{video}}", "pixelWidth": 320, "pixelHeight": 180, "muted": true } ],
              "surfaces": [ { "name": "Clip", "sourceId": "aaaaaaaa-0000-0000-0000-000000000009", "corners": [ {"x":0.9,"y":0.9}, {"x":0.99,"y":0.9}, {"x":0.99,"y":0.99}, {"x":0.9,"y":0.99} ] } ] }
            """);
        File.WriteAllText(Path.Combine(dir.Path, "settings.json"), """{ "activeProfile": "V" }""");
        using var app = new AppProcess(dir.Path);
        var w = UiTests.WaitWindow(app);
        Assert.True(app.WaitForLog("Projection started"));
        UiTests.Activate(w, "Desktop Mapping");
        UiTests.Activate(w, "Live preview");
        UiTests.Activate(w, "Content mode");
        UiTests.Activate(w, "Clip");
        Assert.True(WaitText(w, "Playing"), "status shows Playing");
        UiTests.Activate(w, "Play or pause");
        Assert.True(WaitText(w, "Paused"), "status shows Paused after pressing the button");
        UiTests.Activate(w, "Play or pause");
        Assert.True(WaitText(w, "Playing"), "plays again");
    }

    private static bool WaitText(System.Windows.Automation.AutomationElement root, string text, int ms = 6000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < ms)
        {
            if (root.FindFirst(System.Windows.Automation.TreeScope.Descendants,
                    new System.Windows.Automation.PropertyCondition(System.Windows.Automation.AutomationElement.NameProperty, text)) != null) return true;
            Thread.Sleep(150);
        }
        return false;
    }
}
