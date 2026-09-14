using System.Runtime.CompilerServices;
using NeversoftMultitool.Core.Formats.ArchiveFs;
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
    private bool _disposed;

    /// <summary>Opens a game container while retaining raw ROM input for format-specific native scanners.</summary>
    /// <param name="path">An existing archive or ROM path.</param>
    /// <remarks>Captures original entry objects and names before any workflow can borrow the table. A failed capture closes the newly opened archive.</remarks>
    public ExploreArchiveSource(string path)
    {
        _path = Path.GetFullPath(path);
        if (!File.Exists(_path))
        {
            throw new FileNotFoundException("The Explore source does not exist.", _path);
        }

        Id = new Uri(_path).AbsoluteUri;
        DisplayName = Path.GetFileName(_path);
        _archive = ArchiveFileSystem.TryOpen(_path);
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
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _legacyBackend.Value;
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
        ObjectDisposedException.ThrowIf(_disposed, this);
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
        ObjectDisposedException.ThrowIf(_disposed, this);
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
        ObjectDisposedException.ThrowIf(_disposed, this);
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
    public ValueTask DisposeAsync()
    {
        if (!_disposed)
        {
            _disposed = true;
            _archive?.Dispose();
        }

        return ValueTask.CompletedTask;
    }
}
