namespace BubbyBeam.Core.Mapping;

/// <summary>Frame timing for animated GIFs (pure, unit-tested).</summary>
public sealed class GifTimeline
{
    /// <summary>Browsers treat delays under 20 ms as 100 ms; so do we, to avoid 0-ms busy loops.</summary>
    public const int MinDelayMs = 20, DefaultDelayMs = 100;

    private readonly int[] _start;

    public GifTimeline(IReadOnlyList<int> delaysMs)
    {
        if (delaysMs.Count == 0) throw new ArgumentException("A GIF needs at least one frame.", nameof(delaysMs));
        Delays = delaysMs.Select(d => d < MinDelayMs ? DefaultDelayMs : d).ToArray();
        _start = new int[Delays.Count];
        int t = 0;
        for (int i = 0; i < Delays.Count; i++) { _start[i] = t; t += Delays[i]; }
        TotalMs = t;
    }

    public IReadOnlyList<int> Delays { get; }
    public int TotalMs { get; }
    public int FrameCount => Delays.Count;

    /// <summary>Frame shown at <paramref name="elapsedMs"/> of playback. Without looping the last frame stays.</summary>
    public int FrameAt(double elapsedMs, bool loop)
    {
        if (FrameCount == 1 || elapsedMs <= 0) return 0;
        double t = loop ? elapsedMs % TotalMs : Math.Min(elapsedMs, TotalMs - 0.001);
        int lo = 0, hi = FrameCount - 1;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) / 2;
            if (_start[mid] <= t) lo = mid; else hi = mid - 1;
        }
        return lo;
    }
}

/// <summary>A visible top-level window as seen by the picker / reconnect logic.</summary>
public readonly record struct WindowCandidate(long Handle, string ProcessName, string Title, string ClassName);

/// <summary>Finds the window to reconnect to after an app was closed and reopened.</summary>
public static class WindowMatcher
{
    /// <summary>
    /// Best candidate, or null. Same process + same title wins; otherwise same process + class if it is the only one;
    /// otherwise the only window of that process. Never guesses between several equally good windows.
    /// </summary>
    public static WindowCandidate? Find(WindowMatch saved, IReadOnlyList<WindowCandidate> candidates)
    {
        var sameProcess = candidates.Where(c => string.Equals(c.ProcessName, saved.ProcessName, StringComparison.OrdinalIgnoreCase)).ToList();
        if (sameProcess.Count == 0) return null;
        var exact = sameProcess.Where(c => c.Title == saved.Title).ToList();
        if (exact.Count >= 1) return exact[0];
        var byClass = sameProcess.Where(c => c.ClassName == saved.ClassName).ToList();
        if (byClass.Count == 1) return byClass[0];
        return sameProcess.Count == 1 ? sameProcess[0] : null;
    }

    /// <summary>Media file kinds BubbyBeam recognises by extension.</summary>
    public static SourceKind? KindForFile(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".gif" => SourceKind.Gif,
        ".mp4" or ".m4v" or ".mov" or ".webm" or ".mkv" or ".avi" or ".wmv" => SourceKind.Video,
        ".png" or ".jpg" or ".jpeg" or ".bmp" or ".tif" or ".tiff" or ".webp" or ".heic" => SourceKind.Image,
        _ => null,
    };
}
