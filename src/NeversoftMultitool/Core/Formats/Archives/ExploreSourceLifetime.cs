using NeversoftMultitool.Core.Formats.ArchiveFs;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Browsing;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Core.Formats.Archives;

/// <summary>Retains one Explore scan's original source, nested archives and dependent decoder resources.</summary>
/// <remarks>
///     The caller drains scanning and browsing reads before disposal. Completed scans admit independent job leases;
///     source replacement cancels browsing without invalidating those leases. The final retiring reference must be
///     retained and explicitly retried if cleanup fails. Registered resources retire before nested archives and the
///     original source; each group retires in reverse registration or opening order.
/// </remarks>
internal sealed class ExploreSourceLifetime : IAsyncDisposable
{
    private readonly BrowserLease _sourceLease;
    private readonly Func<ArchiveAssetBackend, ArchiveEntry, ArchiveAssetBackend?> _openNested;
    private readonly Func<IArchiveFileSystem, ArchiveEntry, IArchiveFileSystem?> _openNestedFileSystem;
    private readonly HashSet<ArchiveAssetBackend> _backends = [];
    private readonly Dictionary<IArchiveFileSystem, ExploreArchiveEntryIndex> _fileSystems =
        new(ReferenceEqualityComparer.Instance);
    private readonly List<IArchiveFileSystem> _nested = [];
    private readonly List<IDisposable> _resources = [];
    private MediaInputOwner? _inputOwner;
    private bool _complete;
    private bool _disposed;

    /// <summary>Acquires source ownership before any scanning or nested opens can start.</summary>
    /// <param name="snapshot">The exact current Explore source generation.</param>
    internal ExploreSourceLifetime(BrowserSnapshot snapshot)
        : this(snapshot, static (ArchiveAssetBackend parent, ArchiveEntry entry) => parent.TryOpenNested(entry))
    {
    }

    /// <summary>Allows a controlled nested-open boundary while retaining the same real source ownership contract.</summary>
    /// <param name="snapshot">The source generation retained before opening children.</param>
    /// <param name="openNested">Opens a caller-owned child of the supplied parent and original entry.</param>
    /// <param name="openNestedFileSystem">Optionally controls full-family child opening independently of the legacy adapter.</param>
    internal ExploreSourceLifetime(BrowserSnapshot snapshot,
        Func<ArchiveAssetBackend, ArchiveEntry, ArchiveAssetBackend?> openNested,
        Func<IArchiveFileSystem, ArchiveEntry, IArchiveFileSystem?>? openNestedFileSystem = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(openNested);
        _openNested = openNested;
        _openNestedFileSystem = openNestedFileSystem ?? (static (parent, entry) => parent.TryOpenNested(entry));
        _sourceLease = snapshot.AcquireLease();
    }

    /// <summary>The original source generation; its token governs browsing, not admitted jobs.</summary>
    internal BrowserSnapshot Snapshot => _sourceLease.Snapshot;

    /// <summary>Rejects a scan path that does not belong to this owner's exact source.</summary>
    /// <param name="path">The folder or physical container selected for scanning.</param>
    /// <param name="directory">Whether the scan enumerates a loose folder.</param>
    internal void ValidateScanSource(string path, bool directory)
    {
        EnsureScanning();
        var source = Snapshot.Source;
        var fullPath = Path.GetFullPath(path);
        var expectedId = new Uri(directory
            ? Path.TrimEndingDirectorySeparator(fullPath) + Path.DirectorySeparatorChar
            : fullPath).AbsoluteUri;
        if ((directory ? source is not FolderAssetSource : source is not ExploreArchiveSource)
            || !source.PathComparer.Equals(source.Id, expectedId))
        {
            throw new ArgumentException("The scan path does not belong to the retained Explore source.", nameof(path));
        }
    }

    /// <summary>Borrows the already opened archive and original entry table without reopening the root file.</summary>
    /// <returns>The legacy backend, or null for a folder, raw ROM or unsupported archive family.</returns>
    internal ArchiveAssetBackend? BorrowArchive()
    {
        return BorrowArchive(includeCut: false, includeZip: false);
    }

    /// <summary>Borrows the original root with explicit CUT and ZIP admission and registers it for nested opens.</summary>
    /// <param name="includeCut">Allows CUT after the workflow has applied its physical-container gate.</param>
    /// <param name="includeZip">Allows ZIP without changing the default enumerable archive set.</param>
    /// <returns>A backend over the original filesystem and entries, or null for an excluded or nonarchive input.</returns>
    internal ArchiveAssetBackend? BorrowArchive(bool includeCut, bool includeZip)
    {
        EnsureScanning();
        var backend = (Snapshot.Source as ExploreArchiveSource)?.BorrowBackend(includeCut, includeZip);
        if (backend is not null)
        {
            _backends.Add(backend);
        }
        return backend;
    }

    /// <summary>Borrows the complete original archive filesystem and captures its original entry index.</summary>
    /// <returns>The retained filesystem, or null for a loose folder or a nonenumerable input.</returns>
    internal IArchiveFileSystem? BorrowFileSystem()
    {
        EnsureScanning();
        if (Snapshot.Source is not ExploreArchiveSource source || source.BorrowFileSystem() is not { } fileSystem)
        {
            return null;
        }
        _fileSystems.TryAdd(fileSystem, source.BorrowEntryIndex(fileSystem));
        return fileSystem;
    }

    /// <summary>Returns the original unfiltered entry table retained when a filesystem first joined this scan.</summary>
    /// <param name="fileSystem">The exact root or child filesystem borrowed by this scan.</param>
    /// <returns>The captured entry objects, names and original table ordinals.</returns>
    /// <exception cref="ArgumentException">The filesystem was not borrowed or opened by this scan.</exception>
    internal ExploreArchiveEntryIndex GetEntryIndex(IArchiveFileSystem fileSystem)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);
        EnsureScanning();
        if (!_fileSystems.TryGetValue(fileSystem, out var index))
        {
            throw new ArgumentException("The filesystem does not belong to this Explore scan.", nameof(fileSystem));
        }
        return index;
    }

    /// <summary>Opens any supported nested archive and registers ownership before observing cancellation again.</summary>
    /// <param name="parent">The original filesystem already retained by this scan.</param>
    /// <param name="entry">An exact original entry object belonging to that filesystem.</param>
    /// <param name="cancellationToken">Cancels further scanning without discarding opened child ownership.</param>
    /// <returns>The retained child filesystem, or null when the entry is not an openable nested archive.</returns>
    /// <remarks>The filesystem's existing nesting limit remains authoritative. Children retire before their parents.</remarks>
    internal IArchiveFileSystem? OpenNested(IArchiveFileSystem parent, ArchiveEntry entry,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var index = GetEntryIndex(parent);
        cancellationToken.ThrowIfCancellationRequested();
        _ = index.GetEntry(index.GetOrdinal(entry));
        var child = _openNestedFileSystem(parent, entry);
        if (child is not null)
        {
            _nested.Add(child);
            _fileSystems.Add(child, new ExploreArchiveEntryIndex(Snapshot.Source.Id, child.Entries));
        }
        cancellationToken.ThrowIfCancellationRequested();
        Snapshot.CancellationToken.ThrowIfCancellationRequested();
        return child;
    }

    /// <summary>Registers a newly opened child before checking cancellation again, preserving failed-scan cleanup.</summary>
    /// <param name="parent">An original backend already retained by this scan.</param>
    /// <param name="entry">An exact original entry object from that backend.</param>
    /// <param name="cancellationToken">Cancels further scanning while preserving ownership of opened resources.</param>
    /// <returns>The owned nested backend, or null when the entry is not a supported archive.</returns>
    internal ArchiveAssetBackend? OpenNested(ArchiveAssetBackend parent, ArchiveEntry entry,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(parent);
        ArgumentNullException.ThrowIfNull(entry);
        EnsureScanning();
        cancellationToken.ThrowIfCancellationRequested();
        if (!_backends.Contains(parent) || !parent.Entries.Any(candidate => ReferenceEquals(candidate, entry)))
        {
            throw new ArgumentException("Nested Explore archives require the retained parent and original entry.",
                nameof(entry));
        }

        var child = _openNested(parent, entry);
        if (child is not null)
        {
            _nested.Add(child.FileSystem);
            _backends.Add(child);
        }
        cancellationToken.ThrowIfCancellationRequested();
        Snapshot.CancellationToken.ThrowIfCancellationRequested();
        return child;
    }

    /// <summary>Takes ownership of a scan resource that depends on this source or its nested archives.</summary>
    /// <param name="resource">A caller-owned decoder session or other resource, registered exactly once.</param>
    /// <remarks>
    ///     The caller retains ownership until this method returns successfully. Register during scanning, even when
    ///     the resource is populated lazily after publication. Drain all users before disposing this owner or its final
    ///     job lease. Resources retire in reverse registration order before any nested archive or source lease.
    /// </remarks>
    /// <exception cref="ArgumentNullException">The resource is null.</exception>
    /// <exception cref="InvalidOperationException">Scanning has completed.</exception>
    /// <exception cref="ObjectDisposedException">Retirement has begun.</exception>
    /// <exception cref="OperationCanceledException">The browsing generation has been canceled.</exception>
    internal void RegisterResource(IDisposable resource)
    {
        ArgumentNullException.ThrowIfNull(resource);
        EnsureScanning();
        _resources.Add(resource);
    }

    /// <summary>Freezes a successfully drained scan before its rows are published or jobs admitted.</summary>
    internal void CompleteScan()
    {
        EnsureScanning();
        FreezeOwners();
        _complete = true;
    }

    /// <summary>Retains all original inputs for an admitted job with its own independent cancellation token.</summary>
    /// <returns>A shared input lease whose final cleanup remains retryable on that same handle.</returns>
    internal MediaInputLease AcquireLease()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Snapshot.CancellationToken.ThrowIfCancellationRequested();
        if (!_complete)
        {
            throw new InvalidOperationException("Explore scanning has not completed.");
        }
        return _inputOwner!.AcquireLease();
    }

    /// <summary>Closes admission and retires complete or partial scans, retaining failed cleanup for explicit retry.</summary>
    /// <returns>Ordered retirement if no jobs remain; otherwise the last job lease owns retirement.</returns>
    public ValueTask DisposeAsync()
    {
        _disposed = true;
        FreezeOwners();
        return _inputOwner!.DisposeAsync();
    }

    /// <summary>Checks scan state; the caller serializes scanning, publication and source retirement.</summary>
    private void EnsureScanning()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Snapshot.CancellationToken.ThrowIfCancellationRequested();
        if (_complete)
        {
            throw new InvalidOperationException("Explore scanning has already completed.");
        }
    }

    /// <summary>Retires dependent resources first, then children before parents, then the original source lease.</summary>
    private void FreezeOwners()
    {
        if (_inputOwner is not null)
        {
            return;
        }
        var owners = new IAsyncDisposable[_resources.Count + _nested.Count + 1];
        for (var i = 0; i < _resources.Count; i++)
        {
            owners[i] = new ExploreArchiveOwner(_resources[_resources.Count - i - 1]);
        }
        for (var i = 0; i < _nested.Count; i++)
        {
            owners[_resources.Count + i] = new ExploreArchiveOwner(_nested[_nested.Count - i - 1]);
        }
        owners[^1] = _sourceLease;
        _inputOwner = new MediaInputOwner(owners);
    }
}
