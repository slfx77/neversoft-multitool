namespace NeversoftMultitool.Core.Formats.Mesh.Psp;

/// <summary>A draw-referenced, embedded native PSP model texture.</summary>
public sealed class PspGeMeshTexture
{
    internal PspGeMeshTexture(uint checksum, int pixelFormat, PspGeMeshTextureMip[] mipLevels)
    {
        if (mipLevels.Length is < 1 or > 8)
        {
            throw new ArgumentException("A PSP GE texture must have one to eight authored levels", nameof(mipLevels));
        }

        Checksum = checksum;
        PixelFormat = pixelFormat;
        MipLevels = Array.AsReadOnly((PspGeMeshTextureMip[])mipLevels.Clone());
    }

    public uint Checksum { get; }
    public int Width => MipLevels[0].Width;
    public int Height => MipLevels[0].Height;
    public int PixelFormat { get; }
    public int MipCount => MipLevels.Count;
    public byte[]? Rgba => MipLevels[0].Rgba;

    /// <summary>Source-authored levels in GE slot order, including mip zero.</summary>
    public IReadOnlyList<PspGeMeshTextureMip> MipLevels { get; }

    internal byte[] GetPngBytes()
    {
        return MipLevels[0].GetPngBytes();
    }
}
