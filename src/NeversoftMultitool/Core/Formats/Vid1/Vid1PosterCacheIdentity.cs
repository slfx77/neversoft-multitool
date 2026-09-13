using System.Buffers.Binary;
using System.Security.Cryptography;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Caching;
using Slfx77.Multitool.Media.Video;

namespace NeversoftMultitool.Core.Formats.Vid1;

/// <summary>Builds bounded poster identities from complete loose-file occurrences and effective pixel inputs.</summary>
internal static class Vid1PosterCacheIdentity
{
    /// <summary>Identifies the admitted VID1 decoder, filename variant rules and bounded streaming poster profile.</summary>
    internal const string DecoderRecipe = "nmt-vid1-stream-poster-profile-v1";

    /// <summary>Hashes separately framed identity fields without retaining unbounded source names.</summary>
    /// <param name="reference">Stable folder source and relative file occurrence.</param>
    /// <param name="originalFileName">Original basename used by the VID1 variant classifier.</param>
    /// <param name="contentHash">SHA-256 of the exact bytes used for decoding.</param>
    /// <param name="cellPixels">Requested square poster bound.</param>
    /// <param name="options">The exact immutable pixel settings passed to decoding.</param>
    /// <param name="cancellationToken">Cancels bounded text hashing before the key is returned.</param>
    /// <returns>A canonical key independent of localization, logging and source generations.</returns>
    /// <exception cref="ArgumentException">An identity field or digest length is invalid.</exception>
    internal static ThumbnailCacheKey Create(AssetReference reference, string originalFileName,
        ReadOnlySpan<byte> contentHash, int cellPixels, Vid1DecoderOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(reference);
        ArgumentException.ThrowIfNullOrWhiteSpace(originalFileName);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(cellPixels);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(cellPixels, VideoPoster.MaximumDimension);
        if (contentHash.Length != 32) throw new ArgumentException("A poster content hash must contain 32 bytes.", nameof(contentHash));
        cancellationToken.ThrowIfCancellationRequested();
        using var identity = new MemoryStream(512);
        using (var writer = new BinaryWriter(identity, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            writer.Write("nmt-vid1-poster-key-v1");
            writer.Write(HashText(reference.SourceId, cancellationToken));
            writer.Write(HashText(reference.Path, cancellationToken));
            writer.Write(HashText(originalFileName, cancellationToken));
            writer.Write(contentHash);
            writer.Write(DecoderRecipe);
            writer.Write(VideoPoster.DefaultRecipeId);
            writer.Write(options.PixelCacheIdentity);
            writer.Write(cellPixels);
            writer.Write(cellPixels);
        }
        cancellationToken.ThrowIfCancellationRequested();
        return new ThumbnailCacheKey(identity.GetBuffer().AsSpan(0, checked((int)identity.Length)));
    }

    /// <summary>Hashes exact UTF-16 code units in bounded little-endian blocks, including unmatched surrogates.</summary>
    /// <param name="value">An existing identity string; no normalized or localized replacement is used.</param>
    /// <param name="cancellationToken">Cancels between blocks.</param>
    /// <returns>A fixed 32-byte digest without allocating a complete encoded string.</returns>
    private static byte[] HashText(string value, CancellationToken cancellationToken)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> buffer = stackalloc byte[2048];
        for (var offset = 0; offset < value.Length;)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var count = Math.Min(buffer.Length / 2, value.Length - offset);
            for (var index = 0; index < count; index++)
                BinaryPrimitives.WriteUInt16LittleEndian(buffer.Slice(index * 2, 2), value[offset + index]);
            hash.AppendData(buffer[..(count * 2)]);
            offset += count;
        }
        cancellationToken.ThrowIfCancellationRequested();
        return hash.GetHashAndReset();
    }
}
