using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using BubbyBeam.App.Services;
using BubbyBeam.Core.Mapping;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using WinRT;

namespace BubbyBeam.App.Rendering;

/// <summary>Enumerates windows the user can sensibly pick for live capture.</summary>
public static class WindowList
{
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc proc, IntPtr l);
    private delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr h, uint cmd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr h, StringBuilder sb, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr h, StringBuilder sb, int n);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int value, int size);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool GetWindowDisplayAffinity(IntPtr h, out uint affinity);

    public static string ClassOf(IntPtr h) { var sb = new StringBuilder(256); GetClassName(h, sb, 256); return sb.ToString(); }
    public static string TitleOf(IntPtr h) { var sb = new StringBuilder(512); GetWindowText(h, sb, 512); return sb.ToString(); }

    public static string ProcessNameOf(IntPtr h)
    {
        GetWindowThreadProcessId(h, out uint pid);
        try { using var p = Process.GetProcessById((int)pid); return p.ProcessName; }
        catch (ArgumentException) { return ""; }
        catch (InvalidOperationException) { return ""; }
    }

    /// <param name="includeOwnProcess">Tests capture their own windows; the app never offers its own windows.</param>
    public static IReadOnlyList<WindowCandidate> Capturable(bool includeOwnProcess = false)
    {
        uint self = (uint)Environment.ProcessId;
        var list = new List<WindowCandidate>();
        EnumWindows((h, _) =>
        {
            if (!IsWindowVisible(h) || GetWindow(h, 4 /* GW_OWNER */) != IntPtr.Zero) return true;
            long ex = Native.Win32.GetExStyle(h);
            if ((ex & Native.Win32.WS_EX_TOOLWINDOW) != 0) return true;
            if (DwmGetWindowAttribute(h, 14 /* DWMWA_CLOAKED */, out int cloaked, 4) == 0 && cloaked != 0) return true;
            GetWindowThreadProcessId(h, out uint pid);
            if (pid == self && !includeOwnProcess) return true;
            string title = TitleOf(h);
            if (string.IsNullOrWhiteSpace(title)) return true;
            list.Add(new WindowCandidate(h.ToInt64(), ProcessNameOf(h), title, ClassOf(h)));
            return true;
        }, IntPtr.Zero);
        return list;
    }

    public static WindowMatch MatchFor(IntPtr h) => new() { ProcessName = ProcessNameOf(h), Title = TitleOf(h), ClassName = ClassOf(h) };
}

[ComImport, Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IGraphicsCaptureItemInterop
{
    IntPtr CreateForWindow([In] IntPtr window, [In] ref Guid iid);
    IntPtr CreateForMonitor([In] IntPtr monitor, [In] ref Guid iid);
}

[ComImport, Guid("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IDirect3DDxgiInterfaceAccess
{
    IntPtr GetInterface([In] ref Guid iid);
}

/// <summary>
/// Live picture of another app's window through Windows.Graphics.Capture (supported OS API; no injection, no hooks).
/// Handles resize (frame pool recreated), minimise (last frame kept), close (waits and reconnects when an
/// app with the same process/title reopens), and windows that forbid capture (reported, never bypassed).
/// Display-only: no input is forwarded to the captured app.
/// </summary>
public sealed class WindowCaptureSource : IDynamicSource
{
    public const int MaxSize = 2560;
    private static readonly Guid GraphicsCaptureItemIid = new("79C3F95B-31F7-4EC2-A464-632EF5D30760");
    private static readonly Guid Texture2DIid = typeof(ID3D11Texture2D).GUID;

    [DllImport("d3d11.dll")] private static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgiDevice, out IntPtr graphicsDevice);

    private readonly ID3D11Device _device;
    private readonly IDirect3DDevice _winrtDevice;
    private readonly WindowMatch _match;
    private readonly bool _allowOwnProcess;
    private IntPtr _hwnd;
    private GraphicsCaptureItem? _item;
    private Direct3D11CaptureFramePool? _pool;
    private GraphicsCaptureSession? _session;
    private Windows.Graphics.SizeInt32 _poolSize;
    private MipTexture? _texture;
    private long _lastFrameTicks = Environment.TickCount64;
    private volatile bool _closed;
    private long _nextReconnectTicks;
    private bool _disposed;

    public WindowCaptureSource(ID3D11Device device, ContentSource src, IntPtr hwndHint = default, bool allowOwnProcess = false)
    {
        Id = src.Id;
        _device = device;
        _match = src.Window ?? throw new InvalidOperationException("Window source without window details.");
        _allowOwnProcess = allowOwnProcess;
        using var dxgi = device.QueryInterface<IDXGIDevice>();
        Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgi.NativePointer, out var ptr));
        _winrtDevice = MarshalInterface<IDirect3DDevice>.FromAbi(ptr);
        Marshal.Release(ptr);
        var hwnd = hwndHint != IntPtr.Zero && WindowList.IsWindow(hwndHint) ? hwndHint : FindWindow();
        if (hwnd != IntPtr.Zero) Start(hwnd); else _closed = true;
    }

    public Guid Id { get; }
    public ID3D11ShaderResourceView? View { get; private set; }
    public int FramesShown { get; private set; }
    public IntPtr Hwnd => _hwnd;
    public int Reconnects { get; private set; }
    public int PoolRecreations { get; private set; }

    public SourceState State
    {
        get
        {
            if (_closed || _hwnd == IntPtr.Zero || !WindowList.IsWindow(_hwnd)) return SourceState.Closed;
            if (WindowList.GetWindowDisplayAffinity(_hwnd, out uint aff) && aff != 0) return SourceState.Protected;
            if (WindowList.IsIconic(_hwnd)) return SourceState.Minimized;
            return SourceState.Playing;
        }
    }

    public string Status => State switch
    {
        SourceState.Closed => $"\"{_match.Title}\" is closed. BubbyBeam will reconnect when {(_match.ProcessName.Length > 0 ? _match.ProcessName : "the app")} opens it again.",
        SourceState.Protected => "This app does not allow its window to be captured (protected content). BubbyBeam cannot show it.",
        SourceState.Minimized => "The window is minimised — showing its last picture. Restore it to see it live.",
        _ => IsBrowser && Environment.TickCount64 - _lastFrameTicks > 4000 ? BrowserTip : "Live",
    };

    /// <summary>Seconds since the app last sent a new picture (a still page sends none; a covered browser stops drawing).</summary>
    public double SecondsSinceFrame => (Environment.TickCount64 - _lastFrameTicks) / 1000.0;

    public bool IsBrowser => IsBrowserProcess(_match.ProcessName);

    public static bool IsBrowserProcess(string process) =>
        process.ToLowerInvariant() is "firefox" or "chrome" or "msedge" or "brave" or "opera" or "vivaldi" or "librewolf" or "waterfox" or "zen";

    /// <summary>
    /// Browsers stop drawing a window that is completely covered by other windows (to save power). Windows can only
    /// capture what the app draws, so a video then freezes on the projector. This is the browser's choice, not a
    /// capture failure; the fix is a browser setting.
    /// </summary>
    public const string BrowserTip = "No new picture for a few seconds. If a video should be playing: browsers pause drawing when their window is fully covered by other windows. Keep part of the browser visible, or turn that off — Firefox: about:config › widget.windows.window_occlusion_tracking.enabled = false, then restart Firefox. Chrome/Edge: start them with --disable-features=CalculateNativeWinOcclusion.";

    private IntPtr FindWindow()
    {
        var c = WindowMatcher.Find(_match, WindowList.Capturable(_allowOwnProcess));
        return c is { } w ? new IntPtr(w.Handle) : IntPtr.Zero;
    }

    private void Start(IntPtr hwnd)
    {
        StopCapture();
        _hwnd = hwnd;
        _closed = false;
        var factory = ActivationFactory.Get("Windows.Graphics.Capture.GraphicsCaptureItem");
        var interop = factory.AsInterface<IGraphicsCaptureItemInterop>();
        var iid = GraphicsCaptureItemIid;
        var itemPtr = interop.CreateForWindow(hwnd, ref iid);
        _item = GraphicsCaptureItem.FromAbi(itemPtr);
        Marshal.Release(itemPtr);
        _item.Closed += OnItemClosed;
        _poolSize = _item.Size;
        _pool = Direct3D11CaptureFramePool.CreateFreeThreaded(_winrtDevice, DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, _poolSize);
        _session = _pool.CreateCaptureSession(_item);
        _session.IsCursorCaptureEnabled = false;
        try { _session.IsBorderRequired = false; } // Windows 11; otherwise Windows draws a yellow border around the app
        catch (Exception ex) when (ex is InvalidCastException or COMException or UnauthorizedAccessException or NotSupportedException) { }
        _session.StartCapture();
    }

    private void OnItemClosed(GraphicsCaptureItem sender, object args) => _closed = true;

    private void StopCapture()
    {
        if (_item != null) _item.Closed -= OnItemClosed;
        // Dispose can fail with RPC_E_CANTCALLOUT_ININPUTSYNCCALL when Windows is ending the session;
        // that must never stop the rest of the shutdown.
        try { _session?.Dispose(); } catch (COMException) { }
        _session = null;
        try { _pool?.Dispose(); } catch (COMException) { }
        _pool = null;
        _item = null;
    }

    public void Apply(ContentSource settings) { }

    public bool Advance(ID3D11DeviceContext ctx)
    {
        if (_disposed) return false;
        if (State == SourceState.Closed)
        {
            // Reconnect at most every 2 s (window enumeration is cheap but not free).
            long now = Environment.TickCount64;
            if (now < _nextReconnectTicks) return false;
            _nextReconnectTicks = now + 2000;
            var hwnd = FindWindow();
            if (hwnd == IntPtr.Zero) return false;
            Log.Info($"Live window \"{_match.Title}\" found again; reconnecting.");
            Reconnects++;
            Start(hwnd);
        }
        if (_pool == null) return false;
        using var frame = _pool.TryGetNextFrame();
        if (frame == null) return false;
        var size = frame.ContentSize;
        if (size.Width != _poolSize.Width || size.Height != _poolSize.Height)
        {
            // App window resized: rebuild the pool at the new size; this frame is skipped.
            _poolSize = size;
            _pool.Recreate(_winrtDevice, DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, size);
            PoolRecreations++;
            return false;
        }
        var access = frame.Surface.As<IDirect3DDxgiInterfaceAccess>();
        var iid = Texture2DIid;
        using var src = new ID3D11Texture2D(access.GetInterface(ref iid));
        var sd = src.Description;
        int w = Math.Min(Math.Min(size.Width, (int)sd.Width), MaxSize), h = Math.Min(Math.Min(size.Height, (int)sd.Height), MaxSize);
        if (w <= 0 || h <= 0) return false;
        if (_texture == null || _texture.Width != w || _texture.Height != h)
        {
            _texture?.Dispose();
            _texture = new MipTexture(_device, w, h);
            View = _texture.View;
        }
        _texture.CopyFrom(ctx, src, w, h);
        _lastFrameTicks = Environment.TickCount64;
        FramesShown++;
        return true;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopCapture();
        _texture?.Dispose();
        View = null;
        _winrtDevice.Dispose();
    }
}
