using NeversoftMultitool.Core.BinaryIO;

namespace NeversoftMultitool.Core.Formats.Mesh.Psp;

/// <summary>A draw-referenced, embedded native PSP model texture.</summary>
public sealed class PspGeMeshTexture
{
    internal PspGeMeshTexture(uint checksum, int pixelFormat, PspGeMeshTextureMip[] mipLevels)
    {
        if (mipLevels.Length is < 1 or > 8)
            throw new ArgumentException("A PSP GE texture must have one to eight authored levels", nameof(mipLevels));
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

    internal byte[] GetPngBytes() => MipLevels[0].GetPngBytes();
}

/// <summary>A logical GE mip image; inspection validates it without retaining decoded pixels.</summary>
public sealed class PspGeMeshTextureMip
{
    private readonly Lazy<byte[]>? _png;

    internal PspGeMeshTextureMip(int width, int height, byte[]? rgba)
    {
        if (width <= 0 || height <= 0 || rgba != null && rgba.Length != checked(width * height * 4))
            throw new ArgumentException("PSP GE mip dimensions and pixels are inconsistent", nameof(rgba));
        Width = width;
        Height = height;
        Rgba = rgba;
        if (rgba != null)
            _png = new Lazy<byte[]>(() => ImageWriter.WritePngToMemory(width, height, rgba));
    }

    public int Width { get; }
    public int Height { get; }
    public byte[]? Rgba { get; }

    internal byte[] GetPngBytes() => _png?.Value
        ?? throw new InvalidOperationException("This inspected PSP mesh did not retain texture pixels");
}
