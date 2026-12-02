using System.Numerics;
using System.Runtime.InteropServices;
using BubbyBeam.Core.Audio;
using BubbyBeam.Core.Masks;
using BubbyBeam.Core.Studio;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace BubbyBeam.App.Rendering;

/// <summary>
/// Neon / LED-strip lights along cut-out outlines: a hot core line plus a soft glow, animated (breathe, rainbow, chase)
/// or driven by the music. Drawn on the GPU window under the cut-out window, so the black cut-out hides the inner half
/// and the light seems to spill around the real object (desk, TV, shelf).
/// </summary>
internal sealed class NeonRenderer : IDisposable
{
    public const int MaxPoints = NeonPaths.MaxPoints + 1;

    [StructLayout(LayoutKind.Sequential)]
    private struct NeonParams
    {
        public Vector4 ColA, ColB;
        public Vector4 P0;      // core width px, glow px, brightness, time s
        public Vector4 P1;      // effect, speed, point count, total length
        public Vector4 Audio;   // level, bass, mid, beat
        public Vector4 Screen;  // width, height, has "under" texture, pass (0 classic, 1 wall light, 2 core over a lit wall)
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Vertex { public float X, Y, U, V; }

    private const string Hlsl = """
        cbuffer N : register(b0) { float4 colA; float4 colB; float4 p0; float4 p1; float4 audio; float4 screen; };
        Texture2D under : register(t0);
        SamplerState samp : register(s0);
        cbuffer Pts : register(b1) { float4 pts[129]; };
        struct PSIn { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; };
        float3 hsv(float h) { float3 k = saturate(abs(frac(h + float3(0, 2.0 / 3, 1.0 / 3)) * 6 - 3) - 1); return k; }
        float4 PS(PSIn i) : SV_Target
        {
            float2 p = i.uv;
            int n = (int)p1.z;
            float best = 1e9, s = 0;
            [loop] for (int k = 0; k < n - 1; k++) {
                float2 a = pts[k].xy, b = pts[k + 1].xy, ab = b - a;
                float t = saturate(dot(p - a, ab) / max(dot(ab, ab), 1e-6));
                float d = length(p - a - ab * t);
                if (d < best) { best = d; s = lerp(pts[k].z, pts[k + 1].z, t); }
            }
            float total = max(p1.w, 1), tm = p0.w * p1.y;
            int fx = (int)(p1.x + 0.5);
            float3 c = colA.rgb; float bright = p0.z;
            if (fx == 1) { float k = 0.5 + 0.5 * sin(tm * 1.6); c = lerp(colA.rgb, colB.rgb, k); bright *= 0.65 + 0.35 * k; }
            else if (fx == 2) { c = hsv(frac(s / total - tm * 0.12)); }
            else if (fx == 3) { float ph = frac(s / total * 5 - tm * 0.35); float pulse = smoothstep(0.0, 0.08, ph) * smoothstep(0.35, 0.1, ph); c = lerp(colB.rgb * 0.5, colA.rgb, pulse); bright *= 0.45 + 0.75 * pulse; }
            else if (fx == 4) { c = lerp(colA.rgb, colB.rgb, saturate(audio.z * 1.2)); c = lerp(c, hsv(frac(s / total + tm * 0.05)), 0.25 * audio.w); bright *= 0.15 + 1.1 * audio.x + 0.6 * audio.w + 0.3 * audio.y; }
            float w = p0.x * (fx == 4 ? 0.8 + 0.6 * audio.y : 1);
            float core = 1 - smoothstep(w * 0.5, w * 0.5 + 1.2, best);
            float glow = p0.y > 0 ? exp(-best / max(p0.y * 0.5, 0.5)) * 0.7 + exp(-best / max(p0.y * 0.12, 0.5)) * 0.6 : 0;
            int stage = (int)(screen.w + 0.5);
            // Pass 1 (wall setups): the glow *lights* the painted wall (blend: wall * (1 + light)), so its stones,
            // tiles and lighting show through tinted, like a real LED strip, instead of a flat haze laid over it.
            if (stage == 1) {
                float lit = exp(-best / max(p0.y * 0.6, 0.5)) * 1.1 + exp(-best / max(p0.y * 0.15, 0.5)) * 0.9;
                return float4(c * lit * bright * 1.6, 0);
            }
            float gk = stage == 2 ? 0.22 : 1.0;      // pass 2: core plus a faint halo; the wall light does the rest
            float3 rgb = c * glow * bright * gk + lerp(c, 1, 0.55) * core * saturate(bright);
            float a = saturate(max(core * saturate(bright), glow * bright * 0.9 * gk));
            // Over a cut-out that is lower in the list: glow on black (that cut-out has a gap for this light).
            float cov = screen.z > 0.5 ? under.Sample(samp, p / screen.xy).r : 0;
            return float4(saturate(rgb), a + (1 - a) * cov);
        }
        """;

    private readonly ID3D11Device _device;
    private readonly ID3D11PixelShader _ps;
    private readonly ID3D11Buffer _cb, _cbPts;
    private readonly Dictionary<Guid, (string Key, NeonPath? Path)> _paths = new();
    private readonly Vector4[] _pts = new Vector4[MaxPoints];
    private readonly DynamicGeometry _geo;
    private static readonly int[] Quad = [0, 1, 2, 0, 2, 3];

    private readonly ID3D11BlendState _lightBlend;

    public NeonRenderer(ID3D11Device device)
    {
        _device = device;
        // result = wall * light + wall  (alpha untouched)
        var bd = new BlendDescription(Blend.DestinationColor, Blend.One);
        bd.RenderTarget[0].SourceBlendAlpha = Blend.Zero;
        bd.RenderTarget[0].DestinationBlendAlpha = Blend.One;
        _lightBlend = device.CreateBlendState(bd);
        _geo = new DynamicGeometry(device);
        _ps = device.CreatePixelShader(ShaderCache.Get(Hlsl, "PS", "ps_4_0"));
        _cb = device.CreateBuffer((uint)Marshal.SizeOf<NeonParams>(), BindFlags.ConstantBuffer, ResourceUsage.Default, CpuAccessFlags.None, ResourceOptionFlags.None, 0);
        _cbPts = device.CreateBuffer((uint)(16 * MaxPoints), BindFlags.ConstantBuffer, ResourceUsage.Default, CpuAccessFlags.None, ResourceOptionFlags.None, 0);
    }

    public int Draws { get; private set; }

    private static Vector4 Rgb(string hex)
    {
        WallSettings.TryParseColor(hex, out var c);
        return new Vector4((float)c.R, (float)c.G, (float)c.B, 1);
    }

    /// <summary>Draws every neon light. The caller has set the vertex shader, layout and blend state.</summary>
    /// <param name="litWall">An opaque painted wall is under the lights: the glow lights it up (two passes) and
    /// <paramref name="overBlend"/> is restored for the core line. Otherwise (desktop shows through) the classic glow.</param>
    public void Draw(ID3D11DeviceContext ctx, IReadOnlyList<Mask> lights, int w, int h, double timeSeconds, AudioLevels audio,
        Func<Mask, ID3D11ShaderResourceView?>? under = null, bool litWall = false, ID3D11BlendState? overBlend = null)
    {
        if (overBlend == null) litWall = false;
        var keep = new HashSet<Guid>();
        foreach (var m in lights)
        {
            if (m.Neon is not { } spec) continue;
            keep.Add(m.Id);
            var key = $"{m.Kind}|{m.Center}|{m.Size}|{m.RotationDegrees}|{m.Smoothing}|{string.Join(";", m.Points)}|{w}x{h}";
            if (!_paths.TryGetValue(m.Id, out var e) || e.Key != key) _paths[m.Id] = e = (key, NeonPaths.Build(m, w, h));
            if (e.Path is not { } path) continue;
            var sp = spec.Sanitized();
            float core = (float)(sp.Width * h), glow = (float)(sp.Glow * h);
            var prm = new NeonParams
            {
                ColA = Rgb(sp.Color), ColB = Rgb(sp.Color2),
                P0 = new Vector4(Math.Max(1, core), glow, (float)sp.Brightness, (float)timeSeconds),
                P1 = new Vector4((float)sp.Effect, (float)sp.Speed, path.Points.Length, (float)path.Length),
                Audio = new Vector4((float)audio.Level, (float)audio.Bass, (float)audio.Mid, (float)audio.Beat),
            };
            var below = under?.Invoke(m);
            prm.Screen = new Vector4(w, h, below != null ? 1 : 0, 0);
            if (below != null) ctx.PSSetShaderResource(0, below);
            var pts = _pts;
            Array.Clear(pts);
            for (int i = 0; i < path.Points.Length && i < MaxPoints; i++) pts[i] = new Vector4((float)path.Points[i].X, (float)path.Points[i].Y, (float)path.Along[i], 0);
            ctx.UpdateSubresource(in prm, _cb);
            ctx.UpdateSubresource(pts, _cbPts);
            ctx.PSSetShader(_ps);
            ctx.PSSetConstantBuffers(0, [_cb, _cbPts]);
            double pad = glow * 3 + core + 2;
            double x0 = Math.Max(0, path.Bounds.X - pad), y0 = Math.Max(0, path.Bounds.Y - pad);
            double x1 = Math.Min(w, path.Bounds.Right + pad), y1 = Math.Min(h, path.Bounds.Bottom + pad);
            if (x1 <= x0 || y1 <= y0) continue;
            Vertex V(double x, double y) => new() { X = (float)(x / w * 2 - 1), Y = (float)(1 - y / h * 2), U = (float)x, V = (float)y };
            var verts = new[] { V(x0, y0), V(x1, y0), V(x1, y1), V(x0, y1) };
            _geo.Bind<Vertex>(ctx, verts, Quad);
            if (litWall)
            {
                prm.Screen.W = 1;
                ctx.UpdateSubresource(in prm, _cb);
                ctx.OMSetBlendState(_lightBlend);
                ctx.DrawIndexed(6, 0, 0);
                ctx.OMSetBlendState(overBlend);
                prm.Screen.W = 2;
                ctx.UpdateSubresource(in prm, _cb);
            }
            ctx.DrawIndexed(6, 0, 0);
            Draws++;
        }
        foreach (var gone in _paths.Keys.Where(k => !keep.Contains(k)).ToList()) _paths.Remove(gone);
    }

    public void Dispose() { _lightBlend.Dispose(); _geo.Dispose(); _cbPts.Dispose(); _cb.Dispose(); _ps.Dispose(); }
}
