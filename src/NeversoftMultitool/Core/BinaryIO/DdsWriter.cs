using NeversoftMultitool.Core.Formats.Texture;
using NeversoftMultitool.Core.Formats.Texture.Pvr;
using Slfx77.Multitool.Media.Images;

namespace NeversoftMultitool.Core.BinaryIO;

/// <summary>
///     Writes 16-bit pixel data to DDS (DirectDraw Surface) files.
/// </summary>
public static class DdsWriter
{
    /// <summary>Validates and writes one packed sixteen-bit DDS surface through the shared serializer.</summary>
    /// <param name="outputPath">The direct destination, created only after the existing complete-surface validation.</param>
    /// <param name="width">The original positive surface width.</param>
    /// <param name="height">The original positive surface height.</param>
    /// <param name="format">The exact application mask profile, including its established unknown-value fallback.</param>
    /// <param name="pixelData">The borrowed original packed words, left unchanged.</param>
    /// <exception cref="ArgumentException">The path or original complete-surface pixel count is invalid.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Dimensions are nonpositive or exceed the existing byte-payload limit.</exception>
    /// <exception cref="ArgumentNullException">The original pixel array is null.</exception>
    /// <exception cref="IOException">Direct directory/file creation, writing or retirement fails.</exception>
    /// <remarks>Direct overwrite/partial-output policy is unchanged; bounded shared writes do not own publication.</remarks>
    public static void WriteDds(string outputPath, int width, int height, ColorFormat format, ushort[] pixelData)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        ArgumentNullException.ThrowIfNull(pixelData);

        var expectedPixelCount = (long)width * height;
        if (expectedPixelCount > Array.MaxLength / (long)sizeof(ushort))
        {
            throw new ArgumentOutOfRangeException(
                nameof(width),
                $"16-bit DDS dimensions {width}x{height} exceed the runtime byte-array limit.");
        }

        if (pixelData.Length != expectedPixelCount)
        {
            throw new ArgumentException(
                $"DDS dimensions {width}x{height} require exactly {expectedPixelCount} pixels; " +
                $"found {pixelData.Length}.",
                nameof(pixelData));
        }

        var directory = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        using var stream = File.Create(outputPath);
        DdsExporter.WritePacked16Header(stream, width, height, GetSharedFormat(format));
        WritePixelData(stream, pixelData);
    }

    /// <summary>Writes the original PowerVR mip sequence through the shared fixed-header and packed-word primitives.</summary>
    /// <param name="outputPath">The direct destination, created at the existing pre-header boundary.</param>
    /// <param name="format">The original application mask profile, retaining unknown-value fallback.</param>
    /// <param name="mipChain">The borrowed original levels, emitted largest to smallest without copying their arrays.</param>
    /// <exception cref="IOException">Direct directory/file creation, writing or retirement fails.</exception>
    /// <remarks>This compatibility route retains its original unchecked dimensions/pitch and absence of chain
    /// validation. Counts at most one retain the zero mip-count field and ordinary texture caps. Malformed/null
    /// chain inputs fail at the existing adapter boundary; a failed write leaves the direct partial file.</remarks>
    public static void WriteDds(string outputPath, ColorFormat format, PvrMipChain mipChain)
    {
        var directory = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        using var stream = File.Create(outputPath);
        DdsExporter.WritePacked16Header(stream, mipChain.Width, mipChain.Height,
            GetSharedFormat(format), mipChain.MipCount);

        foreach (var level in mipChain.Levels)
        {
            WritePixelData(stream, level);
        }
    }

    /// <summary>Delegates exact packed-word output while retaining the mip adapter's null-array failure boundary.</summary>
    /// <param name="output">The direct caller-owned DDS file, disposed by the surrounding adapter.</param>
    /// <param name="pixelData">The original borrowed surface/mip array; no complete byte copy is created.</param>
    /// <remarks>Length is read before shared admission, preserving the existing null-level failure after the header.</remarks>
    private static void WritePixelData(Stream output, ushort[] pixelData)
        => DdsExporter.WritePacked16Pixels(output, pixelData.AsSpan(0, pixelData.Length));

    /// <summary>Maps application formats to exact shared masks, retaining the established unknown-format fallback.</summary>
    /// <param name="format">The original application color interpretation.</param>
    /// <returns>The exact ARGB1555, RGB565 or ARGB4444 profile; unknown values retain ARGB1555.</returns>
    private static DdsPacked16Format GetSharedFormat(ColorFormat format)
        => format switch
        {
            ColorFormat.Argb1555 => DdsPacked16Format.Argb1555,
            ColorFormat.Rgb565 => DdsPacked16Format.Rgb565,
            ColorFormat.Argb4444 => DdsPacked16Format.Argb4444,
            _ => DdsPacked16Format.Argb1555
        };
}
