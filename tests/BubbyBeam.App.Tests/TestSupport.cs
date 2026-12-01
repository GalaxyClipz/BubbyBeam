using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Threading;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace BubbyBeam.App.Tests;

/// <summary>Runs a test body on a dedicated STA thread with its own WPF dispatcher.</summary>
public static class Sta
{
    public static void Run(Action body, int timeoutSeconds = 60)
    {
        Exception? error = null;
        var t = new Thread(() =>
        {
            try { body(); }
            catch (Exception ex) { error = ex; }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        if (!t.Join(TimeSpan.FromSeconds(timeoutSeconds))) throw new TimeoutException("STA test body timed out.");
        if (error != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
    }

    /// <summary>Processes pending dispatcher work (including rendering) for roughly <paramref name="ms"/>.</summary>
    public static void Pump(int ms = 150)
    {
        var sw = Stopwatch.StartNew();
        do
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () => frame.Continue = false);
            Dispatcher.PushFrame(frame);
            Thread.Sleep(10);
        } while (sw.ElapsedMilliseconds < ms);
    }
}

public sealed class TempDataDir : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "bubbybeam-apptests", Guid.NewGuid().ToString("N"));
    public TempDataDir() => Directory.CreateDirectory(Path);
    public void Dispose()
    {
        for (int i = 0; i < 10; i++)
        {
            try { Directory.Delete(Path, true); return; }
            catch (IOException) { Thread.Sleep(100); }
            catch (UnauthorizedAccessException) { Thread.Sleep(100); }
        }
    }
}

internal static class NativeTest
{
    [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
    [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(POINT p);
    [DllImport("user32.dll")] public static extern IntPtr GetAncestor(IntPtr h, uint flags);
    [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern uint GetGuiResources(IntPtr hProcess, uint flags);

    public static IntPtr RootAt(int x, int y) => GetAncestor(WindowFromPoint(new POINT { X = x, Y = y }), 2);

    public static (uint gdi, uint user, int handles) Resources()
    {
        using var p = Process.GetCurrentProcess();
        p.Refresh();
        return (GetGuiResources(p.Handle, 0), GetGuiResources(p.Handle, 1), p.HandleCount);
    }
}

/// <summary>Starts the real BubbyBeam.exe with an isolated data folder.</summary>
public sealed class AppProcess : IDisposable
{
    public static string ExePath
    {
        get
        {
            string dir = AppContext.BaseDirectory; // tests/.../bin/<cfg>/net10.0-windows/
            string cfg = dir.Contains($"{System.IO.Path.DirectorySeparatorChar}Release{System.IO.Path.DirectorySeparatorChar}") ? "Release" : "Debug";
            var root = new DirectoryInfo(dir);
            while (root != null && !File.Exists(System.IO.Path.Combine(root.FullName, "BubbyBeam.slnx"))) root = root.Parent;
            if (root == null) throw new InvalidOperationException("Solution root not found.");
            return System.IO.Path.Combine(root.FullName, "src", "BubbyBeam.App", "bin", cfg, "BubbyBeam.exe");
        }
    }

    public AppProcess(string dataDir, params string[] args) : this(dataDir, Array.Empty<(string, string)>(), args) { }

    public AppProcess(string dataDir, (string Name, string Value)[] env, params string[] args)
    {
        DataDir = dataDir;
        var psi = new ProcessStartInfo(ExePath) { UseShellExecute = false };
        foreach (var a in args) psi.ArgumentList.Add(a);
        psi.Environment["BUBBYBEAM_DATA_DIR"] = dataDir;
        foreach (var (n, v) in env) psi.Environment[n] = v;
        Started = Stopwatch.StartNew();
        Process = Process.Start(psi) ?? throw new InvalidOperationException("Could not start BubbyBeam.");
    }

    public Process Process { get; }
    public string DataDir { get; }
    public Stopwatch Started { get; }

    public string LogText => File.Exists(LogPath) ? ReadShared(LogPath) : "";
    public string LogPath => System.IO.Path.Combine(DataDir, "logs", "bubbybeam.log");

    private static string ReadShared(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var r = new StreamReader(fs);
        return r.ReadToEnd();
    }

    public bool WaitForLog(string text, int timeoutMs = 15000)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            if (LogText.Contains(text)) return true;
            if (Process.HasExited) return false;
            Thread.Sleep(50);
        }
        return false;
    }

    public void RequestShutdown()
    {
        var psi = new ProcessStartInfo(ExePath, "--shutdown") { UseShellExecute = false };
        psi.Environment["BUBBYBEAM_DATA_DIR"] = DataDir;
        using var p = Process.Start(psi)!;
        p.WaitForExit(10000);
    }

    /// <summary>Direct children of this process (via WMI-free toolhelp snapshot through Process API).</summary>
    public IReadOnlyList<int> ChildProcessIds()
    {
        var result = new List<int>();
        foreach (var p in System.Diagnostics.Process.GetProcesses())
        {
            try
            {
                if (ParentOf(p.Id) == Process.Id) result.Add(p.Id);
            }
            catch (Exception) { }
            finally { p.Dispose(); }
        }
        return result;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_BASIC_INFORMATION { public IntPtr R1, PebBase, R2a, R2b, UniqueProcessId, InheritedFromUniqueProcessId; }
    [DllImport("ntdll.dll")] private static extern int NtQueryInformationProcess(IntPtr h, int cls, ref PROCESS_BASIC_INFORMATION pbi, int len, out int ret);

    private static int ParentOf(int pid)
    {
        using var p = System.Diagnostics.Process.GetProcessById(pid);
        var pbi = new PROCESS_BASIC_INFORMATION();
        if (NtQueryInformationProcess(p.Handle, 0, ref pbi, Marshal.SizeOf(pbi), out _) != 0) return -1;
        return pbi.InheritedFromUniqueProcessId.ToInt32();
    }

    public void Dispose()
    {
        if (!Process.HasExited)
        {
            RequestShutdown();
            if (!Process.WaitForExit(5000)) Process.Kill(true);
        }
        Process.Dispose();
    }
}
