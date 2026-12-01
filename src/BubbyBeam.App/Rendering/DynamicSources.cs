using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BubbyBeam.App.Services;
using BubbyBeam.Core.Mapping;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.MediaFoundation;
using Vortice;
using Vortice.Mathematics;

namespace BubbyBeam.App.Rendering;

public enum SourceState { Loading, Playing, Paused, Ended, Minimized, Closed, Protected, Unsupported, Missing, LimitReached, Error }

/// <summary>Content that changes over time and owns a GPU texture on the render device.</summary>
public interface IDynamicSource : IDisposable
{
    Guid Id { get; }
    ID3D11ShaderResourceView? View { get; }
    SourceState State { get; }
    /// <summary>Plain-language status for the UI.</summary>
    string Status { get; }
    int FramesShown { get; }
    /// <summary>Uploads a new frame if one is due. Returns true when the picture changed.</summary>
    bool Advance(ID3D11DeviceContext context);
    /// <summary>Applies loop/rate/volume/mute settings without recreating the source.</summary>
    void Apply(ContentSource settings);
}

/// <summary>Play/pause/seek for GIFs and videos.</summary>
public interface IMediaControl
{
    bool IsPlaying { get; }
    double PositionSeconds { get; }
    double DurationSeconds { get; }
    void Play();
    void Pause();
    void Seek(double seconds);
}

/// <summary>Placeholder used when a limit is reached or a source can't be created: shows nothing, explains why.</summary>
internal sealed class UnavailableSource(Guid id, SourceState state, string status) : IDynamicSource
{
    public Guid Id { get; } = id;
    public ID3D11ShaderResourceView? View => null;
    public SourceState State { get; } = state;
    public string Status { get; } = status;
    public int FramesShown => 0;
    public bool Advance(ID3D11DeviceContext context) => false;
    public void Apply(ContentSource settings) { }
    public void Dispose() { }
}

// =====================================================================================================  GIF

/// <summary>
/// Animated GIF: frames are decoded and composited once (respecting disposal methods), downscaled if the whole
/// animation would exceed <see cref="MaxBytes"/>, then uploaded to one GPU texture as they come due.
/// </summary>
public sealed class GifSource : IDynamicSource, IMediaControl
{
    public const long MaxBytes = 96L * 1024 * 1024;
    private readonly byte[][] _frames;
    private readonly int _w, _h;
    private readonly GifTimeline _timeline;
    private readonly MipTexture _texture;
    private readonly Stopwatch _clock = new();
    private double _offsetMs;
    private double _rate = 1;
    private bool _loop = true;
    private int _current = -1;

    public GifSource(ID3D11Device device, ContentSource src)
    {
        Id = src.Id;
        (_frames, _w, _h, var delays) = Decode(src.FilePath ?? throw new InvalidOperationException("GIF without file."));
        _timeline = new GifTimeline(delays);
        _texture = new MipTexture(device, _w, _h);
        View = _texture.View;
        Apply(src);
        if (src.AutoPlay) _clock.Start();
    }

    public Guid Id { get; }
    public ID3D11ShaderResourceView? View { get; }
    public int FramesShown { get; private set; }
    public int FrameCount => _frames.Length;
    public int CurrentFrame => _current;
    public SourceState State => _clock.IsRunning ? SourceState.Playing : (!_loop && ElapsedMs >= _timeline.TotalMs ? SourceState.Ended : SourceState.Paused);
    public string Status => State switch { SourceState.Playing => "Playing", SourceState.Ended => "Finished", _ => "Paused" };

    private double ElapsedMs => _offsetMs + _clock.Elapsed.TotalMilliseconds * _rate;

    public bool IsPlaying => _clock.IsRunning;
    public double PositionSeconds => (_loop ? ElapsedMs % _timeline.TotalMs : Math.Min(ElapsedMs, _timeline.TotalMs)) / 1000.0;
    public double DurationSeconds => _timeline.TotalMs / 1000.0;

    public void Play() { if (!_loop && ElapsedMs >= _timeline.TotalMs) Seek(0); _clock.Start(); }
    public void Pause() => _clock.Stop();

    public void Seek(double seconds)
    {
        _offsetMs = Math.Clamp(seconds, 0, DurationSeconds) * 1000;
        bool running = _clock.IsRunning;
        _clock.Reset();
        if (running) _clock.Start();
    }

    public void Apply(ContentSource s)
    {
        // Re-base so changing speed does not jump.
        _offsetMs = ElapsedMs;
        bool running = _clock.IsRunning;
        _clock.Reset();
        if (running) _clock.Start();
        _rate = s.Sanitized().PlaybackRate;
        _loop = s.Loop;
    }

    public unsafe bool Advance(ID3D11DeviceContext ctx)
    {
        int f = _timeline.FrameAt(ElapsedMs, _loop);
        if (!_loop && ElapsedMs >= _timeline.TotalMs) _clock.Stop();
        if (f == _current) return false;
        _current = f;
        _texture.Upload(ctx, _frames[f]);
        FramesShown++;
        return true;
    }

    /// <summary>Decodes and composites all frames. Public for unit tests.</summary>
    public static (byte[][] Frames, int W, int H, int[] DelaysMs) Decode(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var dec = new GifBitmapDecoder(fs, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        int w = Meta<ushort>(dec.Metadata, "/logscrdesc/Width") is ushort lw and > 0 ? lw : dec.Frames[0].PixelWidth;
        int h = Meta<ushort>(dec.Metadata, "/logscrdesc/Height") is ushort lh and > 0 ? lh : dec.Frames[0].PixelHeight;
        long total = (long)w * h * 4 * dec.Frames.Count;
        double scale = total > MaxBytes ? Math.Sqrt((double)MaxBytes / total) : 1;
        int ow = Math.Max(1, (int)(w * scale)), oh = Math.Max(1, (int)(h * scale));

        var canvas = new byte[w * h * 4];
        byte[]? previous = null;
        var frames = new List<byte[]>(dec.Frames.Count);
        var delays = new List<int>(dec.Frames.Count);
        foreach (var frame in dec.Frames)
        {
            var md = frame.Metadata as BitmapMetadata;
            int fx = Meta<ushort>(md, "/imgdesc/Left") ?? 0, fy = Meta<ushort>(md, "/imgdesc/Top") ?? 0;
            int disposal = Meta<byte>(md, "/grctlext/Disposal") ?? 0;
            delays.Add((Meta<ushort>(md, "/grctlext/Delay") ?? 10) * 10);
            if (disposal == 3) previous = (byte[])canvas.Clone();

            var px = new FormatConvertedBitmap(frame, PixelFormats.Pbgra32, null, 0);
            int pw = px.PixelWidth, ph = px.PixelHeight;
            var buf = new byte[pw * ph * 4];
            px.CopyPixels(buf, pw * 4, 0);
            for (int y = 0; y < ph; y++)
            {
                int cy = y + fy;
                if (cy < 0 || cy >= h) continue;
                for (int x = 0; x < pw; x++)
                {
                    int cx = x + fx;
                    if (cx < 0 || cx >= w) continue;
                    int si = (y * pw + x) * 4, di = (cy * w + cx) * 4;
                    byte a = buf[si + 3];
                    if (a == 0) continue; // GIF transparency is binary
                    canvas[di] = buf[si]; canvas[di + 1] = buf[si + 1]; canvas[di + 2] = buf[si + 2]; canvas[di + 3] = a;
                }
            }
            frames.Add(scale < 1 ? Scale(canvas, w, h, ow, oh) : (byte[])canvas.Clone());

            if (disposal == 2)
                for (int y = Math.Max(0, fy); y < Math.Min(h, fy + ph); y++)
                    Array.Clear(canvas, (y * w + Math.Max(0, fx)) * 4, Math.Max(0, Math.Min(w, fx + pw) - Math.Max(0, fx)) * 4);
            else if (disposal == 3 && previous != null)
                canvas = previous;
        }
        return (frames.ToArray(), scale < 1 ? ow : w, scale < 1 ? oh : h, delays.ToArray());
    }

    private static byte[] Scale(byte[] src, int w, int h, int ow, int oh)
    {
        var bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Pbgra32, null, src, w * 4);
        var t = new TransformedBitmap(bmp, new ScaleTransform((double)ow / w, (double)oh / h));
        var dst = new byte[ow * oh * 4];
        t.CopyPixels(new System.Windows.Int32Rect(0, 0, ow, oh), dst, ow * 4, 0);
        return dst;
    }

    private static T? Meta<T>(ImageMetadata? md, string query) where T : struct
    {
        try { return (md as BitmapMetadata)?.GetQuery(query) is T v ? v : null; }
        catch (Exception ex) when (ex is NotSupportedException or ArgumentException or InvalidOperationException) { return null; }
    }

    public void Dispose()
    {
        _texture.Dispose();
    }
}

// =====================================================================================================  Video

/// <summary>Starts Media Foundation once per process.</summary>
public static class MediaFoundationRuntime
{
    private static readonly Lazy<bool> Started = new(() => { MediaFactory.MFStartup(true).CheckError(); return true; });
    public static void Ensure() => _ = Started.Value;
    public static void Shutdown() { if (Started.IsValueCreated) MediaFactory.MFShutdown(); }
}

/// <summary>
/// Video via the Media Foundation Media Engine in frame-server mode: hardware (DXVA) decoding into the render device,
/// audio through the default output, loop/rate/seek/volume built in. Frames are streamed, never fully decoded to RAM.
/// </summary>
public sealed class VideoSource : IDynamicSource, IMediaControl
{
    public const int MaxWidth = 1920;
    private readonly IMFDXGIDeviceManager _manager;
    private readonly IMFMediaEngine _engine;
    private readonly ID3D11Device _device;
    private readonly MediaEngineNotifyDelegate _notify; // kept alive for native callbacks
    private ID3D11Texture2D? _texture;
    private MipTexture? _mips;
    private volatile int _error;
    private volatile bool _ended;
    private volatile bool _metadata;
    private bool _disposed;

    public VideoSource(ID3D11Device device, ContentSource src)
    {
        Id = src.Id;
        _device = device;
        string path = src.FilePath ?? throw new InvalidOperationException("Video without file.");
        if (!File.Exists(path)) throw new FileNotFoundException("The video file is missing.", path);
        MediaFoundationRuntime.Ensure();
        _manager = MediaFactory.MFCreateDXGIDeviceManager();
        _manager.ResetDevice(device).CheckError();
        _notify = OnEngineEvent;
        using var attr = MediaFactory.MFCreateAttributes(2);
        attr.Set(MediaEngineAttributeKeys.DxgiManager.Guid, _manager);
        attr.Set(MediaEngineAttributeKeys.VideoOutputFormat.Guid, (uint)Format.B8G8R8A8_UNorm);
        using var factory = new IMFMediaEngineClassFactory();
        _engine = factory.CreateInstance(MediaEngineCreateFlags.None, attr, _notify);
        Apply(src);
        _engine.AutoPlay = src.AutoPlay;
        _engine.SetSource(FileUrl(path)).CheckError();
    }

    /// <summary>
    /// file:/// URL built per path segment. System.Uri rejects some long local paths with
    /// "hostname could not be parsed" (found by the Release test run).
    /// </summary>
    public static string FileUrl(string path)
    {
        var full = Path.GetFullPath(path);
        if (full.StartsWith(@"\\", StringComparison.Ordinal)) // UNC: \\server\share\x → file://server/share/x
            return "file://" + string.Join("/", full.TrimStart('\\').Split('\\').Select(Uri.EscapeDataString));
        var parts = full.Split('\\');
        return "file:///" + parts[0] + "/" + string.Join("/", parts.Skip(1).Select(Uri.EscapeDataString));
    }

    public Guid Id { get; }
    public ID3D11ShaderResourceView? View { get; private set; }
    public int FramesShown { get; private set; }
    public int NativeWidth { get; private set; }
    public int NativeHeight { get; private set; }

    private void OnEngineEvent(MediaEngineEvent e, UIntPtr param1, int param2)
    {
        // Called on a Media Foundation thread: only set flags here.
        if (e == MediaEngineEvent.Error) _error = (int)param1.ToUInt32();
        else if (e == MediaEngineEvent.Ended) _ended = true;
        else if (e is MediaEngineEvent.LoadedMetadata or MediaEngineEvent.FirstFrameReady or MediaEngineEvent.FormatChange) _metadata = true;
        else if (e is MediaEngineEvent.Playing or MediaEngineEvent.Seeked) _ended = false;
    }

    public SourceState State =>
        _error == 4 ? SourceState.Unsupported : _error != 0 ? SourceState.Error :
        _texture == null ? SourceState.Loading : _ended && !(bool)_engine.Loop ? SourceState.Ended :
        (bool)_engine.IsPaused ? SourceState.Paused : SourceState.Playing;

    public string Status => State switch
    {
        SourceState.Unsupported => "This video format can't be played on this PC (a codec may be missing — e.g. WebM needs the VP9 Video Extensions from the Microsoft Store).",
        SourceState.Error => $"The video could not be played (Media Foundation error {_error}).",
        SourceState.Loading => "Loading…",
        SourceState.Ended => "Finished",
        SourceState.Paused => "Paused",
        _ => "Playing",
    };

    public bool IsPlaying => !(bool)_engine.IsPaused && !_ended;
    public double PositionSeconds => _engine.CurrentTime;
    public double DurationSeconds => double.IsFinite(_engine.Duration) ? _engine.Duration : 0;
    public void Play() { _engine.Play().CheckError(); }
    public void Pause() { _engine.Pause().CheckError(); }
    public void Seek(double seconds) => _engine.CurrentTime = Math.Clamp(seconds, 0, Math.Max(0, DurationSeconds));

    public void Apply(ContentSource s)
    {
        var x = s.Sanitized();
        _engine.Loop = x.Loop;
        _engine.Muted = x.Muted;
        _engine.Volume = x.Volume;
        _engine.DefaultPlaybackRate = x.PlaybackRate;
        _engine.PlaybackRate = x.PlaybackRate;
    }

    public bool Advance(ID3D11DeviceContext ctx)
    {
        if (_disposed || _error != 0) return false;
        if (_texture == null)
        {
            if (!_metadata) return false; // size is unknown until metadata has loaded
            _engine.GetNativeVideoSize(out int w, out int h);
            if (w <= 0 || h <= 0) return false;
            NativeWidth = w; NativeHeight = h;
            if (w > MaxWidth) { h = (int)Math.Round((double)h * MaxWidth / w); w = MaxWidth; }
            _texture = _device.CreateTexture2D(new Texture2DDescription(Format.B8G8R8A8_UNorm, (uint)w, (uint)h, 1, 1,
                BindFlags.RenderTarget | BindFlags.ShaderResource, ResourceUsage.Default, CpuAccessFlags.None, 1, 0, ResourceOptionFlags.None));
            _mips = new MipTexture(_device, w, h);
            View = _mips.View;
        }
        if (!_engine.OnVideoStreamTick(out _)) return false;
        var d = _texture.Description;
        _engine.TransferVideoFrame(_texture, null, new RawRect(0, 0, (int)d.Width, (int)d.Height), null);
        _mips!.CopyFrom(ctx, _texture, (int)d.Width, (int)d.Height);
        FramesShown++;
        return true;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _engine.Shutdown();
        _engine.Dispose();
        _mips?.Dispose();
        _texture?.Dispose();
        _manager.Dispose();
    }
}
