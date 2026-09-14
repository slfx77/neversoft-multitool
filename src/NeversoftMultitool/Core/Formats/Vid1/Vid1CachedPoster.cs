using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Caching;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Video;

namespace NeversoftMultitool.Core.Formats.Vid1;

/// <summary>Registers VID1 interpretation and immutable options with the shared cached poster producer.</summary>
internal static class Vid1CachedPoster
{
    /// <summary>Captures the existing VID1 cache domain without changing stored key bytes.</summary>
    /// <param name="options">Exact effective options passed to the decoder.</param>
    /// <returns>The VID1-specific policy consumed by shared identity and storage processing.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is null.</exception>
    internal static VideoPosterCachePolicy CreatePolicy(Vid1DecoderOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return new VideoPosterCachePolicy("nmt-vid1-poster-key-v1", "nmt-vid1-stream-poster-profile-v1",
            options.PixelCacheIdentity);
    }

    /// <summary>Delegates protected input, hashing and optional storage to Shared while preserving VID1 decoding.</summary>
    /// <param name="source">Caller-leased folder or archive source.</param><param name="reference">Exact file occurrence.</param>
    /// <param name="originalFileName">Original VID1 variant basename.</param><param name="cellPixels">Requested pixel bound.</param>
    /// <param name="options">Immutable decoder settings also used in the cache identity.</param>
    /// <param name="cache">Application storage owner.</param><param name="cancellationToken">Request lifetime.</param>
    /// <returns>Owned cached or decoded pixels, or null when no poster is emitted.</returns>
    /// <exception cref="NotSupportedException">The input or VID1 poster profile is not admitted.</exception>
    /// <exception cref="OperationCanceledException">The request was canceled.</exception>
    /// <remarks>The decoder callback borrows the protected stream and captures the same name and immutable settings as the cache policy.</remarks>
    internal static ValueTask<DecodedImage?> ReadAsync(IAssetSource source, AssetReference reference,
        string originalFileName, int cellPixels, Vid1DecoderOptions options, ApplicationThumbnailCache cache,
        CancellationToken cancellationToken = default)
    {
        var policy = CreatePolicy(options);
        Func<Stream, int, CancellationToken, ValueTask<DecodedImage?>> decode = (input, size, token) =>
            Vid1Poster.ReadAsync(input, originalFileName, size, size, token, options);
        return source is FolderAssetSource folder
            ? CachedVideoPoster.ReadAsync(folder, reference, originalFileName, cellPixels, policy, cache,
                ValidateAsync, decode, cancellationToken)
            : CachedVideoPoster.ReadAsync(source, reference, originalFileName, cellPixels, policy, cache,
                ValidateAsync, decode, cancellationToken);
    }

    /// <summary>Checks the actual protected bytes before a previously cached VID1 poster can be returned.</summary>
    /// <param name="input">Borrowed seekable source at position zero.</param><param name="cancellationToken">Request lifetime.</param>
    /// <returns>Completion after the four-byte VID1 signature is checked.</returns>
    /// <exception cref="NotSupportedException">Input is not VID1.</exception>
    /// <exception cref="EndOfStreamException">Input contains fewer than four bytes.</exception>
    private static async ValueTask ValidateAsync(Stream input, CancellationToken cancellationToken)
    {
        var signature = new byte[4];
        await input.ReadExactlyAsync(signature, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (!signature.AsSpan().SequenceEqual("VID1"u8))
        {
            throw new NotSupportedException("The selected asset is not a VID1 poster source.");
        }
    }
}
