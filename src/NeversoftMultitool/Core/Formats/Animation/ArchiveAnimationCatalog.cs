namespace NeversoftMultitool.Core.Formats.Animation;

/// <summary>
///     Deferred-decode animation probes from a root archive and its supported
///     nested archives. Probes retain their exact backend/entry identity, so
///     this catalog owns every backend until the caller removes those probes.
/// </summary>
internal sealed class ArchiveAnimationCatalog : IDisposable
{
    private readonly object _lifetimeLock = new();
    private bool _disposeRequested;
    private int _leaseCount;
    private List<ArchiveAssetBackend>? _ownedBackends;

    private ArchiveAnimationCatalog(
        List<ArchiveAssetBackend> ownedBackends,
        IReadOnlyList<AnimationProbe> probes)
    {
        _ownedBackends = ownedBackends;
        Probes = probes;
    }

    public IReadOnlyList<AnimationProbe> Probes { get; }

    public void Dispose()
    {
        List<ArchiveAssetBackend>? backends = null;
        lock (_lifetimeLock)
        {
            if (_disposeRequested)
            {
                return;
            }

            _disposeRequested = true;
            if (_leaseCount == 0)
            {
                backends = DetachBackends();
            }
        }

        if (backends != null)
        {
            DisposeBackends(backends);
        }
    }

    /// <summary>
    ///     Keeps every archive backend behind this catalog alive while a deferred
    ///     probe is being decoded. Disposing the catalog requests shutdown, but
    ///     the handles are released only after the final lease ends.
    /// </summary>
    internal IDisposable AcquireLease()
    {
        lock (_lifetimeLock)
        {
            ObjectDisposedException.ThrowIf(_disposeRequested, this);
            _leaseCount++;
            return new CatalogLease(this);
        }
    }

    public static ArchiveAnimationCatalog Open(
        string archivePath,
        int? skeletonBoneCount,
        bool includePsxAnimationBanks = false,
        AssetSource? targetCharacterSource = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(archivePath);
        cancellationToken.ThrowIfCancellationRequested();

        var root = ArchiveAssetBackend.TryOpen(archivePath)
                   ?? throw new InvalidDataException(
                       $"'{Path.GetFileName(archivePath)}' is not a supported enumerable archive.");
        var owned = new List<ArchiveAssetBackend> { root };

        try
        {
            var probes = new List<AnimationProbe>();
            var pending = new Queue<ArchiveAssetBackend>();
            pending.Enqueue(root);

            while (pending.Count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var backend = pending.Dequeue();
                probes.AddRange(AnimationDiscovery.FindInArchive(
                    backend,
                    skeletonBoneCount,
                    cancellationToken,
                    includePsxAnimationBanks,
                    targetCharacterSource));

                foreach (var entry in backend.Entries)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var nested = backend.TryOpenNested(entry);
                    if (nested == null)
                    {
                        continue;
                    }

                    owned.Add(nested);
                    pending.Enqueue(nested);
                }
            }

            return new ArchiveAnimationCatalog(owned, probes);
        }
        catch
        {
            DisposeBackends(owned);
            throw;
        }
    }

    private void ReleaseLease()
    {
        List<ArchiveAssetBackend>? backends = null;
        lock (_lifetimeLock)
        {
            if (_leaseCount <= 0)
            {
                throw new InvalidOperationException("Archive animation catalog lease underflow.");
            }

            _leaseCount--;
            if (_disposeRequested && _leaseCount == 0)
            {
                backends = DetachBackends();
            }
        }

        if (backends != null)
        {
            DisposeBackends(backends);
        }
    }

    private List<ArchiveAssetBackend>? DetachBackends()
    {
        var backends = _ownedBackends;
        _ownedBackends = null;
        return backends;
    }

    private static void DisposeBackends(List<ArchiveAssetBackend> backends)
    {
        // Nested reload closures refer to their parents, so release children
        // before the root handle.
        for (var index = backends.Count - 1; index >= 0; index--)
        {
            backends[index].FileSystem.Dispose();
        }
    }

    private sealed class CatalogLease(ArchiveAnimationCatalog owner) : IDisposable
    {
        private ArchiveAnimationCatalog? _owner = owner;

        public void Dispose()
        {
            Interlocked.Exchange(ref _owner, null)?.ReleaseLease();
        }
    }
}
