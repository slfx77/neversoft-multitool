using System.Runtime.Versioning;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Caching;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Video;

namespace NeversoftMultitool.Core.Formats.Vid1;

/// <summary>Produces loose VID1 posters through the shared persistent cache without creating playback state.</summary>
internal static class Vid1CachedPoster
{
    /// <summary>Hashes protected file bytes and reuses or decodes an owned poster with identical settings.</summary>
    /// <param name="source">The leased folder source. Archive sources are not admitted by this API.</param>
    /// <param name="reference">The exact source and relative loose-file occurrence.</param>
    /// <param name="originalFileName">Original basename used for VID1 variant interpretation.</param>
    /// <param name="cellPixels">Positive square thumbnail bound, at most the shared recipe limit.</param>
    /// <param name="options">The immutable settings shared by pixel identity and decoder.</param>
    /// <param name="cache">The application's optional 512 MiB persistent cache owner.</param>
    /// <param name="cancellationToken">Cancels source reads, optional snapshot, cache waits and decoding.</param>
    /// <returns>Newly owned RGBA pixels, or null if the decoder emits no frame.</returns>
    /// <exception cref="ArgumentException">Arguments or source identity are invalid.</exception>
    /// <exception cref="IOException">Source or temporary snapshot access fails.</exception>
    /// <exception cref="NotSupportedException">Input is not VID1 or exceeds an explicit poster profile bound.</exception>
    /// <exception cref="OperationCanceledException">Cancellation is observed before publication.</exception>
    /// <remarks>Call on a background worker while retaining the source lease. Windows keeps one FileShare.Read handle
    /// through hashing and decoding. Other platforms use a private snapshot capped at 512 MiB of temporary disk;
    /// its exact captured bytes determine the hash, without claiming an atomic observation of external mutation.</remarks>
    internal static async ValueTask<DecodedImage?> ReadAsync(FolderAssetSource source, AssetReference reference,
        string originalFileName, int cellPixels, Vid1DecoderOptions options, ApplicationThumbnailCache cache,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(reference);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(cache);
        ArgumentException.ThrowIfNullOrWhiteSpace(originalFileName);
        if (originalFileName.Contains('/') || originalFileName.Contains('\\'))
            throw new ArgumentException("A poster source name must be its original basename.", nameof(originalFileName));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(cellPixels);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(cellPixels, VideoPoster.MaximumDimension);
        cancellationToken.ThrowIfCancellationRequested();
        DecodedImage? result;
        await using (var input = await source.OpenReadAsync(reference, cancellationToken).ConfigureAwait(false))
        {
            var signature = new byte[4];
            await input.ReadExactlyAsync(signature, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (!signature.AsSpan().SequenceEqual("VID1"u8))
                throw new NotSupportedException("The loose file is not a VID1 poster source.");
            if (OperatingSystem.IsWindows())
                result = await ReadProtectedAsync(input, null, reference, originalFileName, cellPixels, options, cache,
                    cancellationToken).ConfigureAwait(false);
            else
            {
                await using var snapshot = CreateSnapshot();
                result = await ReadProtectedAsync(input, snapshot, reference, originalFileName, cellPixels, options, cache,
                    cancellationToken).ConfigureAwait(false);
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
        return result;
    }

    /// <summary>Connects bounded content hashing, canonical keys and the shared disk cache to the existing timed decoder.</summary>
    /// <param name="input">Caller-owned source stream.</param><param name="snapshot">Optional private copy destination.</param>
    /// <param name="reference">Exact loose occurrence.</param><param name="originalFileName">Original variant basename.</param>
    /// <param name="cellPixels">Requested poster bound.</param><param name="options">Exact immutable decoder settings.</param>
    /// <param name="cache">Optional persistent storage owner.</param><param name="cancellationToken">Request lifetime.</param>
    /// <returns>Owned hit or decoded pixels; optional cache errors do not replace a successful result.</returns>
    private static async ValueTask<DecodedImage?> ReadProtectedAsync(Stream input, Stream? snapshot,
        AssetReference reference, string originalFileName, int cellPixels, Vid1DecoderOptions options,
        ApplicationThumbnailCache cache, CancellationToken cancellationToken)
    {
        var digest = await Vid1PosterContentHash.ReadAsync(input, snapshot, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        var key = Vid1PosterCacheIdentity.Create(reference, originalFileName, digest, cellPixels, options, cancellationToken);
        var storage = cache.TryOpen(cancellationToken);
        var hit = storage?.TryRead(key, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (hit is not null && hit.Width <= cellPixels && hit.Height <= cellPixels) return hit;
        var image = await Vid1Poster.ReadAsync(snapshot ?? input, originalFileName, cellPixels, cellPixels,
            cancellationToken, options).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (image is not null) storage?.TryStore(key, image, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        return image;
    }

    /// <summary>Creates an unlinked, private non-Windows temporary stream whose disposal releases the snapshot.</summary>
    /// <returns>A caller-owned read/write stream; copying enforces the separate 512 MiB source limit.</returns>
    /// <exception cref="IOException">Private temporary storage cannot be created or unlinked.</exception>
    [UnsupportedOSPlatform("windows")]
    private static FileStream CreateSnapshot()
    {
        var path = Path.Combine(Path.GetTempPath(), "nmt-vid1-poster-" + Guid.NewGuid().ToString("N") + ".tmp");
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.ReadWrite,
            Share = FileShare.None,
            BufferSize = Vid1PosterContentHash.BufferBytes,
            Options = FileOptions.Asynchronous | FileOptions.SequentialScan | FileOptions.DeleteOnClose,
            UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
        };
        var stream = new FileStream(path, options);
        try
        {
            File.Delete(path);
            return stream;
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }
}
