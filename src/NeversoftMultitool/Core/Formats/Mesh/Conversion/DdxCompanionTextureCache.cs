using System.Buffers;
using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.ExceptionServices;
using NeversoftMultitool.Core.Formats.Archives;
using Slfx77.Multitool.Core.IO;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Owns original DDX slots and lazily serves exact ordinals or legacy first-wins names.</summary>
/// <remarks>
/// The existing caller retains the asset/archive lease through preparation. Source capture, texture reads and
/// retirement are synchronous and serialized. This owner must not escape DDM material preparation;
/// returned documents retain only independently owned decoded texture bytes. Enumerating values deliberately
/// requests every retained texture. Header fields, names and entry ranges use the existing DDX parser.
/// </remarks>
internal sealed class DdxCompanionTextureCache : IReadOnlyDictionary<string, byte[]>, IDisposable
{
    /// <summary>Identifies the cached owner of failed mesh-writer, DDX cursor and snapshot retirement.</summary>
    internal const string RetirementDataKey = "DdxCompanionTextureCache.Retirement";

    private const int ReadChunkSize = 64 * 1024;
    private static readonly IReadOnlyList<IReadOnlyList<string>> RetirementOwnerStages =
    [
        [StreamingMediaProcess.RetirementDataKey],
        ["DdxCompanionTextureCache.InputRetirement"],
        ["SeekableInputSnapshot.InputRetirement"]
    ];
    private static readonly string[] PreparationKeys = ["DdxCompanionTextureCache.InputPreparationFailure"];
    private readonly SeekableInputSnapshot _snapshot;
    private readonly Dictionary<string, ArchiveEntry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, byte[]> _materialized = new(StringComparer.OrdinalIgnoreCase);
    private readonly ArchiveEntry[] _ordinalEntries;
    private readonly Dictionary<int, byte[]> _materializedOrdinals = [];
    private readonly CancellationToken _cancellationToken;
    private bool _readAdmissionClosed;
    private bool _disposed;

    /// <summary>Projects unfinished mesh writers before DDX input prerequisites without starting retirement.</summary>
    /// <param name="error">The completed failure carrying process, stage, DDX cursor, cache or snapshot ownership markers.</param>
    /// <returns>The cached ordered owner, or null when no known resource requires retirement.</returns>
    /// <exception cref="ArgumentNullException">The original failure is null.</exception>
    /// <remarks>The caller retains this owner before its original borrowed source lease and retries cleanup only after readers drain.</remarks>
    internal static IAsyncDisposable? GetRetirement(Exception error)
        => AssetInputRetirement.GetRetirement(error, RetirementDataKey, RetirementOwnerStages, PreparationKeys);

    /// <summary>Retains the completed snapshot and indexes all original table slots without allocating payload arrays.</summary>
    /// <param name="snapshot">The completed, privately owned original archive or packed retained payloads.</param>
    /// <param name="entries">All original table-slot descriptors from the catalog or completed packed capture.</param>
    /// <param name="cancellationToken">The original preparation lifetime.</param>
    /// <exception cref="OverflowException">An original entry cannot have an Int32-indexed payload array.</exception>
    private DdxCompanionTextureCache(SeekableInputSnapshot snapshot, IEnumerable<ArchiveEntry> entries,
        CancellationToken cancellationToken)
    {
        _snapshot = snapshot;
        _cancellationToken = cancellationToken;
        _ordinalEntries = entries.ToArray();
        foreach (var entry in _ordinalEntries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // Eager reads attempted allocation for duplicate and unused slots too. Retain representability
            // admission without recreating obsolete allocations or claiming identical memory-pressure failures.
            _ = checked((int)entry.Size);
            _entries.TryAdd(Path.GetFileNameWithoutExtension(entry.Name), entry);
        }
    }

    /// <summary>Gets the unique, case-insensitive stem count without loading texture payloads.</summary>
    public int Count { get { ThrowIfUnavailable(); return _entries.Count; } }

    /// <summary>Gets original first-wins stems without loading texture payloads.</summary>
    public IEnumerable<string> Keys { get { ThrowIfUnavailable(); return _entries.Keys; } }

    /// <summary>Gets lazily enumerated values; enumeration requests each retained texture.</summary>
    public IEnumerable<byte[]> Values => Keys.Select(key => this[key]);

    /// <summary>Gets a retained texture's encoded bytes, loading that entry at most once.</summary>
    /// <param name="key">The original texture stem, compared case-insensitively.</param>
    /// <returns>The independently owned original entry bytes.</returns>
    /// <exception cref="KeyNotFoundException">The texture stem is absent.</exception>
    public byte[] this[string key] => TryGetValue(key, out var value) ? value : throw new KeyNotFoundException(key);

    /// <summary>Gets how many unique encoded texture arrays preparation has actually requested.</summary>
    internal int MaterializedCount => _materialized.Count + _materializedOrdinals.Count;

    /// <summary>Captures the original eager-read input scope and closes its cursor before publishing a lazy dictionary.</summary>
    /// <param name="ownedInput">The cursor whose ownership transfers immediately, even on failure.</param>
    /// <param name="preserveCatalogReadOrder">Retains loose-file catalog-first, TOC-order payload reads and ignores gaps/tails.</param>
    /// <param name="cancellationToken">Cancels source capture, indexing and subsequent material preparation.</param>
    /// <returns>A scoped owner with no materialized texture arrays.</returns>
    /// <exception cref="InvalidDataException">Any original header, table or entry range is malformed.</exception>
    /// <exception cref="OperationCanceledException">The original lifetime is canceled.</exception>
    /// <exception cref="IOException">Source reading, private storage or input retirement fails.</exception>
    /// <remarks>
    /// Loose files validate the complete catalog first, then drain every slot in original TOC order, including
    /// duplicates, while appending every original slot to a generated snapshot. Their unread gaps and tails
    /// remain unread. Archive/byte-only sources capture the complete original input before parsing, matching
    /// their existing whole-entry read readiness. Original-source close failures retain their former using-scope
    /// precedence; any earlier preparation exception remains under Data["DdxCompanionTextureCache.InputPreparationFailure"].
    /// New temporary-owner cleanup preserves that primary failure and retains diagnostics/retryable owners in Data.
    /// No DDS decoding is performed at this boundary.
    /// </remarks>
    internal static DdxCompanionTextureCache Create(Stream ownedInput, bool preserveCatalogReadOrder,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ownedInput);
        SeekableInputSnapshot? snapshot = null;
        DdxCompanionTextureCache? cache = null;
        Exception? failure = null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            List<ArchiveEntry> entries;
            if (preserveCatalogReadOrder)
            {
                var originalEntries = ReadCatalog(ownedInput, cancellationToken);
                entries = [];
                snapshot = CaptureOrderedEntries(ownedInput, originalEntries, entries, cancellationToken);
            }
            else
            {
                if (ownedInput.CanSeek)
                {
                    ownedInput.Position = 0;
                }
                snapshot = SeekableInputSnapshot.Create(ownedInput, long.MaxValue, cancellationToken);
                entries = ReadCatalog(snapshot.Stream, cancellationToken);
            }
            cache = new DdxCompanionTextureCache(snapshot, entries, cancellationToken);
            snapshot = null;
        }
        catch (Exception error) { failure = error; }
        finally { failure = RetireSource(ownedInput, failure); }

        if (failure is not null)
        {
            failure = Retire(cache, failure);
            failure = Retire(snapshot, failure);
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
        return cache!;
    }

    /// <summary>Reads the unchanged DDX catalog through a full-extent, token-bound borrowed cursor.</summary>
    /// <param name="input">The readable, seekable loose cursor or completed private snapshot; ownership stays with preparation.</param>
    /// <param name="cancellationToken">The original generation lifetime, checked by every catalog read and seek.</param>
    /// <returns>The existing original-order catalog with the same extent validation and ignored header fields.</returns>
    /// <remarks>The borrowed cursor preserves the owner's position. Original loose payload capture explicitly
    /// seeks every TOC offset, and lazy lookup uses private ranges; neither depends on catalog advancement.</remarks>
    private static List<ArchiveEntry> ReadCatalog(Stream input, CancellationToken cancellationToken)
    {
        using var catalog = new BorrowedReadOnlyRangeStream(input, 0, input.Length, cancellationToken);
        return DdxArchive.GetFileList(catalog);
    }

    /// <summary>Captures every original slot exactly once in the existing TOC order.</summary>
    /// <param name="input">The owned loose cursor after the existing complete catalog validation.</param>
    /// <param name="originalEntries">Original offsets, sizes and names in table order.</param>
    /// <param name="capturedEntries">Receives private packed offsets only after each retained payload completes.</param>
    /// <param name="cancellationToken">Cancels read/write boundaries without publishing partial capture.</param>
    /// <returns>The completed append-only Shared snapshot, with distinct duplicate-name slots retained for ordinal lookup.</returns>
    private static SeekableInputSnapshot CaptureOrderedEntries(Stream input, IEnumerable<ArchiveEntry> originalEntries,
        List<ArchiveEntry> capturedEntries, CancellationToken cancellationToken)
        => SeekableInputSnapshot.CreateGenerated((output, token) =>
        {
            var buffer = ArrayPool<byte>.Shared.Rent(ReadChunkSize);
            try
            {
                foreach (var entry in originalEntries)
                {
                    token.ThrowIfCancellationRequested();
                    input.Seek(entry.Offset, SeekOrigin.Begin);
                    var remaining = checked((int)entry.Size);
                    var capturedOffset = output.Length;
                    while (remaining > 0)
                    {
                        token.ThrowIfCancellationRequested();
                        var requested = Math.Min(ReadChunkSize, remaining);
                        input.ReadExactly(buffer.AsSpan(0, requested));
                        token.ThrowIfCancellationRequested();
                        output.Write(buffer.AsSpan(0, requested));
                        remaining -= requested;
                    }
                    capturedEntries.Add(new ArchiveEntry { Name = entry.Name, Offset = capturedOffset, Size = entry.Size });
                }
            }
            finally { ArrayPool<byte>.Shared.Return(buffer, clearArray: true); }
        }, long.MaxValue, cancellationToken);

    /// <summary>Runs synchronous material preparation and closes snapshot admission before returning its independent result.</summary>
    /// <typeparam name="TResult">The existing prepared document or other independently owned result.</typeparam>
    /// <param name="operation">The existing material preparation borrowing this dictionary only until return.</param>
    /// <returns>The completed result after private storage has retired.</returns>
    /// <exception cref="OperationCanceledException">Cancellation is observed before or after preparation.</exception>
    /// <remarks>A primary operation failure is preserved if cleanup also fails. A result completed before
    /// retirement failure is retained under Data["DdxCompanionTextureCache.OperationResult"] without publication.</remarks>
    internal TResult Execute<TResult>(Func<IReadOnlyDictionary<string, byte[]>?, TResult> operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        TResult result = default!;
        var completed = false;
        Exception? failure = null;
        try
        {
            ThrowIfUnavailable();
            result = operation(this);
            completed = true;
            _cancellationToken.ThrowIfCancellationRequested();
        }
        catch (Exception error) { failure = error; }
        finally { failure = Retire(this, failure); }

        if (failure is not null)
        {
            if (completed && result is not null)
            {
                failure.Data["DdxCompanionTextureCache.OperationResult"] = result;
            }
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
        return result;
    }

    /// <summary>Checks a stem without allocating or reading its encoded texture.</summary>
    /// <param name="key">The case-insensitive original stem.</param>
    /// <returns>True when a first-wins entry exists.</returns>
    public bool ContainsKey(string key) { ThrowIfUnavailable(); return _entries.ContainsKey(key); }

    /// <summary>Resolves an original physical table slot without substituting a logical index or first-wins duplicate.</summary>
    /// <param name="ordinal">Physical DDX ordinal paired with the original PSX texture-header ordinal.</param>
    /// <returns>The original slot's name and independently owned encoded bytes, materialized only on demand.</returns>
    /// <exception cref="InvalidDataException">The slot is outside the retained original table.</exception>
    internal KeyValuePair<string, byte[]> GetOriginalEntry(int ordinal)
    {
        ThrowIfUnavailable();
        if ((uint)ordinal >= (uint)_ordinalEntries.Length)
        {
            throw new InvalidDataException("The original DDX texture ordinal is outside the retained table.");
        }
        var entry = _ordinalEntries[ordinal];
        var key = Path.GetFileNameWithoutExtension(entry.Name);
        if (ReferenceEquals(entry, _entries[key]))
        {
            return new KeyValuePair<string, byte[]>(key, this[key]);
        }
        if (!_materializedOrdinals.TryGetValue(ordinal, out var bytes))
        {
            bytes = ReadEntry(entry);
            _materializedOrdinals.Add(ordinal, bytes);
        }
        return new KeyValuePair<string, byte[]>(key, bytes);
    }

    /// <summary>Materializes one validated range in bounded read requests, retaining the same encoded array on repeated lookup.</summary>
    /// <param name="key">The case-insensitive original texture stem.</param>
    /// <param name="value">The independently owned entry bytes, or null when the stem is absent.</param>
    /// <returns>Whether the original first-wins catalog contains that stem.</returns>
    public bool TryGetValue(string key, [MaybeNullWhen(false)] out byte[] value)
    {
        ThrowIfUnavailable();
        if (_materialized.TryGetValue(key, out value))
        {
            return true;
        }
        if (!_entries.TryGetValue(key, out var entry))
        {
            value = null!;
            return false;
        }
        var bytes = ReadEntry(entry);
        _materialized.Add(key, bytes);
        value = bytes;
        return true;
    }

    /// <summary>Materializes exactly one already validated private range without reopening its source.</summary>
    /// <param name="entry">The retained original slot or first-wins descriptor.</param>
    /// <returns>Independently owned encoded bytes.</returns>
    private byte[] ReadEntry(ArchiveEntry entry)
    {
        var bytes = new byte[checked((int)entry.Size)];
        using var range = new BorrowedReadOnlyRangeStream(_snapshot.Stream, entry.Offset, entry.Size, _cancellationToken);
        var copied = 0;
        while (copied < bytes.Length)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            var requested = Math.Min(ReadChunkSize, bytes.Length - copied);
            var read = range.Read(bytes.AsSpan(copied, requested));
            if (read == 0)
            {
                throw new EndOfStreamException("The completed DDX snapshot ended inside a validated texture.");
            }
            copied += read;
        }
        _cancellationToken.ThrowIfCancellationRequested();
        return bytes;
    }

    /// <summary>Enumerates original first-wins pairs, requesting each value only when enumeration reaches it.</summary>
    /// <returns>A synchronous enumerator borrowing this owner until enumeration finishes.</returns>
    public IEnumerator<KeyValuePair<string, byte[]>> GetEnumerator()
    {
        ThrowIfUnavailable();
        foreach (var key in _entries.Keys)
        {
            yield return new KeyValuePair<string, byte[]>(key, this[key]);
        }
    }

    /// <summary>Enumerates the same first-wins pairs through the nongeneric dictionary interface.</summary>
    /// <returns>The synchronous typed enumerator.</returns>
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    /// <summary>Closes read admission, then retires private storage; a failed retirement can be retried.</summary>
    /// <remarks>Previously returned byte arrays remain valid; this dictionary never owns the asset/archive backend.</remarks>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _readAdmissionClosed = true;
        _snapshot.Dispose();
        _disposed = true;
        _materialized.Clear();
        _materializedOrdinals.Clear();
    }

    /// <summary>Rejects reads after retirement starts or the caller's source generation is canceled.</summary>
    /// <exception cref="ObjectDisposedException">The preparation scope has ended.</exception>
    /// <exception cref="OperationCanceledException">The original source lifetime is canceled.</exception>
    private void ThrowIfUnavailable()
    {
        ObjectDisposedException.ThrowIf(_readAdmissionClosed, this);
        _cancellationToken.ThrowIfCancellationRequested();
    }

    /// <summary>Preserves original-source using-scope close precedence while retaining any earlier preparation failure.</summary>
    /// <param name="source">The original caller-owned cursor transferred to preparation.</param>
    /// <param name="preparationFailure">An earlier catalog, payload, cancellation or private-storage failure, if any.</param>
    /// <returns>The exact source-close exception when closing fails; otherwise the unchanged preparation exception.</returns>
    private static Exception? RetireSource(Stream source, Exception? preparationFailure)
    {
        try { source.Dispose(); }
        catch (Exception closeFailure)
        {
            if (preparationFailure is not null && !ReferenceEquals(closeFailure, preparationFailure))
            {
                const string preparationKey = "DdxCompanionTextureCache.InputPreparationFailure";
                closeFailure.Data[preparationKey] = closeFailure.Data[preparationKey] is Exception previous
                    ? new AggregateException(previous, preparationFailure) : preparationFailure;
            }
            RetainFailedOwner(closeFailure, source);
            return closeFailure;
        }
        return preparationFailure;
    }

    /// <summary>Retires one owned component without replacing a primary failure, retaining failed owners for retry.</summary>
    /// <param name="owner">The privately owned original cursor, cache or incomplete snapshot.</param>
    /// <param name="failure">An original source or operation failure, if any.</param>
    /// <returns>The primary failure with cleanup diagnostics, or the first cleanup failure.</returns>
    [return: NotNullIfNotNull("failure")]
    private static Exception? Retire(IDisposable? owner, Exception? failure)
    {
        if (owner is null)
        {
            return failure;
        }
        try { owner.Dispose(); }
        catch (Exception cleanupFailure)
        {
            failure ??= cleanupFailure;
            if (!ReferenceEquals(failure, cleanupFailure))
            {
                const string failureKey = "DdxCompanionTextureCache.InputCleanupFailure";
                failure.Data[failureKey] = failure.Data[failureKey] is Exception previous
                    ? new AggregateException(previous, cleanupFailure) : cleanupFailure;
            }
            RetainFailedOwner(failure, owner);
        }
        return failure;
    }

    /// <summary>Retains each failed owned component for explicit retirement retry without discarding earlier owners.</summary>
    /// <param name="failure">The exception carrying the ownership diagnostic.</param>
    /// <param name="owner">The source, cache or temporary snapshot whose disposal failed.</param>
    private static void RetainFailedOwner(Exception failure, IDisposable owner)
    {
        const string ownerKey = "DdxCompanionTextureCache.InputRetirement";
        var owners = failure.Data[ownerKey] as List<IDisposable> ?? [];
        owners.Add(owner);
        failure.Data[ownerKey] = owners;
    }
}
