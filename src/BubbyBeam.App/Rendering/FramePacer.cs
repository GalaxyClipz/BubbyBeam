using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace BubbyBeam.App.Rendering;

/// <summary>
/// Wakes the UI thread at a fine, steady interval while animated content is shown, using a high-resolution
/// waitable timer (Windows 10 1803+). Normal timers have ~15.6 ms steps, which turns 30 fps into ~21–24 fps.
/// This does not change the system-wide timer resolution, and the thread exists only while running.
/// </summary>
public sealed class FramePacer : IDisposable
{
    private const uint CREATE_WAITABLE_TIMER_HIGH_RESOLUTION = 0x2, TIMER_ALL_ACCESS = 0x1F0003, INFINITE = 0xFFFFFFFF;
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern IntPtr CreateWaitableTimerExW(IntPtr attr, string? name, uint flags, uint access);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetWaitableTimer(IntPtr h, ref long due, int periodMs, IntPtr cb, IntPtr arg, bool resume);
    [DllImport("kernel32.dll")] private static extern uint WaitForMultipleObjects(uint count, IntPtr[] handles, bool all, uint ms);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);

    private readonly Dispatcher _dispatcher;
    private readonly Action _onTick;
    private Thread? _thread;
    private ManualResetEvent? _stop;
    private volatile bool _pending;
    private double _periodMs = 8;

    public FramePacer(Dispatcher dispatcher, Action onTick)
    {
        _dispatcher = dispatcher;
        _onTick = onTick;
    }

    public bool IsRunning => _thread != null;

    /// <summary>Wake-up period; a quarter of the frame interval keeps frame timing within a few ms.</summary>
    public void SetFrameRate(int fps) => _periodMs = Math.Clamp(1000.0 / fps / 4, 2, 20);

    public void Start()
    {
        if (_thread != null) return;
        _stop = new ManualResetEvent(false);
        var stop = _stop;
        _thread = new Thread(() => Run(stop)) { IsBackground = true, Name = "BubbyBeam frame pacer", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    public void Stop()
    {
        if (_thread == null) return;
        _stop!.Set();
        _thread.Join(1000);
        _thread = null;
        _stop.Dispose();
        _stop = null;
    }

    private void Run(ManualResetEvent stop)
    {
        IntPtr timer = CreateWaitableTimerExW(IntPtr.Zero, null, CREATE_WAITABLE_TIMER_HIGH_RESOLUTION, TIMER_ALL_ACCESS);
        bool highRes = timer != IntPtr.Zero;
        try
        {
            var handles = highRes ? new[] { stop.SafeWaitHandle.DangerousGetHandle(), timer } : null;
            while (true)
            {
                if (highRes)
                {
                    long due = -(long)(_periodMs * 10_000); // relative, 100 ns units
                    SetWaitableTimer(timer, ref due, 0, IntPtr.Zero, IntPtr.Zero, false);
                    if (WaitForMultipleObjects(2, handles!, false, INFINITE) == 0) return; // stop signalled
                }
                else if (stop.WaitOne((int)Math.Ceiling(_periodMs))) return; // older Windows: normal timer
                if (_pending) continue; // UI thread busy: don't pile up work
                _pending = true;
                _dispatcher.BeginInvoke(DispatcherPriority.Render, () => { _pending = false; _onTick(); });
            }
        }
        finally
        {
            if (highRes) CloseHandle(timer);
        }
    }

    public void Dispose() => Stop();
}
