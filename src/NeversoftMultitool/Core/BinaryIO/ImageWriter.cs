using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Images;

namespace NeversoftMultitool.Core.BinaryIO;

/// <summary>Preserves Neversoft pixel-buffer conventions while delegating PNG encoding and publication to Shared.</summary>
public static class ImageWriter
{
    /// <summary>Publishes borrowed RGBA8 pixels through Shared's PNG encoder and staged output.</summary>
    /// <param name="outputPath">The destination; missing parents are created after pixel validation.</param>
    /// <param name="width">Positive pixel width.</param>
    /// <param name="height">Positive pixel height.</param>
    /// <param name="rgbaPixels">Stable straight-alpha pixels retained unchanged through this call; unused trailing bytes are accepted.</param>
    /// <exception cref="ArgumentException">The pixel buffer, dimensions or destination are invalid.</exception>
    /// <exception cref="OverflowException">The required pixel prefix exceeds Int32 arithmetic.</exception>
    /// <exception cref="IOException">Encoding or publication fails; an earlier destination remains intact.</exception>
    /// <remarks>
    ///     Keeps the synchronous public API and original row/pixel order, including RGB under zero alpha.
    ///     Shared borrows the requested prefix without another full pixel surface. Encoder workspace remains;
    ///     the admitted image finishes before return and this wrapper does not expose cancellation.
    /// </remarks>
    public static void WritePng(string outputPath, int width, int height, byte[] rgbaPixels)
    {
        ArgumentNullException.ThrowIfNull(rgbaPixels);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        var image = new DecodedImage(width, height, rgbaPixels.AsMemory(0, checked(width * height * 4)));
        PngExporter.SavePngAsync(image, outputPath).GetAwaiter().GetResult();
    }

    /// <summary>Encodes borrowed row-major, straight-alpha RGBA8 pixels through Shared's PNG exporter.</summary>
    /// <param name="width">The positive image width.</param>
    /// <param name="height">The positive image height.</param>
    /// <param name="rgbaPixels">
    ///     At least width times height times four bytes, retained unchanged and stable until this call returns.
    ///     Trailing bytes are ignored; RGB values under zero alpha are preserved.
    /// </param>
    /// <returns>A complete caller-owned PNG byte array independent of the input buffer.</returns>
    /// <exception cref="ArgumentNullException">The pixel array is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A dimension is nonpositive or the required pixel prefix is missing.</exception>
    /// <exception cref="OverflowException">The required RGBA byte count exceeds Int32 arithmetic.</exception>
    /// <remarks>
    ///     Shared borrows the requested prefix without another full pixel surface. The caller's pixels,
    ///     the complete encoded stream buffer and independent returned PNG can overlap in memory.
    ///     Bounded row/IDAT buffers and external compression workspace remain additional costs.
    ///     This synchronous API does not provide cancellation.
    /// </remarks>
    public static byte[] WritePngToMemory(int width, int height, byte[] rgbaPixels)
    {
        return PngExporter.WritePngToMemory(width, height, rgbaPixels);
    }

    /// <summary>Publishes borrowed opaque RGB24 pixels through Shared's PNG encoder and staged output.</summary>
    /// <param name="outputPath">The destination; missing parents are created after pixel validation.</param>
    /// <param name="width">Positive pixel width.</param>
    /// <param name="height">Positive pixel height.</param>
    /// <param name="rgbPixels">Stable row-major RGB pixels retained unchanged until return; unused trailing bytes are accepted.</param>
    /// <exception cref="ArgumentException">The pixel buffer, dimensions or destination are invalid.</exception>
    /// <exception cref="OverflowException">The required pixel prefix exceeds Int32 arithmetic.</exception>
    /// <exception cref="IOException">Encoding or publication fails; an earlier destination remains intact.</exception>
    /// <remarks>Shared borrows RGB24 without converting to RGBA; compressed encoder workspace remains allocated.</remarks>
    public static void WritePngRgb(string outputPath, int width, int height, byte[] rgbPixels)
    {
        PngExporter.WritePngRgb(outputPath, width, height, rgbPixels);
    }
}
