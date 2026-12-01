using System.IO;
using System.Net;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BubbyBeam.App.Services;
using BubbyBeam.Core.Calibration;
using BubbyBeam.Core.Geometry;
using BubbyBeam.Core.Masks;

namespace BubbyBeam.App.Calibration;

/// <summary>Shows calibration patterns on the projector (null = black).</summary>
public interface IPatternDisplay
{
    Task ShowAsync(CheckerPattern? pattern);
    void Hide();
}

/// <summary>Camera pictures of one calibration run, in memory only. <see cref="Wipe"/> clears them.</summary>
public sealed class CalibrationCapture
{
    public CalibrationCapture(GrayImage[] frames, GrayImage again, QuadDetection quad, ObstacleDetection? obstacles, string? warning)
    {
        Frames = frames; Again = again; Quad = quad; Obstacles = obstacles; Warning = warning;
    }

    public GrayImage[] Frames { get; }
    public GrayImage Again { get; }
    public QuadDetection Quad { get; }
    public ObstacleDetection? Obstacles { get; set; }
    public string? Warning { get; }
    public int Width => Frames[0].Width;
    public int Height => Frames[0].Height;

    public (GrayImage A, GrayImage B, CheckerPattern P)[] Pairs()
    {
        var seq = CheckerPattern.Sequence;
        return Enumerable.Range(0, seq.Count / 2).Select(i => (Frames[2 * i], Frames[2 * i + 1], seq[2 * i])).ToArray();
    }

    public void Wipe()
    {
        foreach (var f in Frames) f.Clear();
        Again.Clear();
    }
}

/// <summary>
/// One calibration from start to finish: private server up, phone pairs, patterns are projected and photographed,
/// the PC analyses them, the user reviews, and everything is torn down. Disposing always stops the server and wipes
/// the pictures — on confirm, cancel, error or app exit.
/// </summary>
public sealed class CalibrationSession : IAsyncDisposable
{
    private static readonly HashSet<CalibrationSession> Live = new();
    private readonly IPatternDisplay _display;
    private readonly TimeSpan _settle;
    private CalibrationCapture? _capture;
    private bool _disposed;

    public CalibrationSession(CertificateAuthority ca, IPAddress ip, IPatternDisplay display, TimeSpan? settle = null, PairingSession? pairing = null)
    {
        _display = display;
        _settle = settle ?? TimeSpan.FromMilliseconds(700);
        Server = new CalibrationServer(ca, ip, pairing ?? new PairingSession());
        lock (Live) Live.Add(this);
    }

    public CalibrationServer Server { get; }
    public CalibrationCapture? Capture => _capture;
    public static int LiveCount { get { lock (Live) return Live.Count; } }

    public Task StartAsync() => Server.StartAsync();

    /// <summary>Projects the six patterns plus one repeat (movement check) and photographs each.</summary>
    public async Task<CalibrationCapture> CaptureAsync(IProgress<string>? progress, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _capture?.Wipe();
        _capture = null;
        var seq = CheckerPattern.Sequence;
        var frames = new GrayImage[seq.Count];
        GrayImage again;
        await Server.SendStatusAsync("Hold the phone still…").ConfigureAwait(false);
        try
        {
            for (int i = 0; i < seq.Count; i++)
            {
                progress?.Report($"Test pattern {i + 1} of {seq.Count + 1}…");
                frames[i] = await ShowAndGrabAsync(seq[i], ct).ConfigureAwait(false);
            }
            progress?.Report($"Test pattern {seq.Count + 1} of {seq.Count + 1} (checking the phone did not move)…");
            again = await ShowAndGrabAsync(seq[0], ct).ConfigureAwait(false);
        }
        catch
        {
            foreach (var f in frames) f?.Clear();
            throw;
        }
        finally
        {
            _display.Hide();
        }
        await Server.SendStatusAsync("Pictures taken — check the result on your PC.").ConfigureAwait(false);
        progress?.Report("Analysing…");
        if (frames.Any(f => f.Width != frames[0].Width || f.Height != frames[0].Height) || again.Width != frames[0].Width)
        {
            foreach (var f in frames) f.Clear();
            again.Clear();
            throw new InvalidOperationException("The phone was turned during calibration (picture size changed). Hold it still and try again.");
        }
        var quad = PatternDetector.DetectQuad(frames[0], frames[1]);
        ObstacleDetection? obstacles = null;
        string? warning = null;
        if (quad.Success)
        {
            var cap0 = new CalibrationCapture(frames, again, quad, null, null);
            obstacles = PatternDetector.FindObstacles(cap0.Pairs(), quad.Corners);
            double change = PatternDetector.ChangeBetween(frames[0], again, quad.Corners, quad.Contrast);
            if (change > 0.3) warning = "The phone or the light seems to have moved during calibration. The outline may be fine, but suggested cut-outs may be wrong — retake if they look odd.";
            else if (!obstacles.Reliable) warning = "The pattern was too faint to judge objects reliably. Darken the room or raise the projector brightness.";
        }
        _capture = new CalibrationCapture(frames, again, quad, obstacles, warning);
        return _capture;
    }

    private async Task<GrayImage> ShowAndGrabAsync(CheckerPattern p, CancellationToken ct)
    {
        await _display.ShowAsync(p).ConfigureAwait(false);
        await Task.Delay(_settle, ct).ConfigureAwait(false);
        var jpeg = await Server.RequestFrameAsync(960, ct).ConfigureAwait(false);
        try { return Jpeg.ToGray(jpeg); }
        finally { Array.Clear(jpeg); }
    }

    /// <summary>After the user moved corners: find obstacles again for those corners.</summary>
    public static ObstacleDetection Reanalyse(CalibrationCapture cap, IReadOnlyList<Vec2> corners)
    {
        var o = PatternDetector.FindObstacles(cap.Pairs(), corners);
        cap.Obstacles = o;
        return o;
    }

    /// <summary>What gets saved: geometry only, plus the chosen suggestions as polygon cut-outs.</summary>
    public static (CalibrationData Data, IReadOnlyList<Mask> NewMasks) BuildResult(int camW, int camH, IReadOnlyList<Vec2> corners, ObstacleDetection? obstacles, IReadOnlySet<int> selected, int existingMaskCount = 0)
    {
        var masks = new List<Mask>();
        var saved = new List<CalibrationObstacle>();
        var list = obstacles?.Obstacles ?? Array.Empty<Obstacle>();
        for (int i = 0; i < list.Count; i++)
        {
            var pts = list[i].Polygon.Select(p => new Vec2(Math.Clamp(p.X, 0, 1), Math.Clamp(p.Y, 0, 1))).ToArray();
            Guid? id = null;
            if (selected.Contains(i))
            {
                var m = Mask.Polygon(pts, $"Calibration cut-out {existingMaskCount + masks.Count + 1}");
                masks.Add(m);
                id = m.Id;
            }
            saved.Add(new CalibrationObstacle { Points = pts, AreaFraction = list[i].AreaFraction, MaskId = id });
        }
        var data = new CalibrationData
        {
            CapturedUtc = DateTimeOffset.UtcNow,
            CameraWidth = camW,
            CameraHeight = camH,
            CameraCorners = corners.ToArray(),
            Obstacles = saved,
            FlatWallFraction = obstacles?.FlatFraction ?? 0,
        };
        return (data, masks);
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        try { _display.Hide(); } catch (InvalidOperationException) { }
        _capture?.Wipe();
        _capture = null;
        await Server.StopAsync().ConfigureAwait(false);
        lock (Live) Live.Remove(this);
    }

    /// <summary>App exit: make sure no calibration server outlives the app.</summary>
    public static void StopAll(TimeSpan timeout)
    {
        CalibrationSession[] all;
        lock (Live) all = Live.ToArray();
        foreach (var s in all)
        {
            try { Task.Run(() => s.DisposeAsync().AsTask()).Wait(timeout); }
            catch (AggregateException ex) { Log.Warn("Stopping calibration on exit: " + ex.InnerException?.Message); }
        }
    }
}

/// <summary>JPEG ↔ in-memory images. Nothing touches the disk.</summary>
public static class Jpeg
{
    public static GrayImage ToGray(byte[] jpeg)
    {
        using var ms = new MemoryStream(jpeg, writable: false);
        BitmapSource src;
        try
        {
            var dec = BitmapDecoder.Create(ms, BitmapCreateOptions.IgnoreColorProfile | BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            src = dec.Frames[0];
        }
        catch (Exception ex) when (ex is NotSupportedException or FileFormatException or ArgumentException or IOException)
        {
            throw new InvalidDataException("The phone sent a picture that could not be read.", ex);
        }
        if (src.PixelWidth < 64 || src.PixelHeight < 64 || src.PixelWidth > 4096 || src.PixelHeight > 4096)
            throw new InvalidDataException("The phone sent a picture of an unexpected size.");
        var gray = new FormatConvertedBitmap(src, PixelFormats.Gray8, null, 0);
        var px = new byte[src.PixelWidth * src.PixelHeight];
        gray.CopyPixels(px, src.PixelWidth, 0);
        return new GrayImage(src.PixelWidth, src.PixelHeight, px);
    }

    public static byte[] FromGray(GrayImage img, int quality = 85)
    {
        var bmp = BitmapSource.Create(img.Width, img.Height, 96, 96, PixelFormats.Gray8, null, img.Pixels, img.Width);
        var enc = new JpegBitmapEncoder { QualityLevel = quality };
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }

    public static BitmapSource ToBitmap(GrayImage img)
    {
        var bmp = BitmapSource.Create(img.Width, img.Height, 96, 96, PixelFormats.Gray8, null, img.Pixels, img.Width);
        bmp.Freeze();
        return bmp;
    }
}
