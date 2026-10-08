using System.Runtime.CompilerServices;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using Slfx77.Multitool.Core.Assets;
using SharedAssetEntry = Slfx77.Multitool.Core.Assets.AssetEntry;

namespace NeversoftMultitool.Core.Formats;

/// <summary>Adapts native archive metadata and payloads to the shared browsing lifetime contract.</summary>
public sealed class ExploreArchiveSource : IAssetSource
{
    private readonly IArchiveFileSystem? _archive;
    private readonly Lazy<ArchiveAssetBackend?> _legacyBackend;
    private readonly ExploreArchiveEntryIndex _entryIndex;
    private readonly string _path;
    private readonly Lock _disposeGate = new();
    private volatile bool _closed;
    private Task? _disposeTask;
    private int _disposeThreadId;

    /// <summary>Opens a game container while retaining raw ROM input for format-specific native scanners.</summary>
    /// <param name="path">An existing archive or ROM path.</param>
    /// <remarks>Captures original entry objects and names before any workflow can borrow the table. A failed capture closes the newly opened archive.</remarks>
    public ExploreArchiveSource(string path) : this(path, null, openFromPath: true)
    {
    }

    /// <summary>Takes ownership of an already opened root archive after validating its source path.</summary>
    /// <param name="path">The source path used for stable identity and display metadata.</param>
    /// <param name="archive">The root filesystem whose cleanup ownership transfers to this source.</param>
    /// <remarks>A failed entry capture closes the transferred archive; invalid arguments leave ownership with the caller.</remarks>
    internal ExploreArchiveSource(string path, IArchiveFileSystem archive)
        : this(path, archive, openFromPath: false)
    {
    }

    /// <summary>Initializes source metadata before opening or accepting ownership of its archive.</summary>
    /// <param name="path">The path used for the source identity.</param>
    /// <param name="archive">The preopened filesystem, required when opening from the path is disabled.</param>
    /// <param name="openFromPath">Whether to open the validated path instead of accepting a provided archive.</param>
    private ExploreArchiveSource(string path, IArchiveFileSystem? archive, bool openFromPath)
    {
        if (!openFromPath)
        {
            ArgumentNullException.ThrowIfNull(archive);
        }

        _path = Path.GetFullPath(path);
        Id = new Uri(_path).AbsoluteUri;
        DisplayName = Path.GetFileName(_path);
        _archive = openFromPath ? OpenExistingArchive(_path) : archive;
        try
        {
            _entryIndex = new ExploreArchiveEntryIndex(Id, _archive?.Entries ?? []);
            _legacyBackend = new Lazy<ArchiveAssetBackend?>(CreateLegacyBackend);
        }
        catch
        {
            _archive?.Dispose();
            throw;
        }
    }

    /// <summary>Preserves the public path constructor's existence check before opening archive resources.</summary>
    /// <param name="path">The normalized full source path.</param>
    /// <returns>The opened archive, or null for supported raw input handling.</returns>
    private static IArchiveFileSystem? OpenExistingArchive(string path)
    {
        if (!File.Exists(path))
        {
            throw new FileNotFoundException("The Explore source does not exist.", path);
        }

        return ArchiveFileSystem.TryOpen(path);
    }

    /// <inheritdoc />
    public string Id { get; }

    /// <inheritdoc />
    public string DisplayName { get; }

    /// <inheritdoc />
    public StringComparer PathComparer => StringComparer.OrdinalIgnoreCase;

    /// <summary>Returns one legacy adapter borrowing this source's already opened archive filesystem.</summary>
    /// <returns>The retained borrowed backend, or null for raw inputs and nonlegacy archive types.</returns>
    /// <exception cref="ObjectDisposedException">This source has been disposed.</exception>
    /// <remarks>Callers retain this source's BrowserLease until scanning, previewing or conversion has finished; only this source disposes the filesystem.</remarks>
    internal ArchiveAssetBackend? BorrowLegacyBackend()
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        return _legacyBackend.Value;
    }

    /// <summary>Borrows the original archive with independent CUT and ZIP opt-ins, without reopening its path.</summary>
    /// <param name="includeCut">Allows CUT after the workflow has applied its physical-container gate.</param>
    /// <param name="includeZip">Allows ZIP without admitting DDX, BON or other excluded families.</param>
    /// <returns>The cached legacy backend, an opted-in wrapper over the same filesystem and entries, or null.</returns>
    /// <exception cref="ObjectDisposedException">This source has been disposed.</exception>
    /// <remarks>The caller retains this source's BrowserLease; only this source disposes the root filesystem.</remarks>
    internal ArchiveAssetBackend? BorrowBackend(bool includeCut, bool includeZip)
    {
        var legacy = BorrowLegacyBackend();
        return legacy ?? (_archive is null ? null : ArchiveAssetBackend.TryBorrow(_archive, includeCut, includeZip));
    }

    /// <summary>Borrows the complete original archive filesystem without applying the legacy tab format filter.</summary>
    /// <returns>The retained filesystem, or null for an input that has no enumerable archive.</returns>
    /// <exception cref="ObjectDisposedException">This source has been disposed.</exception>
    /// <remarks>The caller retains the matching BrowserLease; only this source disposes the root filesystem.</remarks>
    internal IArchiveFileSystem? BorrowFileSystem()
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        return _archive;
    }

    /// <summary>Borrows the captured original table for the exact root filesystem, independent of later list ordering.</summary>
    /// <param name="fileSystem">The root filesystem retained by the caller's source lease.</param>
    /// <returns>The original entry index, which owns no payload resources.</returns>
    /// <exception cref="ArgumentException">The filesystem belongs to another source.</exception>
    /// <exception cref="ObjectDisposedException">This source has been disposed.</exception>
    internal ExploreArchiveEntryIndex BorrowEntryIndex(IArchiveFileSystem fileSystem)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);
        ObjectDisposedException.ThrowIf(_closed, this);
        if (!ReferenceEquals(_archive, fileSystem))
        {
            throw new ArgumentException("The filesystem belongs to a different Explore archive source.", nameof(fileSystem));
        }
        return _entryIndex;
    }

    /// <summary>Checks the actual filesystem and original entry occurrence without resolving names or paths.</summary>
    /// <param name="source">The archive entry source captured by an application workflow.</param>
    /// <returns>True only for this filesystem and an entry object in its original table.</returns>
    /// <exception cref="ArgumentNullException">The entry source is null.</exception>
    /// <exception cref="ObjectDisposedException">This source has been disposed.</exception>
    /// <remarks>A cached reference-identity ordinal index makes subsequent checks independent of archive size. Callers hold the matching source lease while validating and reading.</remarks>
    internal bool Owns(ArchiveAssetSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        ObjectDisposedException.ThrowIf(_closed, this);
        return ReferenceEquals(_archive, source.Backend.FileSystem) && _entryIndex.Contains(source.Entry);
    }

    /// <summary>Identifies an original archive occurrence while preserving its logical path and actual source ownership.</summary>
    /// <param name="source">The workflow's original archive entry source, independent of displayed or filtered row indices.</param>
    /// <returns>A stable occurrence-qualified reference belonging to this Explore source.</returns>
    /// <exception cref="ArgumentNullException">The entry source is null.</exception>
    /// <exception cref="ArgumentException">The filesystem or entry is foreign, or the original object occupies several table slots.</exception>
    /// <exception cref="ObjectDisposedException">This source has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The original entry name changed after source capture.</exception>
    /// <remarks>Callers retain the matching source lease. Names and table order are captured once; payload metadata must not be mutated during reads.</remarks>
    internal AssetReference GetReference(ArchiveAssetSource source)
    {
        if (!Owns(source))
        {
            throw new ArgumentException("The entry belongs to a different Explore archive source.", nameof(source));
        }
        return _entryIndex.GetReference(_entryIndex.GetOrdinal(source.Entry));
    }

    /// <summary>Identifies an exact original entry from any supported root archive family.</summary>
    /// <param name="fileSystem">The original filesystem retained by this source.</param>
    /// <param name="entry">The original entry object, independent of names and displayed row order.</param>
    /// <returns>The occurrence-qualified reference into this source's captured root table.</returns>
    /// <exception cref="ArgumentException">The filesystem or entry is foreign, or the entry occupies multiple original slots.</exception>
    /// <exception cref="ObjectDisposedException">This source has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The original entry name changed after capture.</exception>
    internal AssetReference GetReference(IArchiveFileSystem fileSystem, ArchiveEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var index = BorrowEntryIndex(fileSystem);
        return index.GetReference(index.GetOrdinal(entry));
    }

    /// <summary>Creates the borrowed backend once without reopening or transferring ownership of its filesystem.</summary>
    /// <returns>A legacy adapter or null when the source has no eligible archive.</returns>
    private ArchiveAssetBackend? CreateLegacyBackend()
    {
        return _archive is null ? null : ArchiveAssetBackend.TryBorrowLegacy(_archive);
    }

    /// <inheritdoc />
    /// <remarks>Archive occurrence tokens use the captured unfiltered table ordinal; a prefix filters presentation without renumbering. Raw-ROM references remain path-only.</remarks>
    public async IAsyncEnumerable<SharedAssetEntry> EnumerateAsync(string? prefix = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        cancellationToken.ThrowIfCancellationRequested();
        var normalized = AssetPath.Normalize(prefix ?? "").TrimEnd('/');
        if (_archive is null)
        {
            if (normalized.Length == 0)
            {
                yield return new SharedAssetEntry(new AssetReference(Id, DisplayName), new FileInfo(_path).Length,
                    Provenance: _path);
            }
        }
        else
        {
            for (var ordinal = 0; ordinal < _entryIndex.Count; ordinal++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var entry = _entryIndex.GetEntry(ordinal);
                var reference = _entryIndex.GetReference(ordinal);
                var relative = reference.Path;
                if (normalized.Length == 0 || relative.StartsWith(normalized + "/", StringComparison.OrdinalIgnoreCase))
                {
                    yield return new SharedAssetEntry(reference, entry.Size,
                        Provenance: _archive.DisplayPath);
                }
            }
        }

        await Task.CompletedTask.ConfigureAwait(false);
    }

    /// <inheritdoc />
    /// <remarks>Qualified archive references require their exact original occurrence and matching logical path. References without an occurrence retain legacy first-wins path lookup. Returned streams borrow the matching source lease.</remarks>
    public ValueTask<Stream> OpenReadAsync(AssetReference reference, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        cancellationToken.ThrowIfCancellationRequested();
        if (reference.SourceId != Id)
        {
            throw new ArgumentException("The asset belongs to a different Explore source.", nameof(reference));
        }

        if (_archive is null)
        {
            if (reference.OccurrenceId is not null)
            {
                throw new ArgumentException("The detached ROM source does not contain archive occurrences.", nameof(reference));
            }
            if (!PathComparer.Equals(reference.Path, DisplayName))
            {
                throw new FileNotFoundException("The ROM source contains no matching detached entry.", reference.Path);
            }

            return ValueTask.FromResult<Stream>(File.OpenRead(_path));
        }

        var entry = reference.OccurrenceId is null
            ? _archive.FindByPath(reference.Path)
                ?? throw new FileNotFoundException("The archive entry does not exist.", reference.Path)
            : _entryIndex.Resolve(reference, PathComparer);
        return ValueTask.FromResult(_archive.OpenRead(entry, cancellationToken));
    }

    /// <inheritdoc />
    /// <remarks>Closes admission immediately. Overlapping callers share one cleanup attempt; a later call retries a failed attempt. Synchronous cleanup reentry is rejected to avoid waiting on itself.</remarks>
    public ValueTask DisposeAsync()
    {
        TaskCompletionSource attempt;
        lock (_disposeGate)
        {
            _closed = true;
            if (_disposeTask is { IsCompleted: false })
            {
                return _disposeThreadId == Environment.CurrentManagedThreadId
                    ? ValueTask.FromException(new InvalidOperationException("Archive source cleanup cannot reenter itself."))
                    : new ValueTask(_disposeTask);
            }
            if (_disposeTask is { IsCompletedSuccessfully: true })
            {
                return ValueTask.CompletedTask;
            }

            attempt = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _disposeTask = attempt.Task;
            _disposeThreadId = Environment.CurrentManagedThreadId;
        }

        try
        {
            _archive?.Dispose();
            lock (_disposeGate)
            {
                _disposeThreadId = 0;
                attempt.SetResult();
            }
        }
        catch (Exception exception)
        {
            lock (_disposeGate)
            {
                _disposeThreadId = 0;
                attempt.SetException(exception);
            }
        }

        return new ValueTask(attempt.Task);
    }
}
