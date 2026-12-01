using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using BubbyBeam.App.Services;
using BubbyBeam.Core.Mapping;
using BubbyBeam.Core.Studio;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace BubbyBeam.App.Rendering;

/// <summary>
/// A built-in generative effect (plasma, aurora, fire, equalizer …) drawn by a pixel shader into its own texture every
/// frame, so it can be placed, warped and framed like any picture. One small shader per effect, compiled in the
/// background the first time and cached on disk.
/// </summary>
internal sealed class EffectSource : IDynamicSource
{
    public const int MaxWidth = 1280;

    [StructLayout(LayoutKind.Sequential)]
    private struct FxParams
    {
        public Vector4 ColA, ColB;
        public Vector4 T;       // time, scale, aspect, music reaction
        public Vector4 Audio;   // level, bass, mid, beat
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Vertex { public float X, Y, U, V; }

    private const string VsHlsl = """
        struct VSIn { float2 pos : POSITION; float2 uv : TEXCOORD0; };
        struct PSIn { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; };
        PSIn VS(VSIn i) { PSIn o; o.pos = float4(i.pos, 0, 1); o.uv = i.uv; return o; }
        """;

    internal const string Hlsl = """
        cbuffer F : register(b0) { float4 colA; float4 colB; float4 T; float4 audio; };
        struct PSIn { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; };
        static const float PI = 3.14159265;
        float hash(float2 p) { p = frac(p * float2(123.34, 456.21)); p += dot(p, p + 45.32); return frac(p.x * p.y); }
        float2 hash2(float2 p) { return float2(hash(p), hash(p + 17.17)); }
        float vnoise(float2 p) { float2 i = floor(p), f = frac(p); float2 u = f * f * (3 - 2 * f);
            return lerp(lerp(hash(i), hash(i + float2(1, 0)), u.x), lerp(hash(i + float2(0, 1)), hash(i + float2(1, 1)), u.x), u.y); }
        float fbm(float2 p) { float v = 0, a = 0.5; [unroll] for (int k = 0; k < 5; k++) { v += a * vnoise(p); p = p * 2.03 + 17.1; a *= 0.5; } return v; }
        float3 hsv(float h) { return saturate(abs(frac(h + float3(0, 2.0 / 3, 1.0 / 3)) * 6 - 3) - 1); }
        float3 ramp(float x) { x = saturate(x); return x < 0.5 ? lerp(float3(0, 0, 0), colA.rgb, x * 2) : lerp(colA.rgb, colB.rgb, x * 2 - 1); }

        float3 effect(float2 uv, float2 p, float t)
        {
            const int e = EFFECT_ID;
            float lv = audio.x, bass = audio.y, mid = audio.z, beat = audio.w;
            if (e == 0) {           // plasma
                float v = sin(p.x * 3 + t) + sin(p.y * 4 - t * 1.3) + sin((p.x + p.y) * 3 + t * 0.7) + sin(length(p) * 5 - t * 2);
                return lerp(colA.rgb, colB.rgb, 0.5 + 0.5 * sin(v * 1.5)) * (0.65 + 0.35 * sin(v * 3 + t));
            }
            if (e == 1) {           // aurora
                float3 c = lerp(float3(0.01, 0.02, 0.06), float3(0.02, 0.05, 0.12), uv.y);
                [unroll] for (int k = 0; k < 4; k++) {
                    float y = 0.25 * sin(p.x * 1.3 + k * 1.7 + t * 0.25) + 0.12 * fbm(float2(p.x * 1.5 + t * 0.1, k)) - 0.25 + k * 0.08;
                    float band = exp(-abs(p.y + y) * (5 + k)) * (0.55 + 0.45 * sin(p.x * 30 + fbm(float2(p.x * 4, t * 0.3 + k)) * 12));
                    c += lerp(colA.rgb, colB.rgb, k / 3.0) * band * 0.55;
                }
                float st = step(0.997, hash(floor(uv * 400))) * (0.5 + 0.5 * sin(t * 3 + hash(floor(uv * 400)) * 30));
                return c + st * 0.8 * (1 - uv.y * 0.3);
            }
            if (e == 2) {           // starfield
                float3 c = 0;
                [unroll] for (int k = 0; k < 4; k++) {
                    float z = frac(k * 0.25 - t * 0.08);
                    float2 q = p / (z * 2.5 + 0.05) + k * 13.1;
                    float2 id = floor(q * 3); float2 f = frac(q * 3) - 0.5;
                    float2 o = hash2(id) - 0.5;
                    float d = length(f - o * 0.7);
                    float s = smoothstep(0.08 * (1 - z), 0.0, d) * smoothstep(1.0, 0.6, z) * smoothstep(0.0, 0.15, z);
                    c += lerp(colA.rgb, colB.rgb, hash(id + 3)) * s * 2;
                }
                return c;
            }
            if (e == 3) {           // nebula
                float2 q = p * 1.2; float a = fbm(q + fbm(q * 1.5 + t * 0.05) * 2 + t * 0.03);
                float b = fbm(q * 2 - t * 0.04 + 5);
                float3 c = colA.rgb * pow(a, 2.5) * 2.2 + colB.rgb * pow(b, 3) * 1.8;
                float st = step(0.996, hash(floor(uv * 500))); return c + st * (0.6 + 0.4 * sin(t * 4 + uv.x * 90));
            }
            if (e == 4) {           // fire
                float y = 1 - uv.y;
                float n = fbm(float2(p.x * 2.5, p.y * 2 + t * 2.2)) + 0.5 * fbm(float2(p.x * 5, p.y * 4 + t * 3.5));
                float f = saturate(1.35 - y * 1.6 - n * 0.75 + 0.15 * sin(p.x * 3 + t));
                float3 c = f < 0.5 ? lerp(0, colA.rgb, f * 2) : lerp(colA.rgb, lerp(colB.rgb, 1, 0.4), f * 2 - 1);
                return c * f * 1.4;
            }
            if (e == 5) {           // ocean
                float3 c = lerp(colA.rgb * 0.15, colA.rgb * 0.6, uv.y < 0.5 ? 1 - uv.y * 2 : 0) + colA.rgb * 0.08;
                float rays = 0; [unroll] for (int k = 0; k < 5; k++) rays += smoothstep(0.85, 1.0, sin(p.x * (2 + k) + p.y * 0.6 * (k - 2) + t * (0.2 + k * 0.07) + k));
                c += colB.rgb * rays * 0.18 * (1 - uv.y);
                float2 bq = float2(p.x * 6, p.y * 6 + t * 1.5); float2 bid = floor(bq); float2 bf = frac(bq) - 0.5 - (hash2(bid) - 0.5) * 0.6;
                c += step(0.8, hash(bid)) * smoothstep(0.08, 0.05, length(bf)) * smoothstep(0.03, 0.05, length(bf)) * 0.5;
                return c;
            }
            if (e == 6) {           // lava lamp
                float fsum = 0;
                [unroll] for (int k = 0; k < 7; k++) {
                    float2 c = float2(sin(t * 0.35 * (1 + k * 0.13) + k * 2.1) * 0.6, sin(t * 0.25 * (1 + k * 0.21) + k) * 0.8);
                    float r = 0.18 + 0.08 * sin(k * 3.3);
                    fsum += r * r / max(dot(p - c, p - c), 1e-4);
                }
                float m = smoothstep(0.9, 1.1, fsum);
                float3 bg = lerp(colB.rgb * 0.12, colA.rgb * 0.15, uv.y);
                return lerp(bg, lerp(colA.rgb, colB.rgb, saturate(uv.y + 0.2 * sin(t))), m) + colB.rgb * smoothstep(0.6, 0.9, fsum) * (1 - m) * 0.4;
            }
            if (e == 7) {           // kaleidoscope
                float a = atan2(p.y, p.x) + t * 0.15, r = length(p);
                float seg = PI / 4; a = abs(fmod(abs(a), 2 * seg) - seg);
                float2 q = float2(cos(a), sin(a)) * r * 2.5;
                float v = sin(q.x * 3 + t) + sin(q.y * 5 - t * 1.2) + sin((q.x + q.y) * 2.5 + t * 0.6) + fbm(q + t * 0.2) * 2;
                return lerp(colA.rgb, colB.rgb, 0.5 + 0.5 * sin(v * 2)) * (0.4 + 0.6 * smoothstep(-1, 2, v)) * smoothstep(1.8, 0.2, r);
            }
            if (e == 8) {           // tunnel
                float a = atan2(p.y, p.x) / PI, r = max(length(p), 1e-3);
                float2 q = float2(a * 3, 0.6 / r + t * 0.8);
                float g = smoothstep(0.42, 0.5, abs(frac(q.x) - 0.5)) + smoothstep(0.42, 0.5, abs(frac(q.y) - 0.5));
                return lerp(colA.rgb, colB.rgb, frac(q.y * 0.25)) * g * saturate(r * 1.4) * 1.3;
            }
            if (e == 9) {           // digital rain
                float2 grid = float2(48, 27) * T.y; float2 q = uv * grid; float2 id = floor(q); float2 f = frac(q);
                float speed = 0.6 + hash(float2(id.x, 7)) * 1.2;
                float head = frac(t * speed * 0.25 + hash(float2(id.x, 3)));
                float y = id.y / grid.y;
                float trail = frac(head - y); float b = smoothstep(0.6, 0.0, trail) * step(0.0, trail);
                float glyph = step(0.45, hash(floor(f * 4) + id * 3.1 + floor(t * 6 * hash(id))));
                float isHead = smoothstep(0.03, 0.0, trail);
                return (colA.rgb * b + colB.rgb * isHead * 1.5) * glyph * smoothstep(0.05, 0.15, f.x) * smoothstep(0.95, 0.85, f.x);
            }
            if (e == 10) {          // fireflies
                float3 c = lerp(float3(0.005, 0.01, 0.02), colB.rgb * 0.05, uv.y);
                [loop] for (int k = 0; k < 36; k++) {
                    float2 o = float2(hash(float2(k, 1)), hash(float2(k, 2))) * 2 - 1;
                    float2 pos = float2(o.x * 1.7 + sin(t * 0.3 + k) * 0.25, o.y + cos(t * 0.23 + k * 1.3) * 0.2);
                    float fl = 0.5 + 0.5 * sin(t * (1.5 + hash(float2(k, 5)) * 2) + k * 4);
                    c += colA.rgb * fl * 0.0025 / max(dot(p - pos, p - pos), 1e-4) * (0.6 + 0.4 * hash(float2(k, 9)));
                }
                return c;
            }
            if (e == 11) {          // bokeh
                float3 c = lerp(float3(0.01, 0.01, 0.02), float3(0.03, 0.02, 0.05), uv.y);
                [loop] for (int k = 0; k < 28; k++) {
                    float2 pos = float2(hash(float2(k, 11)) * 3.6 - 1.8 + sin(t * 0.1 + k) * 0.15, hash(float2(k, 12)) * 2 - 1 + cos(t * 0.08 + k) * 0.1);
                    float r = 0.06 + 0.12 * hash(float2(k, 13));
                    float d = length(p - pos);
                    float disc = smoothstep(r, r * 0.85, d) * (0.6 + 0.4 * smoothstep(r * 0.7, r, d));
                    c += lerp(colA.rgb, colB.rgb, hash(float2(k, 14))) * disc * (0.25 + 0.2 * sin(t * 0.5 + k));
                }
                return c;
            }
            if (e == 12) {          // snow
                float3 c = lerp(colB.rgb * 0.25, colB.rgb * 0.05, uv.y);
                [unroll] for (int k = 0; k < 4; k++) {
                    float sc = 6 + k * 5;
                    float2 q = float2(p.x * sc + sin(t * 0.5 + p.y * 2 + k) * 0.5, p.y * sc - t * (0.8 + k * 0.3)) + k * 7;
                    float2 id = floor(q); float2 f = frac(q) - 0.5 - (hash2(id) - 0.5) * 0.7;
                    c += colA.rgb * smoothstep(0.12 - k * 0.02, 0.0, length(f)) * step(0.4, hash(id + 1)) * (1 - k * 0.18);
                }
                return c;
            }
            if (e == 13) {          // clouds
                float3 sky = lerp(colA.rgb * 1.1, colA.rgb * 0.55, uv.y * 0.9 + 0.1) ;
                float2 q = p * 0.9 + float2(t * 0.04, 0);
                float n = fbm(q * 1.5 + fbm(q * 2 + t * 0.02));
                float cl = smoothstep(0.42, 0.75, n);
                return lerp(sky, colB.rgb * (0.85 + 0.25 * fbm(q * 4)), cl);
            }
            if (e == 14) {          // gradient flow
                float n = fbm(p * 0.8 + float2(t * 0.05, -t * 0.04)) + 0.5 * sin(p.x * 0.8 + t * 0.2);
                float3 c = lerp(colA.rgb, colB.rgb, saturate(n * 1.2 - 0.1));
                return c * 0.85 + hsv(frac(n * 0.3 + t * 0.02)) * 0.15;
            }
            if (e == 15) {          // hex glow
                float2 q = p * 4; float2 r = float2(1, 1.732); float2 h = r * 0.5;
                float2 a = fmod(abs(q), r) - h, b = fmod(abs(q - h), r) - h;
                float2 g = dot(a, a) < dot(b, b) ? a : b;
                float edge = 0.5 - max(abs(g.x) * 0.866 + abs(g.y) * 0.5, abs(g.y));
                float wave = 0.5 + 0.5 * sin(length(p) * 4 - t * 2);
                float ln = smoothstep(0.06, 0.0, edge);
                return lerp(colA.rgb, colB.rgb, wave) * (ln * (0.35 + 0.9 * wave) + smoothstep(0.5, 0.0, edge) * 0.06);
            }
            if (e == 16) {          // synthwave
                float hz = 0.12;
                if (p.y < hz) {
                    float3 sky = lerp(colB.rgb * 0.5, float3(0.05, 0.0, 0.12), saturate((hz - p.y) * 0.9));
                    float2 sc = float2(p.x, p.y + 0.35); float sd = length(sc);
                    float stripes = step(0.0, sin((p.y + 0.35) * 40 + t * 2)) + step(-0.05, p.y + 0.35 - 0.25) * 0;
                    float sun = smoothstep(0.42, 0.41, sd) * (p.y < -0.38 ? 1 : stripes * step(p.y, hz) + step(p.y, -0.38));
                    return sky + lerp(colB.rgb, colA.rgb, saturate((p.y + 0.75) * 1.4)) * sun * 1.2 + colA.rgb * exp(-abs(sd - 0.42) * 12) * 0.2;
                }
                float z = 0.35 / max(p.y - hz, 1e-3);
                float2 g = float2(p.x * z, z + t * 1.5);
                float grid = max(smoothstep(0.06 * z, 0, abs(frac(g.x) - 0.5) - 0.47), smoothstep(0.06 * z, 0, abs(frac(g.y) - 0.5) - 0.47));
                return float3(0.03, 0.0, 0.07) + colA.rgb * grid * saturate(1.5 / z) * 1.3 + colA.rgb * exp(-(p.y - hz) * 12) * 0.4;
            }
            if (e == 17) {          // julia fractal
                float2 c = 0.7885 * float2(cos(t * 0.15), sin(t * 0.15));
                float2 z = p * 1.3; float it = 0;
                [loop] for (int k = 0; k < 80; k++) { z = float2(z.x * z.x - z.y * z.y, 2 * z.x * z.y) + c; if (dot(z, z) > 16) break; it++; }
                float sm = it - log2(log2(max(dot(z, z), 1.0001))) + 4;
                float v = it >= 80 ? 0 : sm / 80;
                return lerp(colA.rgb, colB.rgb, frac(v * 3 + t * 0.05)) * sqrt(saturate(v * 2.5));
            }
            if (e == 18) {          // equalizer
                const float bars = 28; float id = floor(uv.x * bars); float fx = frac(uv.x * bars);
                float x = id / (bars - 1);
                float band = x < 0.33 ? lerp(bass, mid, x * 3) : lerp(mid, audio.x, (x - 0.33) * 1.5);
                float idle = 0.08 + 0.06 * sin(t * 2 + id * 0.7);
                float hgt = saturate(max(band * (0.65 + 0.5 * vnoise(float2(id * 3.1, t * 6))), idle));
                float y = 1 - uv.y;
                float on = step(y, hgt) * smoothstep(0.08, 0.16, fx) * smoothstep(0.92, 0.84, fx) * step(0.25, frac(y * 40));
                float3 col = lerp(colA.rgb, colB.rgb, y);
                return col * on * 1.2 + col * exp(-abs(y - hgt) * 40) * 0.5 * smoothstep(0.08, 0.16, fx) * smoothstep(0.92, 0.84, fx);
            }
            if (e == 19) {          // music ring
                float a = atan2(p.y, p.x), r = length(p);
                float k = abs(sin(a * 6 + t)) * mid + abs(sin(a * 11 - t * 1.4)) * audio.x * 0.6 + abs(sin(a * 3)) * bass;
                float rr = 0.45 + 0.18 * k + 0.06 * beat;
                float ring = exp(-abs(r - rr) * 60) + exp(-abs(r - rr) * 12) * 0.35;
                float core = smoothstep(0.25 + 0.12 * bass, 0.0, r) * 0.4;
                return lerp(colA.rgb, colB.rgb, 0.5 + 0.5 * sin(a * 2 + t * 0.5)) * (ring * (0.5 + lv) + core * (0.2 + beat));
            }
            if (e == 20) {          // pulse rings
                float r = length(p); float3 c = 0;
                [unroll] for (int k = 0; k < 6; k++) {
                    float ph = frac(t * 0.25 + k / 6.0);
                    float rr = ph * 2.2;
                    c += lerp(colA.rgb, colB.rgb, k % 2) * exp(-abs(r - rr) * 30) * (1 - ph) * (0.4 + 0.8 * lv + 0.8 * beat);
                }
                return c + colA.rgb * smoothstep(0.3, 0.0, r) * beat * 0.6;
            }
            if (e == 21) {          // lightning
                float3 c = float3(0.01, 0.01, 0.03) + colA.rgb * 0.04 * fbm(p * 2 + t * 0.1);
                float seed = floor(t * 1.3);
                float flash = smoothstep(0.25, 0.0, frac(t * 1.3)) * step(0.4, hash(float2(seed, 1)));
                [unroll] for (int k = 0; k < 3; k++) {
                    float x = (hash(float2(seed, k + 2)) * 2 - 1) * 1.2 + (fbm(float2(p.y * 3, seed + k)) - 0.5) * 0.6 + (fbm(float2(p.y * 12, seed * 3 + k)) - 0.5) * 0.12;
                    float d = abs(p.x - x);
                    c += lerp(colA.rgb, colB.rgb, 0.7) * (0.004 / max(d, 0.001)) * flash * (0.5 + 0.5 * hash(float2(seed, k + 9)));
                }
                return c + colA.rgb * flash * 0.15;
            }
            if (e == 22) {          // rain
                float3 c = lerp(colB.rgb * 0.5, colB.rgb * 0.15, uv.y);
                [unroll] for (int k = 0; k < 3; k++) {
                    float2 q = float2(p.x * (30 + k * 18) + p.y * 3, p.y * (2 + k) - t * (5 + k * 2));
                    float2 id = floor(q); float2 f = frac(q);
                    float drop = step(0.92, hash(float2(id.x, 1))) * smoothstep(0.0, 0.05, f.y) * smoothstep(0.5, 0.1, f.y) * smoothstep(0.5, 0.0, abs(f.x - 0.5));
                    float2 id2 = floor(float2(q.x, q.y + hash(float2(id.x, 2)) * 4));
                    c += colA.rgb * drop * step(0.5, hash(id2)) * (0.5 - k * 0.12);
                }
                return c;
            }
            {                       // caustics (pool light)
                float2 q = p * 3; float2 i = q; float c = 1; float inten = 0.005;
                [unroll] for (int n = 0; n < 5; n++) {
                    float tt = t * (1 - 3.5 / (n + 1));
                    i = q + float2(cos(tt - i.x) + sin(tt + i.y), sin(tt - i.y) + cos(tt + i.x));
                    c += 1.0 / length(float2(q.x / (sin(i.x + tt) / inten), q.y / (cos(i.y + tt) / inten)));
                }
                c /= 5; c = 1.17 - pow(c, 1.4);
                float v = pow(abs(c), 8);
                return lerp(colB.rgb * 0.6, colA.rgb, saturate(v)) + v * 0.3;
            }
        }

        float4 PS(PSIn i) : SV_Target
        {
            float m = T.w;
            float pump = 1 + m * (audio.w * 0.06);
            float2 p = (i.uv - 0.5) * float2(T.z, 1) * 2 / (T.y * pump);
            float3 c = effect(i.uv, p, T.x);
            c *= 1 + m * (audio.x * 0.6 + audio.w * 0.5) - m * 0.15;
            return float4(saturate(c), 1);
        }
        """;

    public static string Source(EffectKind k) => Hlsl.Replace("EFFECT_ID", ((int)k).ToString(System.Globalization.CultureInfo.InvariantCulture));

    private readonly ID3D11Device _device;
    private readonly MipTexture _target;
    private readonly ID3D11RenderTargetView _rtv;
    private readonly ID3D11Buffer _cb;
    private readonly ID3D11VertexShader _vs;
    private readonly ID3D11InputLayout _layout;
    private readonly ID3D11Buffer _vb, _ib;
    private ID3D11PixelShader? _ps;
    private EffectKind _psKind;
    private bool _compiling;
    private EffectSpec _spec;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private double _lastS, _t;
    private bool _disposed;

    public EffectSource(ID3D11Device device, ContentSource src)
    {
        Id = src.Id;
        _device = device;
        _spec = (src.Effect ?? new EffectSpec()).Sanitized();
        double aspect = src.Aspect;
        int w = MaxWidth, h = (int)Math.Round(MaxWidth / Math.Clamp(aspect, 0.25, 4));
        if (h > MaxWidth) { h = MaxWidth; w = (int)Math.Round(MaxWidth * aspect); }
        _target = new MipTexture(device, w, h);
        _rtv = device.CreateRenderTargetView(_target.Texture, new RenderTargetViewDescription(RenderTargetViewDimension.Texture2D, Format.B8G8R8A8_UNorm, 0));
        _cb = device.CreateBuffer((uint)Marshal.SizeOf<FxParams>(), BindFlags.ConstantBuffer, ResourceUsage.Default, CpuAccessFlags.None, ResourceOptionFlags.None, 0);
        var vsCode = ShaderCache.Get(VsHlsl, "VS", "vs_4_0");
        _vs = device.CreateVertexShader(vsCode);
        _layout = device.CreateInputLayout(
            [new InputElementDescription("POSITION", 0, Format.R32G32_Float, 0, 0), new InputElementDescription("TEXCOORD", 0, Format.R32G32_Float, 8, 0)], vsCode);
        Vertex[] verts = [new() { X = -1, Y = 1, U = 0, V = 0 }, new() { X = 1, Y = 1, U = 1, V = 0 }, new() { X = 1, Y = -1, U = 1, V = 1 }, new() { X = -1, Y = -1, U = 0, V = 1 }];
        _vb = device.CreateBuffer<Vertex>(verts, BindFlags.VertexBuffer);
        _ib = device.CreateBuffer<int>([0, 1, 2, 0, 2, 3], BindFlags.IndexBuffer);
    }

    public Guid Id { get; }
    public ID3D11ShaderResourceView? View => FramesShown > 0 ? _target.View : null;
    public SourceState State => _ps == null ? SourceState.Loading : SourceState.Playing;
    public string Status => _ps == null ? "Preparing the effect (first time only)…" : "Playing";
    public int FramesShown { get; private set; }
    public int Width => _target.Width;
    public int Height => _target.Height;

    /// <summary>Starts compiling an effect's shader in the background (cached on disk afterwards).</summary>
    public static Task PrepareAsync(EffectKind k) => ShaderCache.CompileAsync(Source(k), "PS", "ps_4_0");

    public void Apply(ContentSource settings) => _spec = (settings.Effect ?? _spec).Sanitized();

    private ID3D11PixelShader? Shader()
    {
        if (_ps != null && _psKind == _spec.Kind) return _ps;
        var src = Source(_spec.Kind);
        var code = ShaderCache.TryGet(src, "PS", "ps_4_0");
        if (code == null)
        {
            if (!_compiling)
            {
                _compiling = true;
                ShaderCache.CompileAsync(src, "PS", "ps_4_0").ContinueWith(t =>
                {
                    _compiling = false;
                    if (t.IsFaulted) Log.Error($"Effect {_spec.Kind} failed to compile", t.Exception);
                }, TaskScheduler.Default);
            }
            return _ps;      // keep showing the previous effect while the new one compiles
        }
        _ps?.Dispose();
        _psKind = _spec.Kind;
        return _ps = _device.CreatePixelShader(code);
    }

    private static Vector4 Rgb(string hex)
    {
        WallSettings.TryParseColor(hex, out var c);
        return new Vector4((float)c.R, (float)c.G, (float)c.B, 1);
    }

    public bool Advance(ID3D11DeviceContext ctx)
    {
        if (_disposed) return false;
        var ps = Shader();
        if (ps == null) return false;
        double now = _clock.Elapsed.TotalSeconds;
        _t = (_t + (now - _lastS) * _spec.Speed) % 3600;
        _lastS = now;
        var a = AudioMonitor.Levels;
        var info = EffectCatalog.Info(_spec.Kind);
        double react = info.NeedsMusic ? 1 : _spec.MusicReact;
        var prm = new FxParams
        {
            ColA = Rgb(_spec.Color), ColB = Rgb(_spec.Color2),
            T = new Vector4((float)_t, (float)_spec.Scale, (float)_target.Width / _target.Height, (float)(info.NeedsMusic ? 0 : react)),
            Audio = react > 0 ? new Vector4((float)a.Level, (float)a.Bass, (float)a.Mid, (float)a.Beat) : Vector4.Zero,
        };
        ctx.UpdateSubresource(in prm, _cb);
        ctx.OMSetRenderTargets(_rtv);
        ctx.RSSetViewport(0, 0, _target.Width, _target.Height);
        ctx.IASetPrimitiveTopology(Vortice.Direct3D.PrimitiveTopology.TriangleList);
        ctx.IASetInputLayout(_layout);
        ctx.IASetVertexBuffer(0, _vb, (uint)Marshal.SizeOf<Vertex>());
        ctx.IASetIndexBuffer(_ib, Format.R32_UInt, 0);
        ctx.VSSetShader(_vs);
        ctx.PSSetShader(ps);
        ctx.PSSetConstantBuffer(0, _cb);
        ctx.OMSetBlendState(null);
        ctx.DrawIndexed(6, 0, 0);
        ctx.OMSetRenderTargets((ID3D11RenderTargetView)null!);
        ctx.GenerateMips(_target.View);
        FramesShown++;
        return true;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _ps?.Dispose(); _vb.Dispose(); _ib.Dispose(); _layout.Dispose(); _vs.Dispose(); _cb.Dispose(); _rtv.Dispose(); _target.Dispose();
    }
}
