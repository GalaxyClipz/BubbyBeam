using System.IO;
using System.Windows;

namespace BubbyBeam.App.Services;

/// <summary>
/// Browsers stop drawing a window that is fully covered by other windows (Windows "occlusion tracking"), so a video in
/// a captured browser freezes on the projector as soon as another app is on top. Firefox can turn this off with one
/// preference. This helper adds it to the user's Firefox profiles — only after the user confirms — and can remove it.
/// </summary>
public static class BrowserFix
{
    public const string Pref = "widget.windows.window_occlusion_tracking.enabled";

    /// <summary>
    /// Every preference BubbyBeam sets (all false). Occlusion: keep drawing when covered. EcoQoS: Windows otherwise runs a
    /// long-unfocused Firefox in "efficiency mode" and after 20–30 minutes video playback can stall. Background video
    /// suspend: keep decoding even if Firefox thinks the video is hidden.
    /// </summary>
    public static readonly string[] Prefs =
    [
        Pref,
        "dom.ipc.processPriorityManager.backgroundUsesEcoQoS",
        "media.suspend-bkgnd-video.enabled",
    ];

    private static string LineFor(string pref) => "user_pref(\"" + pref + "\", false); // added by BubbyBeam: projected videos keep playing";

    public static string ProfilesRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Mozilla", "Firefox", "Profiles");

    public static IReadOnlyList<string> FirefoxProfiles(string? root = null)
    {
        root ??= ProfilesRoot;
        return Directory.Exists(root) ? Directory.GetDirectories(root).Where(d => File.Exists(Path.Combine(d, "prefs.js"))).ToList() : [];
    }

    /// <summary>Adds the preference to every profile's user.js. Returns how many profiles were changed.</summary>
    public static int ApplyFirefox(string? root = null)
    {
        int changed = 0;
        foreach (var dir in FirefoxProfiles(root))
        {
            var file = Path.Combine(dir, "user.js");
            var text = File.Exists(file) ? File.ReadAllText(file) : "";
            var missing = Prefs.Where(pr => !text.Contains("\"" + pr + "\"", StringComparison.Ordinal)).ToList();
            if (missing.Count == 0) continue;
            File.AppendAllText(file, (text.Length > 0 && !text.EndsWith('\n') ? Environment.NewLine : "") + string.Concat(missing.Select(pr => LineFor(pr) + Environment.NewLine)));
            changed++;
        }
        Log.Info($"Firefox occlusion fix written to {changed} profile(s).");
        return changed;
    }

    /// <summary>Removes the line BubbyBeam added (undo).</summary>
    public static int UndoFirefox(string? root = null)
    {
        int changed = 0;
        foreach (var dir in FirefoxProfiles(root))
        {
            var file = Path.Combine(dir, "user.js");
            if (!File.Exists(file)) continue;
            var lines = File.ReadAllLines(file);
            var keep = lines.Where(l => !l.Contains("added by BubbyBeam", StringComparison.Ordinal)).ToArray();
            if (keep.Length == lines.Length) continue;
            File.WriteAllLines(file, keep);
            changed++;
        }
        return changed;
    }

    /// <summary>Asks first, explains exactly what changes, then applies.</summary>
    public static void AskAndApply(Window? owner)
    {
        var profiles = FirefoxProfiles();
        if (profiles.Count == 0)
        {
            MessageBox.Show(owner!, "No Firefox profile was found on this PC.\n\nIn Firefox you can do it by hand: open about:config, search for\n" + Pref + "\nand set it to false, then restart Firefox.",
                "BubbyBeam", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var r = MessageBox.Show(owner!,
            "Firefox pauses drawing when its window is completely covered by other windows. That is why the video froze on the projector when you switched apps.\n\n" +
            "Windows can also put a long-unfocused Firefox into \"efficiency mode\", which can stall video after 20–30 minutes.\n\n" +
            $"BubbyBeam can turn both off by adding these lines to Firefox's user.js file ({profiles.Count} profile(s)):\n\n" +
            string.Concat(Prefs.Select(pr => "  " + pr + " = false\n")) + "\n" +
            "Note: YouTube itself sometimes pauses with \"Video paused. Continue watching?\" — that is the website, not Firefox. Click it (inside a frame works with \"Control apps in frames\" on).\n\n" +
            "Firefox may then use a little more power while it's hidden. You can undo this any time in Settings. Restart Firefox afterwards.\n\nAdd it now?",
            "Stop Firefox freezing on the projector", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (r != MessageBoxResult.Yes) return;
        try
        {
            int n = ApplyFirefox();
            MessageBox.Show(owner!, n > 0 ? "Done. Restart Firefox (close every Firefox window) for it to take effect." : "Firefox already has these settings.",
                "BubbyBeam", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(owner!, "Could not change Firefox's settings: " + ex.Message + "\n\nClose Firefox and try again, or set it by hand in about:config.",
                "BubbyBeam", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
