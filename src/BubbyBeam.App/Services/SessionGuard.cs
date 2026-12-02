using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace BubbyBeam.App.Services;

/// <summary>
/// Handles Windows asking BubbyBeam to close (sign-out, shutdown, or an installer/updater using
/// Restart Manager).
/// <list type="bullet">
/// <item>WM_QUERYENDSESSION only saves. Nothing is closed yet, because another app may still cancel
/// the shutdown. (WPF's SessionEnding fires here, and exiting at that point closed BubbyBeam even when
/// Windows never signed out.)</item>
/// <item>WM_ENDSESSION with wParam=FALSE means the shutdown was cancelled, so BubbyBeam keeps running.</item>
/// <item>WM_ENDSESSION with ENDSESSION_CLOSEAPP means an installer asked apps to close while the user
/// stays signed in. BubbyBeam exits cleanly and starts itself again, in the tray.</item>
/// <item>A real sign-out or shutdown exits cleanly. RegisterApplicationRestart lets Windows reopen
/// BubbyBeam after the restart, if the "restart apps" setting is on.</item>
/// </list>
/// The real exit runs after the message returns. COM/WinRT calls fail inside these input-synchronous
/// messages, so no exit work happens while handling them.
/// </summary>
internal static class SessionGuard
{
    public const string RelaunchArg = "--relaunch";
    private const int WM_QUERYENDSESSION = 0x0011, WM_ENDSESSION = 0x0016;
    private const long ENDSESSION_CLOSEAPP = 0x1;
    private const int RESTART_NO_CRASH = 1, RESTART_NO_HANG = 2;

    private static HwndSource? _window;
    private static App? _app;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int RegisterApplicationRestart(string? commandLine, int flags);

    private delegate nint SubclassProc(nint hwnd, int msg, nint wParam, nint lParam, nint id, nint data);
    [DllImport("comctl32.dll")] private static extern bool SetWindowSubclass(nint hwnd, SubclassProc proc, nint id, nint data);
    [DllImport("comctl32.dll")] private static extern bool RemoveWindowSubclass(nint hwnd, SubclassProc proc, nint id);
    [DllImport("comctl32.dll")] private static extern nint DefSubclassProc(nint hwnd, int msg, nint wParam, nint lParam);
    private static readonly SubclassProc WpfFilter = FilterWpfWindow;   // kept alive for the process
    private static nint _wpfHwnd;

    public static void Install(App app)
    {
        _app = app;
        // A hidden top-level window. Message-only windows do not get the session broadcasts.
        var p = new HwndSourceParameters("BubbyBeam session") { Width = 0, Height = 0, WindowStyle = 0 };
        _window = new HwndSource(p);
        _window.AddHook(Hook);
        TakeOverWpfSessionHandling(app);
        try { RegisterApplicationRestart("--tray", RESTART_NO_CRASH | RESTART_NO_HANG); }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { }
    }

    /// <summary>
    /// WPF's own hidden window calls Application.Shutdown() as soon as Windows *asks* about ending the
    /// session, before Windows knows whether the sign-out goes ahead, and it does not go through
    /// ExitApplication. Its session messages are answered here instead, so they never reach WPF.
    /// If this can't be done (a WPF internals change), WPF keeps its old behaviour, which closes the
    /// app but never blocks Windows from signing out.
    /// </summary>
    private static void TakeOverWpfSessionHandling(App app)
    {
        try
        {
            var field = typeof(System.Windows.Application)
                .GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                .FirstOrDefault(f => f.FieldType.Name == "HwndWrapper");
            var wrapper = field?.GetValue(app);
            if (wrapper?.GetType().GetProperty("Handle")?.GetValue(wrapper) is nint h && h != 0
                && SetWindowSubclass(h, WpfFilter, 1, 0))
            {
                _wpfHwnd = h;
                return;
            }
            Log.Warn("Could not take over WPF's session-end handling; Windows sign-out prompts may close BubbyBeam early.");
        }
        catch (Exception ex) when (ex is System.Reflection.TargetException or MemberAccessException or DllNotFoundException or EntryPointNotFoundException)
        {
            Log.Warn("Could not take over WPF's session-end handling: " + ex.Message);
        }
    }

    private static nint FilterWpfWindow(nint hwnd, int msg, nint wParam, nint lParam, nint id, nint data)
    {
        if (msg == WM_QUERYENDSESSION) return 1;     // SessionGuard's own window does the work
        if (msg == WM_ENDSESSION) return 0;
        return DefSubclassProc(hwnd, msg, wParam, lParam);
    }

    public static void Uninstall()
    {
        if (_wpfHwnd != 0) { RemoveWindowSubclass(_wpfHwnd, WpfFilter, 1); _wpfHwnd = 0; }
        _window?.RemoveHook(Hook);
        _window?.Dispose();
        _window = null;
    }

    /// <summary>Pure decision logic, kept separate so it can be tested.</summary>
    internal enum Action { None, SaveOnly, Exit, ExitAndRelaunch }

    internal static Action Decide(int msg, nint wParam, nint lParam) => msg switch
    {
        WM_QUERYENDSESSION => Action.SaveOnly,
        WM_ENDSESSION when wParam == 0 => Action.None,                            // cancelled: keep running
        WM_ENDSESSION when ((long)lParam & ENDSESSION_CLOSEAPP) != 0 => Action.ExitAndRelaunch,
        WM_ENDSESSION => Action.Exit,
        _ => Action.None,
    };

    private static nint Hook(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg != WM_QUERYENDSESSION && msg != WM_ENDSESSION) return 0;
        var app = _app;
        if (app == null) return 0;
        var action = Decide(msg, wParam, lParam);
        switch (action)
        {
            case Action.SaveOnly:
                Log.Info("Windows asked whether BubbyBeam can close (sign-out, shutdown or an installer). Saving; still running.");
                try { app.Controller?.SaveNow(); } catch (Exception ex) { Log.Error("Save on session end failed", ex); }
                handled = true;
                return 1;   // allowed to end
            case Action.None when msg == WM_ENDSESSION:
                Log.Info("Windows cancelled the sign-out/shutdown; BubbyBeam keeps running.");
                break;
            case Action.Exit:
                Log.Info("Windows is signing out / shutting down; closing cleanly.");
                app.Dispatcher.BeginInvoke(app.ExitApplication);
                break;
            case Action.ExitAndRelaunch:
                Log.Info("An installer or updater asked running apps to close; BubbyBeam will close and start again.");
                StartRelaunch();
                app.Dispatcher.BeginInvoke(app.ExitApplication);
                break;
        }
        handled = true;
        return 0;
    }

    private static void StartRelaunch()
    {
        try
        {
            string? exe = Environment.ProcessPath;
            if (exe == null) return;
            Process.Start(new ProcessStartInfo(exe, $"--tray {RelaunchArg}") { UseShellExecute = false })?.Dispose();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Log.Error("Could not start BubbyBeam again after the installer closed it", ex);
        }
    }
}
