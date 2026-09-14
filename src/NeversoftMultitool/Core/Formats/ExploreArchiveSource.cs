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
    private readonly Lazy<HashSet<ArchiveEntry>> _entryMembership;
    private readonly string _path;
    private bool _disposed;

    /// <summary>Opens a game container while retaining raw ROM input for format-specific native scanners.</summary>
    /// <param name="path">An existing archive or ROM path.</param>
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
        _legacyBackend = new Lazy<ArchiveAssetBackend?>(CreateLegacyBackend);
        _entryMembership = new Lazy<HashSet<ArchiveEntry>>(CreateEntryMembership);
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
    /// <remarks>A lazy reference-identity set makes subsequent checks independent of archive size. Callers hold the matching source lease while validating and reading.</remarks>
    internal bool Owns(ArchiveAssetSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        ObjectDisposedException.ThrowIf(_disposed, this);
        return ReferenceEquals(_archive, source.Backend.FileSystem) && _entryMembership.Value.Contains(source.Entry);
    }

    /// <summary>Creates the borrowed backend once without reopening or transferring ownership of its filesystem.</summary>
    /// <returns>A legacy adapter or null when the source has no eligible archive.</returns>
    private ArchiveAssetBackend? CreateLegacyBackend()
    {
        return _archive is null ? null : ArchiveAssetBackend.TryBorrowLegacy(_archive);
    }

    /// <summary>Indexes the existing entry objects once, preserving duplicate names as distinct occurrences.</summary>
    /// <returns>A reference-identity set containing this archive's original entries, or an empty set for raw inputs.</returns>
    private HashSet<ArchiveEntry> CreateEntryMembership()
    {
        return new HashSet<ArchiveEntry>(_archive?.Entries ?? [], ReferenceEqualityComparer.Instance);
    }

    /// <inheritdoc />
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
            foreach (var entry in _archive.Entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var relative = AssetPath.Normalize(entry.FullName);
                if (normalized.Length == 0 || relative.StartsWith(normalized + "/", StringComparison.OrdinalIgnoreCase))
                {
                    yield return new SharedAssetEntry(new AssetReference(Id, relative), entry.Size,
                        Provenance: _archive.DisplayPath);
                }
            }
        }

        await Task.CompletedTask.ConfigureAwait(false);
    }

    /// <inheritdoc />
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
            if (!PathComparer.Equals(reference.Path, DisplayName))
            {
                throw new FileNotFoundException("The ROM source contains no matching detached entry.", reference.Path);
            }

            return ValueTask.FromResult<Stream>(File.OpenRead(_path));
        }

        var entry = _archive.FindByPath(reference.Path)
            ?? throw new FileNotFoundException("The archive entry does not exist.", reference.Path);
        return ValueTask.FromResult<Stream>(new MemoryStream(_archive.ReadEntry(entry), writable: false));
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
