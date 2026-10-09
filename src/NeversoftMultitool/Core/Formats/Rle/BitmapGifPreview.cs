using SixLabors.ImageSharp;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Images;
using Slfx77.Multitool.Media.IO;

namespace NeversoftMultitool.Core.Formats.Rle;

/// <summary>Adapts existing GIF first-frame behavior to optional bounded Shared frame inspection.</summary>
/// <remarks>
/// The caller retains the original source owner and serializes these synchronous calls on its existing worker.
/// Every request owns and closes its source cursor. First-frame preparation retains the existing complete encoded
/// read and decoder; indexed decoding bounds the encoded extent before reading a seekable cursor directly,
/// or buffers a nonseekable cursor within a separate encoded-byte limit. No source owner, playback clock,
/// frame cache or export behavior is introduced.
/// </remarks>
internal static class BitmapGifPreview
{
    /// <summary>Bounds optional frame prefixes to 256 choices and 256 MiB of decoded prefix, scratch and result pixels.</summary>
    /// <remarks>Codec workspace and encoded buffers are additional; this does not limit the legacy first frame.</remarks>
    internal static ImageFramePolicy DefaultPolicy { get; } = new(Array.MaxLength / 4, int.MaxValue, 256, 256L * 1024 * 1024);

    /// <summary>Limits optional indexed requests to 64 MiB of encoded GIF input, independently of the decoded-pixel policy.</summary>
    internal const int DefaultMaximumEncodedBytes = 64 * 1024 * 1024;

    /// <summary>Reads one captured GIF for the original decoder and discovers optional frames from those same bytes.</summary>
    /// <param name="source">Original GIF occurrence whose external owner remains alive through the call.</param>
    /// <param name="policy">Limits optional frame discovery without changing ordinary first-frame admission.</param>
    /// <param name="token">Cancels the source read, optional census and publication of completed results.</param>
    /// <param name="maximumEncodedBytes">Optional-frame encoded limit; the legacy first frame remains available when it is exceeded.</param>
    /// <returns>The unchanged first-frame result, optional structural census and any additional-frame diagnostic.</returns>
    /// <exception cref="ArgumentNullException">The source or policy is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The optional encoded limit is outside the managed array range.</exception>
    /// <exception cref="NotSupportedException">The source name does not select the existing GIF decoder.</exception>
    /// <exception cref="OperationCanceledException">The request was canceled.</exception>
    internal static (RleConversionResult Result, ImageFrameInspection? Frames, string? Diagnostic) ReadFirst(
        AssetSource source, ImageFramePolicy policy, CancellationToken token,
        int maximumEncodedBytes = DefaultMaximumEncodedBytes)
    {
        ValidateRequest(source, policy, token);
        ArgumentOutOfRangeException.ThrowIfNegative(maximumEncodedBytes);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maximumEncodedBytes, Array.MaxLength);
        var data = BitmapConversion.ReadBytes(source, token);
        var result = BitmapFile.Convert(data, source.EntryName);
        token.ThrowIfCancellationRequested();
        if (!result.Success)
        {
            return (result, null, null);
        }
        if (data.Length > maximumEncodedBytes)
        {
            return (result, null, "The encoded GIF exceeds the optional frame input byte budget.");
        }

        try
        {
            using var input = new MemoryStream(data, writable: false);
            var frames = ImageFrameDecoder.InspectFrames(input, policy, token);
            token.ThrowIfCancellationRequested();
            return (result, frames, frames.Diagnostic);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or NotSupportedException or ImageFormatException)
        {
            token.ThrowIfCancellationRequested();
            return (result, null, error.Message);
        }
    }

    /// <summary>Decodes an explicit GIF frame through Shared using one owned source cursor.</summary>
    /// <param name="source">The same original occurrence retained by the caller's source lifetime.</param>
    /// <param name="frameIndex">Zero-based source frame admitted by the current selector.</param>
    /// <param name="policy">The same optional-frame policy used during discovery.</param>
    /// <param name="token">Cancels opening, metadata, reads and returned pixel publication.</param>
    /// <param name="maximumEncodedBytes">Separate encoded-input limit; zero admits only empty input. Does not affect legacy first-frame reading.</param>
    /// <returns>Independent composited straight-alpha RGBA pixels, usable after the request closes its cursor.</returns>
    /// <exception cref="ArgumentNullException">The source or policy is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The frame index is negative or does not exist, or the encoded limit is outside the managed array range.</exception>
    /// <exception cref="NotSupportedException">The extension, bytes or requested frame exceed GIF preview admission.</exception>
    /// <exception cref="OperationCanceledException">The request was canceled.</exception>
    /// <remarks>
    /// Seekable requests check their remaining extent before decoding. Forward-only requests retain at most
    /// the encoded limit in chunks, probe one excess byte, and use at most twice that payload storage when
    /// joining accepted chunks. Decoded pixels and codec workspace are additional costs.
    /// </remarks>
    internal static DecodedImage DecodeFrame(AssetSource source, int frameIndex, ImageFramePolicy policy,
        CancellationToken token, int maximumEncodedBytes = DefaultMaximumEncodedBytes)
    {
        ValidateRequest(source, policy, token);
        ArgumentOutOfRangeException.ThrowIfNegative(frameIndex);
        ArgumentOutOfRangeException.ThrowIfNegative(maximumEncodedBytes);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maximumEncodedBytes, Array.MaxLength);
        using var input = source.OpenRead(token);
        if (input.CanSeek)
        {
            if (input.Length - input.Position > maximumEncodedBytes)
            {
                throw new NotSupportedException("The encoded GIF exceeds the optional frame input byte budget.");
            }
            return DecodeBorrowed(input, frameIndex, policy, token);
        }

        var bytes = SourceFileRead.ReadToEndBytes(input, maximumEncodedBytes, token);
        using var buffered = new MemoryStream(bytes, writable: false);
        return DecodeBorrowed(buffered, frameIndex, policy, token);
    }

    /// <summary>Keeps extension-specific GIF admission before any source read.</summary>
    /// <param name="source">Borrowed source whose entry name selects the decoder.</param>
    /// <param name="policy">Required optional-frame policy.</param>
    /// <param name="token">Cancellation observed before source access.</param>
    private static void ValidateRequest(AssetSource source, ImageFramePolicy policy, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(policy);
        token.ThrowIfCancellationRequested();
        if (!source.EntryName.EndsWith(".gif", StringComparison.OrdinalIgnoreCase))
        {
            throw new NotSupportedException("Explicit bitmap frames are available only for GIF inputs.");
        }
    }

    /// <summary>Checks GIF identity before allowing Shared's general image decoder to inspect the borrowed cursor.</summary>
    /// <param name="input">Readable seekable cursor, kept open with its incoming position restored.</param>
    /// <param name="frameIndex">Requested zero-based frame.</param>
    /// <param name="policy">Optional frame decoding limits.</param>
    /// <param name="token">Cancellation observed before and after the signature and within Shared decoding.</param>
    /// <returns>One independently owned RGBA frame.</returns>
    private static DecodedImage DecodeBorrowed(Stream input, int frameIndex, ImageFramePolicy policy,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var origin = input.Position;
        Span<byte> signature = stackalloc byte[6];
        try
        {
            input.ReadExactly(signature);
        }
        finally
        {
            input.Position = origin;
        }
        token.ThrowIfCancellationRequested();
        if (!signature.SequenceEqual("GIF87a"u8) && !signature.SequenceEqual("GIF89a"u8))
        {
            throw new NotSupportedException("The selected bitmap does not contain GIF data.");
        }
        return ImageFrameDecoder.DecodeFrame(input, frameIndex, policy, token);
    }
}
