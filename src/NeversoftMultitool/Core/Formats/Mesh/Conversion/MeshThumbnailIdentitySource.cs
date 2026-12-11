using System.Security.Cryptography;
using System.Text;
using NeversoftMultitool.Core.Formats.Animation;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Caching;
using Slfx77.Multitool.Core.IO;
using NeversoftMultitool.Core.Formats.Archives;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Fingerprints the exact primary and companion bytes returned to static DDM and DFF preparation.</summary>
/// <remarks>
///     This observer owns no source or payload cache. Call only under the original source lease on one bounded worker.
///     Primary and legacy byte-only reads allocate before their byte-budget checks. Streamed physical/archive
///     companions are admitted against the same budgets before capture and hashed without whole-companion arrays.
///     Ordered companion searches and the existing archive texture fallback are observed without changing precedence.
///     Existence queries are recorded with their answers. Explicit paths and build-tree searches remain outside this read
///     contract.
/// </remarks>
internal sealed class MeshThumbnailIdentitySource : AssetSource, IDisposable
{
    internal const int MaximumPayloadBytes = 128 * 1024 * 1024;
    private const long MaximumTotalBytes = 192L * 1024 * 1024;
    private const int MaximumSearchFields = 256;
    private static readonly UTF8Encoding IdentityEncoding = new(false, true);
    private readonly AssetSource _source;
    private readonly CancellationToken _token;
    private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    private long _readBytes;
    private bool _primaryRead;
    private bool _companionReadPending;
    private bool _finished;
    private bool _readFailed;
    private bool _disposed;

    /// <summary>Starts one bounded read transcript without opening or retaining another source.</summary>
    /// <param name="source">Exact original source, retained by the caller throughout preparation.</param>
    /// <param name="token">Cancels observed reads and bounded hashing loops.</param>
    internal MeshThumbnailIdentitySource(AssetSource source, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(source);
        _source = source;
        _token = token;
    }

    /// <inheritdoc />
    public override string DisplayName => _source.DisplayName;
    /// <inheritdoc />
    public override string EntryName => _source.EntryName;

    internal void ObserveOutfitInput(string path, byte[] bytes)
    {
        EnsureReading();
        try
        {
            Record("outfit-input", path, bytes);
            _primaryRead |= path == Thps3ProModelImporter.RosterPath;
        }
        catch
        {
            _readFailed = true;
            throw;
        }
    }

    /// <summary>Returns the same primary array it fingerprints, without reopening it to establish cache identity.</summary>
    /// <returns>The original reader's bytes; the parser must treat them as immutable.</returns>
    public override byte[] ReadBytes()
    {
        EnsureReading();
        try
        {
            var bytes = _source.ReadBytes();
            Record("primary", EntryName, bytes);
            _primaryRead = true;
            return bytes;
        }
        catch
        {
            _readFailed = true;
            throw;
        }
    }

    /// <summary>Reads the selected idle clip once and includes the same bytes and source location in the tile identity.</summary>
    internal byte[] ReadAnimation(AssetSource animation)
    {
        ArgumentNullException.ThrowIfNull(animation);
        EnsureReading();
        try
        {
            using var stream = animation.OpenRead(_token);
            var limit = Math.Min(MaximumPayloadBytes, MaximumTotalBytes - _readBytes);
            if (stream.Length < 0 || stream.Length > limit)
            {
                throw new NotSupportedException("Animation exceeds the model thumbnail preparation budget.");
            }
            var bytes = new byte[checked((int)stream.Length)];
            stream.ReadExactly(bytes);
            Record("animation", animation.DisplayName, bytes);
            return bytes;
        }
        catch
        {
            _readFailed = true;
            throw;
        }
    }

    /// <summary>Records both present and missing exact-name companions using the reader's existing resolution rules.</summary>
    /// <param name="nameWithExtension">The exact DDM parser request, including .psx, .ddx, .lit, object or trigger companions.</param>
    /// <returns>The exact resolved array, or null when missing or ambiguous.</returns>
    public override byte[]? TryReadCompanion(string nameWithExtension)
    {
        EnsureReading();
        try
        {
            var bytes = _source.TryReadCompanion(nameWithExtension);
            Record("companion", nameWithExtension, bytes);
            return bytes;
        }
        catch
        {
            _readFailed = true;
            throw;
        }
    }

    /// <summary>Observes exact owner-relative detail reads without exposing a path or changing source-specific resolution.</summary>
    /// <param name="relativePath">The original relative request, including its authored detail filename.</param>
    /// <returns>The same array fingerprinted here, or the recorded missing/ambiguous result.</returns>
    public override byte[]? TryReadRelativeCompanion(string relativePath) =>
        ObserveRelativeCompanion(relativePath, () => _source.TryReadRelativeCompanion(relativePath));

    /// <summary>Records the stock artwork selected by the same disc or loose-file resolver as ordinary export.</summary>
    internal byte[]? ReadStockDeck(ThpsPsxRoster.Entry skater) =>
        ObserveRelativeCompanion(skater.DefaultDeckTexture, () => ThpsPsxInstall.ReadStockDeck(_source, skater));

    internal bool TryReadNintendoGeometryTextureParent(out byte[]? bytes)
    {
        bytes = null;
        if (_source is not ArchiveAssetSource archive || !NintendoGeometryTextureParent.TrySelect(archive, out var texture))
        {
            return false;
        }

        bytes = ObserveRelativeCompanion($"pak-texture-parent/{archive.Entry.PakParentChecksum:X8}",
            () => texture is null ? null : archive.Backend.ReadEntryBytes(texture));
        return true;
    }

    private byte[]? ObserveRelativeCompanion(string relativePath, Func<byte[]?> read)
    {
        EnsureReading();
        try
        {
            var bytes = read();
            Record("relative-companion", relativePath, bytes);
            return bytes;
        }
        catch
        {
            _readFailed = true;
            throw;
        }
    }

    /// <summary>Observes one original ordered companion search and the exact array returned to preparation.</summary>
    /// <param name="stem">Original requested basename without its candidate suffix.</param>
    /// <param name="extensions">Ordered suffixes, copied before source discovery.</param>
    /// <param name="subdirs">Ordered directories, or null to retain the source's default search policy.</param>
    /// <returns>The original result array, or null for a missing or ambiguous companion.</returns>
    /// <exception cref="NotSupportedException">Search metadata or returned bytes exceed their preparation bounds.</exception>
    public override byte[]? TryReadCompanion(string stem, IReadOnlyList<string> extensions,
        IReadOnlyList<string>? subdirs = null)
    {
        EnsureReading();
        try
        {
            var suffixes = SnapshotSearchFields(extensions);
            var directories = subdirs is null ? null : SnapshotSearchFields(subdirs);
            RecordSearchRequest("companion-search", stem, suffixes, directories);
            var bytes = _source.TryReadCompanion(stem, suffixes, directories);
            Record("companion-search-result", stem, bytes);
            return bytes;
        }
        catch
        {
            _readFailed = true;
            throw;
        }
    }

    /// <summary>Records the full companion through its existing resolver while capture consumes one bounded sequential cursor.</summary>
    /// <param name="nameWithExtension">The same exact basename used by the array companion request.</param>
    /// <param name="maximumBytes">The caller's additional extent ceiling, combined with existing thumbnail budgets.</param>
    /// <param name="cancellationToken">Cancels source opening and subsequent observed capture reads.</param>
    /// <returns>An owning cursor consumed completely before disposal, or null for the same missing/ambiguous result.</returns>
    /// <remarks>Known physical/archive extents are rejected before decoding or complete payload allocation.
    /// The v1 transcript remains exactly kind/name/Int32 length/raw bytes, including all DDX headers, gaps and tails.
    /// Custom byte-only sources keep their existing compatibility allocation before observation.</remarks>
    public override Stream? TryOpenCompanion(string nameWithExtension, long maximumBytes,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maximumBytes);
        EnsureReading();
        Stream? input = null;
        try
        {
            var limit = Math.Min(maximumBytes, Math.Min(MaximumPayloadBytes, MaximumTotalBytes - _readBytes));
            input = _source.TryOpenCompanion(nameWithExtension, limit, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (input is null)
            {
                Record("companion", nameWithExtension, null);
                return null;
            }
            var length = input.Length;
            if (length < 0 || length > limit)
            {
                throw new NotSupportedException("Model thumbnail input exceeds its bounded preparation byte budget.");
            }
            if (input.CanSeek)
            {
                input.Position = 0;
            }
            var observed = new MeshThumbnailCompanionStream(input, this, length, cancellationToken);
            BeginRecord("companion", nameWithExtension, checked((int)length));
            _companionReadPending = true;
            input = null;
            return observed;
        }
        catch (Exception failure)
        {
            _readFailed = true;
            if (input is not null)
            {
                AssetInputRetirement.RetireFailedAdmission(failure,
                    [new ExploreArchiveOwner(input)], "MeshThumbnailIdentitySource.CompanionInput");
            }
            throw;
        }
    }

    /// <summary>Appends exactly the bytes returned by the active companion cursor, without framing or copying them again.</summary>
    /// <param name="bytes">A borrowed bounded read buffer, valid only during this synchronous call.</param>
    internal void ObserveCompanionBytes(ReadOnlySpan<byte> bytes)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _token.ThrowIfCancellationRequested();
        if (_readFailed || _finished || !_companionReadPending)
        {
            throw new InvalidOperationException("The thumbnail companion transcript is not writable.");
        }
        _hash.AppendData(bytes);
    }

    /// <summary>Prevents identity publication after an original cursor read or retirement failure.</summary>
    internal void FailCompanionRead() => _readFailed = true;

    /// <summary>Closes the active transcript slot only after the original cursor has successfully retired.</summary>
    /// <param name="complete">Whether every byte of the captured original extent was observed.</param>
    internal void RetireCompanionRead(bool complete)
    {
        _companionReadPending = false;
        if (!complete)
        {
            _readFailed = true;
        }
    }

    /// <summary>Rejects texture routes that could read files outside the observed source and companion contract.</summary>
    /// <param name="explicitPath">Unsupported explicit texture override; null or whitespace retains ordinary discovery.</param>
    /// <param name="searchBuildTree">Whether the unsupported cross-build search was requested.</param>
    /// <exception cref="NotSupportedException">An explicit path or build-tree search was requested.</exception>
    internal void ValidateTextureSearch(string? explicitPath, bool searchBuildTree)
    {
        EnsureReading();
        if (!string.IsNullOrWhiteSpace(explicitPath) || searchBuildTree)
        {
            _readFailed = true;
            throw new NotSupportedException("Model thumbnails do not fingerprint explicit texture paths or build-tree searches.");
        }
    }

    /// <summary>Observes the original archive's nearest-preceding texture fallback without hiding its source type.</summary>
    /// <param name="extensions">The same ordered texture suffixes used by ordinary companion discovery.</param>
    /// <returns>The selected original array, or null when this source has no eligible archive fallback.</returns>
    /// <exception cref="NotSupportedException">Request metadata or returned bytes exceed their preparation bounds.</exception>
    internal byte[]? TryReadNearestPrecedingTexture(IReadOnlyList<string> extensions)
    {
        EnsureReading();
        try
        {
            var suffixes = SnapshotSearchFields(extensions);
            RecordSearchRequest("texture-nearest-preceding", EntryName, suffixes, null);
            var bytes = _source is ArchiveAssetSource archive
                ? MeshCompanionResolver.TryReadNearestPrecedingArchiveCompanion(archive, suffixes)
                : null;
            Record("texture-nearest-preceding-result", EntryName, bytes);
            return bytes;
        }
        catch
        {
            _readFailed = true;
            throw;
        }
    }

    /// <summary>Reads a companion's leading bytes from the original source and records exactly those bytes.</summary>
    /// <param name="nameWithExtension">The companion whose header the parser checks.</param>
    /// <param name="count">The most bytes read.</param>
    /// <param name="cancellationToken">Cancels opening and the read.</param>
    /// <returns>The leading bytes, or null for a missing or ambiguous companion.</returns>
    /// <remarks>
    ///     The decision rests on these bytes alone, so they are the complete input to record; a companion the parse then
    ///     reads whole is recorded again by that read. Before December 9, 2026 the header check went through an observed
    ///     cursor it stopped reading after 16 bytes, which counted as a failed read: no Spider-Man level, no Spider-Man 2
    ///     level and no Tony Hawk object bank got a tile.
    /// </remarks>
    public override byte[]? TryReadCompanionPrefix(string nameWithExtension, int count,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        EnsureReading();
        try
        {
            byte[]? prefix = null;
            using (var input = _source.TryOpenCompanion(nameWithExtension, long.MaxValue, cancellationToken))
            {
                if (input is not null)
                {
                    prefix = ReadPrefix(input, count, cancellationToken);
                }
            }
            Record("companion-prefix", nameWithExtension, prefix);
            return prefix;
        }
        catch
        {
            _readFailed = true;
            throw;
        }
    }

    /// <summary>Lists the original source's neighbours and records the question with the names it returned.</summary>
    /// <param name="suffix">The name ending the loader lists.</param>
    /// <returns>The original source's ordered basenames.</returns>
    /// <remarks>
    ///     A companion added, removed or renamed changes the key; each listed companion the loader then reads is recorded
    ///     by that read. A PS1 two-player bank or a bank shared by several levels takes its texture libraries from the
    ///     trigger scripts of its folder, which only a listing finds.
    /// </remarks>
    /// <exception cref="NotSupportedException">The listing exceeds the search field bounds.</exception>
    public override IReadOnlyList<string> ListCompanions(string suffix)
    {
        EnsureReading();
        try
        {
            var names = SnapshotSearchFields(_source.ListCompanions(suffix));
            RecordSearchRequest("companion-list", suffix, names, null);
            return names;
        }
        catch
        {
            _readFailed = true;
            throw;
        }
    }

    /// <summary>Answers an existence query from the original source and records the question with its answer.</summary>
    /// <param name="nameWithExtension">The companion name the parser asks about.</param>
    /// <returns>Whether the original source holds that companion.</returns>
    /// <remarks>
    ///     The answer joins the transcript as a header-only record (length zero when present, minus one when absent), so
    ///     a companion that appears or disappears changes the key. Before December 8, 2026 this query was refused, and
    ///     every PlayStation Tony Hawk skater, whose loader asks whether its companions exist, got no tile.
    /// </remarks>
    public override bool CompanionExists(string nameWithExtension)
    {
        EnsureReading();
        try
        {
            var exists = _source.CompanionExists(nameWithExtension);
            BeginRecord("companion-exists", nameWithExtension, exists ? 0 : -1);
            return exists;
        }
        catch
        {
            _readFailed = true;
            throw;
        }
    }

    /// <summary>Freezes the read transcript with independently framed source, occurrence and rendering-recipe fields.</summary>
    /// <param name="reference">Exact retained source, ancestor/leaf occurrence and path; never a generation number.</param>
    /// <param name="recipe">Invariant adapter, smoothing, material and framing recipe.</param>
    /// <param name="pixels">The requested square extent.</param>
    /// <returns>A complete persistence key, or null when identity text exceeds the cache's bound.</returns>
    /// <exception cref="InvalidOperationException">No primary was parsed, or a key was already finalized.</exception>
    internal ThumbnailCacheKey? Complete(AssetReference reference, string recipe, int pixels)
    {
        ArgumentNullException.ThrowIfNull(reference);
        ArgumentException.ThrowIfNullOrWhiteSpace(recipe);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pixels);
        EnsureReading();
        if (!_primaryRead)
        {
            throw new InvalidOperationException("Thumbnail identity requires an observed primary read.");
        }
        _finished = true;
        return MeshThumbnailContentKey.Create(reference, EntryName, recipe, pixels, _hash.GetHashAndReset(), _token);
    }

    /// <summary>Releases only private hashing state; source leases remain with the thumbnail producer.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _hash.Dispose();
        _disposed = true;
    }

    /// <summary>Copies a bounded search list so later caller changes cannot alter the recorded request.</summary>
    /// <param name="fields">Original ordered suffixes or directories.</param>
    /// <returns>A private ordered copy; strings remain immutable.</returns>
    /// <exception cref="NotSupportedException">The list exceeds the field-count bound.</exception>
    private string[] SnapshotSearchFields(IReadOnlyList<string> fields)
    {
        ArgumentNullException.ThrowIfNull(fields);
        _token.ThrowIfCancellationRequested();
        if (fields.Count > MaximumSearchFields)
        {
            throw new NotSupportedException("Model thumbnail companion search exceeds its field-count budget.");
        }
        return fields.ToArray();
    }

    /// <summary>Hashes independently framed ordered search arguments before discovery, using bounded private scratch space.</summary>
    /// <param name="kind">The ordinary or nearest-preceding discovery route.</param>
    /// <param name="stem">Original requested stem or archive entry basename.</param>
    /// <param name="extensions">Private ordered suffix copy.</param>
    /// <param name="subdirs">Private ordered directory copy; null remains distinct from an empty list.</param>
    /// <exception cref="NotSupportedException">The request exceeds the metadata byte budget.</exception>
    private void RecordSearchRequest(string kind, string stem, string[] extensions, string[]? subdirs)
    {
        long length = 64;
        AddSearchFieldLength(kind, ref length);
        AddSearchFieldLength(stem, ref length);
        foreach (var field in extensions)
        {
            AddSearchFieldLength(field, ref length);
        }
        if (subdirs is not null)
        {
            foreach (var field in subdirs)
            {
                AddSearchFieldLength(field, ref length);
            }
        }
        using var header = new MemoryStream(checked((int)length));
        using (var writer = new BinaryWriter(header, IdentityEncoding, leaveOpen: true))
        {
            writer.Write(kind);
            writer.Write(stem);
            writer.Write(extensions.Length);
            foreach (var field in extensions)
            {
                writer.Write(field);
            }
            writer.Write(subdirs?.Length ?? -1);
            if (subdirs is not null)
            {
                foreach (var field in subdirs)
                {
                    writer.Write(field);
                }
            }
        }
        _token.ThrowIfCancellationRequested();
        _hash.AppendData(header.GetBuffer().AsSpan(0, checked((int)header.Length)));
    }

    /// <summary>Checks one immutable request field before allocating or discovering companion inputs.</summary>
    /// <param name="field">An ordered request field with strict UTF-8 identity.</param>
    /// <param name="length">Accumulated scratch-space bound, including length prefixes.</param>
    /// <exception cref="NotSupportedException">The field or accumulated request exceeds its identity budget.</exception>
    private void AddSearchFieldLength(string field, ref long length)
    {
        ArgumentNullException.ThrowIfNull(field);
        _token.ThrowIfCancellationRequested();
        if (field.Length > ThumbnailCacheKey.MaximumIdentityBytes)
        {
            throw new NotSupportedException("Model thumbnail companion search exceeds its identity byte budget.");
        }
        length += 5L + IdentityEncoding.GetByteCount(field);
        if (length > ThumbnailCacheKey.MaximumIdentityBytes)
        {
            throw new NotSupportedException("Model thumbnail companion search exceeds its identity byte budget.");
        }
    }

    /// <summary>Hashes length-prefixed request fields and content, preserving missing versus present-empty companions.</summary>
    /// <param name="kind">Primary or companion read.</param>
    /// <param name="name">Exact basename used by the parser.</param>
    /// <param name="bytes">The very array returned to the parser, or null for an absent companion.</param>
    private void Record(string kind, string name, byte[]? bytes)
    {
        _token.ThrowIfCancellationRequested();
        BeginRecord(kind, name, bytes?.Length ?? -1);
        if (bytes is null)
        {
            return;
        }
        for (var offset = 0; offset < bytes.Length; offset += 64 * 1024)
        {
            _token.ThrowIfCancellationRequested();
            _hash.AppendData(bytes.AsSpan(offset, Math.Min(64 * 1024, bytes.Length - offset)));
        }
    }

    /// <summary>Appends the unchanged v1 length-prefixed record header after checking preparation and identity budgets.</summary>
    /// <param name="kind">The original primary/companion transcript kind.</param><param name="name">Exact parser request name.</param>
    /// <param name="length">The complete payload byte count, or minus one for missing input.</param>
    private void BeginRecord(string kind, string name, int length)
    {
        var count = Math.Max(length, 0);
        if (count > MaximumPayloadBytes || _readBytes + count > MaximumTotalBytes)
        {
            throw new NotSupportedException("Model thumbnail input exceeds its bounded preparation byte budget.");
        }
        _readBytes += count;
        if (IdentityEncoding.GetByteCount(name) > ThumbnailCacheKey.MaximumIdentityBytes)
        {
            throw new NotSupportedException("Model thumbnail companion name exceeds its identity budget.");
        }
        using var header = new MemoryStream();
        using (var writer = new BinaryWriter(header, IdentityEncoding, leaveOpen: true))
        {
            writer.Write(kind);
            writer.Write(name);
            writer.Write(length);
        }
        _hash.AppendData(header.GetBuffer().AsSpan(0, (int)header.Length));
    }

    /// <summary>Stops retired, failed, finalized or canceled preparation before another source read or cache publication.</summary>
    private void EnsureReading()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_readFailed)
        {
            throw new InvalidOperationException("Thumbnail identity cannot be published after a failed source read.");
        }
        if (_finished)
        {
            throw new InvalidOperationException("The thumbnail read transcript is already complete.");
        }
        if (_companionReadPending)
        {
            throw new InvalidOperationException("The previous thumbnail companion cursor has not retired.");
        }
        _token.ThrowIfCancellationRequested();
    }
}
