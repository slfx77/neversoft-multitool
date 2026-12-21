using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text;
using NeversoftMultitool.Core.Formats.Archives;
using Slfx77.Multitool.Core.Caching;
using Slfx77.Multitool.Core.IO;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Core.Workflows;
using Slfx77.Multitool.Media.Images;
using Slfx77.Multitool.Media.IO;

namespace NeversoftMultitool.Core.Formats.Texture;

/// <summary>Produces bounded gallery artwork with optional persistence for self-contained texture inputs.</summary>
/// <remarks>
/// The caller retains the source lease through completion. Decoder output limits are checked after decoding;
/// they cannot prevent allocations inside existing codecs. Companion-dependent routes retain the original
/// source and have only a primary-size preflight, not a bound on companion reads or concurrent source changes.
/// Existing archive and compatibility OpenRead implementations may materialize bytes before the bounded reader.
/// The loader owns this producer ahead of its original source lease. Mutable preparation is serialized within
/// that existing bounded worker; failed dependent cleanup closes preparation until explicit disposal retries it.
/// </remarks>
internal sealed class TextureBrowserThumbnailProducer : IAsyncDisposable
{
    internal const int MaximumSourceBytes = 64 * 1024 * 1024;
    internal const int MaximumDecodedEdge = 8192;
    internal const int MaximumDecodedPixels = 16 * 1024 * 1024;
    internal const int MaximumCellPixels = 1024;
    private const string Recipe = "nmt-texture-browser-rgba8-shared-pixel-fit-v1";
    private static readonly UTF8Encoding IdentityEncoding = new(false, true);
    private const string InputRetirementKey = "TextureBrowserThumbnailProducer.InputRetirement";
    private const string CleanupFailureKey = "TextureBrowserThumbnailProducer.CleanupFailure";
    private static readonly RetainedWorkflowOperationMessages Messages = new(
        "No texture artwork preparation is active.", "Texture artwork preparation already drained.",
        "Texture artwork inputs failed.", "Texture artwork preparation and input cleanup failed.",
        "Texture artwork input cleanup reporting failed.", "Texture artwork input retirement retry failed.",
        "Texture artwork input retirement failed.");
    /// <summary>The Files gallery chooses zoom at layout time and has no persistent picture cache.</summary>
    internal static TextureBrowserThumbnailProducer ForFiles() => new(null) { PreserveNativePixels = true };

    private bool PreserveNativePixels { get; init; }
    private readonly ApplicationThumbnailCache? _cache;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly RetainedWorkflowOperation _inputs;
#pragma warning disable S1450 // Assigned by the constructor-registered workflow callback and read after the awaited serialized action.
    private Exception? _reportedFailure;
#pragma warning restore S1450
    private bool _cleanupPending;
    private volatile bool _stopping;

    /// <summary>Borrows the application's optional disk cache without opening storage or acquiring a source.</summary>
    /// <param name="cache">The window's existing bounded cache owner.</param>
    internal TextureBrowserThumbnailProducer(ApplicationThumbnailCache? cache)
    {
        _cache = cache;
        _inputs = RetainedWorkflowOperation.CreateBatchProjected(ProjectFailure,
            static () => { }, error => _reportedFailure = error, static () => { }, Messages);
    }

    /// <summary>Hashes eligible input without an encoded array, snapshotting misses while preserving uncached companion discovery.</summary>
    /// <param name="source">Original source whose owner remains retained by the caller.</param>
    /// <param name="occurrenceIdentity">Complete source and original occurrence identity, independent of UI generations.</param>
    /// <param name="textureIndex">Original texture index within the container.</param>
    /// <param name="cellPixels">Positive square bound, at most 1024 pixels.</param>
    /// <param name="persistentEligible">True only for self-contained codecs with complete occurrence provenance.</param>
    /// <param name="decode">Existing synchronous decoder; completes all captured-source reads before returning.</param>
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
        var (image, failure) = ProduceAsync(source, occurrenceIdentity, textureIndex, cellPixels, persistentEligible, decode, token)
            .ConfigureAwait(false).GetAwaiter().GetResult();
        if (failure is not null)
        {
            ExceptionDispatchInfo.Throw(failure);
        }
        return image;
    }

    /// <summary>Serializes this producer's mutable owner and closes preparation while a failed input awaits explicit retirement.</summary>
    /// <param name="source">The original borrowed source, still leased by the loader.</param>
    /// <param name="occurrenceIdentity">The complete original source occurrence.</param>
    /// <param name="textureIndex">The original container index.</param>
    /// <param name="cellPixels">The admitted device-pixel bound.</param>
    /// <param name="persistentEligible">Whether the original decoder is self-contained and cacheable.</param>
    /// <param name="decode">The existing synchronous decoder, running on the caller's bounded worker.</param>
    /// <param name="token">Cancels admission, reading and image preparation.</param>
    /// <returns>Owned pixels after successful input retirement, or the exact original failure for synchronous rethrow.</returns>
    private async Task<(DecodedImage? Image, Exception? Failure)> ProduceAsync(AssetSource source, string occurrenceIdentity, int textureIndex,
        int cellPixels, bool persistentEligible, Func<AssetSource, int, CancellationToken, DecodedImage?> decode,
        CancellationToken token)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_stopping, this);
            if (_cleanupPending)
            {
                throw new IOException("Texture artwork input retirement is pending.");
            }
            _reportedFailure = null;
            Exception? actionFailure = null;
            DecodedImage? result = null;
            var admitted = false;
            await _inputs.RunAsync(static () => MediaInputLease.Own(), () =>
            {
                admitted = true;
                try
                {
                    CheckKnownSourceSize(source);
                    if (persistentEligible)
                    {
                        result = ProducePersistent(source, occurrenceIdentity, textureIndex, cellPixels, decode, token);
                    }
                    else
                    {
                        CheckUncachedSourceSize(source, token);
                        result = DecodeAndFit(source, textureIndex, cellPixels, decode, token);
                    }
                    return Task.CompletedTask;
                }
                catch (Exception error) { actionFailure = error; throw; }
            }).ConfigureAwait(false);
            if (_reportedFailure is { } failure)
            {
                if (!ReferenceEquals(failure, actionFailure))
                {
                    _cleanupPending = true;
                }
                return (null, failure);
            }
            if (!admitted)
            {
                throw new InvalidOperationException("Texture artwork preparation was not admitted.");
            }
            return (result, null);
        }
        finally { _gate.Release(); }
    }

    /// <summary>Uses an exact-byte hash for warm lookup and an immutable disk snapshot for decoding misses.</summary>
    /// <param name="source">The original borrowed source and its identity metadata.</param>
    /// <param name="occurrenceIdentity">The complete original source occurrence.</param>
    /// <param name="textureIndex">The original container index.</param>
    /// <param name="cellPixels">The admitted device-pixel bound.</param>
    /// <param name="decode">The existing self-contained synchronous decoder.</param>
    /// <param name="token">Cancels hashing, capture, decode and cache publication.</param>
    /// <returns>Owned pixels after dependent cursors, temporary storage and original input have retired.</returns>
    /// <remarks>A seekable cache hit needs no rewind or temporary file. A miss is keyed again from the actual
    /// snapshot, including changes at rewind. A forward input is captured once. Cache storage follows successful
    /// cleanup, so a close failure cannot publish new artwork or return an otherwise valid cache hit.</remarks>
    private DecodedImage? ProducePersistent(AssetSource source, string occurrenceIdentity, int textureIndex,
        int cellPixels, Func<AssetSource, int, CancellationToken, DecodedImage?> decode, CancellationToken token)
    {
        Stream? input = null;
        SeekableInputSnapshot? snapshot = null;
        CapturedSource? captured = null;
        ThumbnailDiskCache? storage = null;
        ThumbnailCacheKey? key = null;
        DecodedImage? image = null;
        var cacheHit = false;
        Exception? failure = null;
        try
        {
            input = source.OpenRead(token);
            if (input.CanSeek)
            {
                var start = input.Position;
                var (length, digest) = HashEncoded(input, token);
                key = CreateKey(occurrenceIdentity, source.EntryName, textureIndex, cellPixels, length, digest, token);
                storage = _cache?.TryOpen(token);
                image = ReadCached(storage, key, cellPixels, token);
                cacheHit = image is not null;
                if (!cacheHit)
                {
                    input.Position = start;
                    snapshot = SeekableInputSnapshot.Create(input, MaximumSourceBytes, token);
                    var actualDigest = Convert.FromHexString(snapshot.Sha256);
                    if (snapshot.Length != length || !digest.AsSpan().SequenceEqual(actualDigest))
                    {
                        key = CreateKey(occurrenceIdentity, source.EntryName, textureIndex, cellPixels,
                            checked((int)snapshot.Length), actualDigest, token);
                        image = ReadCached(storage, key, cellPixels, token);
                        cacheHit = image is not null;
                    }
                }
            }
            else
            {
                snapshot = SeekableInputSnapshot.Create(input, MaximumSourceBytes, token);
                key = CreateKey(occurrenceIdentity, source.EntryName, textureIndex, cellPixels,
                    checked((int)snapshot.Length), Convert.FromHexString(snapshot.Sha256), token);
                storage = _cache?.TryOpen(token);
                image = ReadCached(storage, key, cellPixels, token);
                cacheHit = image is not null;
            }
            if (!cacheHit)
            {
                captured = new CapturedSource(source.DisplayName, source.EntryName, snapshot!, token);
                image = DecodeAndFit(captured, textureIndex, cellPixels, decode, token);
            }
        }
        catch (Exception error) { failure = error; }

        List<IAsyncDisposable> owners = [];
        if (captured is not null)
        {
            owners.Add(captured.CloseAdmission());
        }
        if (snapshot is not null)
        {
            owners.Add(new ExploreArchiveOwner(snapshot));
        }
        if (input is not null)
        {
            owners.Add(new ExploreArchiveOwner(input));
        }
        var remaining = new MediaInputOwner([.. owners]);
        if (failure is not null && TextureSourceDecoding.GetInputRetirement(failure) is { } pending)
        {
            // These dependent inputs already failed cleanup; only explicit workflow retirement may retry them.
            failure.Data[InputRetirementKey] = new MediaInputOwner(pending, remaining);
        }
        else
        {
            try { AssetInputRetirement.RetireOwner(remaining); }
            catch (Exception cleanup)
            {
                if (failure is null)
                {
                    failure = cleanup;
                }
                else
                {
                    failure.Data[CleanupFailureKey] = cleanup;
                }
                failure.Data[InputRetirementKey] = remaining;
            }
        }
        if (failure is not null)
        {
            ExceptionDispatchInfo.Throw(failure);
        }
        token.ThrowIfCancellationRequested();
        if (!cacheHit && image is not null)
        {
            storage?.TryStore(key!, image, token);
        }
        token.ThrowIfCancellationRequested();
        return image;
    }

    /// <summary>Hashes complete remaining bytes through Shared's bounded reader and unchanged seekable-extent checks.</summary>
    /// <param name="input">The borrowed exclusive original input, advanced through EOF.</param>
    /// <param name="token">Cancels bounded reads and digest publication.</param>
    /// <returns>The actual Int32 encoded length and SHA-256 digest used by the existing v1 identity.</returns>
    private static (int Length, byte[] Digest) HashEncoded(Stream input, CancellationToken token)
    {
        using var hash = SHA256.Create();
        using var sink = new CryptoStream(Stream.Null, hash, CryptoStreamMode.Write, leaveOpen: true);
        var length = SourceFileRead.CopyToEnd(input, sink, MaximumSourceBytes, token);
        sink.FlushFinalBlock();
        token.ThrowIfCancellationRequested();
        return (length, hash.Hash ?? throw new CryptographicException("The texture content digest is unavailable."));
    }

    /// <summary>Preserves existing cache admission, including rejection of cells larger than the requested extent.</summary>
    /// <param name="storage">Optional cache storage already opened by this request.</param>
    /// <param name="key">The exact original v1 identity.</param>
    /// <param name="cellPixels">The requested bound.</param>
    /// <param name="token">Cancels reading and cached-image publication.</param>
    /// <returns>A valid owned cached image or null without invoking a decoder.</returns>
    private static DecodedImage? ReadCached(ThumbnailDiskCache? storage, ThumbnailCacheKey key,
        int cellPixels, CancellationToken token)
    {
        var cached = storage?.TryRead(key, token);
        token.ThrowIfCancellationRequested();
        return cached is not null && cached.Width <= cellPixels && cached.Height <= cellPixels ? cached : null;
    }

    /// <summary>Transfers an already-failed complete input graph to Shared without retrying cleanup in the action.</summary>
    /// <param name="failure">The original read, decode, cancellation or cleanup failure.</param>
    /// <returns>The ordered producer-owned inputs or the existing uncached decoder's marked inputs.</returns>
    private IAsyncDisposable? ProjectFailure(Exception failure)
    {
        try
        {
            var owner = failure.Data[InputRetirementKey] as IAsyncDisposable
                ?? TextureSourceDecoding.GetInputRetirement(failure);
            _cleanupPending |= owner is not null;
            return owner;
        }
        catch { _cleanupPending = true; throw; }
    }

    /// <summary>Closes admission, drains preparation and explicitly retries failed children before the loader releases its source lease.</summary>
    /// <returns>Completion after retained inputs retire; failed attempts remain available to a later call.</returns>
    /// <remarks>Completed tile failures are rethrown by Produce and are not replayed by retirement. Only
    /// actual remaining cleanup failures fault disposal. Retirement never restarts decoding or publishes artwork.</remarks>
    public async ValueTask DisposeAsync()
    {
        _stopping = true;
        await _gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try { await _inputs.DisposeAsync().ConfigureAwait(false); }
        finally { _gate.Release(); }
    }

    private DecodedImage? DecodeAndFit(AssetSource source, int textureIndex, int cellPixels,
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

        return PreserveNativePixels
            ? ImageThumbnailFitter.FitForGallery(decoded, cellPixels, token)
            : ImageThumbnailFitter.Fit(decoded, cellPixels, token);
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
        int cellPixels, int encodedLength, ReadOnlySpan<byte> digest, CancellationToken token)
    {
        // Reserve room for framed strings, recipe, numeric fields and the raw content digest.
        if ((long)IdentityEncoding.GetByteCount(occurrenceIdentity) + IdentityEncoding.GetByteCount(entryName)
            > ThumbnailCacheKey.MaximumIdentityBytes - 1024)
        {
            throw new NotSupportedException("The texture occurrence identity exceeds the gallery key budget.");
        }

        using var identity = new MemoryStream();
        using (var writer = new BinaryWriter(identity, IdentityEncoding, leaveOpen: true))
        {
            writer.Write(Recipe);
            writer.Write(occurrenceIdentity);
            writer.Write(entryName);
            writer.Write(textureIndex);
            writer.Write(cellPixels);
            writer.Write(encodedLength); // Int32 is part of the existing v1 cache identity.
            writer.Write(digest);
        }

        token.ThrowIfCancellationRequested();
        return new ThumbnailCacheKey(identity.GetBuffer().AsSpan(0, checked((int)identity.Length)));
    }

    /// <summary>Exposes the exact hashed snapshot through independent cursors, materializing only legacy byte readers.</summary>
    private sealed class CapturedSource(string displayName, string entryName, SeekableInputSnapshot snapshot,
        CancellationToken token) : AssetSource
    {
        private const string CompanionFailure = "Persistent texture thumbnails require a self-contained decoder.";
        private readonly Lock _cursorGate = new();
        private readonly List<IAsyncDisposable> _cursors = [];
        private MediaInputOwner? _retirement;
        private byte[]? _bytes;
        public override string DisplayName => displayName;
        public override string EntryName => entryName;

        /// <summary>Lazily preserves one original-array result for existing byte-only decoders.</summary>
        /// <returns>The same immutable captured encoded array for each legacy request.</returns>
        public override byte[] ReadBytes()
        {
            lock (_cursorGate)
            {
                token.ThrowIfCancellationRequested();
                ObjectDisposedException.ThrowIf(_retirement is not null, this);
                if (_bytes is not null)
                {
                    return _bytes;
                }
                using var cursor = OpenRead(token);
                _bytes = SourceFileRead.ReadToEndBytes(cursor, MaximumSourceBytes, token);
                return _bytes;
            }
        }

        /// <summary>Creates an independently positioned cursor borrowing the exact retained snapshot.</summary>
        /// <param name="cancellationToken">Cancels cursor admission alongside the owning thumbnail request.</param>
        /// <returns>A caller-owned cursor also retained until the synchronous decode has drained.</returns>
        public override Stream OpenRead(CancellationToken cancellationToken = default)
        {
            lock (_cursorGate)
            {
                token.ThrowIfCancellationRequested();
                cancellationToken.ThrowIfCancellationRequested();
                ObjectDisposedException.ThrowIf(_retirement is not null, this);
                var cursor = snapshot.OpenRead(0, snapshot.Length, cancellationToken);
                _cursors.Add(new ExploreArchiveOwner(cursor));
                return cursor;
            }
        }

        /// <summary>Closes further cursor admission and transfers all decoded child cursors into one ordered Shared owner.</summary>
        /// <returns>The same retryable child owner before snapshot and original-input retirement.</returns>
        internal MediaInputOwner CloseAdmission()
        {
            lock (_cursorGate)
            {
                return _retirement ??= new MediaInputOwner([.. _cursors]);
            }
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
