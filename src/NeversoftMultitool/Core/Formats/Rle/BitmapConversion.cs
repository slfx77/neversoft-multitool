using Slfx77.Multitool.Media.IO;

namespace NeversoftMultitool.Core.Formats.Rle;

/// <summary>Runs the common GUI and CLI bitmap conversion against an already captured original input.</summary>
/// <remarks>Callers retain source and nested-archive ownership through completion. Existing codecs decode whole inputs synchronously.</remarks>
internal static class BitmapConversion
{
    /// <summary>Reads and decodes once, then writes the planned PNG and stored TIFF mip levels.</summary>
    /// <param name="source">The exact original input, independently retained by the caller.</param>
    /// <param name="width">Optional RLE/BMR width; self-described formats ignore this value.</param>
    /// <param name="outputPath">An output allocated by the caller's complete bitmap batch plan.</param>
    /// <param name="cancellationToken">Cancels reads and checks between synchronous decode and output steps.</param>
    /// <returns>The decoded result and number of image levels written; in-place PNG inputs count as one unchanged level.</returns>
    internal static BitmapConversionResult Execute(AssetSource source, int? width, string outputPath,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        var data = ReadBytes(source, cancellationToken);
        var decoded = BitmapFile.Convert(data, source.EntryName, width);
        cancellationToken.ThrowIfCancellationRequested();
        if (!decoded.Success)
        {
            return new BitmapConversionResult(decoded, 0);
        }
        if (BitmapOutputPathPlanner.IsInPlaceFileSystemOutput(source, outputPath))
        {
            return new BitmapConversionResult(decoded, 1);
        }
        var directory = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }
        cancellationToken.ThrowIfCancellationRequested();
        var levelsWritten = BitmapFile.SavePngWithMipLevels(decoded, data, source.EntryName, outputPath,
            cancellationToken);
        return new BitmapConversionResult(decoded, levelsWritten);
    }

    /// <summary>Reads the original cursor with cancellation between bounded reads before invoking legacy bitmap codecs.</summary>
    /// <param name="source">Original input whose owner outlives this call.</param>
    /// <param name="cancellationToken">Cancels opening and reading.</param>
    /// <returns>The owned complete encoded payload.</returns>
    /// <remarks>Compatibility and compressed archive cursor implementations may materialize bytes before this reader.</remarks>
    internal static byte[] ReadBytes(AssetSource source, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        cancellationToken.ThrowIfCancellationRequested();
        using var input = source.OpenRead(cancellationToken);
        return SourceFileRead.ReadToEndBytes(input, Array.MaxLength, cancellationToken);
    }
}
