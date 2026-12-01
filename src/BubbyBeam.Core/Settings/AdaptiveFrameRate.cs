namespace BubbyBeam.Core.Settings;

/// <summary>
/// Adaptive rendering quality for animated content: if drawing a frame takes too large a share of the frame interval
/// (slow GPU, 4K projector, many videos), the frame rate steps down so the desktop stays responsive; when frames are
/// cheap again for a while it steps back up — never above the user's cap.
/// Pure logic (fed with measured costs), so it is unit-tested without a GPU.
/// </summary>
public sealed class AdaptiveFrameRate
{
    private static readonly int[] Steps = [60, 30, 20, 15, 10];

    /// <summary>Step down when the average frame cost over one window exceeds this share of the interval.</summary>
    public const double DownShare = 0.6;
    /// <summary>Step up only when frames would cost less than this share of the faster interval …</summary>
    public const double UpShare = 0.25;
    /// <summary>… for this many windows in a row.</summary>
    public const int UpWindows = 5;
    public const double WindowMs = 1000;

    private int _cap;
    private double _windowStart = double.NaN, _sum;
    private int _count, _goodWindows;

    public AdaptiveFrameRate(int cap) { _cap = Clamp(cap); Current = _cap; }

    /// <summary>The user's limit (15/30/60). Setting it resets to the cap.</summary>
    public int Cap
    {
        get => _cap;
        set { _cap = Clamp(value); Current = _cap; Reset(); }
    }

    public int Current { get; private set; }
    public bool IsReduced => Current < _cap;

    private static int Clamp(int v) => Math.Clamp(v, Steps[^1], Steps[0]);

    private void Reset() { _windowStart = double.NaN; _sum = 0; _count = 0; _goodWindows = 0; }

    /// <summary>Reports one rendered frame. Returns true when <see cref="Current"/> changed.</summary>
    public bool Report(double frameCostMs, double nowMs)
    {
        if (double.IsNaN(frameCostMs) || frameCostMs < 0) return false;
        if (double.IsNaN(_windowStart)) _windowStart = nowMs;
        _sum += frameCostMs; _count++;
        if (nowMs - _windowStart < WindowMs) return false;

        double avg = _sum / _count;
        _windowStart = nowMs; _sum = 0; _count = 0;
        int old = Current;
        if (avg > DownShare * 1000.0 / Current)
        {
            var lower = Steps.FirstOrDefault(s => s < Current);
            if (lower > 0) Current = lower;
            _goodWindows = 0;
        }
        else
        {
            var higher = Steps.LastOrDefault(s => s > Current && s <= _cap);
            if (higher > 0 && avg < UpShare * 1000.0 / higher)
            {
                if (++_goodWindows >= UpWindows) { Current = higher; _goodWindows = 0; }
            }
            else _goodWindows = 0;
        }
        return Current != old;
    }
}

/// <summary>Quality presets. Default favours a responsive desktop (spec: "default should favour responsiveness").</summary>
[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<RenderQuality>))]
public enum RenderQuality { Light, Balanced, High }

public static class RenderQualityExtensions
{
    public static int FrameRate(this RenderQuality q) => q switch { RenderQuality.Light => 15, RenderQuality.High => 60, _ => 30 };

    /// <summary>
    /// Scale for the cached wall texture relative to the projector: Balanced caps it at 1920×1200 (a 4K projector then
    /// uses 8 MB instead of 33 MB; the procedural wall has no fine detail to lose), Light uses half of that, High is native.
    /// </summary>
    public static double WallScale(this RenderQuality q, int displayWidth, int displayHeight)
    {
        if (displayWidth <= 0 || displayHeight <= 0) return 1;
        double fit = Math.Min(1, Math.Min(1920.0 / displayWidth, 1200.0 / displayHeight));
        return q switch { RenderQuality.High => 1, RenderQuality.Light => fit * 0.5, _ => fit };
    }
}
