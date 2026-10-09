using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Core.Formats.Archives;

/// <summary>Retains one single-file archive cursor through independently leased extraction jobs.</summary>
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
    private IReadOnlyList<ArchiveEntry>? _entries;
    private bool _closing;

    /// <summary>Takes the readable, seekable stream after validating its naming path and capabilities.</summary>
    /// <param name="source">Owned only when construction succeeds; never reopened by path.</param>
    /// <param name="inputPath">Original naming and diagnostic path, independent of cursor ownership.</param>
    /// <param name="format">One of the supported single-input ZIP, plain PRE, PKR or BON readers.</param>
    internal RetainedArchiveInput(Stream source, string inputPath, ArchiveExtractionFormat format)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(inputPath);
        if (!source.CanRead || !source.CanSeek)
        {
            throw new ArgumentException("Archive input must be readable and seekable.", nameof(source));
        }
        if (format is not (ArchiveExtractionFormat.Zip or ArchiveExtractionFormat.Pre or
            ArchiveExtractionFormat.Pkr or ArchiveExtractionFormat.Bon))
        {
            throw new ArgumentOutOfRangeException(nameof(format), format, "This archive reader requires a different input adapter.");
        }
        _source = source;
        InputPath = inputPath;
        Format = format;
        _owner = new MediaInputOwner(source);
    }

    /// <summary>The original path used only for output naming and source diagnostics.</summary>
    internal string InputPath { get; }

    /// <summary>The admitted reader; companion and compressed-PRE routes retain their existing adapters.</summary>
    internal ArchiveExtractionFormat Format { get; }

    /// <summary>The existing machine format label used by the independent archive pane.</summary>
    internal string FormatLabel => Format switch
    {
        ArchiveExtractionFormat.Zip => "ZIP",
        ArchiveExtractionFormat.Pre => "PRE",
        ArchiveExtractionFormat.Pkr => "PKR3",
        ArchiveExtractionFormat.Bon => "BON",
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
                default: throw new InvalidOperationException("Unsupported retained archive reader.");
            }
        }
        finally { _cursor.Release(); }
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
