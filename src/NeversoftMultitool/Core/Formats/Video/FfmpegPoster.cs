using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Processes;
using Slfx77.Multitool.Media.Video;

namespace NeversoftMultitool.Core.Formats.Video;

/// <summary>Admits game-specific video containers before shared poster processing of one owned input snapshot.</summary>
/// <remarks>PATH-discovered decoders do not yet have a verified persistent identity. The browser's existing
/// bounded memory cache can retain these pixels; this adapter does not write them to the persistent cache.</remarks>
internal static class FfmpegPoster
{
    /// <summary>The per-request private input disk limit, separate from decoded pixels and persistent thumbnail storage.</summary>
    internal const long MaximumSnapshotBytes = 512L * 1024 * 1024;

    /// <summary>Copies the retained source once, validates that copy, then invokes the common timed poster implementation.</summary>
    /// <param name="source">The folder or archive source retained by the browser's current lease.</param>
    /// <param name="reference">The exact source occurrence and relative path.</param>
    /// <param name="originalFileName">The original interpretation name used by the existing format rules.</param>
    /// <param name="cellPixels">The requested square poster bound.</param>
    /// <param name="cancellationToken">Cancels lookup, copying, admission and both child processes.</param>
    /// <returns>Owned RGBA pixels, or null when the admitted input has no video stream.</returns>
    /// <exception cref="NotSupportedException">Tools, the source format or temporary input profile are unavailable.</exception>
    /// <exception cref="InvalidDataException">The selected poster cannot be decoded and validated.</exception>
    /// <exception cref="OperationCanceledException">The current source or thumbnail request is canceled.</exception>
    internal static async ValueTask<DecodedImage?> ReadAsync(IAssetSource source, AssetReference reference,
        string originalFileName, int cellPixels, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(reference);
        ArgumentException.ThrowIfNullOrWhiteSpace(originalFileName);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(cellPixels);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(cellPixels, VideoPoster.MaximumDimension);
        DecodedImage? result;
        try
        {
            var ffmpeg = SfdConverter.FindFfmpeg(cancellationToken);
            var ffprobe = SfdConverter.FindFfprobe(cancellationToken);
            if (ffmpeg is null || ffprobe is null)
            {
                throw new NotSupportedException("FFmpeg and ffprobe are required for this video poster.");
            }
            ffmpeg = Path.GetFullPath(ffmpeg);
            ffprobe = Path.GetFullPath(ffprobe);
            await using var original = await source.OpenReadAsync(reference, cancellationToken).ConfigureAwait(false);
            if (!original.CanSeek)
            {
                throw new NotSupportedException("External video posters require a seekable source stream.");
            }
            if (original.Length > MaximumSnapshotBytes)
            {
                throw new NotSupportedException("Video poster input exceeds the private snapshot disk limit.");
            }
            await using var snapshot = await MediaProcessInputFile.CreateAsync(original, MaximumSnapshotBytes, cancellationToken)
                .ConfigureAwait(false);
            await using (var probe = new FileStream(snapshot.Path, new FileStreamOptions
            {
                Mode = FileMode.Open,
                Access = FileAccess.Read,
                Share = FileShare.Read,
                BufferSize = 64,
                Options = FileOptions.Asynchronous | FileOptions.SequentialScan
            }))
            {
                if (!await FfmpegVideoFormats.IsPosterInputAsync(probe, originalFileName, cancellationToken).ConfigureAwait(false))
                {
                    throw new NotSupportedException("The captured video does not match its supported poster format.");
                }
            }
            result = await FfmpegVideoPoster.ReadAsync(ffmpeg, ffprobe, snapshot, cellPixels, cellPixels, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception error) when (cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException("Video poster generation was canceled.", error, cancellationToken);
        }
        cancellationToken.ThrowIfCancellationRequested();
        return result;
    }
}
