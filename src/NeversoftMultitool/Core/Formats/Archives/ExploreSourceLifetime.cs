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
    private readonly Func<ArchiveAssetBackend, ArchiveEntry, CancellationToken, ArchiveAssetBackend?> _openNested;
    private readonly Func<IArchiveFileSystem, ArchiveEntry, CancellationToken, IArchiveFileSystem?> _openNestedFileSystem;
    private readonly Dictionary<IArchiveFileSystem, ExploreArchiveOccurrence> _fileSystems =
        new(ReferenceEqualityComparer.Instance);
    private readonly List<IArchiveFileSystem> _nested = [];
    private readonly List<IDisposable> _resources = [];
    private readonly List<IAsyncDisposable> _failedInputs = [];
    private MediaInputOwner? _inputOwner;
    private bool _complete;
    private bool _disposed;

    /// <summary>Acquires source ownership before any scanning or nested opens can start.</summary>
    /// <param name="snapshot">The exact current Explore source generation.</param>
    internal ExploreSourceLifetime(BrowserSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        _openNested = static (parent, entry, token) => parent.TryOpenNested(entry, token);
        _openNestedFileSystem = static (parent, entry, token) => parent.TryOpenNested(entry, token);
        _sourceLease = snapshot.AcquireLease();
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
        _openNested = (parent, entry, _) => openNested(parent, entry);
        _openNestedFileSystem = openNestedFileSystem is null
            ? static (parent, entry, token) => parent.TryOpenNested(entry, token)
            : (parent, entry, _) => openNestedFileSystem(parent, entry);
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

    /// <summary>Opens a cartridge under the selected folder and retains its carved inputs for the catalog.</summary>
    internal ArchiveAssetBackend? OpenFolderGbaCartridge(string path, CancellationToken token)
        => OpenFolderArchive(path, token, ".gba", ArchiveAssetType.Gba);

    /// <summary>Retains a physical archive inside the selected directory, including its original entry identities.</summary>
    internal ArchiveAssetBackend? OpenFolderArchive(string path, CancellationToken token, string extension,
        params ArchiveAssetType[] admittedTypes)
    {
        var fullPath = ResolveFolderArchive(path, token);
        if (!Path.GetExtension(fullPath).Equals(extension, StringComparison.OrdinalIgnoreCase)) return null;
        var backend = ArchiveAssetBackend.TryOpen(fullPath);
        if (backend is null) return null;
        if (!admittedTypes.Contains(backend.Type))
        {
            backend.FileSystem.Dispose();
            return null;
        }
        RegisterFolderArchive(backend.FileSystem, fullPath);
        token.ThrowIfCancellationRequested();
        return backend;
    }

    /// <summary>Retains a physical archive of any family inside the selected directory, for browsing its entries.</summary>
    /// <param name="path">The physical archive inside the selected folder.</param>
    /// <param name="token">Cancels opening; an archive already opened stays registered for retirement.</param>
    /// <returns>The retained filesystem, or null when the file is not an archive the archive filesystem opens.</returns>
    /// <remarks>
    ///     The same checks and entry identities as <see cref="OpenFolderArchive" />, without its extension and legacy
    ///     family gates, so every family <see cref="ArchiveFileSystem.TryOpen(string)" /> reads can be browsed.
    /// </remarks>
    /// <exception cref="InvalidOperationException">The source is not a folder, or scanning has completed.</exception>
    /// <exception cref="ArgumentException">The path lies outside the selected folder.</exception>
    /// <exception cref="ObjectDisposedException">Retirement has begun.</exception>
    /// <exception cref="OperationCanceledException">Opening or the browsing generation was canceled.</exception>
    internal IArchiveFileSystem? OpenFolderFileSystem(string path, CancellationToken token)
    {
        var fullPath = ResolveFolderArchive(path, token);
        var fileSystem = ArchiveFileSystem.TryOpen(fullPath);
        if (fileSystem is null)
        {
            return null;
        }

        RegisterFolderArchive(fileSystem, fullPath);
        token.ThrowIfCancellationRequested();
        return fileSystem;
    }

    /// <summary>Checks the scan state and that a physical archive lies inside the selected folder.</summary>
    /// <param name="path">The physical archive path.</param>
    /// <param name="token">Cancels before anything is opened.</param>
    /// <returns>The archive's full path.</returns>
    private string ResolveFolderArchive(string path, CancellationToken token)
    {
        EnsureScanning();
        token.ThrowIfCancellationRequested();
        if (Snapshot.Source is not FolderAssetSource folder)
        {
            throw new InvalidOperationException("A folder must be selected to open an archive from it.");
        }

        var fullPath = Path.GetFullPath(path);
        var relative = Path.GetRelativePath(new Uri(folder.Id).LocalPath, fullPath);
        // AssetReference enforces that this physical file is inside the selected folder.
        _ = new AssetReference(folder.Id, relative);
        return fullPath;
    }

    /// <summary>Takes ownership of a physical archive opened from the selected folder and captures its entry table.</summary>
    /// <param name="fileSystem">The newly opened archive, retired with this scan.</param>
    /// <param name="fullPath">Its full path, which identifies its entries' source.</param>
    private void RegisterFolderArchive(IArchiveFileSystem fileSystem, string fullPath)
    {
        _nested.Add(fileSystem);
        // Opening the same file directly or from its install folder gives its entries the same identities.
        _fileSystems.Add(fileSystem, new ExploreArchiveOccurrence(
            new ExploreArchiveEntryIndex(new Uri(fullPath).AbsoluteUri, fileSystem.Entries)));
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
            RegisterRoot(backend.FileSystem);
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
        RegisterRoot(fileSystem);
        return fileSystem;
    }

    /// <summary>Retains the root's already captured original table whichever borrowing API the workflow uses.</summary>
    /// <param name="fileSystem">The exact root filesystem supplied by the existing Explore source.</param>
    private void RegisterRoot(IArchiveFileSystem fileSystem)
    {
        if (!_fileSystems.ContainsKey(fileSystem))
        {
            var source = (ExploreArchiveSource)Snapshot.Source;
            _fileSystems.Add(fileSystem, new ExploreArchiveOccurrence(source.BorrowEntryIndex(fileSystem)));
        }
    }

    /// <summary>Returns the original unfiltered entry table retained when a filesystem first joined this scan.</summary>
    /// <param name="fileSystem">The exact root or child filesystem borrowed by this scan.</param>
    /// <returns>The captured entry objects, names and original table ordinals.</returns>
    /// <exception cref="ArgumentException">The filesystem was not borrowed or opened by this scan.</exception>
    internal ExploreArchiveEntryIndex GetEntryIndex(IArchiveFileSystem fileSystem)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);
        EnsureScanning();
        if (!_fileSystems.TryGetValue(fileSystem, out var occurrence))
        {
            throw new ArgumentException("The filesystem does not belong to this Explore scan.", nameof(fileSystem));
        }
        return occurrence.Index;
    }

    /// <summary>Identifies the original retained entry occurrence during scanning or after current scan publication.</summary>
    /// <param name="source">A borrowed backend wrapping a retained filesystem and its exact original entry.</param>
    /// <returns>The existing root reference or a nested reference qualified by every ancestor table ordinal.</returns>
    /// <remarks>
    ///     Nested references are presentation identities, not stream requests supported by the root asset source.
    ///     Callers retain a lease while reading the entry and use this method only while browsing remains current.
    /// </remarks>
    /// <exception cref="ArgumentException">The filesystem or entry is foreign, or the entry occupies several slots.</exception>
    /// <exception cref="InvalidOperationException">A captured entry or ancestor name has changed.</exception>
    /// <exception cref="ObjectDisposedException">Source retirement has begun.</exception>
    /// <exception cref="OperationCanceledException">The browsing source has been replaced.</exception>
    internal AssetReference GetReference(ArchiveAssetSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return GetReference(source.Backend.FileSystem, source.Entry);
    }

    /// <summary>Identifies an original retained entry of any archive family this scan borrowed or opened.</summary>
    /// <param name="fileSystem">The exact root or nested filesystem retained by this scan.</param>
    /// <param name="entry">An exact original entry object of that filesystem.</param>
    /// <returns>The existing root reference or a nested reference qualified by every ancestor table ordinal.</returns>
    /// <remarks>
    ///     Valid during scanning and after the scan completed, while browsing remains current; it opens and registers
    ///     nothing. Callers retain a lease while reading the entry.
    /// </remarks>
    /// <exception cref="ArgumentException">The filesystem or entry is foreign, or the entry occupies several slots.</exception>
    /// <exception cref="InvalidOperationException">A captured entry or ancestor name has changed.</exception>
    /// <exception cref="ObjectDisposedException">Source retirement has begun.</exception>
    /// <exception cref="OperationCanceledException">The browsing source has been replaced.</exception>
    internal AssetReference GetReference(IArchiveFileSystem fileSystem, ArchiveEntry entry)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);
        ArgumentNullException.ThrowIfNull(entry);
        EnsureCurrent();
        if (!_fileSystems.TryGetValue(fileSystem, out var occurrence))
        {
            throw new ArgumentException("The entry's archive does not belong to this Explore scan.", nameof(fileSystem));
        }

        return occurrence.GetReference(entry);
    }

    /// <summary>Opens any supported nested archive and registers ownership before observing cancellation again.</summary>
    /// <param name="parent">The original filesystem already retained by this scan.</param>
    /// <param name="entry">An exact original entry object belonging to that filesystem.</param>
    /// <param name="cancellationToken">Cancels further scanning without discarding opened child ownership.</param>
    /// <returns>The retained child filesystem, or null when the entry is not an openable nested archive.</returns>
    /// <remarks>The filesystem's existing nesting limit remains authoritative. Request and generation tokens are
    /// linked only during admission. Children retire before their parents and admitted jobs retain independent leases.</remarks>
    internal IArchiveFileSystem? OpenNested(IArchiveFileSystem parent, ArchiveEntry entry,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var index = GetEntryIndex(parent);
        cancellationToken.ThrowIfCancellationRequested();
        var parentOccurrence = _fileSystems[parent];
        _ = parentOccurrence.GetReference(entry);
        var ordinal = index.GetOrdinal(entry);
        using var admission = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, Snapshot.CancellationToken);
        var child = _openNestedFileSystem(parent, entry, admission.Token);
        if (child is not null)
        {
            RegisterChild(child, parentOccurrence, ordinal);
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
        if (!_fileSystems.TryGetValue(parent.FileSystem, out var parentOccurrence))
        {
            throw new ArgumentException("Nested Explore archives require the retained parent and original entry.",
                nameof(entry));
        }
        _ = parentOccurrence.GetReference(entry);
        var ordinal = parentOccurrence.Index.GetOrdinal(entry);
        using var admission = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, Snapshot.CancellationToken);
        var child = _openNested(parent, entry, admission.Token);
        if (child is not null)
        {
            RegisterChild(child.FileSystem, parentOccurrence, ordinal);
        }
        cancellationToken.ThrowIfCancellationRequested();
        Snapshot.CancellationToken.ThrowIfCancellationRequested();
        return child;
    }

    /// <summary>Registers child cleanup before capturing its entry index and ancestry, including failed preparations.</summary>
    /// <param name="child">The newly opened child whose ownership has transferred from the archive opener.</param>
    /// <param name="parent">The captured containing archive occurrence.</param>
    /// <param name="parentOrdinal">The original parent table slot that supplied this child.</param>
    private void RegisterChild(IArchiveFileSystem child, ExploreArchiveOccurrence parent, int parentOrdinal)
    {
        if (_fileSystems.ContainsKey(child))
        {
            throw new InvalidOperationException("An already retained filesystem cannot be registered as another child occurrence.");
        }
        _nested.Add(child);
        _fileSystems.Add(child, new ExploreArchiveOccurrence(
            new ExploreArchiveEntryIndex(parent.Index.SourceId, child.Entries), parent, parentOrdinal));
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

    /// <summary>Retains failed decoder input after scan workers drain, including a canceled source generation.</summary>
    /// <param name="input">The completed failure's retry owner, which must settle before nested archives and the source.</param>
    /// <remarks>This is retirement bookkeeping, not new source admission. The caller serializes it after all scan
    /// workers settle and before source disposal or successful scan publication freezes owners.</remarks>
    /// <exception cref="ArgumentNullException">The input owner is null.</exception>
    /// <exception cref="InvalidOperationException">The source owner graph has already frozen.</exception>
    /// <exception cref="ObjectDisposedException">Source retirement has begun.</exception>
    internal void RetainFailedInput(IAsyncDisposable input)
    {
        ArgumentNullException.ThrowIfNull(input);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_inputOwner is not null)
        {
            throw new InvalidOperationException("Explore input ownership has already frozen.");
        }
        _failedInputs.Add(input);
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
        EnsureCurrent();
        if (_complete)
        {
            throw new InvalidOperationException("Explore scanning has already completed.");
        }
    }

    /// <summary>Rejects browsing identity and scan access after cancellation or source retirement without affecting job leases.</summary>
    private void EnsureCurrent()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Snapshot.CancellationToken.ThrowIfCancellationRequested();
    }

    /// <summary>Retires dependent resources first, then children before parents, then the original source lease.</summary>
    private void FreezeOwners()
    {
        if (_inputOwner is not null)
        {
            return;
        }
        var owners = new IAsyncDisposable[_failedInputs.Count + _resources.Count + _nested.Count + 1];
        for (var i = 0; i < _failedInputs.Count; i++)
        {
            owners[i] = _failedInputs[_failedInputs.Count - i - 1];
        }
        for (var i = 0; i < _resources.Count; i++)
        {
            owners[_failedInputs.Count + i] = new ExploreArchiveOwner(_resources[_resources.Count - i - 1]);
        }
        for (var i = 0; i < _nested.Count; i++)
        {
            owners[_failedInputs.Count + _resources.Count + i] = new ExploreArchiveOwner(_nested[_nested.Count - i - 1]);
        }
        owners[^1] = _sourceLease;
        _inputOwner = new MediaInputOwner(owners);
    }
}
