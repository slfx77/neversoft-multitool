using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Browsing;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Core.Formats.Texture;

/// <summary>Retains one texture scan's original source and every opened nested archive.</summary>
/// <remarks>
///     The caller drains scanning and browsing reads before disposal. Completed scans admit independent job leases;
///     source replacement cancels browsing without invalidating those leases. The final retiring reference must be
///     retained and explicitly retried if cleanup fails.
/// </remarks>
internal sealed class TextureSourceLifetime : IAsyncDisposable
{
    private readonly BrowserLease _sourceLease;
    private readonly Func<ArchiveAssetBackend, ArchiveEntry, ArchiveAssetBackend?> _openNested;
    private readonly HashSet<ArchiveAssetBackend> _backends = [];
    private readonly List<IArchiveFileSystem> _nested = [];
    private MediaInputOwner? _inputOwner;
    private bool _complete;
    private bool _disposed;

    /// <summary>Acquires source ownership before any scanning or nested opens can start.</summary>
    /// <param name="snapshot">The exact current Explore source generation.</param>
    internal TextureSourceLifetime(BrowserSnapshot snapshot)
        : this(snapshot, static (parent, entry) => parent.TryOpenNested(entry))
    {
    }

    /// <summary>Allows a controlled nested-open boundary while retaining the same real source ownership contract.</summary>
    /// <param name="snapshot">The source generation retained before opening children.</param>
    /// <param name="openNested">Opens a caller-owned child of the supplied parent and original entry.</param>
    internal TextureSourceLifetime(BrowserSnapshot snapshot,
        Func<ArchiveAssetBackend, ArchiveEntry, ArchiveAssetBackend?> openNested)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(openNested);
        _openNested = openNested;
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
            throw new ArgumentException("The scan path does not belong to the retained texture source.", nameof(path));
        }
    }

    /// <summary>Borrows the already opened archive and original entry table without reopening the root file.</summary>
    /// <returns>The legacy backend, or null for a folder, raw ROM or unsupported archive family.</returns>
    internal ArchiveAssetBackend? BorrowArchive()
    {
        EnsureScanning();
        var backend = (Snapshot.Source as ExploreArchiveSource)?.BorrowLegacyBackend();
        if (backend is not null)
        {
            _backends.Add(backend);
        }
        return backend;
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
            throw new ArgumentException("Nested texture archives require the retained parent and original entry.",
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
            throw new InvalidOperationException("Texture scanning has not completed.");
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
            throw new InvalidOperationException("Texture scanning has already completed.");
        }
    }

    /// <summary>Children always open after parents, so reverse opening order retires every dependency first.</summary>
    private void FreezeOwners()
    {
        if (_inputOwner is not null)
        {
            return;
        }
        var owners = new IAsyncDisposable[_nested.Count + 1];
        for (var i = 0; i < _nested.Count; i++)
        {
            owners[i] = new TextureArchiveOwner(_nested[_nested.Count - i - 1]);
        }
        owners[^1] = _sourceLease;
        _inputOwner = new MediaInputOwner(owners);
    }
}
