using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Core.Formats.Archives;

/// <summary>Retains an archive and its exact selected companions through independently leased extraction jobs.</summary>
/// <remarks>
///     Shared owns reference counting and retryable stream retirement. This adapter only serializes cursor use;
///     it does not copy archive bytes or borrow another browser's source. Callers retain failed disposal for retry.
/// </remarks>
internal sealed class RetainedArchiveInput : IAsyncDisposable
{
    private readonly Stream _source;
    private readonly MediaInputOwner _owner;
    private readonly Lock _admission = new();
    private readonly SemaphoreSlim _cursor = new(1, 1);
    private readonly RetainedArchiveCompanion[] _companions;
    private IReadOnlyList<(string Path, Stream Source)>? _companionSources;
    private IReadOnlyList<ArchiveEntry>? _entries;
    private bool _closing;

    /// <summary>Takes the readable, seekable stream after validating its naming path and capabilities.</summary>
    /// <param name="source">Owned only when construction succeeds; never reopened by path.</param>
    /// <param name="inputPath">Original naming and diagnostic path, independent of cursor ownership.</param>
    /// <param name="format">One of the supported ZIP, plain PRE, PKR, BON or WAD readers.</param>
    /// <param name="companions">Required ordered WAD indexes; no other reader accepts companion ownership.</param>
    internal RetainedArchiveInput(Stream source, string inputPath, ArchiveExtractionFormat format,
        IReadOnlyList<RetainedArchiveCompanion>? companions = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(inputPath);
        if (!source.CanRead || !source.CanSeek)
        {
            throw new ArgumentException("Archive input must be readable and seekable.", nameof(source));
        }
        if (format is not (ArchiveExtractionFormat.Zip or ArchiveExtractionFormat.Pre or
            ArchiveExtractionFormat.Pkr or ArchiveExtractionFormat.Bon or ArchiveExtractionFormat.Wad))
        {
            throw new ArgumentOutOfRangeException(nameof(format), format, "This archive reader requires a different input adapter.");
        }
        if (format == ArchiveExtractionFormat.Wad)
        {
            if (companions is null || companions.Count == 0)
            {
                throw new ArgumentException("A retained WAD requires its selected HED companions.", nameof(companions));
            }
        }
        else if (companions is not null)
        {
            throw new ArgumentException("This archive reader does not accept companions.", nameof(companions));
        }
        _companions = companions is null ? [] : [.. companions];
        var holders = new HashSet<RetainedArchiveCompanion>(ReferenceEqualityComparer.Instance);
        var sources = new HashSet<Stream>(ReferenceEqualityComparer.Instance) { source };
        var resources = new IAsyncDisposable[_companions.Length + 1];
        for (var index = 0; index < _companions.Length; index++)
        {
            var companion = _companions[index];
            ArgumentNullException.ThrowIfNull(companion);
            companion.ValidateForTransfer();
            if (!holders.Add(companion) || companion.OpenedSource is { } opened && !sources.Add(opened))
            {
                throw new ArgumentException("Archive resources cannot transfer the same holder or stream twice.", nameof(companions));
            }
            resources[index] = companion;
        }
        resources[^1] = source;
        CompanionPaths = Array.AsReadOnly(_companions.Select(companion => companion.Path).ToArray());
        _owner = new MediaInputOwner(resources);
        _source = source;
        InputPath = inputPath;
        Format = format;
    }

    /// <summary>Captures existing companion discovery and opens the primary before any companion listing can fail.</summary>
    /// <param name="path">The original physical archive and naming path.</param>
    /// <param name="format">The selected existing reader; WAD uses its established ordered HED discovery.</param>
    /// <param name="cancellationToken">Cancels discovery and primary admission; listing later controls companion opening.</param>
    /// <returns>The root responsible for the primary and lazy companions, ready for TryLoadListing.</returns>
    /// <remarks>Callers retain and dispose this root even if subsequent listing opens only some of its companions.</remarks>
    internal static RetainedArchiveInput Open(string path, ArchiveExtractionFormat format,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (format is not (ArchiveExtractionFormat.Zip or ArchiveExtractionFormat.Pre or
            ArchiveExtractionFormat.Pkr or ArchiveExtractionFormat.Bon or ArchiveExtractionFormat.Wad))
        {
            throw new ArgumentOutOfRangeException(nameof(format), format, "This archive reader requires a different input adapter.");
        }
        RetainedArchiveCompanion[]? companions = format == ArchiveExtractionFormat.Wad
            ? WadArchive.GetHedPaths(path, cancellationToken).Select(hedPath => new RetainedArchiveCompanion(hedPath)).ToArray()
            : null;
        cancellationToken.ThrowIfCancellationRequested();
        var source = File.OpenRead(path);
        try
        {
            return new RetainedArchiveInput(source, path, format, companions);
        }
        catch (Exception constructionFailure)
        {
            try
            {
                source.Dispose();
            }
            catch (Exception cleanupFailure)
            {
                throw new AggregateException(constructionFailure, cleanupFailure);
            }
            throw;
        }
    }

    /// <summary>The original path used only for output naming and source diagnostics.</summary>
    internal string InputPath { get; }

    /// <summary>The admitted reader; compressed PRE and other specialized routes retain their existing adapters.</summary>
    internal ArchiveExtractionFormat Format { get; }

    /// <summary>An immutable copy of the original ordered companion paths, empty for single-input readers.</summary>
    internal IReadOnlyList<string> CompanionPaths { get; }

    /// <summary>The existing machine format label used by the independent archive pane.</summary>
    internal string FormatLabel => Format switch
    {
        ArchiveExtractionFormat.Zip => "ZIP",
        ArchiveExtractionFormat.Pre => "PRE",
        ArchiveExtractionFormat.Pkr => "PKR3",
        ArchiveExtractionFormat.Bon => "BON",
        ArchiveExtractionFormat.Wad => "WAD",
        _ => throw new InvalidOperationException("Unsupported retained archive reader.")
    };

    /// <summary>The original ordered listing; callers must not mutate its entry descriptors.</summary>
    internal IReadOnlyList<ArchiveEntry> Entries => Volatile.Read(ref _entries) ??
        throw new InvalidOperationException("The retained archive has no complete listing.");

    /// <summary>Probes and lists the same retained cursor before making extraction leases available.</summary>
    /// <param name="token">Cancels admission and publication around each existing synchronous grammar.</param>
    /// <returns>False for non-ZIP magic or recognized compressed PRE; malformed supported listings still throw.</returns>
    internal bool TryLoadListing(CancellationToken token)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _closing), this);
        _cursor.Wait(token);
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _closing), this);
            if (_entries is not null)
            {
                return true;
            }
            if (Format == ArchiveExtractionFormat.Zip && !QZipArchive.IsZip(_source))
            {
                return false;
            }
            if (Format == ArchiveExtractionFormat.Pre && CompressedPreArchive.IsCompressedPre(_source))
            {
                return false;
            }
            var entries = Format switch
            {
                ArchiveExtractionFormat.Zip => QZipArchive.GetFileList(_source),
                ArchiveExtractionFormat.Pre => PreArchive.GetFileList(_source),
                ArchiveExtractionFormat.Pkr => PkrArchive.GetFileList(_source),
                ArchiveExtractionFormat.Bon => BonArchive.GetFileList(_source),
                ArchiveExtractionFormat.Wad => WadArchive.GetFileList(_source, InputPath, OpenCompanions(token), token),
                _ => throw new InvalidOperationException("Unsupported retained archive reader.")
            };
            token.ThrowIfCancellationRequested();
            Volatile.Write(ref _entries, entries.AsReadOnly());
            return true;
        }
        finally { _cursor.Release(); }
    }

    /// <summary>Captures job ownership before queueing work or replacing the selected input.</summary>
    /// <returns>A child that may finish using the cursor after this root closes admission.</returns>
    internal RetainedArchiveExtractionLease AcquireExtractionLease()
    {
        // Reference admission never waits for extraction I/O or callbacks on the mutable cursor.
        lock (_admission)
        {
            ObjectDisposedException.ThrowIf(_closing, this);
            _ = Entries;
            return new RetainedArchiveExtractionLease(this, _owner.AcquireLease());
        }
    }

    /// <summary>Closes new job admission and relinquishes the root after active cursor users finish.</summary>
    /// <returns>Actual retirement when no child remains; failed retirement is retried by the same reference.</returns>
    public async ValueTask DisposeAsync()
    {
        lock (_admission)
        {
            Volatile.Write(ref _closing, true);
        }
        await _cursor.WaitAsync().ConfigureAwait(false);
        try
        {
            await _owner.DisposeAsync().ConfigureAwait(false);
        }
        finally { _cursor.Release(); }
    }

    /// <summary>Uses the borrowed job's original stream with exclusive access through the final callback.</summary>
    /// <param name="job">The child whose admission is checked after waiting for the cursor.</param>
    /// <param name="outputDirectory">The existing extraction destination.</param>
    /// <param name="progress">The original entry-completion callback, held inside cursor ownership.</param>
    /// <param name="token">Cancels waiting and existing entry-boundary work.</param>
    internal void Extract(RetainedArchiveExtractionLease job, string outputDirectory, Action<int, int>? progress,
        CancellationToken token)
    {
        _cursor.Wait(token);
        try
        {
            job.ThrowIfClosing();
            switch (Format)
            {
                case ArchiveExtractionFormat.Zip: QZipArchive.ExtractFiles(_source, InputPath, outputDirectory, progress, token); break;
                case ArchiveExtractionFormat.Pre: PreArchive.ExtractFiles(_source, InputPath, outputDirectory, progress, token); break;
                case ArchiveExtractionFormat.Pkr: PkrArchive.ExtractFiles(_source, InputPath, outputDirectory, progress, token); break;
                case ArchiveExtractionFormat.Bon: BonArchive.ExtractFiles(_source, InputPath, outputDirectory, progress, token); break;
                case ArchiveExtractionFormat.Wad: WadArchive.ExtractFiles(_source, InputPath, OpenCompanions(token), outputDirectory, progress, token); break;
                default: throw new InvalidOperationException("Unsupported retained archive reader.");
            }
        }
        finally { _cursor.Release(); }
    }

    /// <summary>Opens each original companion under cursor exclusion and reuses that exact set for extraction.</summary>
    /// <param name="token">Cancels each admission without losing streams already captured by their holders.</param>
    /// <returns>The immutable original path/stream pairs; partially opened sets remain held for retry or retirement.</returns>
    private IReadOnlyList<(string Path, Stream Source)> OpenCompanions(CancellationToken token)
    {
        if (_companionSources is not null)
        {
            return _companionSources;
        }
        var sources = new (string Path, Stream Source)[_companions.Length];
        for (var index = 0; index < _companions.Length; index++)
        {
            var companion = _companions[index];
            sources[index] = (companion.Path, companion.Open(token));
        }
        _companionSources = Array.AsReadOnly(sources);
        return _companionSources;
    }

    /// <summary>Retires a child's Shared reference after active stream access and callbacks have drained.</summary>
    /// <param name="lease">The responsible reference, retained by its caller on retirement failure.</param>
    /// <returns>The complete retirement attempt, including final underlying stream closure when applicable.</returns>
    internal async ValueTask ReleaseLeaseAsync(MediaInputLease lease)
    {
        await _cursor.WaitAsync().ConfigureAwait(false);
        try
        {
            await lease.DisposeAsync().ConfigureAwait(false);
        }
        finally { _cursor.Release(); }
    }
}
