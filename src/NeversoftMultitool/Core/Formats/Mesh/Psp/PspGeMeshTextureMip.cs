using NeversoftMultitool.Core.BinaryIO;

namespace NeversoftMultitool.Core.Formats.Mesh.Psp;

/// <summary>A logical GE mip image; inspection validates it without retaining decoded pixels.</summary>
public sealed class PspGeMeshTextureMip
{
    private readonly Lazy<byte[]>? _png;

    internal PspGeMeshTextureMip(int width, int height, byte[]? rgba)
    {
        if (width <= 0 || height <= 0 || (rgba != null && rgba.Length != checked(width * height * 4)))
        {
            throw new ArgumentException("PSP GE mip dimensions and pixels are inconsistent", nameof(rgba));
        }

        Width = width;
        Height = height;
        Rgba = rgba;
        if (rgba != null)
        {
            _png = new Lazy<byte[]>(() => ImageWriter.WritePngToMemory(width, height, rgba));
        }
    }

    public int Width { get; }
    public int Height { get; }
    public byte[]? Rgba { get; }

    internal byte[] GetPngBytes()
    {
        return _png?.Value
               ?? throw new InvalidOperationException("This inspected PSP mesh did not retain texture pixels");
    }
}
