using System.Runtime.ExceptionServices;
using NeversoftMultitool.Core.Formats.Archives;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Core.Formats.Animation;

/// <summary>
///     Owns deferred animation probes and every root or nested archive opened during their discovery.
///     Construct before loading so failed scans retain an owner whose cleanup can be retried.
/// </summary>
internal sealed class ArchiveAnimationCatalog : IAsyncDisposable
{
    private static readonly IReadOnlyList<IReadOnlyList<string>> AdmissionRetirementStages =
        [[StreamingMediaProcess.RetirementDataKey], ["SeekableInputSnapshot.InputRetirement"]];

    private readonly Lock _lifetimeLock = new();
    private readonly Func<string, ArchiveAssetBackend?> _openArchive;
    private IReadOnlyList<AnimationProbe> _probes = [];
    private MediaInputOwner? _inputs;
    private CancellationTokenSource? _scanCancellation;
    private Task? _load;
    private Task? _retirement;
    private bool _disposeRequested;

    /// <summary>Creates an unloaded owner using the application's supported archive readers.</summary>
    public ArchiveAnimationCatalog() : this(ArchiveAssetBackend.TryOpen)
    {
    }

    /// <summary>Creates an unloaded owner with a deterministic root-opening seam for ownership tests.</summary>
    /// <param name="openArchive">Opens a new owned root; null means the input is not supported.</param>
    internal ArchiveAnimationCatalog(Func<string, ArchiveAssetBackend?> openArchive)
    {
        ArgumentNullException.ThrowIfNull(openArchive);
        _openArchive = openArchive;
    }

    /// <summary>Gets the immutable discovery result, or an empty list until loading succeeds.</summary>
    public IReadOnlyList<AnimationProbe> Probes
    {
        get
        {
            lock (_lifetimeLock) { return _probes; }
        }
    }

    /// <summary>Discovers probes once on a worker, retaining every opened backend even if discovery fails.</summary>
    /// <param name="archivePath">The physical root archive to open.</param>
    /// <param name="skeletonBoneCount">Optional character bone count used to qualify clips.</param>
    /// <param name="includePsxAnimationBanks">Includes compatible PlayStation animation-bank formats.</param>
    /// <param name="targetCharacterSource">Original character source used for game-specific animation binding.</param>
    /// <param name="cancellationToken">Cancels discovery without prematurely releasing its backends.</param>
    /// <returns>Completion after all probes are available; failure leaves cleanup to this catalog.</returns>
    /// <exception cref="ObjectDisposedException">Retirement has begun.</exception>
    /// <exception cref="InvalidOperationException">Loading was already admitted.</exception>
    /// <exception cref="InvalidDataException">The root is not a supported enumerable archive.</exception>
    public Task LoadAsync(
        string archivePath,
        int? skeletonBoneCount,
        bool includePsxAnimationBanks = false,
        AssetSource? targetCharacterSource = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(archivePath);
        lock (_lifetimeLock)
        {
            ObjectDisposedException.ThrowIf(_disposeRequested, this);
            if (_load is not null) { throw new InvalidOperationException("This animation catalog has already started loading."); }
            _scanCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var scanToken = _scanCancellation.Token;
            // Always run the worker's finally, including when cancellation precedes scheduling.
            _load = Task.Run(() => Discover(archivePath, skeletonBoneCount,
                includePsxAnimationBanks, targetCharacterSource, scanToken), CancellationToken.None);
            return _load;
        }
    }

    /// <summary>Retains all probe backends until this independent reader releases its lease asynchronously.</summary>
    /// <returns>A Shared lease; the final lease owns cleanup and explicit retries after catalog retirement.</returns>
    /// <exception cref="ObjectDisposedException">Catalog retirement has begun.</exception>
    /// <exception cref="InvalidOperationException">Loading has not completed successfully.</exception>
    public MediaInputLease AcquireLease()
    {
        lock (_lifetimeLock)
        {
            ObjectDisposedException.ThrowIf(_disposeRequested, this);
            if (_load?.IsCompletedSuccessfully != true)
            {
                throw new InvalidOperationException("Animation discovery must finish before acquiring a probe lease.");
            }
            return _inputs!.AcquireLease();
        }
    }

    /// <summary>Closes admission immediately, drains discovery, and retires archives after independent readers finish.</summary>
    /// <returns>
    ///     The shared retirement attempt. Failed cleanup can be retried through this owner, unless an outstanding
    ///     final lease owns retirement; that same lease must then be retained and retried by its caller.
    /// </returns>
    public ValueTask DisposeAsync()
    {
        lock (_lifetimeLock)
        {
            _disposeRequested = true;
            if (_retirement is null || _retirement.IsFaulted || _retirement.IsCanceled)
            {
                var cancellation = _scanCancellation?.CancelAsync() ?? Task.CompletedTask;
                _retirement = RetireAsync(_load ?? Task.CompletedTask, cancellation);
            }
            return new ValueTask(_retirement);
        }
    }

    /// <summary>Walks archives breadth first and freezes reverse-order ownership before the worker becomes terminal.</summary>
    /// <param name="archivePath">Root path passed to the owned opener.</param>
    /// <param name="skeletonBoneCount">Optional character bone count for discovery.</param>
    /// <param name="includePsxAnimationBanks">Whether discovery includes PlayStation banks.</param>
    /// <param name="targetCharacterSource">Character used for source-specific binding.</param>
    /// <param name="cancellationToken">Stops scanning between archive operations.</param>
    private void Discover(string archivePath, int? skeletonBoneCount, bool includePsxAnimationBanks,
        AssetSource? targetCharacterSource, CancellationToken cancellationToken)
    {
        var owned = new List<ArchiveAssetBackend>();
        Exception? discoveryFailure = null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var root = _openArchive(archivePath) ?? throw new InvalidDataException(
                $"'{Path.GetFileName(archivePath)}' is not a supported enumerable archive.");
            owned.Add(root);
            var probes = new List<AnimationProbe>();
            var pending = new Queue<ArchiveAssetBackend>();
            pending.Enqueue(root);
            while (pending.Count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var backend = pending.Dequeue();
                probes.AddRange(AnimationDiscovery.FindInArchive(backend, skeletonBoneCount, cancellationToken,
                    includePsxAnimationBanks, targetCharacterSource));
                foreach (var entry in backend.Entries)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var nested = backend.TryOpenNested(entry, cancellationToken);
                    if (nested is null) { continue; }
                    owned.Add(nested);
                    pending.Enqueue(nested);
                }
            }
            lock (_lifetimeLock)
            {
                cancellationToken.ThrowIfCancellationRequested();
                _probes = probes.AsReadOnly();
            }
        }
        catch (Exception failure)
        {
            discoveryFailure = failure;
            throw;
        }
        finally
        {
            // Every child was registered before another cancellation/failure could escape.
            // Shared remembers successful releases and retains a failed child with its parents.
            var resources = new IAsyncDisposable[owned.Count];
            for (var index = 0; index < owned.Count; index++)
            {
                resources[index] = new ExploreArchiveOwner(owned[owned.Count - index - 1].FileSystem);
            }
            var inputs = new MediaInputOwner(resources);
            if (discoveryFailure is not null)
            {
                var pending = AssetInputRetirement.GetRetirement(discoveryFailure,
                    "ArchiveAnimationCatalog.AdmissionRetirement", AdmissionRetirementStages, []);
                if (pending is not null)
                {
                    // A child that never published may still own its parent's member cursor.
                    // Both the catalog and the failure expose this same ordered retry owner.
                    inputs = new MediaInputOwner(pending, inputs);
                    discoveryFailure.Data[StreamingMediaProcess.RetirementDataKey] = inputs;
                }
            }
            lock (_lifetimeLock) { _inputs = inputs; }
        }
    }

    /// <summary>Observes a failed scan separately from cleanup and preserves cancellation and cleanup failures together.</summary>
    /// <param name="scan">The single admitted worker, or completed work for an unloaded catalog.</param>
    /// <param name="cancellation">Completion of scan cancellation callbacks.</param>
    /// <returns>Ordered Shared cleanup completion; unsuccessful cleanup remains retryable.</returns>
    private async Task RetireAsync(Task scan, Task cancellation)
    {
        await Task.Yield();
        Exception? cancellationFailure = null;
        try { await cancellation.ConfigureAwait(false); }
        catch (Exception exception) { cancellationFailure = exception; }
        // The LoadAsync caller receives discovery failures; cleanup must still run independently.
        await scan.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        MediaInputOwner inputs;
        lock (_lifetimeLock)
        {
            _scanCancellation?.Dispose();
            _scanCancellation = null;
            inputs = _inputs ??= new MediaInputOwner();
        }
        try { await inputs.DisposeAsync().ConfigureAwait(false); }
        catch (Exception cleanupFailure) when (cancellationFailure is not null)
        {
            throw new AggregateException(cancellationFailure, cleanupFailure);
        }
        if (cancellationFailure is not null) { ExceptionDispatchInfo.Throw(cancellationFailure); }
    }
}
