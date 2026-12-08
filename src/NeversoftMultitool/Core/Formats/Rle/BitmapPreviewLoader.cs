// SPDX-License-Identifier: 0BSD

using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Images;

namespace NeversoftMultitool.Core.Formats.Rle;

/// <summary>
///     Decodes one bitmap for a preview: the picture the Bitmaps view and Files both show. The code was the worker
///     part of the Bitmaps view's preview and its width probe; both views now call it, so a file looks the same in
///     either.
/// </summary>
/// <remarks>
///     Synchronous and safe on any thread. The caller keeps the source readable (its lease) until the call returns,
///     and runs one call at a time per source. Nothing is cached and nothing is written.
/// </remarks>
internal static class BitmapPreviewLoader
{
    /// <summary>One decoded preview.</summary>
    /// <param name="Result">The decoder's result with its dimensions, or its error text when it failed.</param>
    /// <param name="Image">The picture as RGBA, or null when decoding failed.</param>
    /// <param name="Frames">The frames of a GIF, when the file has any beyond what the limits admit; else null.</param>
    /// <param name="Diagnostic">Why further GIF frames were not found, or null.</param>
    internal readonly record struct Preview(RleConversionResult Result, DecodedImage? Image,
        ImageFrameInspection? Frames, string? Diagnostic);

    /// <summary>Decodes the top image of a bitmap, or the first frame of a GIF with its frame census.</summary>
    /// <param name="source">The file's bytes.</param>
    /// <param name="fileName">The file's name, which selects the decoder.</param>
    /// <param name="width">The width for formats that do not record one; self-described formats ignore it.</param>
    /// <param name="token">Stops the read and the decode.</param>
    /// <returns>The preview; a decoder error is in <see cref="Preview.Result" />, not thrown.</returns>
    /// <exception cref="ArgumentNullException">The source or the name is null.</exception>
    /// <exception cref="OperationCanceledException">The token was canceled.</exception>
    internal static Preview Decode(AssetSource source, string fileName, int? width, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(fileName);
        RleConversionResult result;
        ImageFrameInspection? frames = null;
        string? diagnostic = null;
        if (fileName.EndsWith(".gif", StringComparison.OrdinalIgnoreCase))
        {
            (result, frames, diagnostic) = BitmapGifPreview.ReadFirst(source, BitmapGifPreview.DefaultPolicy, token);
        }
        else
        {
            result = BitmapConversion.Decode(source, fileName, width, token);
        }

        token.ThrowIfCancellationRequested();
        var image = result.Success ? Normalize(result, token) : null;
        token.ThrowIfCancellationRequested();
        return new Preview(result, image, frames, diagnostic);
    }

    /// <summary>Normalizes decoded preview pixels on the worker without applying gallery size limits.</summary>
    /// <param name="result">The unchanged decoder result, whose pixels must exactly match its positive dimensions.</param>
    /// <param name="token">Cancellation observed during RGB expansion; the caller checks it again before publication.</param>
    /// <returns>A borrowed RGBA view or one newly allocated opaque RGBA expansion of RGB pixels.</returns>
    /// <exception cref="ArgumentNullException">The result is null.</exception>
    /// <exception cref="ArgumentException">The dimensions are invalid or the pixels do not exactly describe one image.</exception>
    /// <exception cref="OperationCanceledException">RGB expansion is canceled before completion.</exception>
    internal static DecodedImage Normalize(RleConversionResult result, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (result.RgbaPixels is { Length: > 0 } rgba)
        {
            return new DecodedImage(result.Width, result.Height, rgba);
        }

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(result.Width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(result.Height);
        var length = result.RgbPixels.Length;
        if ((long)result.Width * result.Height * 3 != length)
        {
            throw new ArgumentException("Pixel data does not match the image dimensions.", nameof(result));
        }

        return new DecodedImage(result.Width, result.Height, PixelBuffers.OpaqueRgba(result.RgbPixels, token));
    }

    /// <summary>Keeps malformed or unavailable bitmap entries visible for explicit conversion failure reporting.</summary>
    /// <param name="source">Original source whose lifetime is retained by the caller.</param>
    /// <param name="token">Cancels the probe before and after synchronous legacy decoding.</param>
    /// <returns>The detected width, or zero if the source cannot be inspected.</returns>
    /// <exception cref="ArgumentNullException">The source is null.</exception>
    /// <exception cref="OperationCanceledException">The token was canceled.</exception>
    internal static int DetectWidth(AssetSource source, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(source);
        token.ThrowIfCancellationRequested();
        int width;
        try
        {
            width = source.FileSystemPath is { } path && BitmapFile.IsNeversoftExtension(path)
                && !path.EndsWith(".zlb", StringComparison.OrdinalIgnoreCase)
                ? BitmapFile.DetectWidth(path)
                : BitmapFile.DetectWidth(BitmapConversion.ReadBytes(source, token), source.EntryName);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
                                           InvalidDataException or NotSupportedException or ArgumentException)
        {
            width = 0;
        }

        token.ThrowIfCancellationRequested();
        return width;
    }
}
