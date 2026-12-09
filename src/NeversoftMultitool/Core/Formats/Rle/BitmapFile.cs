using System.Runtime.InteropServices;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Audio;
using NeversoftMultitool.Core.Formats.Texture.N64;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Images;

namespace NeversoftMultitool.Core.Formats.Rle;

/// <summary>
///     Unified entry point for the bitmap converter. Neversoft formats
///     (.rle/.bmr/.zlb) route through <see cref="RleImage" />; N64 fullscreen
///     image records route through <see cref="N64TexFile" />; standard bitmaps
///     (.bmp/.tga/.tif/.png/.jpg/.gif, as shipped on THPS/Spider-Man discs)
///     decode via the extension-specific Shared raster boundary with alpha preserved.
/// </summary>
public static class BitmapFile
{
    public static bool IsSupportedExtension(string path)
    {
        return IsNeversoftExtension(path) || IsStandardExtension(path) || IsN64ImageExtension(path);
    }

    public static bool IsNeversoftExtension(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return path.EndsWith(".rle", StringComparison.OrdinalIgnoreCase)
               || path.EndsWith(".bmr", StringComparison.OrdinalIgnoreCase)
               || path.EndsWith(".zlb", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsStandardExtension(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return path.EndsWith(".bmp", StringComparison.OrdinalIgnoreCase)
               || path.EndsWith(".tga", StringComparison.OrdinalIgnoreCase)
               || path.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
               || path.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase)
               || path.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase)
               || path.EndsWith(".gif", StringComparison.OrdinalIgnoreCase)
               || IsTiffExtension(path);
    }

    /// <summary>Identifies ordinary web-image routes whose existing decoders can borrow one retained input.</summary>
    /// <param name="path">The original source name, including its decoder-selecting extension.</param>
    /// <returns>True only for PNG, JPEG and GIF; BMP repair, TGA and authored TIFF levels retain their original paths.</returns>
    internal static bool IsStreamedStandardExtension(string path) =>
        path.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".gif", StringComparison.OrdinalIgnoreCase);

    /// <summary>Decodes the existing PNG, JPEG or GIF route from stable borrowed bytes without an encoded array.</summary>
    /// <param name="input">Readable seekable input positioned at its first byte; ownership remains with the caller.</param>
    /// <param name="name">The original name selecting the exact existing decoder.</param>
    /// <param name="cancellationToken">Cancels source reads, pixel copies and result publication.</param>
    /// <returns>The same first-image RGBA result or codec-error formatter as the byte-array route.</returns>
    /// <exception cref="NotSupportedException">The name does not select PNG, JPEG or GIF.</exception>
    /// <exception cref="OperationCanceledException">The request is canceled.</exception>
    /// <exception cref="IOException">The retained input fails; this is not normalized into a codec result.</exception>
    /// <remarks>
    /// PNG and JPEG retain complete-image validation and metadata; GIF retains first-frame-only decoding.
    /// The existing audio-named observer is reused only to distinguish input failures from codec errors. It owns
    /// no source or lease and closes no borrowed cursor; generic helper extraction is not claimed by this adapter.
    /// </remarks>
    internal static RleConversionResult ConvertStandard(Stream input, string name,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (!IsStreamedStandardExtension(name))
        {
            throw new NotSupportedException("Borrowed bitmap decoding supports only PNG, JPEG and GIF inputs.");
        }
        cancellationToken.ThrowIfCancellationRequested();
        using var observed = new AudioSourceReadStream(input, allowSeek: true);
        try
        {
            string format;
            if (name.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
            {
                format = "PNG";
            }
            else if (name.EndsWith(".gif", StringComparison.OrdinalIgnoreCase))
            {
                format = "GIF";
            }
            else
            {
                format = "JPEG";
            }
            var image = DecodeStandardImage(observed, format, cancellationToken);
            observed.ThrowIfSourceFailed();
            cancellationToken.ThrowIfCancellationRequested();
            var pixels = MemoryMarshal.TryGetArray(image.Pixels, out var buffer)
                         && buffer.Offset == 0 && buffer.Array is { } owned && buffer.Count == owned.Length
                ? owned
                : image.Pixels.ToArray();
            return new RleConversionResult
            {
                Width = image.Width,
                Height = image.Height,
                RgbaPixels = pixels
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error)
        {
            try
            {
                observed.ThrowIfSourceFailed();
            }
            catch (Exception inputFailure)
            {
                if (!ReferenceEquals(inputFailure, error))
                {
                    inputFailure.Data["BitmapFile.DecodeFailure"] = error;
                }
                throw;
            }
            cancellationToken.ThrowIfCancellationRequested();
            return new RleConversionResult
            {
                ErrorMessage = $"Failed to decode {Path.GetExtension(name)}: {error.Message}"
            };
        }
    }

    /// <summary>
    ///     Authoring TIFFs shipped on disc (PG Wii 2,099, THAW GC 3,257,
    ///     THAW PC 3,175). Most are mip chains — see <see cref="TiffMipChain" />.
    /// </summary>
    public static bool IsTiffExtension(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return path.EndsWith(".tif", StringComparison.OrdinalIgnoreCase)
               || path.EndsWith(".tiff", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsN64ImageExtension(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return path.EndsWith(".img.n64", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    ///     Standard bitmaps carry their dimensions in the header, so width
    ///     auto-detection/override only applies to the Neversoft formats.
    /// </summary>
    public static bool HasSelfDescribedDimensions(string path)
    {
        return IsStandardExtension(path) || IsN64ImageExtension(path);
    }

    public static int DetectWidth(string filePath)
    {
        return IsN64ImageExtension(filePath) || IsStandardExtension(filePath)
            ? DetectWidth(File.ReadAllBytes(filePath), filePath)
            : RleImage.DetectWidth(filePath);
    }

    public static int DetectWidth(byte[] data, string extensionOrName)
    {
        if (IsN64ImageExtension(extensionOrName))
        {
            return TryDecodeN64Image(data)?.Width ?? 0;
        }

        return IsStandardExtension(extensionOrName)
            ? DetectStandardWidth(data, extensionOrName)
            : RleImage.DetectWidth(data, extensionOrName);
    }

    /// <summary>
    ///     Convert any supported bitmap to pixel data. <paramref name="width" />
    ///     is ignored for self-described formats.
    /// </summary>
    public static RleConversionResult Convert(byte[] data, string extensionOrName, int? width = null)
    {
        if (IsN64ImageExtension(extensionOrName))
        {
            return ConvertN64Image(data);
        }

        return IsStandardExtension(extensionOrName)
            ? ConvertStandard(data, extensionOrName)
            : RleImage.Convert(data, extensionOrName, width);
    }

    /// <summary>Write a conversion result as PNG, preserving alpha when present.</summary>
    public static void SavePng(RleConversionResult result, string outputPath)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (result.RgbaPixels is { Length: > 0 })
        {
            ImageWriter.WritePng(outputPath, result.Width, result.Height, result.RgbaPixels);
        }
        else
        {
            ImageWriter.WritePngRgb(outputPath, result.Width, result.Height, result.RgbPixels);
        }
    }

    /// <summary>
    ///     Writes the top image, then one <c>_mipN.png</c> companion per lower
    ///     stored level — the same convention the N64 texture exporter uses.
    ///     Only mip-chain TIFFs have lower levels; everything else writes one
    ///     file and reports 1. A lower level that fails to decode is skipped
    ///     rather than losing the top image, and is visible as a returned count
    ///     below <see cref="GetStandardLevelCount" />.
    /// </summary>
    public static int SavePngWithMipLevels(
        RleConversionResult result, byte[] data, string name, string outputPath)
        => SavePngWithMipLevels(result, data, name, outputPath, CancellationToken.None);

    /// <summary>Writes the existing top image and mip outputs with cancellation between each synchronous codec step.</summary>
    /// <param name="result">The successfully decoded top image.</param>
    /// <param name="data">The original encoded input used to decode stored TIFF levels.</param>
    /// <param name="name">The original source name selecting the existing decoder.</param>
    /// <param name="outputPath">The planned output filename for the top PNG.</param>
    /// <param name="cancellationToken">Cancels before and after each decode or PNG write; complete earlier outputs remain.</param>
    /// <returns>The count of complete outputs, excluding damaged lower levels skipped by the existing policy.</returns>
    public static int SavePngWithMipLevels(
        RleConversionResult result, byte[] data, string name, string outputPath,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        SavePng(result, outputPath);
        cancellationToken.ThrowIfCancellationRequested();

        var levels = IsStandardExtension(name) ? GetStandardLevelCount(data, name) : 1;
        cancellationToken.ThrowIfCancellationRequested();
        if (levels <= 1)
        {
            return 1;
        }

        var directory = Path.GetDirectoryName(outputPath) ?? string.Empty;
        var stem = Path.GetFileNameWithoutExtension(outputPath);
        var written = 1;
        for (var level = 1; level < levels; level++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var image = DecodeStandardLevel(data, name, level);
                cancellationToken.ThrowIfCancellationRequested();
                var rgba = image.Pixels.ToArray();
                cancellationToken.ThrowIfCancellationRequested();
                ImageWriter.WritePng(
                    Path.Combine(directory, $"{stem}_mip{level}.png"),
                    image.Width, image.Height, rgba);
                written++;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                // A damaged lower level must not cost the caller the top image.
                System.Diagnostics.Debug.WriteLine($"Skipping mip level {level} for {name}: {ex.Message}");
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        return written;
    }

    private static RleConversionResult ConvertStandard(byte[] data, string name)
    {
        try
        {
            return DecodeStandardToResult(data, name);
        }
        catch (Exception ex)
        {
            var repaired = TryRepairShortBmpPalette(data);
            if (repaired != null)
            {
                try
                {
                    return DecodeStandardToResult(repaired, name);
                }
                catch
                {
                    // Fall through to the original error.
                }
            }

            return new RleConversionResult
            {
                ErrorMessage = $"Failed to decode {Path.GetExtension(name)}: {ex.Message}"
            };
        }
    }

    private static RleConversionResult ConvertN64Image(byte[] data)
    {
        var texture = TryDecodeN64Image(data);
        return texture == null
            ? new RleConversionResult { ErrorMessage = "Failed to decode N64 image record" }
            : new RleConversionResult
            {
                Width = texture.Width,
                Height = texture.Height,
                RgbaPixels = texture.Rgba
            };
    }

    private static N64TexFile.N64Texture? TryDecodeN64Image(byte[] data)
    {
        try
        {
            return N64TexFile.IsImageRecord(data)
                ? N64TexFile.DecodeImageRecord(data)
                : null;
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    private static RleConversionResult DecodeStandardToResult(byte[] data, string name)
    {
        var image = DecodeStandard(data, name);
        return new RleConversionResult
        {
            Width = image.Width,
            Height = image.Height,
            RgbaPixels = image.Pixels.ToArray()
        };
    }

    /// <summary>
    ///     Some shipped paletted BMPs (e.g. THPS2 DC LOADBAR.BMP, biClrUsed=255)
    ///     were rejected by the previous BMP decoder despite being spec-legal.
    ///     Pad the palette to the full 2^bpp entries and clear biClrUsed, then
    ///     let the caller retry.
    /// </summary>
    private static byte[]? TryRepairShortBmpPalette(byte[] data)
    {
        if (data.Length < 54 || data[0] != 'B' || data[1] != 'M')
        {
            return null;
        }

        var headerSize = BitConverter.ToInt32(data, 14);
        if (headerSize != 40)
        {
            return null;
        }

        var bpp = BitConverter.ToInt16(data, 28);
        if (bpp is not (1 or 4 or 8))
        {
            return null;
        }

        var fullEntries = 1 << bpp;
        var clrUsed = BitConverter.ToInt32(data, 46);
        if (clrUsed <= 0 || clrUsed >= fullEntries)
        {
            return null;
        }

        var pixelOffset = BitConverter.ToInt32(data, 10);
        if (pixelOffset != 14 + headerSize + clrUsed * 4)
        {
            return null;
        }

        if (pixelOffset > data.Length)
        {
            return null;
        }

        var pad = (fullEntries - clrUsed) * 4;
        var repaired = new byte[data.Length + pad];
        Array.Copy(data, 0, repaired, 0, pixelOffset);
        Array.Copy(data, pixelOffset, repaired, pixelOffset + pad, data.Length - pixelOffset);
        BitConverter.TryWriteBytes(repaired.AsSpan(2), repaired.Length);
        BitConverter.TryWriteBytes(repaired.AsSpan(10), pixelOffset + pad);
        BitConverter.TryWriteBytes(repaired.AsSpan(46), 0);
        return repaired;
    }

    private static DecodedImage DecodeStandard(byte[] data, string name)
    {
        using var stream = new MemoryStream(data, false);
        return DecodeStandardImage(stream, StandardFormat(name));
    }

    private static DecodedImage DecodeStandardImage(Stream stream, string format,
        CancellationToken cancellationToken = default)
    {
        // A TIFF mip chain has differently sized pages. GIF and TIFF retain their
        // first-image policy; PNG validates all authored frames before returning its root.
        var image = ImageFrameDecoder.DecodeFirstFrame(stream, format,
            validateCompleteImage: format is not ("GIF" or "TIFF"), skipMetadata: false, cancellationToken);
        if (format != "GIF")
        {
            return image;
        }

        // The original GIF decoder leaves skipped transparent samples at zero RGBA.
        // Native palette storage may retain RGB there; preserve the bitmap contract.
        var pixels = MemoryMarshal.TryGetArray(image.Pixels, out var buffer)
                     && buffer.Offset == 0 && buffer.Array is { } owned && buffer.Count == owned.Length
            ? owned
            : image.Pixels.ToArray();
        for (var offset = 0; offset < pixels.Length; offset += 4)
        {
            if ((offset & 0xFFFF) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            if (pixels[offset + 3] == 0)
            {
                pixels.AsSpan(offset, 3).Clear();
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
        return new DecodedImage(image.Width, image.Height, pixels);
    }

    // TGA has no magic bytes. Decode with the caller's extension, never a
    // format silently selected from the encoded contents.
    internal static string StandardFormat(string name) =>
        IsTiffExtension(name) ? "TIFF"
        : name.EndsWith(".tga", StringComparison.OrdinalIgnoreCase) ? "TGA"
        : name.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? "PNG"
        : name.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase)
          || name.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase) ? "JPEG"
        : name.EndsWith(".gif", StringComparison.OrdinalIgnoreCase) ? "GIF"
        : "BMP";

    /// <summary>
    ///     Decodes one page of a standard bitmap. Level 0 is the image itself;
    ///     higher levels exist only for mip-chain TIFFs.
    /// </summary>
    /// <returns>Independently owned RGBA8 pixels; no disposable decoder or native image escapes.</returns>
    public static DecodedImage DecodeStandardLevel(byte[] data, string name, int level)
    {
        if (level == 0)
        {
            return DecodeStandard(data, name);
        }

        if (!IsTiffExtension(name))
        {
            throw new ArgumentOutOfRangeException(nameof(level), "Only TIFF carries additional levels");
        }

        return DecodeStandard(TiffMipChain.ExtractLevel(data, level), name);
    }

    /// <summary>
    ///     Number of stored image levels: 1 for everything except a multi-page
    ///     TIFF, which reports its whole mip chain.
    /// </summary>
    public static int GetStandardLevelCount(byte[] data, string name)
    {
        if (!IsTiffExtension(name))
        {
            return 1;
        }

        return Math.Max(1, TiffMipChain.GetLevelCount(data));
    }

    private static int DetectStandardWidth(byte[] data, string name)
    {
        // Header-only identify — the folder scan calls this once per file, so
        // a full pixel decode here would stall large directories.
        try
        {
            using var stream = new MemoryStream(data, false);
            var header = ImageFrameDecoder.IdentifyHeader(stream);
            return header.Format == StandardFormat(name) ? header.Width : 0;
        }
        catch
        {
            return 0;
        }
    }
}
