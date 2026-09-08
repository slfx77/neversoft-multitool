namespace NeversoftMultitool.Core.Formats.Mesh.Psp;

public sealed class PspLevelTexture
{
    internal PspLevelTexture(
        uint checksum,
        int pixelFormat,
        PspGeMeshTextureMip[] mipLevels)
    {
        if (mipLevels.Length is < 1 or > 4)
        {
            throw new ArgumentException("A PSP level texture must have one to four authored levels", nameof(mipLevels));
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

    /// <summary>Source-authored GE slot order, including the unchanged portable base image.</summary>
    public IReadOnlyList<PspGeMeshTextureMip> MipLevels { get; }

    internal byte[] GetPngBytes()
    {
        return MipLevels[0].GetPngBytes();
    }
}
