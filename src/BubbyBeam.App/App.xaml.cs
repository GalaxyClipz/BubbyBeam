using System.Threading;
using System.Windows;
using System.Windows.Threading;
using BubbyBeam.App.Projection;
using BubbyBeam.App.Services;
using BubbyBeam.App.UI;
using BubbyBeam.Core.Profiles;
using BubbyBeam.Core.Settings;

namespace BubbyBeam.App;

[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "Everything is disposed explicitly in ExitApplication; App lives as long as the process.")]
public partial class App : Application
{
    private Mutex? _instanceMutex;
    private EventWaitHandle? _showEvent;
    private EventWaitHandle? _exitEvent;
    private RegisteredWaitHandle? _showWait;
    private RegisteredWaitHandle? _exitWait;
    private DisplayService? _displays;
    private HotkeyService? _hotkeys;
    private TrayService? _tray;
    private MainWindow? _main;
    private bool _exiting;
    private RunMarker? _marker;
    private DispatcherTimer? _stableTimer;

    /// <summary>Set when this start skipped automatic projection (crash-loop guard or --safe). Shown on the Home page.</summary>
    public string? SafeStartReason { get; private set; }

    public ProjectionController? Controller { get; private set; }
    public HotkeyService? Hotkeys => _hotkeys;
    public bool IsExiting => _exiting;
    public DateTime StartedUtc { get; } = DateTime.UtcNow;

    public static new App Current => (App)Application.Current;

    public App()
    {
        // Earliest possible crash reporting (covers XAML resource parsing, before the logger exists).
        AppDomain.CurrentDomain.UnhandledException += (_, e) => WriteCrashReport(e.ExceptionObject as Exception);
    }

    internal static void WriteCrashReport(Exception? ex)
    {
        try
        {
            System.IO.Directory.CreateDirectory(AppPaths.Logs);
            string file = System.IO.Path.Combine(AppPaths.Logs, $"crash-{DateTime.Now:yyyyMMdd-HHmmss}.txt");
            System.IO.File.WriteAllText(file, $"BubbyBeam {typeof(App).Assembly.GetName().Version} crashed at {DateTime.Now:O}{Environment.NewLine}{Environment.NewLine}{ex}");
            Log.Error("Fatal unhandled exception", ex);
        }
        catch (Exception)
        {
            // Nothing else can be done while the process is dying.
        }
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var args = e.Args.Select(a => a.ToLowerInvariant()).ToHashSet();

        if (args.Contains("--shutdown"))
        {
            // Asks a running copy to exit completely (used by scripts/tests and the installer).
            if (EventWaitHandle.TryOpenExisting(AppPaths.ExitEventName, out var ev)) { ev.Set(); ev.Dispose(); }
            Shutdown(0);
            return;
        }

        _instanceMutex = new Mutex(true, AppPaths.MutexName, out bool first);
        if (!first && args.Contains(SessionGuard.RelaunchArg))
        {
            // Started by the copy that Windows asked to close: wait for it to finish exiting.
            for (int i = 0; i < 60 && !first; i++)
            {
                Thread.Sleep(500);
                try { first = _instanceMutex.WaitOne(0); }
                catch (AbandonedMutexException) { first = true; }
            }
        }
        if (!first)
        {
            if (EventWaitHandle.TryOpenExisting(AppPaths.ShowEventName, out var ev)) { ev.Set(); ev.Dispose(); }
            _instanceMutex.Dispose();
            _instanceMutex = null;
            Shutdown(0);
            return;
        }

        Log.Init(AppPaths.Logs);
        Log.Info($"BubbyBeam starting. Data: {AppPaths.Root}. Args: {string.Join(' ', e.Args)}");
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        TaskScheduler.UnobservedTaskException += (_, ex) => { Log.Error("Unobserved task exception", ex.Exception); ex.SetObserved(); };

        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, AppPaths.ShowEventName);
        _exitEvent = new EventWaitHandle(false, EventResetMode.AutoReset, AppPaths.ExitEventName);
        _showWait = ThreadPool.RegisterWaitForSingleObject(_showEvent, (_, _) => Dispatcher.BeginInvoke(ShowEditor), null, Timeout.Infinite, false);
        _exitWait = ThreadPool.RegisterWaitForSingleObject(_exitEvent, (_, _) => Dispatcher.BeginInvoke(ExitApplication), null, Timeout.Infinite, true);

        // Recovery from interrupted runs (crash, kill, power loss) — see RunMarker.
        _marker = new RunMarker(System.IO.Path.Combine(AppPaths.Root, "running.json"));
        _ = Task.Run(() => BubbyBeam.App.Rendering.ShaderCache.Prune());   // old shader versions left after an update
        _ = Task.Run(() =>
        {
            try
            {
                var snap = ProfileBackups.SnapshotToday(AppPaths.Profiles, AppPaths.Backups, DateTime.Now);
                if (snap != null) Log.Info($"Profiles backed up to {snap}");
            }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) { Log.Warn("Profile backup failed: " + ex.Message); }
        });
        var prev = _marker.Begin(DateTimeOffset.UtcNow);
        if (!prev.EndedCleanly) Log.Warn($"Previous run did not exit cleanly (quick failures in a row: {prev.QuickFailures}).");
        if (prev.SafeStart)
            SafeStartReason = $"BubbyBeam closed unexpectedly {prev.QuickFailures} times in a row right after starting, so the projection was not started automatically this time. Your setups are unchanged. Check Diagnostics for the error, then start the projection.";
        else if (args.Contains("--safe"))
            SafeStartReason = "Started in safe mode (--safe): the projection was not started automatically. Your setups are unchanged.";
        if (SafeStartReason != null) Log.Warn("Safe start: " + SafeStartReason);
        var started = DateTimeOffset.UtcNow;
        _stableTimer = new DispatcherTimer(RunMarker.StableAfter, DispatcherPriority.Background, (_, _) => { _stableTimer?.Stop(); _marker?.MarkStable(started); }, Dispatcher);
        _stableTimer.Start();
        SessionGuard.Install(this);

        _displays = new DisplayService(Dispatcher);
        Controller = new ProjectionController(Dispatcher, _displays, new ProfileStore(AppPaths.Profiles), new SettingsStore(AppPaths.SettingsFile));
        _hotkeys = new HotkeyService();
        _hotkeys.EmergencyPressed += (_, _) => Controller.ToggleBypass();
        _tray = new TrayService(Controller, ShowEditor, ExitApplication);

        if (SafeStartReason == null && Controller.Settings.StartProjectionOnLaunch && (Controller.Profile.Masks.Count > 0 || Controller.Profile.Surfaces.Count > 0))
            Controller.StartProjection();

        if (!args.Contains("--tray") || SafeStartReason != null) ShowEditor();
    }

    public void ShowEditor()
    {
        if (_exiting || Controller == null) return;
        _main ??= new MainWindow(Controller);
        if (!_main.IsVisible) _main.Show();
        if (_main.WindowState == WindowState.Minimized) _main.WindowState = WindowState.Normal;
        _main.Activate();
    }

    /// <summary>Editor closed with "minimize to tray" on.</summary>
    public void OnEditorHiddenToTray() => _tray?.ShowStillRunningHint();

    /// <summary>Full exit: every window, hook, hotkey, icon and handle is released, then the process ends.</summary>
    public void ExitApplication()
    {
        if (_exiting) return;
        _exiting = true;
        Log.Info("Exit requested; shutting down.");
        try
        {
            // Each step on its own: one failing step must not skip the rest (or the profile save).
            Step("timers", () => _stableTimer?.Stop());
            Step("save", () => Controller?.SaveNow());
            Step("calibration", () => Calibration.CalibrationSession.StopAll(TimeSpan.FromSeconds(3)));
            Step("editor", () => { _main?.CloseForExit(); _main = null; });
            Step("projection", () => Controller?.Dispose());
            Step("hotkeys", () => _hotkeys?.Dispose());
            Step("tray", () => _tray?.Dispose());
            Step("displays", () => _displays?.Dispose());
            Step("media", Rendering.MediaFoundationRuntime.Shutdown);
            Step("events", () =>
            {
                _showWait?.Unregister(null);
                _exitWait?.Unregister(null);
                _showEvent?.Dispose();
                _exitEvent?.Dispose();
            });
            Step("windows", () => { foreach (Window w in Windows.Cast<Window>().ToList()) w.Close(); });
            SessionGuard.Uninstall();
        }
        finally
        {
            try { _instanceMutex?.ReleaseMutex(); } catch (ApplicationException) { }
            _instanceMutex?.Dispose();
            _marker?.End();
            Log.Info("Shutdown complete.");
            Shutdown(0);
        }
    }

    private static void Step(string what, Action action)
    {
        try { action(); }
        catch (Exception ex) { Log.Error($"Error during shutdown ({what}); continuing", ex); }
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error("Unhandled UI exception", e.Exception);
        e.Handled = true; // keep projection alive; the error is logged and shown, not hidden
        MessageBox.Show($"Something went wrong:\n\n{e.Exception.Message}\n\nYour cut-outs are saved. Details are in the log (Diagnostics page).",
            "BubbyBeam", MessageBoxButton.OK, MessageBoxImage.Warning);
    }
}
