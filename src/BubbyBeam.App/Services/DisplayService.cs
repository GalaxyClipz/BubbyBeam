using System.Windows.Threading;
using BubbyBeam.App.Native;
using BubbyBeam.Core.Displays;
using Microsoft.Win32;

namespace BubbyBeam.App.Services;

/// <summary>
/// Enumerates displays (physical pixels, Per-Monitor-V2) and raises a debounced event when the
/// display layout changes (resolution, rotation, connect/disconnect, DPI).
/// </summary>
public sealed class DisplayService : IDisposable
{
    private readonly DispatcherTimer _debounce;
    private readonly Func<IReadOnlyList<DisplayInfo>> _enumerate;
    private bool _disposed;

    /// <param name="enumerate">Override for tests (simulated connect/disconnect). Defaults to the real Windows query.</param>
    public DisplayService(Dispatcher dispatcher, Func<IReadOnlyList<DisplayInfo>>? enumerate = null)
    {
        _enumerate = enumerate ?? Enumerate;
        _debounce = new DispatcherTimer(TimeSpan.FromMilliseconds(600), DispatcherPriority.Normal, OnDebounced, dispatcher);
        _debounce.Stop();
        SystemEvents.DisplaySettingsChanged += OnSystemDisplayChanged;
        Current = _enumerate();
    }

    public IReadOnlyList<DisplayInfo> Current { get; private set; }

    /// <summary>Raised on the UI thread after the layout has been stable for 600 ms.</summary>
    public event EventHandler<IReadOnlyList<DisplayInfo>>? DisplaysChanged;

    public int ChangeCount { get; private set; }

    private void OnSystemDisplayChanged(object? sender, EventArgs e)
    {
        // SystemEvents may call on its own thread; restart the timer on the dispatcher.
        _debounce.Dispatcher.BeginInvoke(() =>
        {
            if (_disposed) return;
            _debounce.Stop();
            _debounce.Start();
        });
    }

    private void OnDebounced(object? sender, EventArgs e)
    {
        _debounce.Stop();
        Refresh();
    }

    public void Refresh()
    {
        if (_disposed) return;
        Current = _enumerate();
        ChangeCount++;
        Log.Info($"Displays changed: {string.Join("; ", Current.Select(d => d.DisplayLabel))}");
        DisplaysChanged?.Invoke(this, Current);
    }

    public static IReadOnlyList<DisplayInfo> Enumerate()
    {
        var names = QueryDisplayConfigNames();
        var result = new List<DisplayInfo>();
        Win32.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMon, IntPtr _, ref Win32.RECT _, IntPtr _) =>
        {
            var mi = new Win32.MONITORINFOEX { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<Win32.MONITORINFOEX>() };
            if (!Win32.GetMonitorInfo(hMon, ref mi)) return true;
            double scale = 1.0;
            if (Win32.GetDpiForMonitor(hMon, 0 /*MDT_EFFECTIVE_DPI*/, out uint dx, out _) == 0 && dx > 0) scale = dx / 96.0;
            names.TryGetValue(mi.szDevice, out var n);
            result.Add(new DisplayInfo
            {
                GdiName = mi.szDevice,
                FriendlyName = string.IsNullOrWhiteSpace(n.Friendly) ? FallbackName(mi.szDevice) : n.Friendly,
                DevicePath = n.Path ?? "",
                X = mi.rcMonitor.Left,
                Y = mi.rcMonitor.Top,
                Width = mi.rcMonitor.Right - mi.rcMonitor.Left,
                Height = mi.rcMonitor.Bottom - mi.rcMonitor.Top,
                IsPrimary = (mi.dwFlags & Win32.MONITORINFOF_PRIMARY) != 0,
                DpiScale = scale,
                RotationDegrees = n.Rotation,
                RefreshHz = n.RefreshHz,
            });
            return true;
        }, IntPtr.Zero);
        // Stable order: primary first, then left-to-right.
        return result.OrderByDescending(d => d.IsPrimary).ThenBy(d => d.X).ThenBy(d => d.Y).ToList();
    }

    private static string FallbackName(string gdi) => "Display " + new string(gdi.Where(char.IsDigit).ToArray());

    private readonly record struct ConfigName(string? Friendly, string? Path, int Rotation, int RefreshHz);

    /// <summary>GDI device name → friendly monitor name / stable device path. Empty on failure (falls back gracefully).</summary>
    private static Dictionary<string, ConfigName> QueryDisplayConfigNames()
    {
        var map = new Dictionary<string, ConfigName>(StringComparer.OrdinalIgnoreCase);
        try
        {
            for (int attempt = 0; attempt < 3; attempt++)
            {
                if (Win32.GetDisplayConfigBufferSizes(Win32.QDC_ONLY_ACTIVE_PATHS, out uint np, out uint nm) != Win32.ERROR_SUCCESS) return map;
                var paths = new Win32.DISPLAYCONFIG_PATH_INFO[np];
                var modes = new Win32.DISPLAYCONFIG_MODE_INFO[nm];
                int rc = Win32.QueryDisplayConfig(Win32.QDC_ONLY_ACTIVE_PATHS, ref np, paths, ref nm, modes, IntPtr.Zero);
                if (rc == Win32.ERROR_INSUFFICIENT_BUFFER) continue; // topology changed between calls
                if (rc != Win32.ERROR_SUCCESS) return map;
                for (int i = 0; i < np; i++)
                {
                    var p = paths[i];
                    var src = new Win32.DISPLAYCONFIG_SOURCE_DEVICE_NAME
                    {
                        header = new Win32.DISPLAYCONFIG_DEVICE_INFO_HEADER
                        {
                            type = Win32.DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME,
                            size = (uint)System.Runtime.InteropServices.Marshal.SizeOf<Win32.DISPLAYCONFIG_SOURCE_DEVICE_NAME>(),
                            adapterId = p.sourceInfo.adapterId,
                            id = p.sourceInfo.id,
                        },
                    };
                    if (Win32.DisplayConfigGetDeviceInfo(ref src) != Win32.ERROR_SUCCESS) continue;
                    var tgt = new Win32.DISPLAYCONFIG_TARGET_DEVICE_NAME
                    {
                        header = new Win32.DISPLAYCONFIG_DEVICE_INFO_HEADER
                        {
                            type = Win32.DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME,
                            size = (uint)System.Runtime.InteropServices.Marshal.SizeOf<Win32.DISPLAYCONFIG_TARGET_DEVICE_NAME>(),
                            adapterId = p.targetInfo.adapterId,
                            id = p.targetInfo.id,
                        },
                    };
                    string? friendly = null, path = null;
                    if (Win32.DisplayConfigGetDeviceInfo(ref tgt) == Win32.ERROR_SUCCESS)
                    {
                        friendly = tgt.monitorFriendlyDeviceName;
                        path = tgt.monitorDevicePath;
                    }
                    int rotation = p.targetInfo.rotation switch { 2 => 90, 3 => 180, 4 => 270, _ => 0 };
                    var rr = p.targetInfo.refreshRate;
                    int hz = rr.Denominator == 0 ? 0 : (int)Math.Round((double)rr.Numerator / rr.Denominator);
                    // Mirrored/cloned displays share a source; keep the first target.
                    map.TryAdd(src.viewGdiDeviceName, new ConfigName(friendly, path, rotation, hz));
                }
                return map;
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"QueryDisplayConfig failed, using basic names: {ex.Message}");
        }
        return map;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        SystemEvents.DisplaySettingsChanged -= OnSystemDisplayChanged; // static event: must unsubscribe or we leak
        _debounce.Stop();
    }
}
