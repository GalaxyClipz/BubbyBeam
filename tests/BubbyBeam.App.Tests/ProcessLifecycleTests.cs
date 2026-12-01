using System.Diagnostics;
using Xunit.Abstractions;

namespace BubbyBeam.App.Tests;

/// <summary>Runs the real executable: startup, single instance, full exit, repeated cycles.</summary>
public class ProcessLifecycleTests(ITestOutputHelper output)
{
    private static int CountInstances(string dataDir)
    {
        // Only count our test copies: they are the only BubbyBeam processes started from this exe path in this run.
        return Process.GetProcessesByName("BubbyBeam").Count(p =>
        {
            try { return string.Equals(p.MainModule?.FileName, AppProcess.ExePath, StringComparison.OrdinalIgnoreCase); }
            catch (Exception) { return false; }
            finally { p.Dispose(); }
        });
    }

    [Fact]
    public void Starts_shows_window_and_exits_completely()
    {
        using var dir = new TempDataDir();
        using var app = new AppProcess(dir.Path);
        Assert.True(app.WaitForLog("BubbyBeam starting"), "app did not start: " + app.LogText);
        var sw = Stopwatch.StartNew();
        while (app.Process.MainWindowHandle == IntPtr.Zero && sw.ElapsedMilliseconds < 15000) { Thread.Sleep(50); app.Process.Refresh(); }
        Assert.NotEqual(IntPtr.Zero, app.Process.MainWindowHandle);
        output.WriteLine($"Time to main window: {app.Started.ElapsedMilliseconds} ms");
        Assert.Empty(app.ChildProcessIds());

        app.RequestShutdown();
        Assert.True(app.Process.WaitForExit(5000), "process did not exit after --shutdown");
        Assert.Equal(0, app.Process.ExitCode);
        Assert.Contains("Shutdown complete.", app.LogText);
    }

    [Fact]
    public void Tray_start_has_no_window_and_still_exits()
    {
        using var dir = new TempDataDir();
        using var app = new AppProcess(dir.Path, "--tray");
        Assert.True(app.WaitForLog("BubbyBeam starting"));
        Thread.Sleep(800);
        app.Process.Refresh();
        Assert.Equal(IntPtr.Zero, app.Process.MainWindowHandle);
        app.RequestShutdown();
        Assert.True(app.Process.WaitForExit(5000));
    }

    [Fact]
    public void Second_launch_does_not_create_second_instance()
    {
        using var dir = new TempDataDir();
        using var first = new AppProcess(dir.Path, "--tray");
        Assert.True(first.WaitForLog("BubbyBeam starting"));
        using var second = new AppProcess(dir.Path);
        Assert.True(second.Process.WaitForExit(5000), "second instance should hand over and exit");
        Assert.Equal(0, second.Process.ExitCode);
        Assert.False(first.Process.HasExited);
        // The first instance was asked to show its editor.
        var sw = Stopwatch.StartNew();
        while (first.Process.MainWindowHandle == IntPtr.Zero && sw.ElapsedMilliseconds < 5000) { Thread.Sleep(50); first.Process.Refresh(); }
        Assert.NotEqual(IntPtr.Zero, first.Process.MainWindowHandle);
    }

    [Fact]
    public void Repeated_start_and_exit_leaves_nothing_behind()
    {
        using var dir = new TempDataDir();
        var times = new List<long>();
        for (int i = 0; i < 10; i++)
        {
            using var app = new AppProcess(dir.Path, "--tray");
            Assert.True(app.WaitForLog($"Args: --tray", 15000), $"cycle {i} did not start");
            times.Add(app.Started.ElapsedMilliseconds);
            app.RequestShutdown();
            Assert.True(app.Process.WaitForExit(5000), $"cycle {i} did not exit");
            // Truncate log between cycles so WaitForLog sees only this run.
            File.WriteAllText(app.LogPath, "");
        }
        Assert.Equal(0, CountInstances(dir.Path));
        output.WriteLine($"Start-to-ready times (ms): {string.Join(", ", times)}");
    }

    [Fact]
    public void Projection_with_saved_masks_starts_automatically_and_exit_removes_overlay()
    {
        using var dir = new TempDataDir();
        Directory.CreateDirectory(Path.Combine(dir.Path, "profiles"));
        File.WriteAllText(Path.Combine(dir.Path, "profiles", "T.json"),
            """{ "schemaVersion": 1, "name": "T", "masks": [ { "kind": "Rectangle", "center": {"x":0.02,"y":0.02}, "size": {"x":0.02,"y":0.02} } ] }""");
        File.WriteAllText(Path.Combine(dir.Path, "settings.json"), """{ "activeProfile": "T" }""");
        using var app = new AppProcess(dir.Path, "--tray");
        Assert.True(app.WaitForLog("Projection started"), app.LogText);
        app.RequestShutdown();
        Assert.True(app.Process.WaitForExit(5000));
        Assert.Contains("Projection stopped.", app.LogText);
    }

    [Fact]
    public void Content_only_setup_starts_projection_and_gpu_window()
    {
        // Regression: auto-start used to check cut-outs only, so a setup with just pictures stayed dark.
        using var dir = new TempDataDir();
        Directory.CreateDirectory(Path.Combine(dir.Path, "profiles"));
        File.WriteAllText(Path.Combine(dir.Path, "profiles", "C.json"),
            """{ "schemaVersion": 2, "name": "C", "sources": [ { "id": "aaaaaaaa-0000-0000-0000-000000000001", "name": "g", "kind": "TestPattern", "pattern": "Grid", "pixelWidth": 640, "pixelHeight": 360 } ], "surfaces": [ { "name": "a", "sourceId": "aaaaaaaa-0000-0000-0000-000000000001", "corners": [ {"x":0.95,"y":0.95}, {"x":0.99,"y":0.95}, {"x":0.99,"y":0.99}, {"x":0.95,"y":0.99} ] } ] }""");
        File.WriteAllText(Path.Combine(dir.Path, "settings.json"), """{ "activeProfile": "C" }""");
        using var app = new AppProcess(dir.Path, "--tray");
        Assert.True(app.WaitForLog("Projection started"), app.LogText);
        var sw = Stopwatch.StartNew();
        bool gpuWindow = false;
        while (!gpuWindow && sw.ElapsedMilliseconds < 5000)
        {
            Native.Win32.EnumWindows((h, _) =>
            {
                Native.Win32.GetWindowThreadProcessId(h, out uint pid);
                if (pid != app.Process.Id) return true;
                var sb = new System.Text.StringBuilder(64);
                Native.Win32.GetWindowText(h, sb, 64);
                if (sb.ToString() == "BubbyBeam Surfaces") { gpuWindow = true; return false; }
                return true;
            }, IntPtr.Zero);
            Thread.Sleep(100);
        }
        Assert.True(gpuWindow, "GPU surface window should exist");
        app.RequestShutdown();
        Assert.True(app.Process.WaitForExit(5000));
    }
}
