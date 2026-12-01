using System.Diagnostics;
using System.Windows.Threading;
using BubbyBeam.App.Projection;
using BubbyBeam.App.Services;
using BubbyBeam.Core.Displays;
using BubbyBeam.Core.Geometry;
using BubbyBeam.Core.Masks;
using BubbyBeam.Core.Profiles;
using BubbyBeam.Core.Settings;
using Xunit.Abstractions;

namespace BubbyBeam.App.Tests;

/// <summary>
/// Compressed stress run: many edits, display disconnect/reconnect cycles, profile switches and bypass toggles
/// with a live overlay. Checks that managed memory, handles and GDI/USER objects stay bounded.
/// </summary>
[Trait("Category", "Stress")]
public class StressTests(ITestOutputHelper output)
{
    [Fact]
    public void Long_editing_session_with_display_flaps_stays_bounded()
    {
        Sta.Run(() =>
        {
            using var dir = new TempDataDir();
            var primary = DisplayService.Enumerate().First(d => d.IsPrimary);
            var shown = new List<DisplayInfo> { primary };
            using var svc = new DisplayService(Dispatcher.CurrentDispatcher, () => shown.ToList());
            using var c = new ProjectionController(Dispatcher.CurrentDispatcher, svc,
                new ProfileStore(Path.Combine(dir.Path, "profiles")), new SettingsStore(Path.Combine(dir.Path, "settings.json")));
            c.StartProjection();
            var rng = new Random(1234);

            Mask RandomMask(int i) => (i % 4) switch
            {
                0 => Mask.Rectangle(new Vec2(rng.NextDouble() * 0.1, rng.NextDouble() * 0.1), new Vec2(0.02, 0.02)),
                1 => Mask.Ellipse(new Vec2(0.95 + rng.NextDouble() * 0.04, rng.NextDouble() * 0.1), new Vec2(0.02, 0.03)) with { Feather = 0.005 },
                2 => Mask.Polygon([new(0, 0.95), new(0.03, 0.95), new(0.015, 0.99)]) with { Smoothing = 2 },
                _ => Mask.Freehand([new(0.97, 0.97), new(0.99, 0.97), new(0.99, 0.99), new(0.97, 0.99)]),
            };

            void Round(int round)
            {
                // 200 live drag frames + 20 committed edits
                for (int i = 0; i < 200; i++)
                    c.PreviewMasks([.. c.Profile.Masks.Take(5), Mask.Rectangle(new Vec2(0.02 + i * 0.0001, 0.5), new Vec2(0.02, 0.02))]);
                for (int i = 0; i < 20; i++)
                    c.UpdateMasks(m => m.Count > 12 ? [.. m.Skip(1), RandomMask(i)] : [.. m, RandomMask(i)]);
                for (int i = 0; i < 10; i++) c.Undo();
                for (int i = 0; i < 10; i++) c.Redo();
                // projector unplug / replug
                shown.Clear(); svc.Refresh();
                shown.Add(primary); svc.Refresh();
                c.SetBypass(true); c.SetBypass(false);
                c.SaveNow();
                if (round % 5 == 0) { c.NewProfile("Stress"); c.LoadProfile(c.Profiles.ListNames()[0]); }
                Sta.Pump(20);
            }

            for (int r = 0; r < 10; r++) Round(r); // warm-up
            GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
            long mem0 = GC.GetTotalMemory(true);
            var res0 = NativeTest.Resources();
            var sw = Stopwatch.StartNew();

            const int rounds = 120;
            for (int r = 0; r < rounds; r++) Round(r);

            Sta.Pump(200);
            GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
            long mem1 = GC.GetTotalMemory(true);
            var res1 = NativeTest.Resources();
            output.WriteLine($"{rounds} rounds ({rounds * 240} edits, {rounds} disconnects) in {sw.ElapsedMilliseconds} ms");
            output.WriteLine($"Managed heap {mem0 / 1024} KB -> {mem1 / 1024} KB; GDI {res0.gdi}->{res1.gdi}; USER {res0.user}->{res1.user}; handles {res0.handles}->{res1.handles}");

            Assert.True(c.IsProjecting);
            Assert.InRange(mem1 - mem0, long.MinValue, 8L * 1024 * 1024);
            Assert.InRange((int)res1.gdi - (int)res0.gdi, -1000, 20);
            Assert.InRange((int)res1.user - (int)res0.user, -1000, 20);
            Assert.InRange(res1.handles - res0.handles, -1000, 60);
            c.StopProjection();
        });
    }

    [Fact]
    public void Overlay_redraw_cost_with_50_masks_is_small()
    {
        Sta.Run(() =>
        {
            var d = DisplayService.Enumerate().First(x => x.IsPrimary);
            var w = new OverlayWindow(d);
            var masks = Enumerable.Range(0, 50).Select(i =>
                (i % 2 == 0 ? Mask.Ellipse(new Vec2(0.01 + (i % 10) * 0.002, 0.01 + i * 0.0002), new Vec2(0.005, 0.005))
                            : Mask.Rectangle(new Vec2(0.99 - (i % 10) * 0.002, 0.99 - i * 0.0002), new Vec2(0.005, 0.005))) with { Feather = i % 5 == 0 ? 0.002 : 0 }).ToList();
            w.SetMasks(masks);
            w.Show();
            Sta.Pump(300);
            var times = new List<double>();
            for (int i = 0; i < 30; i++)
            {
                var sw = Stopwatch.StartNew();
                w.SetMasks(masks.Select(m => MaskGeometry.Translate(m, new Vec2(0.0001 * (i % 2 == 0 ? 1 : -1), 0))).ToList());
                Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.Render, () => { }); // force layout+render pass
                times.Add(sw.Elapsed.TotalMilliseconds);
            }
            w.Close();
            times.Sort();
            double median = times[times.Count / 2], p95 = times[(int)(times.Count * 0.95)];
            output.WriteLine($"Overlay rebuild+render, 50 masks @ {d.Width}x{d.Height}: median {median:0.00} ms, p95 {p95:0.00} ms");
            Assert.True(median < 16, $"median {median:0.00} ms should fit in one 60 Hz frame");
        });
    }
}
