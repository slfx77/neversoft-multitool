using System.Security.Cryptography;
using System.Text;
using Slfx77.Multitool.Core.Caching;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Images;
using Slfx77.Multitool.Media.IO;

namespace NeversoftMultitool.Core.Formats.Texture;

/// <summary>Produces bounded gallery artwork with optional persistence for self-contained texture inputs.</summary>
/// <remarks>
/// The caller retains the source lease through completion. Decoder output limits are checked after decoding;
/// they cannot prevent allocations inside existing codecs. Companion-dependent routes retain the original
/// source and have only a primary-size preflight, not a bound on companion reads or concurrent source changes.
/// Existing archive and compatibility OpenRead implementations may materialize bytes before the bounded reader.
/// </remarks>
internal sealed class TextureBrowserThumbnailProducer(ApplicationThumbnailCache? cache)
{
    internal const int MaximumSourceBytes = 64 * 1024 * 1024;
    internal const int MaximumDecodedEdge = 8192;
    internal const int MaximumDecodedPixels = 16 * 1024 * 1024;
    internal const int MaximumCellPixels = 1024;
    private const string Recipe = "nmt-texture-browser-rgba8-shared-pixel-fit-v1";
    private static readonly UTF8Encoding IdentityEncoding = new(false, true);

    /// <summary>Captures and hashes eligible input once, or preserves companion discovery without persistence.</summary>
    /// <param name="source">Original source whose owner remains retained by the caller.</param>
    /// <param name="occurrenceIdentity">Complete source and original occurrence identity, independent of UI generations.</param>
    /// <param name="textureIndex">Original texture index within the container.</param>
    /// <param name="cellPixels">Positive square bound, at most 1024 pixels.</param>
    /// <param name="persistentEligible">True only for self-contained codecs with complete occurrence provenance.</param>
    /// <param name="decode">Existing decoder; treats borrowed captured bytes as immutable.</param>
    /// <param name="token">Cancels capture, hashing, fitting and cache operations.</param>
    /// <returns>Owned fitted artwork, or null when the existing decoder has no image.</returns>
    internal DecodedImage? Produce(AssetSource source, string occurrenceIdentity, int textureIndex,
        int cellPixels, bool persistentEligible, Func<AssetSource, int, CancellationToken, DecodedImage?> decode,
        CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(occurrenceIdentity);
        ArgumentNullException.ThrowIfNull(decode);
        ArgumentOutOfRangeException.ThrowIfNegative(textureIndex);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(cellPixels);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(cellPixels, MaximumCellPixels);
        token.ThrowIfCancellationRequested();
        CheckKnownSourceSize(source);
        if (!persistentEligible)
        {
            CheckUncachedSourceSize(source, token);
            return DecodeAndFit(source, textureIndex, cellPixels, decode, token);
        }

        byte[] bytes;
        using (var input = source.OpenRead(token))
        {
            bytes = SourceFileRead.ReadToEndBytes(input, MaximumSourceBytes, token);
        }

        var key = CreateKey(occurrenceIdentity, source.EntryName, textureIndex, cellPixels, bytes, token);
        var storage = cache?.TryOpen(token);
        var cached = storage?.TryRead(key, token);
        token.ThrowIfCancellationRequested();
        if (cached is not null && cached.Width <= cellPixels && cached.Height <= cellPixels)
        {
            return cached;
        }

        var captured = new CapturedSource(source.DisplayName, source.EntryName, bytes, token);
        var image = DecodeAndFit(captured, textureIndex, cellPixels, decode, token);
        if (image is not null)
        {
            storage?.TryStore(key, image, token);
        }

        token.ThrowIfCancellationRequested();
        return image;
    }

    private static DecodedImage? DecodeAndFit(AssetSource source, int textureIndex, int cellPixels,
        Func<AssetSource, int, CancellationToken, DecodedImage?> decode, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var decoded = decode(source, textureIndex, token);
        token.ThrowIfCancellationRequested();
        if (decoded is null)
        {
            return null;
        }

        if (decoded.Width > MaximumDecodedEdge || decoded.Height > MaximumDecodedEdge
            || (long)decoded.Width * decoded.Height > MaximumDecodedPixels)
        {
            throw new NotSupportedException("The decoded texture exceeds the gallery pixel budget.");
        }

        return ImageThumbnailFitter.Fit(decoded, cellPixels, token);
    }

    private static void CheckKnownSourceSize(AssetSource source)
    {
        if (source is ArchiveAssetSource archive)
        {
            CheckSize(archive.Entry.Size);
        }
        else if (source is FileSystemAssetSource file)
        {
            CheckSize(new FileInfo(file.FileSystemPath).Length);
        }
    }

    private static void CheckUncachedSourceSize(AssetSource source, CancellationToken token)
    {
        if (source is ArchiveAssetSource or FileSystemAssetSource)
        {
            return;
        }

        using var input = source.OpenRead(token);
        token.ThrowIfCancellationRequested();
        if (!input.CanSeek)
        {
            throw new NotSupportedException("The uncached source does not expose a bounded primary extent.");
        }

        CheckSize(input.Length - input.Position);
    }

    private static void CheckSize(long bytes)
    {
        if (bytes < 0 || bytes > MaximumSourceBytes)
        {
            throw new NotSupportedException("The texture source exceeds the gallery input byte budget.");
        }
    }

    private static ThumbnailCacheKey CreateKey(string occurrenceIdentity, string entryName, int textureIndex,
        int cellPixels, byte[] bytes, CancellationToken token)
    {
        // Reserve room for framed strings, recipe, numeric fields and the raw content digest.
        if ((long)IdentityEncoding.GetByteCount(occurrenceIdentity) + IdentityEncoding.GetByteCount(entryName)
            > ThumbnailCacheKey.MaximumIdentityBytes - 1024)
        {
            throw new NotSupportedException("The texture occurrence identity exceeds the gallery key budget.");
        }

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        for (var offset = 0; offset < bytes.Length; offset += 64 * 1024)
        {
            token.ThrowIfCancellationRequested();
            hash.AppendData(bytes.AsSpan(offset, Math.Min(64 * 1024, bytes.Length - offset)));
        }

        using var identity = new MemoryStream();
        using (var writer = new BinaryWriter(identity, IdentityEncoding, leaveOpen: true))
        {
            writer.Write(Recipe);
            writer.Write(occurrenceIdentity);
            writer.Write(entryName);
            writer.Write(textureIndex);
            writer.Write(cellPixels);
            writer.Write(bytes.Length);
            writer.Write(hash.GetHashAndReset());
        }

        token.ThrowIfCancellationRequested();
        return new ThumbnailCacheKey(identity.GetBuffer().AsSpan(0, checked((int)identity.Length)));
    }

    /// <summary>Exposes the exact hashed primary bytes without a second payload copy or filesystem bypass.</summary>
    private sealed class CapturedSource(string displayName, string entryName, byte[] bytes,
        CancellationToken token) : AssetSource
    {
        private const string CompanionFailure = "Persistent texture thumbnails require a self-contained decoder.";
        public override string DisplayName => displayName;
        public override string EntryName => entryName;

        public override byte[] ReadBytes()
        {
            token.ThrowIfCancellationRequested();
            return bytes;
        }

        public override Stream OpenRead(CancellationToken cancellationToken = default)
        {
            token.ThrowIfCancellationRequested();
            cancellationToken.ThrowIfCancellationRequested();
            return new MemoryStream(bytes, writable: false);
        }

        public override bool CompanionExists(string nameWithExtension)
        {
            throw new NotSupportedException(CompanionFailure);
        }

        public override byte[]? TryReadCompanion(string nameWithExtension)
        {
            throw new NotSupportedException(CompanionFailure);
        }

        public override byte[]? TryReadCompanion(string stem, IReadOnlyList<string> extensions,
            IReadOnlyList<string>? subdirs = null)
        {
            throw new NotSupportedException(CompanionFailure);
        }

        public override string? TryResolveCompanionPath(string nameWithExtension)
        {
            throw new NotSupportedException(CompanionFailure);
        }

        public override string? TryResolveCompanionPath(string stem, IReadOnlyList<string> extensions,
            IReadOnlyList<string>? subdirs = null)
        {
            throw new NotSupportedException(CompanionFailure);
        }
    }
}
