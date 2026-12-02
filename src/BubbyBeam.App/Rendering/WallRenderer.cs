using System.Numerics;
using System.Runtime.InteropServices;
using BubbyBeam.Core.Geometry;
using BubbyBeam.Core.Mapping;
using BubbyBeam.Core.Studio;
using BubbyBeam.App.Services;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace BubbyBeam.App.Rendering;

/// <summary>What the wall layer should look like for one render.</summary>
public sealed record WallScene(WallSettings Wall, bool DrawWall, double WallOpacity, bool Lighting, bool Decorations)
{
    /// <summary>Desktop Mapping: no wall, frames still drawn with light and shadow.</summary>
    public static WallScene None { get; } = new(new WallSettings(), false, 0, true, true);
}

/// <summary>
/// Wall Illusion Studio drawing on the surface window's device: procedural wall materials (rendered once into a cached
/// texture and re-used every frame), soft drop/contact shadows and framed pictures (frame moulding, mat, glass) drawn
/// through the picture's own perspective. Pure pixel shaders — no image assets needed.
/// </summary>
internal sealed class WallRenderer : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct StudioParams
    {
        public Vector4 WallColor;   // rgb, opacity
        public Vector4 Light;       // dir.x, dir.y (light → wall), strength, warmth
        public Vector4 Misc;        // material, scale, display aspect, lighting on
        public Vector4 FrameA;      // style, borderU, borderV, mat fraction of border
        public Vector4 FrameB;      // unused, glass, depth, opacity
        public Vector4 MatColor;    // rgb, has content (1/0)
        public Vector4 Crop;        // l t r b
        public Vector4 Shadow;      // offsetU, offsetV, blurU, blurV
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Vertex { public float X, Y, U, V; }

    private const string Hlsl = """
        cbuffer S : register(b0) { float4 wallColor; float4 light; float4 misc; float4 frameA; float4 frameB; float4 matColor; float4 crop; float4 shadowP; };
        Texture2D content : register(t0);
        SamplerState samp : register(s0);

        // High-quality shrink for windows/pictures shown much smaller than their source: 4 rotated-grid sub-samples
        // from one mip level finer than plain trilinear (sharper, less mush), then a light unsharp mask against the
        // next coarser level so small text keeps its edges on a low-resolution projector.
        float4 SampleHQG(Texture2D t, SamplerState s, float2 uv, float2 dx, float2 dy)
        {
            float2 hx = dx * 0.5, hy = dy * 0.5;
            float4 s0 = t.SampleGrad(s, uv + dx * 0.125 + dy * 0.375, hx, hy);
            float4 s1 = t.SampleGrad(s, uv + dx * 0.375 - dy * 0.125, hx, hy);
            float4 s2 = t.SampleGrad(s, uv - dx * 0.125 - dy * 0.375, hx, hy);
            float4 s3 = t.SampleGrad(s, uv - dx * 0.375 + dy * 0.125, hx, hy);
            float4 c = (s0 + s1 + s2 + s3) * 0.25;
            float3 mn = min(min(s0.rgb, s1.rgb), min(s2.rgb, s3.rgb)), mx = max(max(s0.rgb, s1.rgb), max(s2.rgb, s3.rgb));
            float tw, th; t.GetDimensions(tw, th);
            float shrink = max(length(dx * float2(tw, th)), length(dy * float2(tw, th)));   // source px per screen px
            if (shrink > 1.2) {
                float4 blur = t.SampleGrad(s, uv, dx * 2, dy * 2);
                // Contrast-adaptive (like AMD CAS): strong on soft detail, gentle on already hard edges, so text
                // gets crisper without bright halos.
                float3 amp = sqrt(saturate(min(mn, 1 - mx) / max(mx, 1e-3)));
                float k = 0.6 * saturate((shrink - 1.2) / 2);
                c.rgb = saturate(c.rgb + (c.rgb - blur.rgb) * k * amp);
                c.rgb = min(c.rgb, c.a);                                          // stay premultiplied
            }
            return c;
        }
        float4 SampleHQ(Texture2D t, SamplerState s, float2 uv) { return SampleHQG(t, s, uv, ddx(uv), ddy(uv)); }
        struct PSIn { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; };

        float hash(float2 p) { p = frac(p * float2(123.34, 456.21)); p += dot(p, p + 45.32); return frac(p.x * p.y); }
        float vnoise(float2 p) { float2 i = floor(p), f = frac(p); float2 u = f * f * (3 - 2 * f);
            return lerp(lerp(hash(i), hash(i + float2(1, 0)), u.x), lerp(hash(i + float2(0, 1)), hash(i + float2(1, 1)), u.x), u.y); }
        float fbm(float2 p) { float v = 0, a = 0.5; [unroll] for (int k = 0; k < 5; k++) { v += a * vnoise(p); p = p * 2.03 + 17.1; a *= 0.5; } return v; }
        float3 lightColor() { return lerp(float3(1, 1, 1), float3(1.0, 0.86, 0.70), light.w); }

        // Height (bump) and colour of the wall at p (units: 1 = display height).
        void wallMat(float2 p, out float h, out float3 alb, out float sp)
        {
            sp = 0; float3 base = wallColor.rgb; const int m = MATERIAL_ID; /* one shader per material: a 7-way branch x3 took 6.5 s to compile */ float2 q = p / misc.y;
            if (m == 0) { h = fbm(q * 4) * 0.7 + fbm(q * 22) * 0.3; alb = base * (0.94 + 0.08 * fbm(q * 2.5)); }
            else if (m == 1) { h = fbm(q * 60) * 0.25; alb = base * (0.98 + 0.03 * fbm(q * 3)); }
            else if (m == 2) {
                float stripe = step(0.5, frac(q.x * 6));
                float2 cell = frac(q * 12) - 0.5; float dotm = smoothstep(0.12, 0.08, length(cell));
                alb = base * lerp(1.0, 0.9, stripe) * (1 - 0.08 * dotm * stripe); h = 0.2 * fbm(q * 80) + 0.15 * dotm; }
            else if (m == 3) {
                float2 b = q * float2(4.0, 12.0); float row = floor(b.y); b.x += fmod(abs(row), 2) * 0.5;
                float2 id = float2(floor(b.x), row); float2 f = frac(b);
                float e = min(min(f.x, 1 - f.x) / 0.035, min(f.y, 1 - f.y) / 0.1);
                float brick = smoothstep(0.7, 1.3, e);
                float3 bc = base * (0.78 + 0.35 * hash(id)) * (0.9 + 0.15 * fbm(q * 30));
                float3 mc = float3(0.74, 0.72, 0.69) * (0.9 + 0.1 * fbm(q * 50));
                alb = lerp(mc, bc, brick); h = brick * 0.8 + 0.2 * fbm(q * 25); }
            else if (m == 4) {
                float x = q.x * 7; float id = floor(x); float f = frac(x);
                float seam = smoothstep(0.0, 0.03, f) * smoothstep(0.0, 0.03, 1 - f);
                float grain = sin((q.y * 3 + fbm(float2(x * 3, q.y * 2)) * 4 + hash(float2(id, 1)) * 10) * 25) * 0.5 + 0.5;
                alb = base * (0.75 + 0.3 * hash(float2(id, 3))) * (0.85 + 0.15 * grain) * lerp(0.5, 1, seam); h = seam * 0.8 + grain * 0.1; }
            else if (m == 5) {
                float2 g = q * 5; float2 gi = floor(g); float2 gf = frac(g); float d1 = 8, d2 = 8; float2 cid = 0;
                [unroll] for (int y = -1; y <= 1; y++) [unroll] for (int x = -1; x <= 1; x++) {
                    float2 o = float2(x, y); float2 pt = o + float2(hash(gi + o), hash(gi + o + 7.3)) * 0.8 + 0.1;
                    float d = length(pt - gf); if (d < d1) { d2 = d1; d1 = d; cid = gi + o; } else if (d < d2) d2 = d; }
                float edge = smoothstep(0.02, 0.1, d2 - d1);
                alb = base * (0.75 + 0.3 * hash(cid)) * (0.85 + 0.2 * fbm(q * 20)) * lerp(0.55, 1, edge); h = edge * 0.8 + 0.25 * fbm(q * 15); }
            else if (m == 6) {
                float pores = smoothstep(0.78, 0.82, vnoise(q * 90));
                float holes = smoothstep(0.03, 0.02, length(frac(q * 2.5) - 0.5));
                alb = base * (0.9 + 0.15 * fbm(q * 6)) * (1 - 0.35 * pores) * (1 - 0.5 * holes); h = 0.5 * fbm(q * 10) - 0.4 * pores - holes; }
            else if (m == 7) {   // brushed metal panels with rivets
                float2 b = q * float2(2.2, 3.0); float2 f = frac(b); float2 id = floor(b);
                float seam = smoothstep(0.0, 0.012, min(min(f.x, 1 - f.x), min(f.y, 1 - f.y)));
                float brush = vnoise(float2(q.x * 3, q.y * 400 + hash(id) * 50)) * 0.5 + vnoise(float2(q.x * 9, q.y * 900)) * 0.5;
                float2 rv = abs(f - 0.5); float2 rc = float2(0.5 - 0.04, 0.5 - 0.05); float riv = smoothstep(0.022, 0.012, length(rv - rc));
                alb = lerp(float3(0.62, 0.64, 0.66), base, 0.35) * (0.86 + 0.16 * brush) * (0.92 + 0.1 * hash(id)) * lerp(0.45, 1, seam);
                h = seam * 0.6 + brush * 0.08 + riv * 0.8; sp = 0.9; }
            else if (m == 8) {   // marble with veins
                float t = fbm(q * 1.6 + fbm(q * 2.5) * 1.8);
                float vein = smoothstep(0.035, 0.0, abs(sin((q.x * 2 + q.y * 1.3 + t * 5) * 3.1)) * 0.1);
                float fine = smoothstep(0.02, 0.0, abs(sin((q.x * 5 - q.y * 3 + fbm(q * 6) * 6) * 4)) * 0.1) * 0.5;
                alb = lerp(base * 1.05 + 0.08, float3(0.32, 0.31, 0.33), saturate(vein * 0.75 + fine * 0.4)) * (0.95 + 0.06 * fbm(q * 20));
                h = 0.05 * fbm(q * 40); sp = 0.7; }
            else if (m == 9) {   // ceramic tiles
                float2 b = q * 6; float2 f = frac(b); float2 id = floor(b);
                float e = min(min(f.x, 1 - f.x), min(f.y, 1 - f.y));
                float tile = smoothstep(0.02, 0.05, e);
                float bulge = smoothstep(0.02, 0.18, e);
                alb = lerp(float3(0.78, 0.77, 0.74), base * (0.94 + 0.08 * hash(id)), tile);
                h = tile * 0.5 + bulge * 0.3; sp = 0.8 * tile; }
            else {               // glass blocks
                float2 b = q * 4; float2 f = frac(b);
                float e = min(min(f.x, 1 - f.x), min(f.y, 1 - f.y));
                float frameL = smoothstep(0.03, 0.07, e);
                float wav = sin(f.x * 18 + sin(f.y * 7) * 2) * 0.5 + sin(f.y * 16 + sin(f.x * 5) * 2) * 0.5;
                float3 gl = base * float3(0.85, 0.95, 1.0) * (0.75 + 0.2 * wav + 0.15 * smoothstep(0.5, 0.1, length(f - 0.5)));
                alb = lerp(float3(0.70, 0.72, 0.72), gl, frameL);
                h = frameL * 0.4 + wav * 0.12 * frameL + smoothstep(0.07, 0.3, e) * 0.3; sp = 1.0 * frameL; }
        }

        float4 PS_Wall(PSIn i) : SV_Target
        {
            float2 p = float2(i.uv.x * misc.z, i.uv.y);
            const float e = 0.0012;
            float h0, hx, hy, sp, spT; float3 alb, tmp;
            wallMat(p, h0, alb, sp); wallMat(p + float2(e, 0), hx, tmp, spT); wallMat(p + float2(0, e), hy, tmp, spT);
            float3 L = normalize(float3(-light.x, -light.y, 1.1));
            float3 n = normalize(float3(-(hx - h0) / e * 0.006, -(hy - h0) / e * 0.006, 1));
            float shade = 1, g = 1;
            if (misc.w > 0.5) {
                shade = lerp(1, saturate(dot(n, L)) / L.z, light.z);
                g = 1 + light.z * 0.22 * dot(i.uv - 0.5, -light.xy) * 2;          // brighter towards the light
                g *= 1 - light.z * 0.18 * dot(i.uv - 0.5, i.uv - 0.5);          // soft room fall-off
            }
            float3 c = alb * shade * g * lightColor();
            if (misc.w > 0.5 && sp > 0) {
                float3 Hv = normalize(L + float3(0, 0, 1));
                float2 d = i.uv - 0.5 + light.xy * 0.3;
                c += sp * pow(saturate(dot(n, Hv)), 48) * light.z * 0.6 * lightColor();
                c += sp * 0.08 * light.z * saturate(1 - dot(d, d) * 2) * lightColor();   // soft sheen towards the lamp
            }
            return float4(saturate(c), 1);
        }

        float4 PS_Blit(PSIn i) : SV_Target { return content.Sample(samp, i.uv) * wallColor.a; }

        float4 PS_Flat(PSIn i) : SV_Target { return float4(wallColor.rgb * wallColor.a, wallColor.a); }

        float4 PS_Shadow(PSIn i) : SV_Target
        {
            float2 lo = float2(-frameA.y, -frameA.z), hi = float2(1 + frameA.y, 1 + frameA.z);
            float2 q = i.uv - shadowP.xy;
            float2 d = max(lo - q, q - hi) / shadowP.zw;
            float o1 = length(max(d, 0)) + min(max(d.x, d.y), 0);
            float a1 = 1 - smoothstep(-0.4, 1.0, o1);
            float2 d2 = max(lo - i.uv, i.uv - hi) / (shadowP.zw * 0.25);
            float o2 = length(max(d2, 0)) + min(max(d2.x, d2.y), 0);
            float a2 = 1 - smoothstep(0.0, 1.0, o2);
            float a = saturate(max(a1 * (0.25 + 0.35 * frameB.z), a2 * 0.3)) * (0.45 + 0.55 * light.z) * frameB.w;
            return float4(0, 0, 0, a);
        }

        float segDist(float2 p, float2 a, float2 b) { float2 ab = b - a; float t = saturate(dot(p - a, ab) / max(dot(ab, ab), 1e-6)); return length(p - a - ab * t); }

        // Hanging wire: nail above the frame, wire to two points behind the top rail (the frame is drawn over the ends).
        float4 PS_Wire(PSIn i) : SV_Target
        {
            float2 px = shadowP.xy;                                   // picture size in pixels
            float2 p = i.uv * px;
            float2 nail = float2(0.5, -frameA.z - frameA.w) * px;
            float2 a = float2(0.14, 0.02) * px, b = float2(0.86, 0.02) * px;
            float lw = max(1.2, min(px.x, px.y) * 0.0045);
            float d = min(segDist(p, nail, a), segDist(p, nail, b));
            float2 sh = light.xy * lw * 3.0 * (0.5 + frameB.z);
            float ds = min(segDist(p - sh, nail, a), segDist(p - sh, nail, b));
            float wire = 1 - smoothstep(lw * 0.5, lw * 0.5 + 1.0, d);
            float shadow = (1 - smoothstep(0, lw * 2.5, ds)) * 0.35 * misc.w * (0.45 + 0.55 * light.z);
            float head = 1 - smoothstep(lw * 1.6, lw * 1.6 + 1.0, length(p - nail));
            float headSh = (1 - smoothstep(0, lw * 3, length(p - nail - sh))) * 0.4 * misc.w;
            float3 lc = lightColor();
            float3 wc = float3(0.20, 0.20, 0.21) + 0.25 * saturate(1 - d / max(lw, 1e-3)) * light.z;
            float3 hc = float3(0.45, 0.45, 0.47) + 0.4 * saturate(1 - length(p - nail + light.xy * lw) / (lw * 1.6));
            float4 c = float4(0, 0, 0, max(shadow, headSh));
            c = c * (1 - wire) + float4(wc * lc, 1) * wire;
            c = c * (1 - head) + float4(hc * lc, 1) * head;
            return c * frameB.w;
        }

        // Screen-space gradients of the frame uv, set once per pixel by PS_Frame (FrameAt runs per sub-sample).
        static float2 gDX, gDY;
        float4 FrameAt(float2 uv)
        {
            int style = (int)(frameA.x + 0.5); float lit = misc.w; float3 lc = lightColor();
            float3 L = normalize(float3(-light.x, -light.y, 1.0));
            float3 Hh = normalize(L + float3(0, 0, 1));
            if (style == 7) {
                if (uv.x < 0 || uv.x > 1 || uv.y < 0 || uv.y > 1) return 0;
                float grain = sin((uv.x * 40 + fbm(uv * float2(6, 30)) * 6) * 3) * 0.5 + 0.5;
                float3 wood = float3(0.52, 0.36, 0.22) * (0.85 + 0.2 * grain);
                float sh = lerp(1, 1 + 0.35 * smoothstep(0.25, 0.0, uv.y) - 0.4 * smoothstep(0.7, 1.0, uv.y), lit);
                return float4(saturate(wood * sh * lc), 1) * frameB.w;
            }
            if (uv.x >= 0 && uv.x <= 1 && uv.y >= 0 && uv.y <= 1) {
                float4 c = 0;
                if (matColor.w > 0.5) { float2 k = 1.0 - crop.xy - crop.zw; c = SampleHQG(content, samp, crop.xy + uv * k, gDX * k, gDY * k); }
                if (style == 6 && lit > 0.5) { float ed = min(min(uv.x, 1 - uv.x), min(uv.y, 1 - uv.y)); c.rgb *= lerp(0.78, 1, smoothstep(0, 0.025, ed)); }
                if (frameB.y > 0.5) {
                    float k = frac(uv.x * 0.7 - uv.y * 0.9 + 0.15);
                    float band = smoothstep(0.0, 0.22, k) * smoothstep(0.55, 0.3, k);
                    float s = (0.03 + 0.07 * band) * (0.4 + 0.6 * lit);
                    c = c * (1 - s) + float4(lc * s, s);
                }
                return c * frameB.w;
            }
            float2 o = max(-uv, uv - 1);
            float fx = o.x / max(frameA.y, 1e-5), fy = o.y / max(frameA.z, 1e-5);
            float f = max(fx, fy);
            if (f > 1) return 0;
            bool side = fx > fy;
            float2 nOut = side ? float2(uv.x < 0 ? -1 : 1, 0) : float2(0, uv.y < 0 ? -1 : 1);
            float along = side ? uv.y : uv.x;
            float matF = frameA.w;
            float3 col; float shade = 1;
            if (f < matF) {
                col = matColor.rgb;
                float tm = f / max(matF, 1e-5);
                float bevel = smoothstep(0.07, 0.0, tm);
                shade = 1 + lit * bevel * 0.35 * dot(-nOut, -light.xy);
                shade *= 1 - lit * 0.28 * saturate(dot(nOut, -light.xy)) * smoothstep(0.55, 1.0, tm);
                return float4(saturate(col * shade * lc), 1) * frameB.w;
            }
            float t = (f - matF) / max(1 - matF, 1e-5);
            float3 n = normalize(float3(nOut * (t * 2 - 1) * 0.9, 1));
            float specK = 0.15, shin = 16;
            if (style == 1) {
                float grain = sin((along * 30 + fbm(float2(along * 4, t * 2)) * 5) * 6) * 0.5 + 0.5;
                col = lerp(float3(0.42, 0.26, 0.14), float3(0.62, 0.43, 0.25), grain);
            } else if (style == 2) { col = float3(0.06, 0.06, 0.065); specK = 0.35; shin = 30; }
            else if (style == 3) { col = float3(0.92, 0.91, 0.88); specK = 0.1; }
            else if (style == 4) {
                col = float3(0.80, 0.62, 0.24) * (0.9 + 0.2 * fbm(float2(along * 60, t * 4)));
                float orn = sin(along * 220) * step(0.3, t) * step(t, 0.7);
                n = normalize(n + float3(nOut * orn * 0.35, 0)); specK = 0.9; shin = 24;
            } else if (style == 5) { col = float3(0.72, 0.74, 0.76) * (0.92 + 0.12 * fbm(float2(along * 300, t * 2))); specK = 0.6; shin = 40; }
            else { col = float3(0.5, 0.5, 0.5); }
            if (lit > 0.5) {
                float diff = saturate(dot(n, L)) / L.z;
                float spec = pow(saturate(dot(n, Hh)), shin) * specK;
                shade = lerp(1, diff, 0.8 * light.z + 0.2) ;
                col = col * shade + spec * lc;
            }
            col *= lerp(0.55, 1, smoothstep(0.0, 0.06, t)) * lerp(0.6, 1, smoothstep(1.0, 0.94, t));
            return float4(saturate(col * lc), 1) * frameB.w;
        }

        // The frame's edges (picture -> mat -> moulding -> wall) are cuts inside this shader, not triangle
        // edges, so MSAA does not smooth them and they stair-step and crawl on a low-res projector when the
        // frame moves. Pixels near an edge are shaded at 8 sub-pixel spots and averaged (analytic-quality AA).
        // Pixels well inside the picture take one sample.
        float4 PS_Frame(PSIn i) : SV_Target
        {
            gDX = ddx(i.uv); gDY = ddy(i.uv);
            float2 foot = abs(gDX) + abs(gDY);
            float2 uv = i.uv;
            if (all(uv - foot > 0) && all(uv + foot < 1)) return FrameAt(uv);
            static const float2 o[8] = { float2(-0.4375, -0.0625), float2(-0.3125, 0.3125), float2(-0.1875, -0.3125), float2(-0.0625, 0.1875),
                                         float2(0.0625, -0.4375), float2(0.1875, 0.4375), float2(0.3125, -0.1875), float2(0.4375, 0.0625) };
            float4 c = 0;
            [unroll] for (int k = 0; k < 8; k++) c += FrameAt(uv + gDX * o[k].x + gDY * o[k].y);
            return c * 0.125;
        }
        """;

    private readonly ID3D11Device _device;
    private readonly ID3D11PixelShader _psBlit, _psFlat, _psShadow, _psFrame, _psWire;
    private readonly ID3D11PixelShader?[] _psWall = new ID3D11PixelShader?[Enum.GetValues<WallMaterial>().Length];
    private readonly Action? _shaderReady;
    private bool _disposed;
    private readonly ID3D11Buffer _cb;
    private ID3D11Texture2D? _wallTex;
    private readonly DynamicGeometry _geo;
    private ID3D11RenderTargetView? _wallRtv;
    private ID3D11ShaderResourceView? _wallSrv;
    private string? _wallKey;

    public int WallRenders { get; private set; }

    /// <summary>Frames that showed the flat wall colour because the material's shader was still compiling.</summary>
    public int FlatFallbacks { get; private set; }

    /// <param name="shaderReady">Called (on a pool thread) when a wall shader that was still compiling is ready; the owner re-renders.</param>
    public WallRenderer(ID3D11Device device, Action? shaderReady = null)
    {
        _device = device;
        _geo = new DynamicGeometry(device);
        _shaderReady = shaderReady;
        ID3D11PixelShader Ps(string entry) => device.CreatePixelShader(ShaderCache.Get(Source(null), entry, "ps_4_0"));
        _psBlit = Ps("PS_Blit");
        _psFlat = Ps("PS_Flat");
        _psShadow = Ps("PS_Shadow");
        _psFrame = Ps("PS_Frame");
        _psWire = Ps("PS_Wire");
        _cb = device.CreateBuffer((uint)Marshal.SizeOf<StudioParams>(), BindFlags.ConstantBuffer, ResourceUsage.Default, CpuAccessFlags.None, ResourceOptionFlags.None, 0);
    }

    /// <summary>Shader source; the wall entry is specialised per material (non-wall entries use material 0's text, unused).</summary>
    private static string Source(WallMaterial? m) => Hlsl.Replace("MATERIAL_ID", ((int)(m ?? 0)).ToString(System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>True when the wall shader for this material is compiled (also true after the first run: disk cache).</summary>
    public static bool IsWallShaderReady(WallMaterial m) => ShaderCache.TryGet(Source(m), "PS_Wall", "ps_4_0") != null;

    /// <summary>Starts compiling a material's wall shader in the background (e.g. when the user hovers/picks it).</summary>
    public static Task PrepareAsync(WallMaterial m) => ShaderCache.CompileAsync(Source(m), "PS_Wall", "ps_4_0");

    /// <summary>The wall shader if ready; otherwise starts compiling it and returns null (the wall shows flat colour meanwhile).</summary>
    private ID3D11PixelShader? WallShader(WallMaterial m)
    {
        int i = (int)m;
        if (_psWall[i] != null) return _psWall[i];
        var src = Source(m);
        var code = ShaderCache.TryGet(src, "PS_Wall", "ps_4_0");
        if (code == null)
        {
            ShaderCache.CompileAsync(src, "PS_Wall", "ps_4_0").ContinueWith(t =>
            {
                if (t.IsFaulted) Log.Error($"Wall shader {m} failed to compile", t.Exception);
                else if (!_disposed) _shaderReady?.Invoke();
            }, TaskScheduler.Default);
            return null;
        }
        try { return _psWall[i] = _device.CreatePixelShader(code); }
        catch (SharpGen.Runtime.SharpGenException ex) when (ex.HResult == unchecked((int)0x80070057))   // E_INVALIDARG: not valid bytecode
        {
            Log.Warn($"Cached wall shader {m} rejected ({ex.Message}); recompiling.");
            ShaderCache.Invalidate(src, "PS_Wall", "ps_4_0");
            return null;
        }
    }

    private static Vector4 Rgb(string hex, float w)
    {
        WallSettings.TryParseColor(hex, out var c);
        return new Vector4((float)c.R, (float)c.G, (float)c.B, w);
    }

    private static StudioParams Base(WallScene sc, int w, int h)
    {
        var wall = sc.Wall;
        var ld = FrameGeometry.LightDirection(wall.LightAngle);
        return new StudioParams
        {
            WallColor = Rgb(wall.Color, (float)sc.WallOpacity),
            Light = new Vector4((float)ld.X, (float)ld.Y, (float)wall.LightStrength, (float)wall.Warmth),
            Misc = new Vector4((float)wall.Material, (float)wall.Scale, (float)w / h, sc.Lighting ? 1 : 0),
        };
    }

    /// <summary>Draws the wall into the current target. The material is rendered once per settings change into a cached texture.</summary>
    public void DrawWall(ID3D11DeviceContext ctx, WallScene sc, ID3D11RenderTargetView target, int w, int h, double scale = 1)
    {
        var p = Base(sc, w, h);
        int tw = Math.Max(16, (int)Math.Round(w * scale)), th = Math.Max(16, (int)Math.Round(h * scale));
        string key = $"{sc.Wall.Material}|{sc.Wall.Color}|{sc.Wall.Scale}|{sc.Wall.LightAngle}|{sc.Wall.LightStrength}|{sc.Wall.Warmth}|{sc.Lighting}|{tw}x{th}";
        if (key != _wallKey || _wallTex == null)
        {
            var shader = WallShader(sc.Wall.Material);
            if (shader == null)
            {
                // Still compiling (first use of this material): flat wall colour now, the real wall a moment later.
                ctx.PSSetShader(_psFlat);
                Draw(ctx, p, FullScreen());
                FlatFallbacks++;
                return;
            }
            ReleaseWall();
            _wallTex = _device.CreateTexture2D(new Texture2DDescription(Format.B8G8R8A8_UNorm, (uint)tw, (uint)th, 1, 1, BindFlags.ShaderResource | BindFlags.RenderTarget,
                ResourceUsage.Default, CpuAccessFlags.None, 1, 0, ResourceOptionFlags.None));
            _wallRtv = _device.CreateRenderTargetView(_wallTex);
            _wallSrv = _device.CreateShaderResourceView(_wallTex);
            ctx.OMSetRenderTargets(_wallRtv);
            ctx.RSSetViewport(0, 0, tw, th);
            ctx.PSSetShader(shader);
            Draw(ctx, p, FullScreen());
            ctx.OMSetRenderTargets(target);
            ctx.RSSetViewport(0, 0, w, h);
            _wallKey = key;
            WallRenders++;
        }
        ctx.PSSetShader(_psBlit);
        ctx.PSSetShaderResource(0, _wallSrv!);
        Draw(ctx, p, FullScreen());
    }

    /// <summary>Soft shadow on the wall behind a framed picture (or shelf), plus a tight contact shadow.</summary>
    public void DrawShadow(ID3D11DeviceContext ctx, WallScene sc, Surface s, FrameSpec f, int w, int h)
    {
        var (bu, bv, mu, _) = FrameGeometry.BorderUv(s, f, w, h);
        var (pw, ph) = FrameGeometry.PixelSize(s, w, h);
        double side = Math.Min(pw, ph);
        var ld = FrameGeometry.LightDirection(sc.Wall.LightAngle);
        double off = side * (0.02 + 0.07 * f.Depth), blur = side * (0.04 + 0.08 * f.Depth);
        var p = Base(sc, w, h);
        p.FrameA = new Vector4((float)f.Style, (float)bu, (float)bv, 0);
        p.FrameB = new Vector4(0, 0, (float)f.Depth, (float)s.Opacity);
        p.Shadow = new Vector4((float)(ld.X * off / pw), (float)(ld.Y * off / ph), (float)(blur / pw), (float)(blur / ph));
        double ex = (off + blur * 1.6) / pw, ey = (off + blur * 1.6) / ph;
        ctx.PSSetShader(_psShadow);
        Draw(ctx, p, Mesh(s, -bu - ex, -bv - ey, 1 + bu + ex, 1 + bv + ey));
    }

    /// <summary>The hanging wire and nail above a frame (drawn before the frame so the frame hides the wire ends).</summary>
    public void DrawWire(ID3D11DeviceContext ctx, WallScene sc, Surface s, FrameSpec f, int w, int h)
    {
        var (bu, bv, _, _) = FrameGeometry.BorderUv(s, f, w, h);
        var (pw, ph) = FrameGeometry.PixelSize(s, w, h);
        if (pw < 4 || ph < 4) return;
        double dropV = FrameGeometry.NailDrop(f) * (1 + 2 * bv);
        var p = Base(sc, w, h);
        p.FrameA = new Vector4((float)f.Style, (float)bu, (float)bv, (float)dropV);
        p.FrameB = new Vector4(0, 0, (float)f.Depth, (float)s.Opacity);
        p.Shadow = new Vector4((float)pw, (float)ph, 0, 0);
        ctx.PSSetShader(_psWire);
        Draw(ctx, p, Mesh(s, 0.0, -bv - dropV - 0.06, 1.0, 0.08));
    }

    /// <summary>The framed picture: content (if any) inside, then mat, then the moulding.</summary>
    public void DrawFramed(ID3D11DeviceContext ctx, WallScene sc, Surface s, FrameSpec f, ID3D11ShaderResourceView? content, ID3D11ShaderResourceView fallback, int w, int h)
    {
        var (bu, bv, mu, _) = FrameGeometry.BorderUv(s, f, w, h);
        var p = Base(sc, w, h);
        var c = s.Crop.Sanitized();
        p.FrameA = new Vector4((float)f.Style, (float)bu, (float)bv, f.Border > 0 ? (float)(f.Mat / f.Border) : 0);
        p.FrameB = new Vector4(0, f.Glass ? 1 : 0, (float)f.Depth, (float)s.Opacity);
        p.MatColor = Rgb(f.MatColor, content != null ? 1 : 0);
        p.Crop = new Vector4((float)c.Left, (float)c.Top, (float)c.Right, (float)c.Bottom);
        ctx.PSSetShader(_psFrame);
        ctx.PSSetShaderResource(0, content ?? fallback);
        // 2 px of extra mesh outside the moulding, so the shader's edge sub-sampling also smooths the outer edge
        // (that edge is otherwise a triangle edge, smooth only under MSAA).
        var k = s.Corners;
        double Len(Vec2 a, Vec2 b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) * w * w + (a.Y - b.Y) * (a.Y - b.Y) * h * h);
        double pw = Math.Max(8, (Len(k[0], k[1]) + Len(k[3], k[2])) / 2), ph = Math.Max(8, (Len(k[0], k[3]) + Len(k[1], k[2])) / 2);
        double pu = 2 / pw, pv = 2 / ph;
        Draw(ctx, p, Mesh(s, -bu - pu, -bv - pv, 1 + bu + pu, 1 + bv + pv));
    }

    private static (Vec2[] Pos, Vec2[] Uv, int[] Idx) FullScreen() =>
        ([new(0, 0), new(1, 0), new(1, 1), new(0, 1)], [new(0, 0), new(1, 0), new(1, 1), new(0, 1)], [0, 1, 2, 0, 2, 3]);

    private static (Vec2[] Pos, Vec2[] Uv, int[] Idx) Mesh(Surface s, double u0, double v0, double u1, double v1) => FrameGeometry.Grid(s, u0, v0, u1, v1);

    private void Draw(ID3D11DeviceContext ctx, StudioParams p, (Vec2[] Pos, Vec2[] Uv, int[] Idx) m)
    {
        ctx.UpdateSubresource(in p, _cb);
        ctx.PSSetConstantBuffer(0, _cb);
        var verts = new Vertex[m.Pos.Length];
        for (int i = 0; i < verts.Length; i++)
            verts[i] = new Vertex { X = (float)(m.Pos[i].X * 2 - 1), Y = (float)(1 - m.Pos[i].Y * 2), U = (float)m.Uv[i].X, V = (float)m.Uv[i].Y };
        _geo.Bind<Vertex>(ctx, verts, m.Idx);
        ctx.DrawIndexed((uint)m.Idx.Length, 0, 0);
    }

    private void ReleaseWall()
    {
        _wallSrv?.Dispose(); _wallRtv?.Dispose(); _wallTex?.Dispose();
        _wallSrv = null; _wallRtv = null; _wallTex = null; _wallKey = null;
    }

    public long WallTextureBytes => _wallTex != null ? (long)_wallTex.Description.Width * _wallTex.Description.Height * 4 : 0;

    public void Dispose()
    {
        ReleaseWall();
        _disposed = true;
        _geo.Dispose();
        _cb.Dispose(); _psWire.Dispose(); _psFrame.Dispose(); _psShadow.Dispose(); _psBlit.Dispose(); _psFlat.Dispose();
        foreach (var ps in _psWall) ps?.Dispose();
    }
}
