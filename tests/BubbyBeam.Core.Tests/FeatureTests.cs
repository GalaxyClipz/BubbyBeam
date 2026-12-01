using System.Text;
using System.Text.Json;
using BubbyBeam.Core.Audio;
using BubbyBeam.Core.Displays;
using BubbyBeam.Core.Geometry;
using BubbyBeam.Core.Mapping;
using BubbyBeam.Core.Masks;
using BubbyBeam.Core.Models;
using BubbyBeam.Core.Profiles;
using BubbyBeam.Core.Studio;

namespace BubbyBeam.Core.Tests;

public class ZoomTests
{
    [Fact]
    public void Zooming_keeps_the_point_under_the_pointer_fixed()
    {
        var m = PreviewMapping.Fit(1280, 768, 800, 600);
        var anchor = new Vec2(300, 200);
        var under = m.ToNormalized(anchor);
        var pan = PreviewMapping.PanForZoom(1, default, 2.5, anchor);
        var z = m.Zoomed(2.5, pan);
        var back = z.ToPreview(under);
        Assert.Equal(anchor.X, back.X, 6);
        Assert.Equal(anchor.Y, back.Y, 6);
        // Zoom again from there.
        var pan2 = PreviewMapping.PanForZoom(2.5, pan, 4, new Vec2(500, 420));
        var under2 = z.ToNormalized(new Vec2(500, 420));
        var b2 = m.Zoomed(4, pan2).ToPreview(under2);
        Assert.Equal(500, b2.X, 6);
        Assert.Equal(420, b2.Y, 6);
        Assert.Equal(m.Content.Width * 4, m.Zoomed(4, pan2).Content.Width, 6);
    }
}

public class SpectrumTests
{
    private static float[] Tone(double hz, double seconds, int rate = 48000, double amp = 0.5) =>
        Enumerable.Range(0, (int)(seconds * rate)).Select(i => (float)(amp * Math.Sin(2 * Math.PI * hz * i / rate))).ToArray();

    [Fact]
    public void Fft_finds_a_pure_tone_in_the_right_bin()
    {
        int n = 64; var re = new double[n]; var im = new double[n];
        for (int i = 0; i < n; i++) re[i] = Math.Cos(2 * Math.PI * 5 * i / n);
        SpectrumAnalyzer.Fft(re, im);
        var mag = re.Select((r, i) => Math.Sqrt(r * r + im[i] * im[i])).ToArray();
        Assert.Equal(5, Array.IndexOf(mag, mag.Take(n / 2).Max()));
        Assert.Equal(n / 2.0, mag[5], 6);
    }

    [Fact]
    public void Bass_tone_lifts_bass_and_high_tone_lifts_treble()
    {
        var low = new SpectrumAnalyzer(48000);
        low.Add(Tone(80, 0.5));
        var high = new SpectrumAnalyzer(48000);
        high.Add(Tone(7000, 0.5));
        Assert.True(low.Levels.Bass > 0.6, $"{low.Levels}");
        Assert.True(low.Levels.Bass > low.Levels.Treble + 0.3, $"{low.Levels}");
        Assert.True(high.Levels.Treble > high.Levels.Bass + 0.3, $"{high.Levels}");
        Assert.True(low.Levels.Level > 0.5);
    }

    [Fact]
    public void Silence_is_zero_and_levels_decay_when_audio_stops()
    {
        var a = new SpectrumAnalyzer(48000);
        a.Add(new float[48000]);
        Assert.True(a.Levels.Level < 0.01 && a.Levels.Bass < 0.01);
        a.Add(Tone(100, 0.3));
        double before = a.Levels.Level;
        for (int i = 0; i < 30; i++) a.Decay();
        Assert.True(a.Levels.Level < before * 0.05);
        a.Add([float.NaN, float.PositiveInfinity]);   // never poisons the analysis
        Assert.True(double.IsFinite(a.Levels.Level));
    }

    [Fact]
    public void A_bass_hit_after_quiet_is_a_beat()
    {
        var a = new SpectrumAnalyzer(48000);
        a.Add(new float[24000]);
        a.Add(Tone(60, 0.05, amp: 0.9));
        Assert.True(a.Levels.Beat > 0.5, $"{a.Levels}");
    }
}

public class CursorPushTests
{
    [Fact]
    public void Pushing_the_bottom_right_swings_anticlockwise_and_left_swings_clockwise()
    {
        var below = new Vec2(0, 0.4);
        Assert.True(CursorPush.Spin(below, new Vec2(1, 0)) < 0);
        Assert.True(CursorPush.Spin(below, new Vec2(-1, 0)) > 0);
        // Pushing straight towards/away from the nail turns nothing.
        Assert.Equal(0, CursorPush.Spin(below, new Vec2(0, 2)), 9);
        // Faster hits spin more, capped.
        Assert.True(Math.Abs(CursorPush.Spin(below, new Vec2(2, 0))) > Math.Abs(CursorPush.Spin(below, new Vec2(0.5, 0))));
        Assert.Equal(CursorPush.MaxSpin, Math.Abs(CursorPush.Spin(below, new Vec2(500, 0))), 9);
        Assert.Equal(0, CursorPush.Spin(Vec2.Zero, new Vec2(1, 0)));
    }

    [Fact]
    public void Wire_raises_the_nail()
    {
        Assert.True(FrameGeometry.NailDrop(new FrameSpec { Wire = true }) > FrameGeometry.NailDrop(new FrameSpec()));
        Assert.Equal(FrameGeometry.NailDrop(null), FrameGeometry.NailDrop(new FrameSpec()));
    }
}

public class ModelLoaderTests
{
    private const string CubeObj = """
        # cube with quads and a negative index
        v -1 -1 -1
        v 1 -1 -1
        v 1 1 -1
        v -1 1 -1
        v -1 -1 1
        v 1 -1 1
        v 1 1 1
        v -1 1 1
        f 1 2 3 4
        f 5 8 7 6
        f 1 5 6 2
        f 2 6 7 3
        f 3 7 8 4
        f -4 -8 -5 -1
        """;

    [Fact]
    public void Obj_quads_become_triangles_and_the_model_fits_the_unit_sphere()
    {
        var m = ModelLoader.ParseObj(CubeObj);
        Assert.Equal(12, m.TriangleCount);
        double maxR = 0;
        for (int i = 0; i < m.VertexCount; i++)
            maxR = Math.Max(maxR, Math.Sqrt(m.Positions[i * 3] * m.Positions[i * 3] + m.Positions[i * 3 + 1] * m.Positions[i * 3 + 1] + m.Positions[i * 3 + 2] * m.Positions[i * 3 + 2]));
        Assert.Equal(1, maxR, 4);
        for (int i = 0; i < m.VertexCount; i++)
            Assert.Equal(1, Math.Sqrt(m.Normals[i * 3] * m.Normals[i * 3] + m.Normals[i * 3 + 1] * m.Normals[i * 3 + 1] + m.Normals[i * 3 + 2] * m.Normals[i * 3 + 2]), 3);
    }

    [Fact]
    public void Broken_obj_is_rejected_with_a_clear_error()
    {
        Assert.Throws<InvalidDataException>(() => ModelLoader.ParseObj("v 0 0 0\nf 1 2 3"));
        Assert.Throws<InvalidDataException>(() => ModelLoader.ParseObj("# nothing"));
    }

    [Fact]
    public void Stl_ascii_and_binary_load()
    {
        var ascii = "solid t\n facet normal 0 0 1\n outer loop\n vertex 0 0 0\n vertex 1 0 0\n vertex 0 1 0\n endloop\n endfacet\nendsolid t\n";
        Assert.Equal(1, ModelLoader.ParseStl(Encoding.ASCII.GetBytes(ascii)).TriangleCount);
        var bin = new byte[84 + 50 * 2];
        BitConverter.GetBytes(2u).CopyTo(bin, 80);
        float[][] tris = [[0, 0, 0, 1, 0, 0, 0, 1, 0], [0, 0, 1, 1, 0, 1, 0, 1, 1]];
        for (int t = 0; t < 2; t++)
            for (int k = 0; k < 9; k++) BitConverter.GetBytes(tris[t][k]).CopyTo(bin, 84 + t * 50 + 12 + k * 4);
        var m = ModelLoader.ParseStl(bin);
        Assert.Equal(2, m.TriangleCount);
        Assert.Equal(1, m.Normals[2], 4);   // flat normal +Z
    }

    [Fact]
    public void Glb_meshes_follow_node_transforms_and_colours()
    {
        // One triangle, used by two nodes: one shifted far right and coloured red by its material.
        float[] pos = [0, 0, 0, 1, 0, 0, 0, 1, 0];
        ushort[] idx = [0, 1, 2, 0];                 // padded to 4-byte alignment
        var bin = new byte[pos.Length * 4 + idx.Length * 2];
        Buffer.BlockCopy(pos, 0, bin, 0, pos.Length * 4);
        Buffer.BlockCopy(idx, 0, bin, pos.Length * 4, idx.Length * 2);
        var json = """
            {"asset":{"version":"2.0"},"scene":0,"scenes":[{"nodes":[0,1]}],
             "nodes":[{"mesh":0},{"mesh":0,"translation":[10,0,0],"scale":[2,2,2]}],
             "meshes":[{"primitives":[{"attributes":{"POSITION":0},"indices":1,"material":0}]}],
             "materials":[{"pbrMetallicRoughness":{"baseColorFactor":[1,0,0,1]}}],
             "buffers":[{"byteLength":44}],
             "bufferViews":[{"buffer":0,"byteOffset":0,"byteLength":36},{"buffer":0,"byteOffset":36,"byteLength":6}],
             "accessors":[{"bufferView":0,"componentType":5126,"count":3,"type":"VEC3"},{"bufferView":1,"componentType":5123,"count":3,"type":"SCALAR"}]}
            """;
        var m = ModelLoader.ParseGlb(Glb(json, bin));
        Assert.Equal(2, m.TriangleCount);
        Assert.Equal(1, m.Colors[0], 4); Assert.Equal(0, m.Colors[1], 4);
        // Second copy is 10 units right and twice as big: its x span is twice the first one's.
        float span1 = m.Positions[3] - m.Positions[0], span2 = m.Positions[12] - m.Positions[9];
        Assert.Equal(2 * span1, span2, 3);
        Assert.True(m.Positions[9] > m.Positions[3]);
        Assert.Throws<InvalidDataException>(() => ModelLoader.ParseGlb([1, 2, 3]));
    }

    private static byte[] Glb(string json, byte[] bin)
    {
        var j = Encoding.UTF8.GetBytes(json);
        int jl = (j.Length + 3) & ~3, bl = (bin.Length + 3) & ~3;
        var o = new byte[12 + 8 + jl + 8 + bl];
        BitConverter.GetBytes(0x46546C67u).CopyTo(o, 0); BitConverter.GetBytes(2u).CopyTo(o, 4); BitConverter.GetBytes((uint)o.Length).CopyTo(o, 8);
        BitConverter.GetBytes(jl).CopyTo(o, 12); BitConverter.GetBytes(0x4E4F534Au).CopyTo(o, 16);
        Array.Fill(o, (byte)' ', 20, jl); j.CopyTo(o, 20);
        BitConverter.GetBytes(bl).CopyTo(o, 20 + jl); BitConverter.GetBytes(0x004E4942u).CopyTo(o, 24 + jl);
        bin.CopyTo(o, 28 + jl);
        return o;
    }
}

public class NeonAndEffectTests
{
    [Fact]
    public void Neon_path_of_a_rectangle_is_closed_and_measured()
    {
        var m = Mask.Rectangle(new Vec2(0.5, 0.5), new Vec2(0.5, 0.5));
        var p = NeonPaths.Build(m, 1000, 1000)!;
        Assert.Equal(p.Points[0], p.Points[^1]);
        Assert.Equal(2000, p.Length, 3);
        Assert.Equal(p.Length, p.Along[^1], 9);
        var big = Mask.Freehand(Enumerable.Range(0, 2000).Select(i => new Vec2(0.5 + 0.3 * Math.Cos(i * 0.00314), 0.5 + 0.3 * Math.Sin(i * 0.00314))));
        Assert.True(NeonPaths.Build(big, 1920, 1080)!.Points.Length <= NeonPaths.MaxPoints + 1);
    }

    [Fact]
    public void Specs_are_sanitized()
    {
        var n = new NeonSpec { Color = "red", Width = 99, Glow = double.NaN, Speed = -3, Effect = (NeonEffect)77 }.Sanitized();
        Assert.Equal("#FF2BD6", n.Color);
        Assert.Equal(NeonSpec.MaxWidth, n.Width);
        Assert.Equal(0.035, n.Glow);
        Assert.Equal(0, n.Speed);
        Assert.Equal(NeonEffect.Rainbow, n.Effect);
        var e = new EffectSpec { Kind = (EffectKind)999, Speed = 50, Scale = 0 }.Sanitized();
        Assert.Equal(EffectKind.Plasma, e.Kind);
        Assert.Equal(4, e.Speed);
        Assert.Equal(0.25, e.Scale);
        Assert.Equal(Enum.GetValues<EffectKind>().Length, EffectCatalog.All.Count);
        Assert.Equal(EffectCatalog.All.Count, EffectCatalog.All.Select(x => x.Kind).Distinct().Count());
        Assert.False(new NeonSpec { Effect = NeonEffect.Solid }.IsAnimated);
        Assert.True(new NeonSpec { Effect = NeonEffect.Music, Speed = 0 }.IsAnimated);
    }

    [Fact]
    public void New_settings_survive_save_and_load()
    {
        using var dir = new TempDir();
        var store = new ProfileStore(dir.Path);
        var fx = new ContentSource { Name = "fx", Kind = SourceKind.Effect, PixelWidth = 1280, PixelHeight = 720, Effect = EffectCatalog.Default(EffectKind.Synthwave) with { Speed = 2 } };
        var model = new ContentSource { Name = "m", Kind = SourceKind.Model, FilePath = "x.glb", PixelWidth = 1024, PixelHeight = 1024, Model = new ModelSpec { Spin = 45, Tint = "#112233" } };
        var p = new Profile
        {
            Name = "Neon",
            Masks = [Mask.Rectangle(new Vec2(0.5, 0.7), new Vec2(0.6, 0.2), "Desk") with { Neon = new NeonSpec { Effect = NeonEffect.Music, LightOnly = true } }],
            Sources = [fx, model],
            Surfaces = [new Surface { SourceId = fx.Id, Corners = [new(0.1, 0.1), new(0.4, 0.1), new(0.4, 0.4), new(0.1, 0.4)], Frame = new FrameSpec { Style = FrameStyle.Gold, Wire = true } }],
            Wall = new WallSettings { Material = WallMaterial.Marble },
        };
        store.Save(p);
        var back = store.Load("Neon");
        Assert.Equal(NeonEffect.Music, back.Masks[0].Neon!.Effect);
        Assert.True(back.Masks[0].Neon!.LightOnly);
        Assert.False(back.Masks[0].IsCutout);
        Assert.Equal(EffectKind.Synthwave, back.Sources[0].Effect!.Kind);
        Assert.Equal(2, back.Sources[0].Effect!.Speed);
        Assert.Equal(45, back.Sources[1].Model!.Spin);
        Assert.True(back.Surfaces[0].Frame!.Wire);
        Assert.Equal(WallMaterial.Marble, back.Wall.Material);
        Assert.True(back.Sources.All(s => s.IsAnimated));
        Assert.Contains("\"Synthwave\"", File.ReadAllText(Directory.GetFiles(dir.Path, "*.json")[0]));
    }
}
