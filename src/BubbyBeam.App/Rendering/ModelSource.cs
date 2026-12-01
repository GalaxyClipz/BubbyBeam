using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using BubbyBeam.Core.Mapping;
using BubbyBeam.Core.Models;
using BubbyBeam.Core.Studio;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace BubbyBeam.App.Rendering;

/// <summary>
/// A 3D model (OBJ / STL / GLB) rendered with a key light, fill, rim light and soft specular into a transparent
/// texture, turning slowly if wanted. The texture is then placed like any picture, so a model can stand on a shelf
/// or float on the wall. The file is parsed once; the GPU keeps one vertex/index buffer.
/// </summary>
internal sealed class ModelSource : IDynamicSource
{
    public const int Size = 1024;

    [StructLayout(LayoutKind.Sequential)]
    private struct MParams
    {
        public Matrix4x4 World;
        public Matrix4x4 ViewProj;
        public Vector4 Tint;     // rgb, use tint
        public Vector4 Light;    // dir xyz (towards light), shine
    }

    private const string Hlsl = """
        cbuffer M : register(b0) { float4x4 world; float4x4 viewProj; float4 tint; float4 lightP; };
        struct VSIn { float3 pos : POSITION; float3 nrm : NORMAL; float3 col : COLOR; };
        struct PSIn { float4 pos : SV_POSITION; float3 n : NORMAL; float3 col : COLOR; float3 wp : TEXCOORD0; };
        PSIn VS(VSIn i) { PSIn o; float4 w = mul(float4(i.pos, 1), world); o.pos = mul(w, viewProj); o.n = mul(float4(i.nrm, 0), world).xyz; o.col = i.col; o.wp = w.xyz; return o; }
        float4 PS(PSIn i, bool front : SV_IsFrontFace) : SV_Target
        {
            float3 n = normalize(i.n); if (!front) n = -n;
            float3 v = normalize(float3(0, 0, 3.2) - i.wp);
            if (dot(n, v) < 0) n = -n;
            float3 L = normalize(lightP.xyz);
            float3 base = tint.w > 0.5 ? tint.rgb : i.col;
            float diff = saturate(dot(n, L));
            float fill = saturate(dot(n, normalize(float3(0.6, -0.2, 0.6)))) * 0.25;
            float rim = pow(1 - saturate(dot(n, v)), 3) * 0.35;
            float spec = pow(saturate(dot(n, normalize(L + v))), lerp(8, 64, lightP.w)) * lightP.w;
            float3 c = base * (0.22 + diff * 0.85 + fill) + spec + rim * float3(0.8, 0.9, 1.0);
            return float4(saturate(c), 1);
        }
        """;

    private readonly ID3D11Device _device;
    private readonly MipTexture _target;
    private readonly ID3D11RenderTargetView _rtv;
    private readonly ID3D11Texture2D _depth;
    private readonly ID3D11DepthStencilView _dsv;
    private readonly ID3D11DepthStencilState _dss;
    private readonly ID3D11RasterizerState _raster;
    private readonly ID3D11Buffer _cb, _vb, _ib;
    private readonly ID3D11VertexShader _vs;
    private readonly ID3D11PixelShader _ps;
    private readonly ID3D11InputLayout _layout;
    private readonly int _indexCount;
    private ModelSpec _spec;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private double _angle, _lastS;
    private bool _disposed;

    public ModelSource(ID3D11Device device, ContentSource src)
    {
        Id = src.Id;
        _device = device;
        _spec = (src.Model ?? new ModelSpec()).Sanitized();
        var mesh = ModelLoader.Load(src.FilePath ?? throw new InvalidOperationException("3D model without file."));
        Triangles = mesh.TriangleCount;
        var data = new float[mesh.VertexCount * 9];
        for (int i = 0; i < mesh.VertexCount; i++)
        {
            Array.Copy(mesh.Positions, i * 3, data, i * 9, 3);
            Array.Copy(mesh.Normals, i * 3, data, i * 9 + 3, 3);
            Array.Copy(mesh.Colors, i * 3, data, i * 9 + 6, 3);
        }
        _vb = device.CreateBuffer<float>(data, BindFlags.VertexBuffer);
        _ib = device.CreateBuffer<int>(mesh.Indices, BindFlags.IndexBuffer);
        _indexCount = mesh.Indices.Length;
        var vsCode = ShaderCache.Get(Hlsl, "VS", "vs_4_0");
        _vs = device.CreateVertexShader(vsCode);
        _ps = device.CreatePixelShader(ShaderCache.Get(Hlsl, "PS", "ps_4_0"));
        _layout = device.CreateInputLayout(
        [
            new InputElementDescription("POSITION", 0, Format.R32G32B32_Float, 0, 0),
            new InputElementDescription("NORMAL", 0, Format.R32G32B32_Float, 12, 0),
            new InputElementDescription("COLOR", 0, Format.R32G32B32_Float, 24, 0),
        ], vsCode);
        _cb = device.CreateBuffer((uint)Marshal.SizeOf<MParams>(), BindFlags.ConstantBuffer, ResourceUsage.Default, CpuAccessFlags.None, ResourceOptionFlags.None, 0);
        _target = new MipTexture(device, Size, Size);
        _rtv = device.CreateRenderTargetView(_target.Texture, new RenderTargetViewDescription(RenderTargetViewDimension.Texture2D, Format.B8G8R8A8_UNorm, 0));
        _depth = device.CreateTexture2D(new Texture2DDescription(Format.D24_UNorm_S8_UInt, Size, Size, 1, 1, BindFlags.DepthStencil));
        _dsv = device.CreateDepthStencilView(_depth);
        _dss = device.CreateDepthStencilState(DepthStencilDescription.Default);
        _raster = device.CreateRasterizerState(new RasterizerDescription(CullMode.None, FillMode.Solid));
    }

    public Guid Id { get; }
    public int Triangles { get; }
    public ID3D11ShaderResourceView? View => FramesShown > 0 ? _target.View : null;
    public SourceState State => SourceState.Playing;
    public string Status => $"3D model, {Triangles:N0} triangles";
    public int FramesShown { get; private set; }

    public void Apply(ContentSource settings) => _spec = (settings.Model ?? _spec).Sanitized();

    public bool Advance(ID3D11DeviceContext ctx)
    {
        if (_disposed) return false;
        double now = _clock.Elapsed.TotalSeconds;
        double dt = now - _lastS; _lastS = now;
        if (FramesShown > 0 && Math.Abs(_spec.Spin) < 0.01) return false;   // still model: draw once
        _angle = (_angle + dt * _spec.Spin * Math.PI / 180) % (2 * Math.PI);
        var world = Matrix4x4.CreateRotationY((float)_angle) * Matrix4x4.CreateRotationX((float)(_spec.Tilt * Math.PI / 180));
        var view = Matrix4x4.CreateLookAt(new Vector3(0, 0, 3.2f), Vector3.Zero, Vector3.UnitY);
        var proj = Matrix4x4.CreatePerspectiveFieldOfView(0.7f, 1, 0.1f, 20);
        bool tint = WallSettings.TryParseColor(_spec.Tint, out var tc);
        var prm = new MParams
        {
            World = Matrix4x4.Transpose(world),
            ViewProj = Matrix4x4.Transpose(view * proj),
            Tint = new Vector4((float)tc.R, (float)tc.G, (float)tc.B, tint ? 1 : 0),
            Light = new Vector4(-0.5f, 0.75f, 0.8f, (float)_spec.Shine),
        };
        ctx.UpdateSubresource(in prm, _cb);
        ctx.OMSetRenderTargets(_rtv, _dsv);
        ctx.ClearRenderTargetView(_rtv, new Vortice.Mathematics.Color4(0, 0, 0, 0));
        ctx.ClearDepthStencilView(_dsv, DepthStencilClearFlags.Depth, 1, 0);
        ctx.RSSetViewport(0, 0, Size, Size);
        ctx.RSSetState(_raster);
        ctx.OMSetDepthStencilState(_dss);
        ctx.OMSetBlendState(null);
        ctx.IASetPrimitiveTopology(Vortice.Direct3D.PrimitiveTopology.TriangleList);
        ctx.IASetInputLayout(_layout);
        ctx.IASetVertexBuffer(0, _vb, 36);
        ctx.IASetIndexBuffer(_ib, Format.R32_UInt, 0);
        ctx.VSSetShader(_vs);
        ctx.VSSetConstantBuffer(0, _cb);
        ctx.PSSetShader(_ps);
        ctx.PSSetConstantBuffer(0, _cb);
        ctx.DrawIndexed((uint)_indexCount, 0, 0);
        ctx.OMSetRenderTargets((ID3D11RenderTargetView)null!);
        ctx.OMSetDepthStencilState(null);
        ctx.GenerateMips(_target.View);
        FramesShown++;
        return true;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _raster.Dispose(); _dss.Dispose(); _dsv.Dispose(); _depth.Dispose(); _rtv.Dispose(); _target.Dispose();
        _layout.Dispose(); _ps.Dispose(); _vs.Dispose(); _cb.Dispose(); _ib.Dispose(); _vb.Dispose();
    }
}
