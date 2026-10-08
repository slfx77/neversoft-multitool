using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Caching;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Video;

namespace NeversoftMultitool.Core.Formats.Video;

/// <summary>Registers strict STR v2 decoding with the same protected-input and cache implementation as VID1.</summary>
internal static class StrCachedPoster
{
    /// <summary>The decoder and explicit sector-timing assumption that determine persisted pixels.</summary>
    internal static VideoPosterCachePolicy Policy { get; } = new(
        "nmt-str-poster-key-v1", "nmt-str-v2-mdec-sector-stream-profile-v1", "disc-sectors-per-second=150");

    /// <summary>Runs shared source hashing and persistence with STR-specific validation and timed decoding.</summary>
    /// <param name="source">The leased folder or archive source.</param><param name="reference">The exact relative occurrence.</param>
    /// <param name="originalFileName">The original basename retained in the complete identity.</param>
    /// <param name="cellPixels">Requested square pixel bound.</param><param name="cache">The window's shared optional cache.</param>
    /// <param name="cancellationToken">Cancels hashing, sector reads, decoding and storage.</param>
    /// <returns>An owned fitted poster, or null when no complete frame is present.</returns>
    /// <exception cref="InvalidDataException">The selected MDEC frame is unsupported or corrupt.</exception>
    /// <exception cref="NotSupportedException">The sector layout or bounded poster profile is unsupported.</exception>
    internal static ValueTask<DecodedImage?> ReadAsync(IAssetSource source, AssetReference reference,
        string originalFileName, int cellPixels, ApplicationThumbnailCache cache, CancellationToken cancellationToken = default) =>
        source is FolderAssetSource folder
            ? CachedVideoPoster.ReadAsync(folder, reference, originalFileName, cellPixels, Policy, cache,
                ValidateAsync, DecodeAsync, cancellationToken)
            : CachedVideoPoster.ReadAsync(source, reference, originalFileName, cellPixels, Policy, cache,
                ValidateAsync, DecodeAsync, cancellationToken);

    /// <summary>Checks aligned sector layout and original video detection before allowing a persistent hit.</summary>
    /// <param name="input">Borrowed protected input positioned at zero.</param>
    /// <param name="cancellationToken">Cancels the bounded first-sector probe.</param>
    /// <returns>Synchronous completion when the input is admitted.</returns>
    private static ValueTask ValidateAsync(Stream input, CancellationToken cancellationToken)
    {
        _ = new StrStreamReader(input, posterProfile: true, cancellationToken);
        return ValueTask.CompletedTask;
    }

    /// <summary>Uses the existing shared ten-percent/one-second recipe and pixel fitter without a playback session.</summary>
    /// <param name="input">Borrowed stable input; source disposal leaves it open.</param>
    /// <param name="cellPixels">Requested square pixel bound.</param><param name="cancellationToken">Decode lifetime.</param>
    /// <returns>Owned straight RGBA pixels from strict decoding, or null at the complete-frame end.</returns>
    private static async ValueTask<DecodedImage?> DecodeAsync(Stream input, int cellPixels, CancellationToken cancellationToken)
    {
        await using var source = new StrPosterSource(input, cancellationToken);
        return await VideoPoster.ReadDefaultAsync(source, cellPixels, cellPixels, cancellationToken).ConfigureAwait(false);
    }
}
