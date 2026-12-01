using Vortice.Direct3D11;
using Vortice.DXGI;

namespace BubbyBeam.App.Rendering;

/// <summary>
/// One reusable vertex + index buffer pair (CPU-writable, "discard" on every write). Replaces creating and destroying
/// two GPU buffers for every quad on every frame, which churned driver memory 60 times a second.
/// </summary>
internal sealed class DynamicGeometry(ID3D11Device device) : IDisposable
{
    private ID3D11Buffer? _vb, _ib;
    private int _vbCap, _ibCap;

    /// <summary>Uploads the vertices and indices and binds them to the input assembler.</summary>
    public unsafe void Bind<T>(ID3D11DeviceContext ctx, ReadOnlySpan<T> vertices, ReadOnlySpan<int> indices) where T : unmanaged
    {
        int vBytes = vertices.Length * sizeof(T), iBytes = indices.Length * sizeof(int);
        Ensure(ref _vb, ref _vbCap, vBytes, BindFlags.VertexBuffer);
        Ensure(ref _ib, ref _ibCap, iBytes, BindFlags.IndexBuffer);
        Write(ctx, _vb!, vertices, vBytes);
        Write(ctx, _ib!, indices, iBytes);
        ctx.IASetVertexBuffer(0, _vb!, (uint)sizeof(T));
        ctx.IASetIndexBuffer(_ib!, Format.R32_UInt, 0);
    }

    private void Ensure(ref ID3D11Buffer? buf, ref int cap, int bytes, BindFlags bind)
    {
        if (buf != null && cap >= bytes) return;
        buf?.Dispose();
        cap = Math.Max(Math.Max(bytes, cap * 2), 1024);
        buf = device.CreateBuffer(new BufferDescription((uint)cap, bind, ResourceUsage.Dynamic, CpuAccessFlags.Write));
    }

    private static unsafe void Write<T>(ID3D11DeviceContext ctx, ID3D11Buffer buf, ReadOnlySpan<T> data, int bytes) where T : unmanaged
    {
        var m = ctx.Map(buf, 0, MapMode.WriteDiscard, Vortice.Direct3D11.MapFlags.None);
        fixed (T* p = data) Buffer.MemoryCopy(p, (void*)m.DataPointer, bytes, bytes);
        ctx.Unmap(buf, 0);
    }

    public void Dispose() { _vb?.Dispose(); _ib?.Dispose(); _vb = _ib = null; }
}
