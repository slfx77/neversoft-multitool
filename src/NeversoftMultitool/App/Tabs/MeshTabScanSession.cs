using System.Collections.ObjectModel;
using Slfx77.Multitool.Core.Browsing;
using Slfx77.Multitool.Core.Concurrency;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Archives;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Core.Lifetime;

namespace NeversoftMultitool;

/// <summary>
///     The one mesh scan the window holds, shared by the Levels tab and the
///     Meshes &amp; Characters tab.
/// </summary>
/// <remarks>
///     Scanning walks archives and probes file content, so it is far too expensive
///     to run twice. Both tabs publish into this session and each renders its own
///     <see cref="MeshScanSlice" /> of it. Rows admitted to both browsers retain
///     the same source identity, conversion status and export check state.
/// </remarks>
internal sealed class MeshTabScanSession : IAsyncDisposable
{
    private List<MeshFileEntry> _entries = [];

    private readonly BrowserSourceLoad _loads = new();
    private readonly LatestOnlyJob _scans = new(1);
    private readonly Func<MeshScanSummary, CancellationToken, Task<bool>> _confirm;
    private BrowserSnapshot? _snapshot;
    private ExploreSourceLifetime? _source;
    private readonly RetainedAsyncDisposal _retiredSources = new();
    private readonly List<ExploreSourceLifetime> _pendingSourceRetirements = [];
    private readonly HashSet<ExploreSourceLifetime> _preparingSources = new(ReferenceEqualityComparer.Instance);
    private Task? _sourceRetirement;
    private bool _disposed;

    /// <summary>Creates the catalog and scan owner injected into this window's two mesh panes.</summary>
    /// <param name="confirm">Confirms unsupported folder inputs using the active scan's cancellation.</param>
    public MeshTabScanSession(Func<MeshScanSummary, CancellationToken, Task<bool>> confirm)
    {
        ArgumentNullException.ThrowIfNull(confirm);
        _confirm = confirm;
    }

    /// <summary>Joins the exact source's scan, borrowing its lease through preparation and publication.</summary>
    /// <param name="path">The existing Explore folder or archive path.</param>
    /// <param name="archive">Selects the existing archive scan policy.</param>
    /// <param name="snapshot">The window-owned source generation; path-only scans are rejected.</param>
    /// <param name="reportResult">Publishes the initiating pane's resource message after current publication.</param>
    /// <param name="setStatusResource">The initiating pane's immutable source/request callback retaining keys and values.</param>
    /// <returns>Completion after scan work and retained source cleanup.</returns>
    public async Task LoadAsync(string path, bool archive, BrowserSnapshot snapshot, Action reportResult,
        Action<string, object?[]> setStatusResource)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(reportResult);
        ArgumentNullException.ThrowIfNull(setStatusResource);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (snapshot.CancellationToken.IsCancellationRequested)
        {
            return;
        }
        _snapshot = snapshot;
        try
        {
            await _loads.EnsureAsync(snapshot, sourceToken => _scans.RunOnContextAsync(
                async token =>
                {
                    Clear();
                    await RetireSourcesAsync();
                    return await PrepareAsync(path, archive, snapshot, setStatusResource, token);
                },
                entries =>
                {
                    if (!IsCurrent(snapshot) || entries is null)
                    {
                        return;
                    }
                    Publish(path, entries);
                    reportResult();
                }, sourceToken));
        }
        catch (OperationCanceledException) when (snapshot.CancellationToken.IsCancellationRequested)
        {
            // Source replacement cancels discovery without publishing an error for the next source.
        }
        catch (Exception error)
        {
            if (IsCurrent(snapshot))
            {
                setStatusResource("MeshBrowser.Scan.Failed", [error.Message]);
            }
        }
    }

    /// <summary>Invalidates queued progress and waits for all previously admitted scans to finish.</summary>
    /// <returns>Completion after canceled preparation releases its worker slot.</returns>
    public async Task CancelAndDrainAsync()
    {
        _snapshot = null;
        var drain = _scans.CancelAndDrainAsync();
        Clear();
        await drain;
        await RetireSourcesAsync();
    }

    /// <summary>Retains the exact published catalog before a picker or independent export can yield.</summary>
    /// <returns>A job lease whose cancellation policy is independent of later browsing.</returns>
    /// <exception cref="InvalidOperationException">No completed catalog is available.</exception>
    internal MediaInputLease AcquireSourceLease() =>
        (_source ?? throw new InvalidOperationException("No mesh catalog is available.")).AcquireLease();

    /// <summary>Closes scan admission before draining workers and retained source lease cleanup.</summary>
    /// <returns>Completion after both Shared owners retire; cleanup failures remain retryable.</returns>
    public async ValueTask DisposeAsync()
    {
        _disposed = true;
        _snapshot = null;
        Clear();
        List<Exception> failures = [];
        try { await _scans.DisposeAsync(); }
        catch (Exception error) { failures.Add(error); }
        try { await _loads.DisposeAsync(); }
        catch (Exception error) { failures.Add(error); }
        try { await RetireSourcesAsync(); }
        catch (Exception error) { failures.Add(error); }
        if (failures.Count > 0)
        {
            throw new AggregateException("Mesh scan retirement failed.", failures);
        }
    }

    /// <summary>Runs format discovery off-thread while keeping confirmation on its owning UI context.</summary>
    /// <param name="path">The source's original physical path.</param>
    /// <param name="archive">Whether to use archive discovery.</param>
    /// <param name="snapshot">The exact source permitted to update progress.</param>
    /// <param name="setStatusResource">The immutable keyed status callback retained by the admitted scan.</param>
    /// <param name="token">Combined source, replacement and shutdown cancellation.</param>
    /// <returns>Rows in the scanner's existing order, or null when the user declines discovery.</returns>
    private async Task<List<MeshFileEntry>?> PrepareAsync(string path, bool archive,
        BrowserSnapshot snapshot, Action<string, object?[]> setStatusResource, CancellationToken token)
    {
        setStatusResource(archive ? "MeshBrowser.Scan.Archive" : "MeshBrowser.Scan.Directory", [Path.GetFileName(path)]);
        if (!archive)
        {
            var summary = await Task.Run(() => MeshConverterTabFileScanner.AnalyzeDirectory(path, token), token);
            token.ThrowIfCancellationRequested();
            if (summary.UnsupportedFiles.Count > 0 && !await _confirm(summary, token))
            {
                token.ThrowIfCancellationRequested();
                if (IsCurrent(snapshot))
                {
                    setStatusResource("MeshBrowser.Scan.Canceled", []);
                }
                return null;
            }
        }
        token.ThrowIfCancellationRequested();
        var source = new ExploreSourceLifetime(snapshot);
        _pendingSourceRetirements.Add(source);
        var preparing = true;
        var progress = new Progress<int>(count =>
        {
            if (preparing && !token.IsCancellationRequested && IsCurrent(snapshot))
            {
                setStatusResource(archive ? "MeshBrowser.Scan.ArchiveProgress" : "MeshBrowser.Scan.DirectoryProgress",
                    [count, Path.GetFileName(path)]);
            }
        });
        try
        {
            _preparingSources.Add(source);
            source.ValidateScanSource(path, directory: !archive);
            var entries = await Task.Run(() =>
            {
                var scanned = archive
                    ? MeshConverterTabFileScanner.ScanOwnedArchive(path, source, progress, token)
                    : MeshConverterTabFileScanner.ScanDirectory(path, source, progress, token);
                try
                {
                    foreach (var entry in scanned.Where(static entry => entry.IsConsoleHavokPark))
                    {
                        entry.HasSupportedConsoleHavokOverlay =
                            ConsoleHavokLevelCollision.HasSupportedCompanion(entry.Source, token);
                    }
                }
                catch (Exception failure)
                {
                    if (DdxCompanionTextureCache.GetRetirement(failure) is { } pending)
                    {
                        source.RetainFailedInput(pending);
                    }

                    throw;
                }

                return scanned;
            }, token);
            token.ThrowIfCancellationRequested();
            source.CompleteScan();
            foreach (var entry in entries)
            {
                entry.SourceLifetime = source;
                if (entry.NamedSkaterId is not null)
                {
                    entry.ScannedSkaterIdentity = MeshConverterTabFileConverter.GetNativeSourceIdentity(entry);
                }
            }
            _source = source;
            _pendingSourceRetirements.Remove(source);
            return entries;
        }
        catch (Exception preparationFailure)
        {
            // This worker has settled. Newer scans admitted during cancellation may still be preparing.
            _preparingSources.Remove(source);
            try { await RetireSourcesAsync(); }
            catch (Exception cleanupFailure)
            {
                throw new AggregateException("Mesh scan and input retirement failed.",
                    preparationFailure, cleanupFailure);
            }
            throw;
        }
        finally
        {
            preparing = false;
            _preparingSources.Remove(source);
        }
    }

    /// <summary>Joins retirement already running, or publishes its marker before invoking source callbacks.</summary>
    /// <returns>Completion after detached roots close admission; preview and job leases retain their prerequisites.</returns>
    private Task RetireSourcesAsync()
    {
        if (_sourceRetirement is { IsCompleted: false })
        {
            return _sourceRetirement;
        }
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _sourceRetirement = completion.Task;
        _ = CompleteSourceRetirementAsync(completion);
        return completion.Task;
    }

    /// <summary>Transfers drained roots, retries older failures, then attempts each fresh handle once.</summary>
    /// <param name="completion">The task marker already shared by overlapping and reentrant retirement callers.</param>
    /// <returns>Completion after every independent captured cleanup attempt settles.</returns>
    private async Task CompleteSourceRetirementAsync(TaskCompletionSource completion)
    {
        try
        {
            List<Exception> failures = [];
            // Cancellation drains its captured jobs, not newer scans admitted through Changed callbacks.
            var pending = _pendingSourceRetirements.Where(source => !_preparingSources.Contains(source)).ToArray();
            var firstAttempts = new IAsyncDisposable?[pending.Length];
            for (var index = 0; index < pending.Length; index++)
            {
                try
                {
                    firstAttempts[index] = _retiredSources.Own(pending[index]);
                    _pendingSourceRetirements.Remove(pending[index]);
                }
                catch (Exception error) { failures.Add(error); }
            }
            // Unattempted handles cannot enter this failed-only snapshot. Fresh failures wait for explicit retry.
            try { await _retiredSources.RetryFailedAsync(); }
            catch (Exception error) { failures.Add(error); }
            foreach (var attempt in firstAttempts)
            {
                if (attempt is null)
                {
                    continue;
                }
                try { await attempt.DisposeAsync(); }
                catch (Exception error) { failures.Add(error); }
            }
            if (failures.Count > 0)
            {
                throw new AggregateException("Mesh source retirement failed.", failures);
            }
            completion.TrySetResult();
        }
        catch (OperationCanceledException error) { completion.TrySetCanceled(error.CancellationToken); }
        catch (Exception error) { completion.TrySetException(error); }
    }

    /// <summary>Rejects late status and row publication from a replaced or retired source.</summary>
    /// <param name="snapshot">The generation captured by the callback.</param>
    /// <returns>Whether this window still accepts publication for that generation.</returns>
    private bool IsCurrent(BrowserSnapshot snapshot) => !_disposed && ReferenceEquals(_snapshot, snapshot)
        && !snapshot.CancellationToken.IsCancellationRequested;

    /// <summary>Gets the exact published catalog source without transferring its ownership.</summary>
    internal BrowserSnapshot? SourceSnapshot => _source?.Snapshot;

    /// <summary>What was scanned, for the tabs' path boxes and status lines.</summary>
    public string SourcePath { get; private set; } = "";

    /// <summary>Everything the last scan found, in scan order.</summary>
    public IReadOnlyList<MeshFileEntry> Entries => _entries;

    /// <summary>Raised on the UI thread after <see cref="Publish" /> or <see cref="Clear" />.</summary>
    public event Action? Changed;

    /// <summary>Replace the session's contents with a completed scan's result.</summary>
    private void Publish(string sourcePath, IEnumerable<MeshFileEntry> entries)
    {
        SourcePath = sourcePath;
        _entries = [.. entries];
        Changed?.Invoke();
    }

    /// <summary>Drop the current scan (a new one is starting, or it failed).</summary>
    private void Clear()
    {
        if (_source is { } source)
        {
            _pendingSourceRetirements.Add(source);
            _source = null;
        }
        SourcePath = "";
        _entries = [];
        Changed?.Invoke();
    }

    /// <summary>
    ///     Refill <paramref name="target" /> with this session's rows for
    ///     <paramref name="slice" />, preserving scan order.
    /// </summary>
    /// <remarks>
    ///     Order matters beyond appearances: <c>MeshOutputPathPlanner</c> resolves
    ///     colliding output stems by first-seen ordinal, so a reordered list would
    ///     rename converted files.
    /// </remarks>
    public void FillSlice(MeshScanSlice slice, ObservableCollection<MeshFileEntry> target)
    {
        target.Clear();
        foreach (var entry in _entries.Where(entry => MeshScanSlicing.Includes(slice, entry.LevelFacts)))
        {
            target.Add(entry);
        }
    }

    /// <summary>How many rows the other tab is holding, for a "N are over there" hint.</summary>
    public int CountIn(MeshScanSlice slice) =>
        _entries.Count(entry => MeshScanSlicing.Includes(slice, entry.LevelFacts));
}
