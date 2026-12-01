using Vortice.Direct3D11;
using Vortice.DXGI;

namespace BubbyBeam.App.Rendering;

/// <summary>
/// A texture with a full mip chain, rebuilt on the GPU after every update. Content is usually shown much smaller than
/// its source (a 1300 px browser window in a 300 px frame): without mip levels the GPU skips pixels and text turns into
/// sparkly, "pixelated" noise. With mips + trilinear/anisotropic filtering it is smooth and sharp.
/// </summary>
internal sealed class MipTexture : IDisposable
{
    public ID3D11Texture2D Texture { get; }
    public ID3D11ShaderResourceView View { get; }
    public int Width { get; }
    public int Height { get; }
    public int Levels { get; }

    public MipTexture(ID3D11Device device, int width, int height, Format format = Format.B8G8R8A8_UNorm)
    {
        Width = Math.Max(1, width); Height = Math.Max(1, height);
        Levels = LevelCount(Width, Height);
        Texture = device.CreateTexture2D(new Texture2DDescription(format, (uint)Width, (uint)Height, 1, (uint)Levels,
            BindFlags.ShaderResource | BindFlags.RenderTarget, ResourceUsage.Default, CpuAccessFlags.None, 1, 0, ResourceOptionFlags.GenerateMips));
        View = device.CreateShaderResourceView(Texture);
    }

    public static int LevelCount(int w, int h) => 1 + (int)Math.Floor(Math.Log2(Math.Max(1, Math.Max(w, h))));

    /// <summary>Bytes on the GPU including the mip chain (≈ 4/3 of the top level).</summary>
    public long Bytes => (long)Width * Height * 4 * 4 / 3;

    /// <summary>Copies the top-left region of another texture into level 0 and rebuilds the smaller levels.</summary>
    public void CopyFrom(ID3D11DeviceContext ctx, ID3D11Texture2D src, int w, int h)
    {
        ctx.CopySubresourceRegion(Texture, 0, 0, 0, 0, src, 0, new Vortice.Mathematics.Box(0, 0, 0, Math.Min(w, Width), Math.Min(h, Height), 1));
        ctx.GenerateMips(View);
    }

    /// <summary>Uploads BGRA pixels into level 0 and rebuilds the smaller levels.</summary>
    public unsafe void Upload(ID3D11DeviceContext ctx, byte[] pixels, int bytesPerPixel = 4)
    {
        fixed (byte* p = pixels) ctx.UpdateSubresource(Texture, 0, null, (IntPtr)p, (uint)(Width * bytesPerPixel), 0);
        ctx.GenerateMips(View);
    }

    public void Dispose() { View.Dispose(); Texture.Dispose(); }
}
