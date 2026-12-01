using System.Windows.Automation;

namespace BubbyBeam.App.Tests;

/// <summary>
/// Screen-reader and keyboard audit of every page through UI Automation (what Narrator / NVDA see):
/// every interactive control needs a name, and must be reachable with the keyboard.
/// </summary>
public class AccessibilityTests(Xunit.Abstractions.ITestOutputHelper output)
{
    private static readonly ControlType[] Interactive =
        [ControlType.Button, ControlType.CheckBox, ControlType.RadioButton, ControlType.ComboBox, ControlType.Slider, ControlType.Edit, ControlType.Hyperlink, ControlType.ListItem, ControlType.TabItem];

    private static string Describe(AutomationElement e)
    {
        var c = e.Current;
        return $"{c.ControlType.ProgrammaticName.Replace("ControlType.", "")} id='{c.AutomationId}' class='{c.ClassName}' help='{c.HelpText}'";
    }

    [Fact]
    public void Every_control_on_every_page_has_a_name_and_is_keyboard_reachable()
    {
        using var dir = new TempDataDir();
        File.WriteAllText(Path.Combine(dir.Path, "settings.json"), """{ "mode": "Advanced" }""");
        using var app = new AppProcess(dir.Path);
        var w = UiTests.WaitWindow(app);
        var problems = new List<string>();
        int checkedCount = 0;
        foreach (var nav in new[] { "Home", "Desktop Mapping", "Wall Illusion Studio", "Calibration", "Profiles", "Settings", "Diagnostics" })
        {
            UiTests.Activate(w, nav);
            Thread.Sleep(400);
            var cond = new OrCondition(Interactive.Select(t => (Condition)new PropertyCondition(AutomationElement.ControlTypeProperty, t)).ToArray());
            foreach (AutomationElement e in w.FindAll(TreeScope.Descendants, cond))
            {
                var c = e.Current;
                if (!c.IsEnabled) continue;
                // Windows' own title-bar buttons (keyboard: Alt+Space) and a slider's internal page buttons (the slider itself is checked).
                if (c.ClassName == "" && c.AutomationId is "Minimize" or "Maximize" or "Close" or "Restore") continue;
                if (c.ClassName == "RepeatButton" && c.AutomationId is "DecreaseLarge" or "IncreaseLarge") continue;
                checkedCount++;
                bool named = !string.IsNullOrWhiteSpace(c.Name) || c.LabeledBy != null;
                if (!named) problems.Add($"[{nav}] no name: {Describe(e)}");
                if (!c.IsKeyboardFocusable && c.ControlType != ControlType.ListItem) problems.Add($"[{nav}] not keyboard-focusable: '{c.Name}' {Describe(e)}");
            }
        }
        output.WriteLine($"{checkedCount} controls checked");
        foreach (var p in problems.Distinct()) output.WriteLine(p);
        Assert.True(checkedCount > 40, $"only {checkedCount} controls found — audit did not see the pages");
        Assert.Empty(problems.Distinct());
    }
}

/// <summary>Crash-loop recovery in the real app.</summary>
public class SafeStartTests
{
    [Fact]
    public void After_two_quick_crashes_the_app_starts_without_projection_and_offers_to_start_it()
    {
        using var dir = new TempDataDir();
        Directory.CreateDirectory(Path.Combine(dir.Path, "profiles"));
        File.WriteAllText(Path.Combine(dir.Path, "profiles", "S.json"),
            """{ "schemaVersion": 2, "name": "S", "masks": [ { "kind": "Rectangle", "center": {"x":0.5,"y":0.9}, "size": {"x":0.2,"y":0.1} } ] }""");
        File.WriteAllText(Path.Combine(dir.Path, "settings.json"), """{ "activeProfile": "S" }""");
        // Previous run: started, never became stable, never ended — and one quick failure before it.
        File.WriteAllText(Path.Combine(dir.Path, "running.json"), """{ "StartedUtc": "2026-11-30T12:00:00+00:00", "Stable": false, "QuickFailures": 1 }""");
        using var app = new AppProcess(dir.Path, "--tray");             // even --tray shows the editor in safe start
        var w = UiTests.WaitWindow(app);
        Assert.NotNull(UiTests.Find(w, "SAFE START"));
        Assert.NotNull(UiTests.Find(w, "Projection is off."));
        UiTests.Activate(w, "Start projection");
        Assert.NotNull(UiTests.Find(w, "Projection is ON."));
        Assert.Contains("Safe start", app.LogText);
        app.RequestShutdown();
        Assert.True(app.Process.WaitForExit(10000));
        Assert.False(File.Exists(Path.Combine(dir.Path, "running.json")), "clean exit removes the run marker");
    }
}
