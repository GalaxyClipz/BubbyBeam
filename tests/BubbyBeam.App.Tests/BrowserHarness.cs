using System.Net;
using BubbyBeam.App.Calibration;
using BubbyBeam.Core.Calibration;

namespace BubbyBeam.App.Tests;

/// <summary>
/// Developer harness, not part of the normal run: with BUBBYBEAM_HARNESS_OUT set, serves a real calibration session on
/// 127.0.0.1 so a real browser can play the phone (writes the setup URL to url.txt, the outcome to result.txt).
/// Without the variable the test returns immediately.
/// </summary>
public class BrowserHarness
{
    private sealed class NullDisplay : IPatternDisplay
    {
        public Task ShowAsync(CheckerPattern? p) => Task.CompletedTask;
        public void Hide() { }
    }

    [Fact]
    [Trait("Category", "Manual")]
    public async Task Serve_for_a_real_browser()
    {
        string? outDir = Environment.GetEnvironmentVariable("BUBBYBEAM_HARNESS_OUT");
        if (string.IsNullOrEmpty(outDir)) return;
        Directory.CreateDirectory(outDir);
        using var ca = CertificateAuthority.LoadOrCreate(outDir);
        var session = new CalibrationSession(ca, IPAddress.Loopback, new NullDisplay(), TimeSpan.FromMilliseconds(200));
        await session.StartAsync();
        File.WriteAllText(Path.Combine(outDir, "url.txt"), session.Server.SetupUrl + "\n" + session.Server.HttpsOrigin + "/cam#t=" + session.Server.Pairing.Token);
        var log = new List<string>();
        try
        {
            await CalibrationServerTests.WaitFor(() => session.Server.State == PhoneState.Connected, 180_000);
            log.Add("connected: " + session.Server.PhoneDescription);
            var until = DateTime.UtcNow.AddSeconds(90);
            while (true)
            {
                try { var f = await session.Server.RequestFrameAsync(480, CancellationToken.None); log.Add($"preview ok {Jpeg.ToGray(f).Width}x{Jpeg.ToGray(f).Height}"); break; }
                catch (InvalidOperationException ex) when (DateTime.UtcNow < until) { log.Add("preview: " + ex.Message); await Task.Delay(1000); }
            }
            var cap = await session.CaptureAsync(null, CancellationToken.None);
            log.Add($"captured {cap.Frames.Length}+1 frames {cap.Width}x{cap.Height}; quad: {cap.Quad.Success} {cap.Quad.Message}");
            log.Add($"frames received {session.Server.FramesReceived}, bytes {session.Server.BytesReceived}");
        }
        catch (Exception ex) { log.Add("error: " + ex); }
        finally
        {
            await session.DisposeAsync();
            log.Add("stopped");
            File.WriteAllLines(Path.Combine(outDir, "result.txt"), log);
        }
    }
}
