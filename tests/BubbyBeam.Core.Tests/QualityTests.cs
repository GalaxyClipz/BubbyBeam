using System.Text.Json;
using BubbyBeam.Core.Profiles;
using BubbyBeam.Core.Settings;

namespace BubbyBeam.Core.Tests;

public class QualityTests
{
    /// <summary>Feeds frames of a given cost at the current rate for a number of seconds; returns the time reached.</summary>
    private static double Run(AdaptiveFrameRate a, double costMs, double seconds, double t0 = 0)
    {
        double t = t0;
        while (t < t0 + seconds * 1000) { a.Report(costMs, t); t += 1000.0 / a.Current; }
        return t;
    }

    [Fact]
    public void Cheap_frames_stay_at_the_cap()
    {
        var a = new AdaptiveFrameRate(30);
        Run(a, 1.0, 20);
        Assert.Equal(30, a.Current);
        Assert.False(a.IsReduced);
    }

    [Fact]
    public void Slow_frames_step_down_until_they_fit_and_never_below_10()
    {
        var a = new AdaptiveFrameRate(60);
        Run(a, 15, 3);                 // 15 ms > 60 % of 16.7 ms → 30 fps; 15 < 60 % of 33 ms → stays
        Assert.Equal(30, a.Current);
        var b = new AdaptiveFrameRate(30);
        Run(b, 500, 10);               // hopeless: bottom step
        Assert.Equal(10, b.Current);
        Assert.True(b.IsReduced);
    }

    [Fact]
    public void Recovers_only_after_several_good_seconds_and_never_above_the_cap()
    {
        var a = new AdaptiveFrameRate(30);
        double t = Run(a, 40, 3);
        Assert.True(a.Current < 30);
        int low = a.Current;
        t = Run(a, 1, 3, t);           // 3 good seconds: not yet (needs 5 windows)
        Assert.Equal(low, a.Current);
        Run(a, 1, 30, t);
        Assert.Equal(30, a.Current);   // back to the cap, not 60
    }

    [Fact]
    public void Borderline_cost_does_not_flap()
    {
        // 12 ms at 30 fps is 36 % of the interval: too slow to step up to 60 (needs < 25 % of 16.7 ms), fine to stay.
        var a = new AdaptiveFrameRate(60);
        double t = Run(a, 12, 2);
        Assert.Equal(30, a.Current);   // 12 > 10 → down once
        int changes = 0, last = a.Current;
        for (double end = t + 60000; t < end; t += 1000.0 / a.Current) { a.Report(12, t); if (a.Current != last) { changes++; last = a.Current; } }
        Assert.Equal(0, changes);
    }

    [Fact]
    public void Changing_the_cap_resets_and_bad_input_is_ignored()
    {
        var a = new AdaptiveFrameRate(30);
        Run(a, 200, 5);
        a.Cap = 60;
        Assert.Equal(60, a.Current);
        Assert.False(a.Report(double.NaN, 1e9));
        Assert.False(a.Report(-5, 1e9));
        a.Cap = 999;
        Assert.Equal(60, a.Cap);
    }

    [Theory]
    [InlineData(RenderQuality.Balanced, 1280, 768, 1.0)]
    [InlineData(RenderQuality.Balanced, 1920, 1080, 1.0)]
    [InlineData(RenderQuality.Balanced, 3840, 2160, 0.5)]
    [InlineData(RenderQuality.Light, 1280, 768, 0.5)]
    [InlineData(RenderQuality.Light, 3840, 2160, 0.25)]
    [InlineData(RenderQuality.High, 3840, 2160, 1.0)]
    [InlineData(RenderQuality.Balanced, 0, 0, 1.0)]
    public void Wall_texture_scale_per_preset(RenderQuality q, int w, int h, double expected) =>
        Assert.Equal(expected, q.WallScale(w, h), 3);

    [Fact]
    public void Quality_is_saved_by_name_and_old_settings_default_to_balanced()
    {
        var json = JsonSerializer.Serialize(new AppSettings { Quality = RenderQuality.Light }, ProfileStore.JsonOptions);
        Assert.Contains("\"Light\"", json);
        Assert.Equal(RenderQuality.Light, JsonSerializer.Deserialize<AppSettings>(json, ProfileStore.JsonOptions)!.Quality);
        Assert.Equal(RenderQuality.Balanced, JsonSerializer.Deserialize<AppSettings>("{}", ProfileStore.JsonOptions)!.Quality);
        Assert.Equal(15, RenderQuality.Light.FrameRate());
        Assert.Equal(30, RenderQuality.Balanced.FrameRate());
        Assert.Equal(60, RenderQuality.High.FrameRate());
    }
}
