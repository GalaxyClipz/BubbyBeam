using System.IO;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using BubbyBeam.App.Native;
using BubbyBeam.App.Services;
using BubbyBeam.Core.Displays;
using BubbyBeam.Core.Mapping;
using BubbyBeam.Core.Studio;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DirectComposition;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace BubbyBeam.App.Rendering;

/// <summary>
/// GPU output for content surfaces on one display. A click-through, top-most, non-activating window whose content
/// is a Direct3D 11 swap chain shown through DirectComposition with premultiplied alpha, so the real desktop shows
/// wherever nothing is drawn. It sits below the mask window, so masks always win.
/// Renders only when <see cref="Render"/> is called (content changed); there is no render loop.
/// </summary>
public sealed class SurfaceRenderWindow : IDisposable
{
    private const long WS_EX_NOREDIRECTIONBITMAP = 0x00200000;
    private const int WS_POPUP = unchecked((int)0x80000000);
    private const uint LWA_ALPHA = 0x2;
    private const uint WDA_NONE = 0, WDA_EXCLUDEFROMCAPTURE = 0x11;
    private const int MaskSize = 256;

    [DllImport("user32.dll")] private static extern bool SetLayeredWindowAttributes(IntPtr h, uint key, byte alpha, uint flags);
    [DllImport("user32.dll")] private static extern bool SetWindowDisplayAffinity(IntPtr h, uint affinity);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr h, int cmd);

    [StructLayout(LayoutKind.Sequential)]
    private struct Vertex { public float X, Y, U, V; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Params { public float CropL, CropT, CropR, CropB, Opacity, UseMask, Pad0, Pad1; }

    private const string Hlsl = """
        cbuffer P : register(b0) { float4 crop; float opacity; float useMask; float2 pad; };
        struct VSIn { float2 pos : POSITION; float2 uv : TEXCOORD0; };
        struct PSIn { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; };
        Texture2D content : register(t0);
        Texture2D shapeMask : register(t1);
        SamplerState samp : register(s0);
        PSIn VS(VSIn i) { PSIn o; o.pos = float4(i.pos, 0, 1); o.uv = i.uv; return o; }
        // High-quality shrink for windows/pictures shown much smaller than their source: 4 rotated-grid sub-samples
        // from one mip level finer than plain trilinear (sharper, less mush), then a light unsharp mask against the
        // next coarser level so small text keeps its edges on a low-resolution projector.
        float4 SampleHQ(Texture2D t, SamplerState s, float2 uv)
        {
            float2 dx = ddx(uv), dy = ddy(uv);
            float2 hx = dx * 0.5, hy = dy * 0.5;
            float4 s0 = t.SampleGrad(s, uv + dx * 0.125 + dy * 0.375, hx, hy);
            float4 s1 = t.SampleGrad(s, uv + dx * 0.375 - dy * 0.125, hx, hy);
            float4 s2 = t.SampleGrad(s, uv - dx * 0.125 - dy * 0.375, hx, hy);
            float4 s3 = t.SampleGrad(s, uv - dx * 0.375 + dy * 0.125, hx, hy);
            float4 c = (s0 + s1 + s2 + s3) * 0.25;
            float3 mn = min(min(s0.rgb, s1.rgb), min(s2.rgb, s3.rgb)), mx = max(max(s0.rgb, s1.rgb), max(s2.rgb, s3.rgb));
            float tw, th; t.GetDimensions(tw, th);
            float shrink = max(length(dx * float2(tw, th)), length(dy * float2(tw, th)));   // source px per screen px
            if (shrink > 1.2) {
                float4 blur = t.SampleGrad(s, uv, dx * 2, dy * 2);
                // Contrast-adaptive (like AMD CAS): strong on soft detail, gentle on already hard edges, so text
                // gets crisper without bright halos.
                float3 amp = sqrt(saturate(min(mn, 1 - mx) / max(mx, 1e-3)));
                float k = 0.6 * saturate((shrink - 1.2) / 2);
                c.rgb = saturate(c.rgb + (c.rgb - blur.rgb) * k * amp);
                c.rgb = min(c.rgb, c.a);                                          // stay premultiplied
            }
            return c;
        }
        float4 PS(PSIn i) : SV_Target
        {
            float2 t = crop.xy + i.uv * (1.0 - crop.xy - crop.zw);
            float4 c = SampleHQ(content, samp, t);
            float m = useMask > 0.5 ? shapeMask.Sample(samp, i.uv).r : 1.0;
            if (pad.x > 0.5) {
                // No MSAA (see-through modes): fade the last pixel inside each edge by its distance to the edge.
                float2 fw = max(fwidth(i.uv), 1e-6);
                float2 dd = min(i.uv, 1 - i.uv) / fw;
                m *= saturate(min(dd.x, dd.y) + 0.5);
            }
            return c * (m * opacity); // premultiplied in, premultiplied out
        }

        """;

    private sealed class Tex(ID3D11Texture2D texture, ID3D11ShaderResourceView view, long bytes) : IDisposable
    {
        public ID3D11ShaderResourceView View { get; } = view;
        public long Bytes { get; } = bytes;
        public void Dispose() { View.Dispose(); texture.Dispose(); }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEX
    {
        public uint cbSize, style; public IntPtr lpfnWndProc; public int cbClsExtra, cbWndExtra;
        public IntPtr hInstance, hIcon, hCursor, hbrBackground; public string? lpszMenuName, lpszClassName; public IntPtr hIconSm;
    }
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern ushort RegisterClassEx(ref WNDCLASSEX c);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowEx(uint ex, string cls, string title, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
    [DllImport("kernel32.dll", CharSet = CharSet.Ansi)] private static extern IntPtr GetProcAddress(IntPtr module, string name);

    /// <summary>Window class registered once per process. DefWindowProc is the window procedure: no managed callback needed.</summary>
    private static readonly Lazy<string> WindowClass = new(() =>
    {
        const string name = "BubbyBeamSurfaceWindow";
        var wc = new WNDCLASSEX
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEX>(),
            lpfnWndProc = GetProcAddress(GetModuleHandle("user32.dll"), "DefWindowProcW"),
            hInstance = GetModuleHandle(null),
            lpszClassName = name,
        };
        if (RegisterClassEx(ref wc) == 0 && Marshal.GetLastWin32Error() != 1410 /* class already exists */)
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(), "RegisterClassEx failed.");
        return name;
    });

    private DisplayInfo _display;
    private bool _excludeFromCapture;
    private bool _disposed;

    // GPU objects (recreated on device loss)
    private ID3D11Device? _device;
    private ID3D11DeviceContext? _context;
    private IDXGISwapChain1? _swapChain;
    private ID3D11RenderTargetView? _rtv;
    // MSAA target (8x or 4x): everything is drawn here and resolved into the back buffer, so slanted edges of angled
    // screens and frames are smooth instead of stair-stepped. Null when the GPU can't do it (then draw direct).
    private ID3D11Texture2D? _msaaTex;
    private ID3D11RenderTargetView? _msaaRtv;
    // MSAA is used only while an opaque painted wall fills the screen. With MSAA on, the see-through parts of
    // this composition swap chain showed as solid black (measured: DWM, even though the buffer read back as
    // transparent), which hid the desktop in Desktop Mapping / Hybrid (1.0.2 bug). Those modes smooth edges in
    // the shaders instead (edgeAA below, and the frame shader's sub-sampling).
    private bool _msaaOn;
    private ID3D11RenderTargetView DrawRtv => _msaaOn ? _msaaRtv! : _rtv!;
    /// <summary>MSAA sample count in use (1 = off). Tests, diagnostics.</summary>
    public int Samples { get; private set; } = 1;

    private void CreateMsaa()
    {
        _msaaRtv?.Dispose(); _msaaTex?.Dispose(); _msaaRtv = null; _msaaTex = null; Samples = 1;
        try
        {
            // 8x where the GPU has it (projector-size targets are small, so it is cheap), else 4x.
            // BUBBYBEAM_MSAA=0 turns it off (diagnostics).
            var env = Environment.GetEnvironmentVariable("BUBBYBEAM_MSAA");
            if (env == "0") return;
            uint n = uint.TryParse(env, out var forced) && forced is 2 or 4 or 8 ? forced
                   : _device!.CheckMultisampleQualityLevels(Format.B8G8R8A8_UNorm, 8) > 0 ? 8u
                   : _device!.CheckMultisampleQualityLevels(Format.B8G8R8A8_UNorm, 4) > 0 ? 4u : 0u;
            if (n == 0) return;
            _msaaTex = _device!.CreateTexture2D(new Texture2DDescription(Format.B8G8R8A8_UNorm, (uint)_display.Width, (uint)_display.Height, 1, 1,
                BindFlags.RenderTarget, ResourceUsage.Default, CpuAccessFlags.None, n, 0, ResourceOptionFlags.None));
            _msaaRtv = _device.CreateRenderTargetView(_msaaTex);
            Samples = (int)n;
        }
        catch (Exception ex)
        {
            Log.Warn($"MSAA off: {ex.Message}");
            _msaaRtv?.Dispose(); _msaaTex?.Dispose(); _msaaRtv = null; _msaaTex = null;
            Samples = 1;
        }
    }
    private IDCompositionDevice? _dcomp;
    private IDCompositionTarget? _target;
    private IDCompositionVisual? _visual;
    private ID3D11VertexShader? _vs;
    private ID3D11PixelShader? _ps;
    private ID3D11InputLayout? _layout;
    private ID3D11SamplerState? _sampler;
    private ID3D11BlendState? _blend;
    private ID3D11RasterizerState? _raster;
    private ID3D11Buffer? _cb;
    private Tex? _white;
    private WallRenderer? _studio;
    private NeonRenderer? _neon;
    private DynamicGeometry? _geo;
    private IReadOnlyList<BubbyBeam.Core.Masks.Mask> _allMasks = Array.Empty<BubbyBeam.Core.Masks.Mask>();
    private readonly Dictionary<Guid, (string Key, Tex? Tex)> _under = new();

    /// <summary>
    /// For a neon light: where the black cut-outs BELOW it are (half resolution, R8), so its glow is drawn over black
    /// there — the cut-out window has a gap for it. Null when nothing is below. Cached until the masks change.
    /// </summary>
    private ID3D11ShaderResourceView? UnderCoverage(BubbyBeam.Core.Masks.Mask light)
    {
        int idx = -1;
        for (int i = 0; i < _allMasks.Count; i++) if (_allMasks[i].Id == light.Id) { idx = i; break; }
        var below = idx > 0 ? _allMasks.Take(idx).Where(m => m.IsCutout).ToList() : [];
        int w = Math.Max(1, _display.Width / 2), h = Math.Max(1, _display.Height / 2);
        var key = below.Count == 0 ? "" : string.Join("|", below.Select(m => $"{m.Kind}{m.Center}{m.Size}{m.RotationDegrees}{m.Smoothing}{string.Join(";", m.Points)}")) + $"{w}x{h}";
        if (_under.TryGetValue(light.Id, out var e) && e.Key == key) return e.Tex?.View;
        e.Tex?.Dispose();
        Tex? tex = null;
        if (below.Count > 0)
        {
            var dv = new System.Windows.Media.DrawingVisual();
            using (var dc = dv.RenderOpen())
                foreach (var m in below)
                    if (Projection.OverlayWindow.BuildGeometry(m, w, h) is { } g) dc.DrawGeometry(System.Windows.Media.Brushes.White, null, g);
            var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(w, h, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
            rtb.Render(dv);
            var px = new byte[w * h * 4];
            rtb.CopyPixels(px, w * 4, 0);
            var a = new byte[w * h];
            for (int i = 0; i < a.Length; i++) a[i] = px[i * 4 + 3];
            tex = CreateTexture(w, h, a, Format.R8_UNorm, 1);
        }
        _under[light.Id] = (key, tex);
        foreach (var gone in _under.Keys.Where(k => _lastLights.All(l => l.Id != k)).ToList()) { _under[gone].Tex?.Dispose(); _under.Remove(gone); }
        return tex?.View;
    }
    private IReadOnlyList<BubbyBeam.Core.Masks.Mask> _lastLights = Array.Empty<BubbyBeam.Core.Masks.Mask>();
    private bool _animLights;
    private WallScene _lastScene = WallScene.None;
    private readonly Dictionary<Guid, Tex> _sourceTextures = new();
    private readonly Dictionary<Guid, (string Key, Tex Tex)> _maskTextures = new();
    private readonly Dictionary<Guid, IDynamicSource> _dynamic = new();
    private readonly FramePacer _tick;
    private IReadOnlyList<Surface> _lastSurfaces = Array.Empty<Surface>();
    private IReadOnlyList<ContentSource> _lastSources = Array.Empty<ContentSource>();
    private int _frameRate = 30;
    private double _wallScale = 1;
    private readonly BubbyBeam.Core.Settings.AdaptiveFrameRate _adaptive = new(30);

    public SurfaceRenderWindow(DisplayInfo display, bool excludeFromCapture = true)
    {
        _display = display;
        // BUBBYBEAM_CAPTURABLE=1: let screenshots see the projected picture (diagnostics; off by default so
        // BubbyBeam never captures its own output).
        if (Environment.GetEnvironmentVariable("BUBBYBEAM_CAPTURABLE") == "1") excludeFromCapture = false;
        _excludeFromCapture = excludeFromCapture;
        // Created with raw CreateWindowEx: WS_EX_LAYERED must be given at creation together with
        // WS_EX_NOREDIRECTIONBITMAP (Windows refuses to add it later, and WPF's HwndSource strips it),
        // and LAYERED + TRANSPARENT is what makes a top-level window click-through for other apps.
        long ex = Win32.WS_EX_TOPMOST | Win32.WS_EX_TOOLWINDOW | Win32.WS_EX_NOACTIVATE | Win32.WS_EX_TRANSPARENT | Win32.WS_EX_LAYERED | WS_EX_NOREDIRECTIONBITMAP;
        Handle = CreateWindowEx((uint)ex, WindowClass.Value, "BubbyBeam Surfaces", unchecked((uint)WS_POPUP),
            display.X, display.Y, display.Width, display.Height, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        if (Handle == IntPtr.Zero) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(), "Could not create the surface window.");
        SetLayeredWindowAttributes(Handle, 0, 255, LWA_ALPHA); // a layered window is invisible until this is set
        SetWindowDisplayAffinity(Handle, excludeFromCapture ? WDA_EXCLUDEFROMCAPTURE : WDA_NONE);
        _tick = new FramePacer(Dispatcher.CurrentDispatcher, () => OnTick(this, EventArgs.Empty));
        _tick.SetFrameRate(_frameRate);
        CreateGpu();
        Place();
        ShowWindow(Handle, 4 /* SW_SHOWNOACTIVATE */);
    }

    public IntPtr Handle { get; }
    public DisplayInfo Display => _display;
    public int RenderCount { get; private set; }
    public double LastRenderMs { get; private set; }
    public int DeviceRecreations { get; private set; }
    public long TextureBytes => _sourceTextures.Values.Sum(t => t.Bytes) + _maskTextures.Values.Sum(t => t.Tex.Bytes);
    public int CachedSourceTextures => _sourceTextures.Count;

    /// <summary>Live/animated sources currently alive (only those on visible surfaces).</summary>
    public IReadOnlyCollection<IDynamicSource> DynamicSources => _dynamic.Values;
    public IDynamicSource? Dynamic(Guid sourceId) => _dynamic.GetValueOrDefault(sourceId);
    /// <summary>True while animated content is visible; then the window redraws at <see cref="FrameRate"/> at most.</summary>
    public bool IsTicking => _tick.IsRunning;
    public int TickRenders { get; private set; }
    public int MaxLiveWindows { get; set; } = 4;
    public int MaxVideos { get; set; } = 4;
    /// <summary>Tests capture their own windows; the app never does.</summary>
    public bool AllowOwnProcessCapture { get; set; }

    /// <summary>Frame-rate cap for animated content (15–60).</summary>
    public int FrameRate
    {
        get => _frameRate;
        set { _frameRate = Math.Clamp(value, 5, 60); _adaptive.Cap = _frameRate; _tick.SetFrameRate(_adaptive.Current); }
    }

    /// <summary>Frame rate actually used: the cap, or lower while adaptive quality has stepped it down (slow frames).</summary>
    public int EffectiveFrameRate => _adaptive.Current;
    public bool FrameRateReduced => _adaptive.IsReduced;

    /// <summary>Tests only: added to each measured animated-frame cost (simulates a slow GPU).</summary>
    internal double TestExtraFrameCostMs { get; set; }

    /// <summary>Resolution of the cached wall texture relative to the projector (quality preset; 1 = native).</summary>
    public double WallScale
    {
        get => _wallScale;
        set => _wallScale = Math.Clamp(double.IsFinite(value) ? value : 1, 0.25, 1);
    }
    public string? LastError { get; private set; }

    /// <summary>Supplies pixels for a source (called only when its texture is not cached).</summary>
    public Func<ContentSource, PixelData>? PixelProvider { get; set; }

    public bool ExcludeFromCapture
    {
        get => _excludeFromCapture;
        set { _excludeFromCapture = value; SetWindowDisplayAffinity(Handle, value ? WDA_EXCLUDEFROMCAPTURE : WDA_NONE); }
    }

    public void MoveTo(DisplayInfo d)
    {
        bool resized = d.Width != _display.Width || d.Height != _display.Height;
        _display = d;
        Place();
        if (resized && _swapChain != null)
        {
            _rtv?.Dispose();
            _swapChain.ResizeBuffers(2, (uint)d.Width, (uint)d.Height, Format.B8G8R8A8_UNorm, SwapChainFlags.None).CheckError();
            using (var back = _swapChain.GetBuffer<ID3D11Texture2D>(0)) _rtv = _device!.CreateRenderTargetView(back);
            CreateMsaa();
        }
    }

    private void Place() =>
        Win32.SetWindowPos(Handle, Win32.HWND_TOPMOST, _display.X, _display.Y, _display.Width, _display.Height, Win32.SWP_NOACTIVATE | Win32.SWP_NOOWNERZORDER);

    public void ReassertTopmost() =>
        Win32.SetWindowPos(Handle, Win32.HWND_TOPMOST, 0, 0, 0, 0, Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE | Win32.SWP_NOOWNERZORDER);

    // ------------------------------------------------------------------ GPU setup

    private static byte[] VsBytecode => ShaderCache.Get(Hlsl, "VS", "vs_4_0");
    private static byte[] PsBytecode => ShaderCache.Get(Hlsl, "PS", "ps_4_0");

    private void CreateGpu()
    {
        FeatureLevel[] levels = [FeatureLevel.Level_11_0, FeatureLevel.Level_10_1, FeatureLevel.Level_10_0];
        D3D11.D3D11CreateDevice(IntPtr.Zero, DriverType.Hardware, DeviceCreationFlags.BgraSupport, levels, out _device, out _context).CheckError();
        // Media Foundation decodes on its own threads with this device.
        using (var mt = _device!.QueryInterface<ID3D11Multithread>()) mt.SetMultithreadProtected(true);
        using var dxgiDevice = _device!.QueryInterface<IDXGIDevice>();
        using var adapter = dxgiDevice.GetAdapter();
        using var factory = adapter.GetParent<IDXGIFactory2>();
        var desc = new SwapChainDescription1
        {
            Width = (uint)_display.Width,
            Height = (uint)_display.Height,
            Format = Format.B8G8R8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0),
            BufferUsage = Usage.RenderTargetOutput,
            BufferCount = 2,
            Scaling = Scaling.Stretch,
            SwapEffect = SwapEffect.FlipSequential,
            AlphaMode = AlphaMode.Premultiplied,
        };
        _swapChain = factory.CreateSwapChainForComposition(_device, desc, null);
        using (var back = _swapChain.GetBuffer<ID3D11Texture2D>(0)) _rtv = _device.CreateRenderTargetView(back);
        CreateMsaa();

        _dcomp = DComp.DCompositionCreateDevice<IDCompositionDevice>(dxgiDevice);
        _dcomp.CreateTargetForHwnd(Handle, true, out _target).CheckError();
        _visual = _dcomp.CreateVisual();
        _visual.SetContent(_swapChain).CheckError();
        _target!.SetRoot(_visual).CheckError();
        _dcomp.Commit().CheckError();

        var vsCode = VsBytecode;
        _vs = _device.CreateVertexShader(vsCode);
        _ps = _device.CreatePixelShader(PsBytecode);

        _layout = _device.CreateInputLayout(
            [new InputElementDescription("POSITION", 0, Format.R32G32_Float, 0, 0), new InputElementDescription("TEXCOORD", 0, Format.R32G32_Float, 8, 0)],
            vsCode);
        // Anisotropic + mip maps: content shown smaller or at an angle stays sharp instead of pixelated/sparkly.
        _sampler = _device.CreateSamplerState(new SamplerDescription(Filter.Anisotropic, TextureAddressMode.Clamp, TextureAddressMode.Clamp,
            TextureAddressMode.Clamp, 0, 8, ComparisonFunction.Never, new Vortice.Mathematics.Color4(0, 0, 0, 0), 0, float.MaxValue));
        _blend = _device.CreateBlendState(new BlendDescription(Blend.One, Blend.InverseSourceAlpha));
        _raster = _device.CreateRasterizerState(new RasterizerDescription(CullMode.None, FillMode.Solid));
        _cb = _device.CreateBuffer((uint)Marshal.SizeOf<Params>(), BindFlags.ConstantBuffer, ResourceUsage.Default, CpuAccessFlags.None, ResourceOptionFlags.None, 0);
        _white = CreateTexture(1, 1, [255], Format.R8_UNorm, 1);
        _neon = new NeonRenderer(_device);
        _geo = new DynamicGeometry(_device);
        var dispatcher = Dispatcher.CurrentDispatcher;
        _studio = new WallRenderer(_device, () => dispatcher.BeginInvoke(() =>
        {
            if (!_disposed && _context != null && _lastScene.DrawWall) Render(_lastSurfaces, _lastSources, _lastScene, _lastLights, _allMasks);   // keep the neon lights
        }));
        Clear();
    }

    private void ReleaseGpu()
    {
        foreach (var d in _dynamic.Values) d.Dispose();
        _dynamic.Clear();
        foreach (var t in _sourceTextures.Values) t.Dispose();
        _sourceTextures.Clear();
        foreach (var t in _maskTextures.Values) t.Tex.Dispose();
        _maskTextures.Clear();
        _white?.Dispose(); _white = null;
        _studio?.Dispose(); _studio = null;
        _neon?.Dispose(); _neon = null;
        _geo?.Dispose(); _geo = null;
        foreach (var u in _under.Values) u.Tex?.Dispose();
        _under.Clear();
        _cb?.Dispose(); _raster?.Dispose(); _blend?.Dispose(); _sampler?.Dispose(); _layout?.Dispose(); _ps?.Dispose(); _vs?.Dispose();
        _visual?.Dispose(); _target?.Dispose(); _dcomp?.Dispose();
        _msaaRtv?.Dispose(); _msaaTex?.Dispose(); _msaaRtv = null; _msaaTex = null;
        _rtv?.Dispose(); _swapChain?.Dispose();
        _context?.ClearState(); _context?.Flush(); _context?.Dispose(); _device?.Dispose();
        _cb = null; _raster = null; _blend = null; _sampler = null; _layout = null; _ps = null; _vs = null;
        _visual = null; _target = null; _dcomp = null; _rtv = null; _swapChain = null; _context = null; _device = null;
    }

    private unsafe Tex CreateTexture(int w, int h, byte[] data, Format format, int bytesPerPixel)
    {
        fixed (byte* p = data)
        {
            var desc = new Texture2DDescription(format, (uint)w, (uint)h, 1, 1, BindFlags.ShaderResource, ResourceUsage.Immutable, CpuAccessFlags.None, 1, 0, ResourceOptionFlags.None);
            var tex = _device!.CreateTexture2D(desc, [new SubresourceData((IntPtr)p, (uint)(w * bytesPerPixel), 0)]);
            return new Tex(tex, _device.CreateShaderResourceView(tex), (long)w * h * bytesPerPixel);
        }
    }

    // ------------------------------------------------------------------ rendering

    private void Clear()
    {
        _context!.ClearRenderTargetView(_rtv!, new Color4(0, 0, 0, 0));
        _swapChain!.Present(1, PresentFlags.None);
    }

    /// <summary>
    /// Draws the given surfaces (bottom → top). Textures for sources no longer used are released afterwards.
    /// Recovers once from GPU device loss (driver update/reset).
    /// </summary>
    public void Render(IReadOnlyList<Surface> surfaces, IReadOnlyList<ContentSource> sources, WallScene? scene = null,
        IReadOnlyList<BubbyBeam.Core.Masks.Mask>? lights = null, IReadOnlyList<BubbyBeam.Core.Masks.Mask>? allMasks = null)
    {
        if (_disposed) return;
        _allMasks = allMasks ?? Array.Empty<BubbyBeam.Core.Masks.Mask>();
        _lastSurfaces = surfaces;
        _lastSources = sources;
        _lastLights = lights ?? Array.Empty<BubbyBeam.Core.Masks.Mask>();
        _lastScene = scene ?? WallScene.None;
        try
        {
            RenderCore(surfaces, sources);
        }
        catch (SharpGen.Runtime.SharpGenException ex) when (IsDeviceLost(ex))
        {
            Log.Warn($"GPU device lost ({ex.ResultCode}); recreating renderer.");
            DeviceRecreations++;
            ReleaseGpu();
            CreateGpu();
            RenderCore(surfaces, sources);
        }
    }

    private static bool IsDeviceLost(SharpGen.Runtime.SharpGenException ex) =>
        ex.ResultCode == Vortice.DXGI.ResultCode.DeviceRemoved || ex.ResultCode == Vortice.DXGI.ResultCode.DeviceReset;

    /// <summary>Times the wall material was rendered (it is cached between frames).</summary>
    public int WallRenders => _studio?.WallRenders ?? 0;
    public long WallTextureBytes => _studio?.WallTextureBytes ?? 0;

    private void RenderCore(IReadOnlyList<Surface> surfaces, IReadOnlyList<ContentSource> sources)
    {
        var scene = _lastScene;
        LastError = null;
        var ctx = _context!;
        _msaaOn = _msaaRtv != null && scene.DrawWall && scene.WallOpacity >= 0.99;
        SetPipeline(ctx);
        ctx.ClearRenderTargetView(DrawRtv, new Color4(0, 0, 0, 0));
        if (scene.DrawWall && scene.WallOpacity > 0) _studio!.DrawWall(ctx, scene, DrawRtv, _display.Width, _display.Height, _wallScale);
        RenderSurfaces(ctx, surfaces, sources, scene);
    }

    /// <summary>Neon lights currently drawn (tests, diagnostics).</summary>
    public int NeonDraws => _neon?.Draws ?? 0;

    private void SetPipeline(ID3D11DeviceContext ctx)
    {
        ctx.OMSetRenderTargets(DrawRtv);
        ctx.RSSetViewport(0, 0, _display.Width, _display.Height);
        ctx.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        ctx.IASetInputLayout(_layout);
        ctx.VSSetShader(_vs);
        ctx.PSSetShader(_ps);
        ctx.PSSetSampler(0, _sampler);
        ctx.OMSetBlendState(_blend);
        ctx.RSSetState(_raster);
        ctx.VSSetConstantBuffer(0, _cb);
        ctx.PSSetConstantBuffer(0, _cb);
    }

    private void RenderSurfaces(ID3D11DeviceContext ctx, IReadOnlyList<Surface> surfaces, IReadOnlyList<ContentSource> sources, WallScene scene)
    {
        var sw = Stopwatch.StartNew();
        var used = new HashSet<Guid>();
        var usedDynamic = new HashSet<Guid>();
        var usedMasks = new HashSet<Guid>();
        foreach (var s in surfaces)
        {
            if (!s.Visible || s.Opacity <= 0 || !SurfaceGeometry.IsValid(s)) continue;
            var src = s.SourceId is Guid sid ? sources.FirstOrDefault(x => x.Id == sid) : null;
            bool framed = s.Frame != null && scene.Decorations && FrameGeometry.CanFrame(s);
            if (src == null && !framed) continue;
            ID3D11ShaderResourceView? view = null;
            if (src == null) { }
            else if (src.IsAnimated)
            {
                bool fresh = !_dynamic.ContainsKey(src.Id);
                var dyn = GetDynamic(src, ctx);
                if (fresh) SetPipeline(ctx);     // a new effect/model drew its first frame into its own target
                usedDynamic.Add(src.Id);
                view = dyn.View;
            }
            else
            {
                view = GetSourceTexture(src)?.View;
                if (view != null) used.Add(src.Id);
            }
            if (framed)
            {
                var f = s.Frame!;
                if (scene.Lighting) _studio!.DrawShadow(ctx, scene, s, f, _display.Width, _display.Height);
                if (f.Wire && f.Style is not (FrameStyle.Shelf or FrameStyle.None)) _studio!.DrawWire(ctx, scene, s, f, _display.Width, _display.Height);
                _studio!.DrawFramed(ctx, scene, s, f, f.Style == FrameStyle.Shelf ? null : view, _white!.View, _display.Width, _display.Height);
                continue;
            }
            if (view == null) continue;
            ctx.PSSetShader(_ps);
            ctx.PSSetConstantBuffer(0, _cb);
            var mask = GetMaskTexture(s);
            if (mask != null) usedMasks.Add(s.Id);

            var mesh = SurfaceGeometry.Tessellate(s);
            var verts = new Vertex[mesh.Positions.Length];
            for (int i = 0; i < verts.Length; i++)
                verts[i] = new Vertex { X = (float)(mesh.Positions[i].X * 2 - 1), Y = (float)(1 - mesh.Positions[i].Y * 2), U = (float)mesh.Uvs[i].X, V = (float)mesh.Uvs[i].Y };
            var c = s.Crop.Sanitized();
            var prm = new Params { CropL = (float)c.Left, CropT = (float)c.Top, CropR = (float)c.Right, CropB = (float)c.Bottom, Opacity = (float)s.Opacity, UseMask = mask != null ? 1 : 0, Pad0 = _msaaOn ? 0 : 1 };
            ctx.UpdateSubresource(in prm, _cb!);
            _geo!.Bind<Vertex>(ctx, verts, mesh.Indices);
            ctx.PSSetShaderResource(0, view);
            ctx.PSSetShaderResource(1, (mask ?? _white!).View);
            ctx.DrawIndexed((uint)mesh.Indices.Length, 0, 0);
        }

        // Neon lights on top of the content (the cut-out window above hides their inner half).
        _animLights = false;
        if (_lastLights.Count > 0 && _neon != null)
        {
            bool litWall = _lastScene.DrawWall && _lastScene.WallOpacity >= 0.99;
            _neon.Draw(ctx, _lastLights, _display.Width, _display.Height, _frameClock.Elapsed.TotalSeconds, Services.AudioMonitor.Levels, UnderCoverage,
                litWall, _blend);
            _animLights = _lastLights.Any(l => l.Neon?.IsAnimated == true);
        }

        // Release GPU memory for content that is no longer shown.
        foreach (var id in _sourceTextures.Keys.Where(k => !used.Contains(k)).ToList()) { _sourceTextures[id].Dispose(); _sourceTextures.Remove(id); }
        foreach (var id in _maskTextures.Keys.Where(k => !usedMasks.Contains(k)).ToList()) { _maskTextures[id].Tex.Dispose(); _maskTextures.Remove(id); }
        foreach (var id in _dynamic.Keys.Where(k => !usedDynamic.Contains(k)).ToList()) { _dynamic[id].Dispose(); _dynamic.Remove(id); }
        if (_dynamic.Count > 0 || _animLights) _tick.Start();
        else _tick.Stop();

        // Sync interval 0: DWM composes this window anyway; waiting for vblank would stall the UI thread.
        if (_msaaOn)
        {
            using var back = _swapChain!.GetBuffer<ID3D11Texture2D>(0);
            ctx.ResolveSubresource(back, 0, _msaaTex!, 0, Format.B8G8R8A8_UNorm);
        }
        _swapChain!.Present(0, PresentFlags.None).CheckError();
        RenderCount++;
        LastRenderMs = sw.Elapsed.TotalMilliseconds;
    }

    private IDynamicSource GetDynamic(ContentSource src, ID3D11DeviceContext ctx)
    {
        if (_dynamic.TryGetValue(src.Id, out var d)) { d.Apply(src); return d; }
        try
        {
            int windows = _dynamic.Values.Count(x => x is WindowCaptureSource), videos = _dynamic.Values.Count(x => x is VideoSource);
            d = src.Kind switch
            {
                SourceKind.Window when windows >= MaxLiveWindows => new UnavailableSource(src.Id, SourceState.LimitReached,
                    $"Limit of {MaxLiveWindows} live windows reached (Settings). Remove one or raise the limit."),
                SourceKind.Video when videos >= MaxVideos => new UnavailableSource(src.Id, SourceState.LimitReached,
                    $"Limit of {MaxVideos} videos reached (Settings). Remove one or raise the limit."),
                SourceKind.Gif => new GifSource(_device!, src),
                SourceKind.Clock => new ClockSource(_device!, src),
                SourceKind.Video => new VideoSource(_device!, src),
                SourceKind.Window => new WindowCaptureSource(_device!, src, allowOwnProcess: AllowOwnProcessCapture),
                SourceKind.Effect => new EffectSource(_device!, src),
                SourceKind.Model => new ModelSource(_device!, src),
                _ => new UnavailableSource(src.Id, SourceState.Error, "Unknown content type."),
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or InvalidOperationException
                                       or ArgumentException or COMException or SharpGen.Runtime.SharpGenException or FileFormatException or FormatException)
        {
            Log.Warn($"Could not start \"{src.Name}\": {ex.Message}");
            d = new UnavailableSource(src.Id, ex is FileNotFoundException ? SourceState.Missing : SourceState.Error,
                ex is FileNotFoundException ? $"The file for \"{src.Name}\" is missing." : $"\"{src.Name}\" could not be started: {ex.Message}");
        }
        _dynamic[src.Id] = d;
        d.Advance(ctx); // first frame right away where available
        return d;
    }

    private readonly Stopwatch _frameClock = Stopwatch.StartNew();
    private double _lastFrameMs = double.MinValue;

    private void OnTick(object? sender, EventArgs e)
    {
        if (_disposed || _context == null) return;
        double now = _frameClock.Elapsed.TotalMilliseconds, interval = 1000.0 / _adaptive.Current;
        if (now - _lastFrameMs < interval * 0.85) return; // not due yet (keeps the cap)
        bool changed = false;
        try
        {
            var cost = Stopwatch.StartNew();
            foreach (var d in _dynamic.Values) changed |= d.Advance(_context);
            changed |= _animLights;
            if (changed)
            {
                _lastFrameMs = now;
                TickRenders++;
                RenderCore(_lastSurfaces, _lastSources);
                // Adaptive quality: frame cost (decode copy + draw) against the interval.
                if (_adaptive.Report(cost.Elapsed.TotalMilliseconds + TestExtraFrameCostMs, now))
                {
                    _tick.SetFrameRate(_adaptive.Current);
                    Log.Info($"Adaptive quality: animated content now ≤ {_adaptive.Current} fps (cap {_adaptive.Cap}).");
                }
            }
        }
        catch (SharpGen.Runtime.SharpGenException ex) when (IsDeviceLost(ex))
        {
            Log.Warn($"GPU device lost during playback ({ex.ResultCode}); recreating renderer.");
            DeviceRecreations++;
            ReleaseGpu();
            CreateGpu();
            RenderCore(_lastSurfaces, _lastSources);
        }
    }

    private Tex? GetSourceTexture(ContentSource src)
    {
        if (_sourceTextures.TryGetValue(src.Id, out var t)) return t;
        try
        {
            var px = (PixelProvider ?? SourcePixels.Load)(src);
            var mip = new MipTexture(_device!, px.Width, px.Height);
            mip.Upload(_context!, px.Bgra);
            t = new Tex(mip.Texture, mip.View, mip.Bytes);
            _sourceTextures[src.Id] = t;
            return t;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or InvalidOperationException or FileFormatException or ArgumentException)
        {
            SourcePixels.LogLoadFailure(src, ex);
            LastError = $"\"{src.Name}\" could not be loaded: {ex.Message}";
            return null;
        }
    }

    private Tex? GetMaskTexture(Surface s)
    {
        if (s.Shape == SurfaceShape.Quad) return null;
        string key = s.Shape + ":" + string.Join(";", s.ShapePoints.Select(p => $"{p.X:R},{p.Y:R}"));
        if (_maskTextures.TryGetValue(s.Id, out var e) && e.Key == key) return e.Tex;
        if (e.Tex != null) e.Tex.Dispose();
        var data = SourcePixels.ShapeMask(s, MaskSize)!;
        var tex = CreateTexture(MaskSize, MaskSize, data, Format.R8_UNorm, 1);
        _maskTextures[s.Id] = (key, tex);
        return tex;
    }

    /// <summary>Drops a cached texture so the next render reloads it (e.g. the user replaced the file).</summary>
    public void Invalidate(Guid sourceId)
    {
        if (_sourceTextures.Remove(sourceId, out var t)) t.Dispose();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _tick.Dispose();
        ReleaseGpu();
        DestroyWindow(Handle);
    }
}
