using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NeversoftMultitool.Core;
using NeversoftMultitool.Core.Formats;
using Slfx77.Multitool.Core.Browsing;
using Slfx77.Multitool.Core.Concurrency;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Playback;
using Slfx77.Multitool.Media.Processes;
using Windows.Media.Playback;
using Slfx77.Multitool.WinUI.Playback;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Slfx77.Multitool.WinUI.Localization;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using NeversoftMultitool.Core.Formats.Video;
using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool;

/// <summary>Owns native preview preparation, source leases and retirement on the UI thread.</summary>
internal sealed class VideoConverterTabPreviewController : IDisposable, IAsyncDisposable
{
    private static readonly TimeSpan CacheMaxAge = TimeSpan.FromDays(30);
    private const string StagingRetirementKey = "NeversoftMultitool.VideoPreview.StagingRetirement";
    private const string StagingCleanupFailureKey = "NeversoftMultitool.VideoPreview.StagingCleanupFailure";
    private static readonly IReadOnlyList<IReadOnlyList<string>> PreparationRetirementStages =
        [[WindowsFirstMediaInput.RetirementDataKey], [StreamingMediaProcess.RetirementDataKey],
         [VideoConversionOperation.InputRetirementDataKey]];

    private readonly string _cacheDir;
    private readonly VideoPreviewView _view;
    private bool _disposed;
    private readonly NativeMediaSession _sharedMedia;
    private MediaPlayer? _sharedObservedPlayer;
    private DecodedMediaProviderChain? _decoders;
    private Task _playbackRetirement = Task.CompletedTask;
    private readonly List<IAsyncDisposable> _retiredSourceOwners = [];
    private readonly LatestOnlyJob _previewJobs = new(maximumConcurrency: 1);
    private bool _previewShutdownObserved;
    private Task? _disposeTask;
    private long _previewGeneration;
    private readonly bool _tracePlayback = Environment.GetEnvironmentVariable("NMT_VID_STARTUP_TRACE") is "1" or "buffered";
    private readonly List<PlaybackTrace>? _bufferedPlaybackTrace =
        Environment.GetEnvironmentVariable("NMT_VID_STARTUP_TRACE") == "buffered" ? new(512) : null;
    private MediaPlaybackSession? _traceSession;
    private MediaPlaybackCommandManager? _traceCommandManager;
    private int _tracePlaybackEvents;
    private readonly List<ButtonBase> _traceButtons = [];
    private int _traceTemplateScans;
    public VideoConverterTabPreviewController(VideoPreviewView view)
    {
        _view = view;
        _sharedMedia = new NativeMediaSession(view.VideoPlayer);
        _sharedMedia.PlayerReplaced += SharedPlayerReplaced;
        _sharedMedia.Failed += SharedPlaybackFailed;
        _cacheDir = Path.Combine(view.TempDir, "cache");
        _ = Task.Run(PruneStaleCacheEntries, CancellationToken.None);
    }

    /// <summary>Invoked on the UI thread when a new source finishes opening.</summary>
    public Action? MediaOpened { get; set; }

    /// <summary>Injects the existing window codec chain without opening files or discovering executables.</summary>
    /// <param name="decoders">Windows fallback providers in their registered order.</param>
    internal void ConfigureMediaDecoders(DecodedMediaProviderChain decoders)
    {
        ArgumentNullException.ThrowIfNull(decoders);
        _decoders = decoders;
    }

    /// <summary>Natural pixel size of the currently opened stream, if any.</summary>
    public (uint Width, uint Height)? NaturalVideoSize
    {
        get
        {
            var session = _sharedMedia.Player?.PlaybackSession;
            if (session == null || session.NaturalVideoWidth == 0)
            {
                return null;
            }

            return (session.NaturalVideoWidth, session.NaturalVideoHeight);
        }
    }

    /// <summary>Stops playback immediately and observes asynchronous shutdown for legacy owners.</summary>
    public void Dispose() => _ = ObserveRetirementAsync(DisposeAsync().AsTask());

    /// <summary>Cancels and drains every accepted preparation before source ownership is released.</summary>
    /// <returns>The retained shutdown task on repeated calls.</returns>
    public ValueTask DisposeAsync()
    {
        if (_disposed && _disposeTask is { IsFaulted: false, IsCanceled: false })
        {
            return new ValueTask(_disposeTask);
        }
        _disposed = true;
        _disposeTask = DisposeOwnersAsync();
        return new ValueTask(_disposeTask);
    }

    /// <summary>Drains preparation and native requests before retiring the shared playback owner.</summary>
    private async Task DisposeOwnersAsync()
    {
        await RetirePreviewAsync(clearShell: false);
        ObserveSharedPlayer(null);
        _sharedMedia.PlayerReplaced -= SharedPlayerReplaced;
        _sharedMedia.Failed -= SharedPlaybackFailed;
        await _sharedMedia.DisposeAsync();
    }

    /// <summary>
    ///     Archive-sourced video preview needs a real path for MediaPlayerElement
    ///     and for the STR/VID decoders. Stream bytes under the original leaf name
    ///     in a unique directory. The caller owns the returned stage for the
    ///     duration of direct decoding or fallback conversion.
    /// </summary>
    /// <param name="entry">The validated entry occurrence whose source lease remains held by the caller.</param>
    /// <param name="token">Cancels opening and copying; partial stages are retired before completion.</param>
    /// <returns>A completed private stage, or null when the original filesystem path can be used.</returns>
    private static async Task<ArchiveVideoTempFile?> PreparePreviewPathAsync(SfdFileEntry entry, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (entry.Source.FileSystemPath is not null)
        {
            return null;
        }

        var input = entry.Source.OpenRead(token);
        ArchiveVideoTempFile? staged = null;
        Exception? failure = null;
        try
        {
            staged = await ArchiveVideoTempFile.WriteAsync("VideoPreview", entry.FileName, input, token)
                .ConfigureAwait(false);
        }
        catch (Exception error)
        {
            failure = error;
        }
        if (failure is not null && AssetInputRetirement.GetRetirement(failure,
                "NeversoftMultitool.VideoPreview.StagingPreparationRetirement", PreparationRetirementStages, [])
            is { } preparation)
        {
            // The failed Shared stage may still depend on the exact original cursor. Do not retry it here.
            failure.Data[StagingRetirementKey] = new MediaInputOwner(preparation, input);
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
        try
        {
            input.Dispose();
        }
        catch (Exception cleanup)
        {
            if (failure is null)
            {
                failure = cleanup;
            }
            else
            {
                var previous = failure.Data[StagingCleanupFailureKey] as Exception;
                failure.Data[StagingCleanupFailureKey] = previous is null
                    ? cleanup : new AggregateException(previous, cleanup);
            }
            // Preserve a just-failed close for explicit retry before its independent stage and source lease.
            var cursorOwner = staged is null
                ? new MediaInputOwner(input)
                : new MediaInputOwner(input, staged);
            var cursorPreparation = AssetInputRetirement.GetRetirement(cleanup,
                "NeversoftMultitool.VideoPreview.CursorCleanupRetirement", PreparationRetirementStages, []);
            failure.Data[StagingRetirementKey] = cursorPreparation is null
                ? cursorOwner : new MediaInputOwner(cursorPreparation, cursorOwner);
        }
        if (failure is not null)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
        return staged;
    }

    /// <summary>Accepts the latest selection and acquires its source lease before any asynchronous work.</summary>
    /// <param name="entry">The selected occurrence; archive entries require their actual snapshot.</param>
    /// <param name="ffmpegAvailable">The captured fallback capability.</param>
    /// <param name="snapshot">The source owner, or null for standalone loose-file previews.</param>
    /// <returns>The entire preparation and cleanup task, including direct STR and VID1 creation.</returns>
    public Task ShowPreviewAsync(SfdFileEntry entry, bool ffmpegAvailable, BrowserSnapshot? snapshot = null)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (_disposed)
        {
            return Task.CompletedTask;
        }
        BrowserLease? lease;
        try { lease = snapshot?.AcquireLease(); }
        catch (InvalidOperationException)
        {
            // A queued selection from a retired source cannot replace the current preview.
            return Task.CompletedTask;
        }
        long? autoplay = _view.VideoPlayer.IsPresentationActive ? _view.VideoPlayer.PresentationVersion : null;
        var generation = checked(++_previewGeneration);
        var sourceOwner = lease is null ? new MediaInputOwner() : new MediaInputOwner(lease);
        return RunPreviewAsync(entry, ffmpegAvailable, snapshot, sourceOwner, autoplay, generation);
    }

    /// <summary>Transfers the original source to Shared's serial preparation while native playback retains independent leases.</summary>
    /// <param name="entry">The accepted occurrence.</param><param name="ffmpegAvailable">The fallback capability.</param>
    /// <param name="snapshot">The matching source.</param><param name="sourceOwner">The synchronously acquired source owner.</param>
    /// <param name="autoplay">The original pane activation, never refreshed after an await.</param>
    /// <param name="generation">The preview presentation identity, independent of Shared request ownership.</param>
    /// <returns>Completion after materialization/conversion and source release.</returns>
    private async Task RunPreviewAsync(SfdFileEntry entry, bool ffmpegAvailable, BrowserSnapshot? snapshot,
        MediaInputOwner sourceOwner, long? autoplay, long generation)
    {
        var token = snapshot?.CancellationToken ?? CancellationToken.None;
        var transferred = false;
        try
        {
            _previewJobs.Cancel();
            StopPlayback();
            if (!IsCurrentPreview(generation, CancellationToken.None)) { return; }
            var preparation = _previewJobs.RunOwnedRetainedOnContextAsync(async selectionToken =>
            {
                token = selectionToken;
                try
                {
                    await _playbackRetirement;
                    await RetrySourceRetirementsAsync();
                    selectionToken.ThrowIfCancellationRequested();
                    if (!IsCurrentPreview(generation, selectionToken)) { return; }
                    // The serial slot has drained the old factory, which may have published late native cleanup.
                    StopPlayback();
                    await _playbackRetirement;
                    selectionToken.ThrowIfCancellationRequested();
                    if (!IsCurrentPreview(generation, selectionToken)) { return; }
                    if (entry.Source is ArchiveAssetSource archiveEntry &&
                        (snapshot?.Source is not ExploreArchiveSource archive || !archive.Owns(archiveEntry)))
                    {
                        throw new InvalidOperationException("The archive entry does not belong to this preview source.");
                    }
                    var reference = snapshot is null ? null
                        : VideoPosterReference.TryCreate(snapshot.Source, entry.Source, entry.RelativePath);
                    await PreparePreviewAsync(entry, ffmpegAvailable, sourceOwner, reference, autoplay, generation, selectionToken);
                }
                catch (OperationCanceledException) when (selectionToken.IsCancellationRequested)
                {
                    // Retired selection work cannot publish a replacement preview error.
                }
                catch (Exception exception) { ShowCurrentPreviewError(generation, "VideoPreview.Error", selectionToken, exception.Message); }
            }, sourceOwner, snapshot?.CancellationToken ?? CancellationToken.None);
            transferred = true;
            await preparation;
        }
        catch (Exception exception)
        {
            // Shared suppresses matching selection cancellation; cleanup failures remain observable even if canceled.
            System.Diagnostics.Trace.TraceError("Video source retirement failed: {0}", exception);
            ShowCurrentPreviewError(generation, transferred
                ? "VideoPreview.SourceRetirementFailed"
                : "VideoPreview.Error", token, exception.Message);
        }
        finally
        {
            if (!transferred)
            {
                // Fallible cancellation, playback retirement or an obsolete selection can leave before admission.
                // An attempted owning admission already retains rejected inputs, so only this preamble releases here.
                try { await sourceOwner.DisposeAsync(); }
                catch (Exception cleanup)
                {
                    _retiredSourceOwners.Add(sourceOwner);
                    System.Diagnostics.Trace.TraceError("Video source retirement failed: {0}", cleanup);
                    ShowCurrentPreviewError(generation, "VideoPreview.SourceRetirementFailed", token, cleanup.Message);
                }
            }
        }
    }

    /// <summary>Prepares original native media or the retained game audio conversion under the caller's complete lifetime.</summary>
    /// <param name="entry">The validated occurrence.</param><param name="ffmpegAvailable">The captured fallback capability.</param>
    /// <param name="sourceOwner">Existing source lifetime, retained independently by ongoing native or decoded playback.</param>
    /// <param name="reference">Exact source occurrence when the original snapshot can represent it.</param>
    /// <param name="autoplayVersion">Captured activation.</param>
    /// <param name="generation">The current preview identity.</param><param name="token">The source-linked token.</param>
    /// <returns>Completion after staging and decoding/conversion have finished.</returns>
    private async Task PreparePreviewAsync(SfdFileEntry entry, bool ffmpegAvailable, MediaInputOwner sourceOwner,
        AssetReference? reference,
        long? autoplayVersion, long generation, CancellationToken token)
    {
        if (!IsCurrentPreview(generation, token))
        {
            return;
        }
        ShowPreviewShell(entry);

        if (OrdinalIsStr(entry.FileName) || OrdinalIsVid(entry.FileName))
        {
            await StartSharedCodecPlaybackAsync(entry, sourceOwner, reference, autoplayVersion, generation, token);
            return;
        }

        ArchiveVideoTempFile? stagedPreview;
        try
        {
            token.ThrowIfCancellationRequested();
            // Legacy compressed sources may still decode synchronously during OpenRead.
            // Keep that work off the UI thread and inside the retained preparation task.
            stagedPreview = await Task.Run(() => PreparePreviewPathAsync(entry, token), token);
        }
        catch (Exception ex)
        {
            var stagedOwner = ex.Data[StagingRetirementKey] as IAsyncDisposable
                ?? AssetInputRetirement.GetRetirement(ex,
                    "NeversoftMultitool.VideoPreview.StagingPreparationRetirement", PreparationRetirementStages, []);
            if (stagedOwner is not null)
            {
                _retiredSourceOwners.Add(new MediaInputOwner(stagedOwner, sourceOwner.AcquireLease()));
            }
            ShowCurrentPreviewError(generation, "VideoPreview.PreparationFailed", token, ex.Message);
            return;
        }

        string previewPath;
        MediaDecoderRequirements? containerRequirements;
        try
        {
            token.ThrowIfCancellationRequested();
            previewPath = stagedPreview?.Path ?? entry.Source.FileSystemPath
                ?? throw new InvalidOperationException("The video source has no prepared input path.");
            // Qualify the original container without allowing a video-only decoder to hide private audio.
            containerRequirements = await Task.Run(
                () => GetSharedContainerRequirements(previewPath, entry.FileName, token), token);
            token.ThrowIfCancellationRequested();
        }
        catch (Exception failure)
        {
            if (VideoConversionOperation.GetRetirement(failure) is { } inspectionRetirement)
            {
                // An incomplete ADS retirement still depends on these exact prepared bytes and source generation.
                var sourceLease = sourceOwner.AcquireLease();
                RetainSourceRetirement(stagedPreview is null
                    ? new MediaInputOwner(inspectionRetirement, sourceLease)
                    : new MediaInputOwner(inspectionRetirement, stagedPreview, sourceLease));
            }
            else if (stagedPreview is not null)
            {
                await RetirePreparedStageAsync(new MediaInputOwner(stagedPreview), failure);
            }
            throw;
        }

        if (!IsCurrentPreview(generation, token))
        {
            if (stagedPreview is not null)
            {
                await RetirePreparedStageAsync(new MediaInputOwner(stagedPreview), null);
            }
            return;
        }
        if (containerRequirements is not null)
        {
            // The existing stage transfers on entry; no second archive copy is needed.
            await StartSharedCodecPlaybackAsync(entry, sourceOwner, reference, autoplayVersion, generation, token,
                stagedPreview, ffmpegAvailable, containerRequirements);
            return;
        }

        // Existing game audio conversion keeps the original stage and cache lifetime.
        using var previewStage = stagedPreview;

        if (!ffmpegAvailable)
        {
            ShowCurrentPreviewError(generation, "VideoPreview.FfmpegRequired", token);
            return;
        }

        string? mp4Path;
        try
        {
            mp4Path = await GetConvertedPreviewPathAsync(entry, previewPath, token);
        }
        catch (Exception ex)
        {
            if (VideoConversionOperation.GetRetirement(ex) is { } retirement)
            {
                RetainSourceRetirement(new MediaInputOwner(retirement, sourceOwner.AcquireLease()));
            }
            if (ex is OperationCanceledException || !IsCurrentPreview(generation, token))
            {
                return;
            }

            ShowCurrentPreviewError(generation, "VideoPreview.Error", token, ex.Message);
            return;
        }

        if (!IsCurrentPreview(generation, token))
        {
            return;
        }

        _view.PreviewLoading.IsActive = false;
        if (mp4Path != null && File.Exists(mp4Path))
        {
            await _sharedMedia.ReplaceAsync(_ => Task.FromResult(PreparedMediaInput.FromFile(mp4Path)),
                ShouldAutoPlay(autoplayVersion), token);
            return;
        }

        ShowCurrentPreviewError(generation, "VideoPreview.ConversionFailed", token);
    }

    /// <summary>Reuses the existing full-transcode cache without opening a second playback session or restaging input.</summary>
    /// <param name="entry">The same source occurrence used by the original cache identity.</param>
    /// <param name="previewPath">The caller-retained original loose path or completed archive stage.</param>
    /// <param name="token">The existing conversion lifetime; cancellation is checked before cache publication.</param>
    /// <returns>The compatible cached MP4 path, or null for the original converter's no-output result.</returns>
    /// <remarks>Codec selection, preview quality, scratch cleanup and overwrite behavior remain in the existing converter.</remarks>
    private Task<string?> GetConvertedPreviewPathAsync(SfdFileEntry entry, string previewPath, CancellationToken token)
    {
        // Converted previews cache on disk keyed by source identity, so a file
        // previewed in an earlier session plays instantly.
        var cachePath = GetPreviewCachePath(entry);
        if (File.Exists(cachePath))
        {
            return Task.FromResult<string?>(cachePath);
        }

        return Task.Run(() =>
        {
            // Convert into a unique scratch dir (the converter names output
            // by stem), then move the result to its cache slot.
            var scratchDir = Path.Combine(_view.TempDir, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(scratchDir);
            try
            {
                var result = VideoConverterTabOperations.ConvertFile(
                    previewPath,
                    scratchDir,
                    cancellationToken: token,
                    previewQuality: true);
                token.ThrowIfCancellationRequested();
                if (!result.Success || result.OutputPath == null)
                {
                    return null;
                }

                Directory.CreateDirectory(_cacheDir);
                File.Move(result.OutputPath, cachePath, true);
                return cachePath;
            }
            finally
            {
                try
                {
                    Directory.Delete(scratchDir, true);
                }
                catch
                {
                    /* ignore */
                }
            }
        }, token);
    }

    /// <summary>Stops playback immediately and observes retirement for legacy synchronous callers.</summary>
    public void ClearPreview() => _ = ObserveRetirementAsync(ClearPreviewAsync());

    /// <summary>Clears the current presentation and drains its complete preparation chain.</summary>
    /// <returns>The retained retirement task; its completion cannot clear a later selection.</returns>
    public Task ClearPreviewAsync() => _disposed ? _disposeTask ?? Task.CompletedTask : RetirePreviewAsync(clearShell: true);

    /// <summary>Closes the selected presentation before Shared drains its accepted preparation and retained token callbacks.</summary>
    /// <param name="clearShell">Whether to restore the empty presentation rather than finish permanent shutdown.</param>
    /// <returns>Completion after current native and preparation inputs retire; failed ownership remains retryable.</returns>
    private async Task RetirePreviewAsync(bool clearShell)
    {
        var generation = checked(++_previewGeneration);
        var preparationDrain = DrainPreviewJobsAsync(shutdown: _disposed);
        List<Exception> failures = [];
        try
        {
            StopPlayback();
            if (clearShell && !_disposed && generation == _previewGeneration)
            {
                _view.PreviewLoading.IsActive = false;
                _view.VideoPlaceholderPanel.Visibility = Visibility.Visible;
                LiveText.SetValue(_view.PreviewFileNameText, TextBlock.TextProperty, string.Empty);
                LiveText.SetValue(_view.PreviewInfoText, TextBlock.TextProperty, string.Empty);
                LiveText.SetValue(_view.PreviewErrorText, TextBlock.TextProperty, string.Empty);
                _view.PreviewErrorText.Visibility = Visibility.Collapsed;
            }
        }
        catch (Exception error) { failures.Add(error); }
        var playbackDrain = _playbackRetirement;
        try { await preparationDrain; }
        catch (Exception error) { failures.Add(error); }
        try { await playbackDrain; }
        catch (Exception error) { failures.Add(error); }
        // An obsolete clear must not close a newer selection's player after its drain completes.
        if (generation == _previewGeneration)
        {
            // A factory canceled during Clear can publish a failed cleanup handle while draining.
            try { StopPlayback(); }
            catch (Exception error) { failures.Add(error); }
            try { await _playbackRetirement; }
            catch (Exception error) { failures.Add(error); }
            if (generation == _previewGeneration)
            {
                try { await _previewJobs.RetryRetainedInputCleanupAsync(); }
                catch (Exception error) { failures.Add(error); }
                if (generation == _previewGeneration)
                {
                    try { await RetrySourceRetirementsAsync(); }
                    catch (Exception error) { failures.Add(error); }
                }
                if (generation == _previewGeneration && failures.Count == 0 &&
                    (_previewJobs.HasRetainedInputs || _retiredSourceOwners.Count != 0))
                {
                    failures.Add(new InvalidOperationException("Video preview inputs still retain source cleanup."));
                }
            }
        }
        var distinctFailures = failures.Distinct<Exception>(ReferenceEqualityComparer.Instance).ToArray();
        if (distinctFailures.Length == 1)
        {
            ExceptionDispatchInfo.Capture(distinctFailures[0]).Throw();
        }
        if (distinctFailures.Length > 1)
        {
            throw new AggregateException("Video preview retirement failed.", distinctFailures);
        }
    }

    /// <summary>Propagates the first request-drain failure without replaying a historical shutdown failure on retry.</summary>
    /// <param name="shutdown">Whether to close admission permanently.</param>
    /// <returns>Completion after accepted preparation and token callbacks finish, including first input-release attempts.</returns>
    /// <remarks>Current ownership retries run separately after native playback drains, even if this drain failed. Later shutdown attempts
    /// freshly drain late rejected-input cleanup without replaying the historical shutdown result.</remarks>
    private async Task DrainPreviewJobsAsync(bool shutdown)
    {
        try
        {
            if (shutdown && !_previewShutdownObserved)
            {
                await _previewJobs.DisposeAsync();
            }
            else
            {
                await _previewJobs.CancelAndDrainAsync();
            }
        }
        finally
        {
            if (shutdown) { _previewShutdownObserved = true; }
        }
    }

    /// <summary>Observes asynchronous failures without discarding the task retained by the controller.</summary>
    /// <param name="retirement">The already-started cleanup.</param><returns>Completion after any failure is recorded.</returns>
    private static async Task ObserveRetirementAsync(Task retirement)
    {
        try { await retirement; }
        catch (Exception exception) { System.Diagnostics.Trace.TraceError("Video preview retirement failed: {0}", exception); }
    }

    /// <summary>Retains a failed scan's input prerequisites followed by its original source lease for explicit retry.</summary>
    /// <param name="owner">The ordered owner transferred by the source callback on the UI thread.</param>
    /// <remarks>Admission never disposes the owner; replacement, clear and shutdown reuse the existing retry collection.</remarks>
    /// <exception cref="ArgumentNullException">The transferred owner is null.</exception>
    internal void RetainSourceRetirement(IAsyncDisposable owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        _retiredSourceOwners.Add(owner);
    }

    /// <summary>Retries failed source cleanup without losing the source or later prerequisites on another failure.</summary>
    /// <returns>Completion after each retained owner retires; a failure retains that owner and all later entries.</returns>
    private async Task RetrySourceRetirementsAsync()
    {
        foreach (var owner in _retiredSourceOwners.ToArray())
        {
            await owner.DisposeAsync();
            _retiredSourceOwners.Remove(owner);
        }
    }

    /// <summary>Checks selection identity and source cancellation before updating native controls.</summary>
    /// <param name="generation">The accepted preview identity.</param><param name="token">Its source-linked token.</param>
    /// <returns>True only while this is the current live preview.</returns>
    private bool IsCurrentPreview(long generation, CancellationToken token)
        => !_disposed && generation == _previewGeneration && !token.IsCancellationRequested;

    /// <summary>Binds a current selection's display message without translating its captured decoder diagnostic.</summary>
    /// <param name="generation">The original preview identity, rejected after source replacement.</param>
    /// <param name="resourceKey">The application-owned presentation message.</param>
    /// <param name="token">The original selection cancellation lifetime.</param>
    /// <param name="arguments">Captured source values or diagnostics, unchanged by later language switches.</param>
    private void ShowCurrentPreviewError(long generation, string resourceKey, CancellationToken token,
        params object?[] arguments)
    {
        if (IsCurrentPreview(generation, token))
        {
            ShowPreviewError(resourceKey, arguments);
        }
    }

    /// <summary>Preserves loose-file cache keys while separating original archive entry occurrences.</summary>
    /// <param name="entry">The validated occurrence.</param>
    /// <returns>The existing persistent MP4 cache location with a versioned archive identity.</returns>
    /// <remarks>Raw archive metadata is not a content hash. Companion changes and non-file backends still need a complete persistent invalidation policy.</remarks>
    private string GetPreviewCachePath(SfdFileEntry entry)
    {
        string identity;
        if (entry.Source.FileSystemPath is { } filePath && File.Exists(filePath))
        {
            var info = new FileInfo(filePath);
            identity = $"{filePath}|{info.Length}|{info.LastWriteTimeUtc.Ticks}";
        }
        else if (entry.Source is ArchiveAssetSource source)
        {
            var ordinal = -1;
            for (var index = 0; index < source.Backend.Entries.Count; index++)
            {
                if (ReferenceEquals(source.Entry, source.Backend.Entries[index]))
                {
                    ordinal = index;
                    break;
                }
            }
            if (ordinal < 0)
            {
                throw new InvalidOperationException("The preview occurrence is absent from its archive table.");
            }
            var outer = new FileInfo(source.Backend.ArchivePath);
            identity = JsonSerializer.Serialize(new
            {
                Version = "nmt-archive-preview-v2", source.Backend.ArchivePath, source.Backend.DisplayPath,
                EntryPath = source.Entry.FullName, Ordinal = ordinal, source.Entry.Offset, source.Entry.Size,
                source.Entry.CompressedSize, source.Entry.IsCompressed, source.Entry.InCompanion,
                source.Entry.Crc, source.Entry.PakTypeHash, source.Entry.PakAssetChecksum,
                ArchiveType = source.Backend.Type, OuterLength = outer.Exists ? (long?)outer.Length : null,
                OuterModified = outer.Exists ? (long?)outer.LastWriteTimeUtc.Ticks : null
            });
        }
        else
        {
            identity = $"{entry.FilePath}|{entry.SizeDisplay}";
        }
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
        return Path.Combine(_cacheDir, $"{hash}.mp4");
    }

    private void PruneStaleCacheEntries()
    {
        try
        {
            if (!Directory.Exists(_cacheDir))
            {
                return;
            }

            var cutoff = DateTime.UtcNow - CacheMaxAge;
            foreach (var file in Directory.EnumerateFiles(_cacheDir, "*.mp4"))
            {
                try
                {
                    if (File.GetLastAccessTimeUtc(file) < cutoff)
                    {
                        File.Delete(file);
                    }
                }
                catch
                {
                    /* ignore */
                }
            }
        }
        catch
        {
            /* ignore */
        }
    }

    private static bool OrdinalIsStr(string fileName)
        => fileName.EndsWith(".str", StringComparison.OrdinalIgnoreCase);

    private static bool OrdinalIsVid(string fileName)
        => fileName.EndsWith(".vid", StringComparison.OrdinalIgnoreCase);

    /// <summary>Qualifies original-container playback while retaining application-specific private audio requirements.</summary>
    /// <param name="preparedPath">The unchanged loose file or retained private archive stage.</param>
    /// <param name="originalFileName">The source name used for explicit application format admission.</param>
    /// <param name="cancellationToken">Cancels bounded PSS or PSMF inspection before playback preparation.</param>
    /// <returns>Required selected tracks, or null to preserve the existing complete conversion route.</returns>
    /// <exception cref="InvalidDataException">A recognized PSS or PSMF packet listing is malformed.</exception>
    /// <exception cref="IOException">Original reads or temporary ADS retirement fail.</exception>
    /// <exception cref="OperationCanceledException">Source inspection is canceled.</exception>
    private static MediaDecoderRequirements? GetSharedContainerRequirements(string preparedPath,
        string originalFileName, CancellationToken cancellationToken)
    {
        // Strict source inspection must include private ATRAC that a general probe can omit.
        if (IsPsmfInput(preparedPath))
        {
            using var stream = File.OpenRead(preparedPath);
            return PsmfPlaybackPolicy.GetRequirements(PsmfAudioExtractor.InspectForPlayback(stream, cancellationToken));
        }
        if (PssPlaybackPolicy.IsPss(new MediaDecoderInput(preparedPath, Path.GetFileName(originalFileName))))
        {
            using var stream = File.OpenRead(preparedPath);
            return PssPlaybackPolicy.GetRequirements(PssAudioExtractor.InspectForPlayback(stream, cancellationToken));
        }
        return FfmpegVideoFormats.IsFfmpegVideo(preparedPath) ? MediaDecoderRequirements.None : null;
    }

    /// <summary>Recognizes PSMF by its original prepared suffix or validated container signature before applying PSS rules.</summary>
    /// <param name="preparedPath">The exact loose or retained archive-stage path.</param>
    /// <returns>Whether the existing PSMF reader must inspect the complete original track inventory.</returns>
    private static bool IsPsmfInput(string preparedPath) =>
        OrdinalFileName.HasExtension(preparedPath, ".pmf") || FfmpegVideoFormats.IsPsmf(preparedPath);

    /// <summary>Lets Windows admit the original input before the shared FFmpeg/application codec chain and native delivery bridge.</summary>
    /// <param name="entry">The exact loose or archived occurrence.</param>
    /// <param name="sourceOwner">The retained original source; its lease remains until native decoding drains.</param>
    /// <param name="reference">The exact optional source occurrence, never a display-name identity.</param>
    /// <param name="autoplayVersion">Captured pane activation.</param><param name="generation">Selection identity.</param>
    /// <param name="token">Cancellation for the complete playback lifetime.</param>
    /// <param name="preparedStage">Optional validated archive stage; ownership transfers on entry, including a rejected factory.</param>
    /// <param name="ffmpegAvailable">Captured legacy conversion capability after clean final provider decline; STR/VID keep the default.</param>
    /// <param name="requirements">Required selected source tracks; null preserves ordinary container admission.</param>
    private async Task StartSharedCodecPlaybackAsync(SfdFileEntry entry, MediaInputOwner sourceOwner, AssetReference? reference,
        long? autoplayVersion, long generation, CancellationToken token, ArchiveVideoTempFile? preparedStage = null,
        bool ffmpegAvailable = false, MediaDecoderRequirements? requirements = null)
    {
        var stageOwner = preparedStage is null ? null : new MediaInputOwner(preparedStage);
        try
        {
            await ReplaceSharedCodecInputAsync(entry, sourceOwner, reference, autoplayVersion, generation,
                preparedStage, stageOwner, ffmpegAvailable, requirements, token);
        }
        catch (Exception failure)
        {
            if (stageOwner is not null)
            {
                await RetirePreparedStageAsync(stageOwner, failure);
            }
            throw;
        }
        if (stageOwner is not null)
        {
            await RetirePreparedStageAsync(stageOwner, null);
        }
    }

    /// <summary>Reuses the existing native preparation factory with one optional already-staged input lease.</summary>
    /// <param name="entry">The original loose or archived occurrence.</param>
    /// <param name="sourceOwner">The existing source root whose new lease transfers to playback preparation.</param>
    /// <param name="reference">The unchanged exact source identity.</param>
    /// <param name="autoplayVersion">The captured pane activation.</param>
    /// <param name="generation">The accepted preview identity.</param>
    /// <param name="token">The full source cancellation lifetime.</param>
    /// <param name="preparedStage">The already completed original-name stage, or null for the existing path.</param>
    /// <param name="stageOwner">The stage root retained by the caller until adoption or failure finishes.</param>
    /// <param name="ffmpegAvailable">Captured legacy conversion capability, used only after clean universal decoded decline.</param>
    /// <param name="requirements">Selected-track requirements established by the application source inspection.</param>
    /// <returns>Completion after native source admission, with playback retaining its independent source and stage leases.</returns>
    /// <remarks>Shared owns late native replacement; the optional hook only prepares an eligible converted input.</remarks>
    private async Task ReplaceSharedCodecInputAsync(SfdFileEntry entry, MediaInputOwner sourceOwner,
        AssetReference? reference, long? autoplayVersion, long generation,
        ArchiveVideoTempFile? preparedStage, MediaInputOwner? stageOwner, bool ffmpegAvailable,
        MediaDecoderRequirements? requirements, CancellationToken token)
    {
        var decoders = _decoders ?? throw new InvalidOperationException("Video codec providers were not configured.");
        MediaDecoderProvidersDeclinedException? conversionWithoutOutput = null;
        try
        {
            await _sharedMedia.ReplaceAsync(async preparationToken =>
            {
                var sourceRetention = sourceOwner.AcquireLease();
                IAsyncDisposable? retained = sourceRetention;
                try
                {
                    var path = preparedStage?.Path ?? entry.Source.FileSystemPath;
                    if (stageOwner is not null)
                    {
                        retained = new MediaInputOwner(stageOwner.AcquireLease(), sourceRetention);
                    }
                    if (path is null)
                    {
                        path = await Task.Run(async () =>
                        {
                            // Retain even the original read cursor until all prepared-input consumers drain.
                            var cursor = entry.Source.OpenRead(preparationToken);
                            var cursorOwner = new MediaInputOwner(cursor, sourceRetention);
                            retained = cursorOwner;
                            var staged = await ArchiveVideoTempFile.WriteAsync("VideoPreview", entry.FileName,
                                cursor, preparationToken).ConfigureAwait(false);
                            retained = new MediaInputOwner(staged, cursorOwner);
                            return staged.Path;
                        }, preparationToken);
                    }
                    var input = new MediaDecoderInput(path, Path.GetFileName(entry.FileName), reference, requirements);
                    // Only ordinary native tracks can use late converted selection mapping. Engine-private PSS
                    // requirements deliberately use the decoded provider route before native playback starts.
                    NativeMediaFinalDeclineRecovery? lateRecovery = ffmpegAvailable &&
                        (requirements is null || requirements.Tracks.All(track => track.Codec is null && track.NativeId is null))
                        ? (context, inputLease, recoveryToken) => RecoverLateConvertedPreviewAsync(
                            context, inputLease, input, entry, generation, recoveryToken)
                        : null;
                    var transferred = retained ?? throw new InvalidOperationException("Prepared video ownership was lost.");
                    retained = null; // WindowsFirstMediaInput owns prerequisites on entry, including failed admission.
                    try
                    {
                        return await WindowsFirstMediaInput.CreateAsync(input, transferred, decoders, null,
                            lateRecovery, preparationToken);
                    }
                    catch (MediaDecoderProvidersDeclinedException decline)
                        when (decline.IsFinalChainDecline && ffmpegAvailable && !HasFailedInputRetirement(decline))
                    {
                        // The failed attempt released its lease; caller roots still retain these exact original bytes.
                        // A provider-thrown rejection, malformed/I/O failure or retained cleanup never enters this path.
                        var convertedPath = await GetConvertedPreviewPathAsync(entry, path, preparationToken);
                        preparationToken.ThrowIfCancellationRequested();
                        if (convertedPath is null || !File.Exists(convertedPath))
                        {
                            conversionWithoutOutput = decline;
                            throw;
                        }

                        return PreparedMediaInput.FromFile(convertedPath);
                    }
                }
                catch (Exception failure)
                {
                    if (retained is not null)
                    {
                        var partial = AssetInputRetirement.GetRetirement(failure,
                            "NeversoftMultitool.VideoPreview.SharedStagingRetirement", PreparationRetirementStages, []);
                        if (partial is not null)
                        {
                            // Shared preparation has already reported failed cleanup. Keep its dependencies intact
                            // until the session's explicit retirement retry, ahead of the cursor and source lease.
                            failure.Data[WindowsFirstMediaInput.RetirementDataKey] = new MediaInputOwner(partial, retained);
                        }
                        else
                        {
                            try { await retained.DisposeAsync(); }
                            catch (Exception cleanup)
                            {
                                failure.Data[WindowsFirstMediaInput.RetirementDataKey] = retained;
                                failure.Data[WindowsFirstMediaInput.CleanupFailureDataKey] = cleanup;
                            }
                        }
                    }
                    throw;
                }
            }, ShouldAutoPlay(autoplayVersion), token);
        }
        catch (MediaDecoderProvidersDeclinedException decline)
            when (ReferenceEquals(decline, conversionWithoutOutput))
        {
            // Preserve the original converter's status-only no-output outcome without inventing an admission error.
            ShowCurrentPreviewError(generation, "VideoPreview.ConversionFailed", token);
            return;
        }
        if (IsCurrentPreview(generation, token))
        {
            _view.PreviewLoading.IsActive = false;
        }
    }

    /// <summary>Prepares one late converted input within Shared's existing owning replacement task.</summary>
    /// <param name="context">The exact final decline and copied original native selection.</param>
    /// <param name="inputLease">The transferred original-input lease, closed on every outcome.</param>
    /// <param name="originalInput">The exact input captured by this qualified container registration.</param>
    /// <param name="entry">The same source occurrence used by the existing conversion cache.</param>
    /// <param name="generation">The accepted selection identity.</param>
    /// <param name="token">The existing source/replacement lifetime.</param>
    /// <returns>An owning converted input without recursive fallback, or null to preserve the exact decline.</returns>
    /// <remarks>
    ///     Conversion has no selected-track option. Strict source inspection must establish a sole actual occurrence
    ///     for each observed enabled kind over the original bytes, including PSMF private audio. The actual output must pass the same
    ///     inventory check and native admission before adoption; no multitrack correspondence is inferred.
    /// </remarks>
    private async Task<PreparedMediaInput?> RecoverLateConvertedPreviewAsync(NativeMediaFinalDeclineContext context,
        MediaInputLease inputLease, MediaDecoderInput originalInput, SfdFileEntry entry, long generation,
        CancellationToken token)
    {
        PreparedMediaInput? prepared = null;
        Exception? failure = null;
        try
        {
            prepared = await PrepareLateConvertedPreviewAsync(context, originalInput, entry, generation, token)
                .ConfigureAwait(false);
        }
        catch (Exception error)
        {
            failure = error;
        }

        try
        {
            await inputLease.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception cleanup)
        {
            failure ??= context.Decline;
            PreserveLateRecoveryRetirement(failure, cleanup, inputLease);
        }

        if (failure is not null)
        {
            if (prepared is not null)
            {
                try { await prepared.DisposeAsync().ConfigureAwait(false); }
                catch (Exception cleanup) { PreserveLateRecoveryRetirement(failure, cleanup, prepared); }
            }
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        }
        return prepared;
    }

    /// <summary>Validates sole source/output occurrences before admitting the existing converted cache result.</summary>
    /// <param name="context">The copied native observations and still-leased original input.</param>
    /// <param name="originalInput">The exact input identity registered by this qualified container route.</param>
    /// <param name="entry">The source occurrence used by the conversion cache.</param>
    /// <param name="generation">The accepted preview identity.</param>
    /// <param name="token">The owning replacement/source lifetime.</param>
    /// <returns>An unregistered owning native input, or null when safe selection correspondence is unavailable.</returns>
    private async Task<PreparedMediaInput?> PrepareLateConvertedPreviewAsync(NativeMediaFinalDeclineContext context,
        MediaDecoderInput originalInput, SfdFileEntry entry, long generation, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!ReferenceEquals(context.Input, originalInput) || !IsCurrentPreview(generation, token) ||
            !HasSoleEnabledNativeOccurrences(context))
        {
            return null;
        }
        var ffprobe = SfdConverter.FindFfprobe(token);
        if (ffprobe is null)
        {
            return null;
        }
        PsmfPlaybackInspection? psmf = null;
        FfmpegMediaProbeResult? original = null;
        if (IsPsmfInput(context.Input.PreparedPath))
        {
            // General probes can omit the private soundtrack. Reuse the original reader on these retained bytes.
            psmf = await Task.Run(() =>
            {
                using var stream = File.OpenRead(context.Input.PreparedPath);
                return PsmfAudioExtractor.InspectForPlayback(stream, token);
            }, token).ConfigureAwait(false);
            if (!PsmfPlaybackPolicy.MatchesNativeInventory(psmf, context.NativeTracks!))
            {
                return null;
            }
        }
        else
        {
            // Windows may omit unsupported tracks; ordinary containers retain their strict all-stream probe.
            original = await FfmpegMediaProbe.ReadAsync(ffprobe, context.Input.PreparedPath, token).ConfigureAwait(false);
            if (!MatchesSoleSourceInventory(context, original))
            {
                return null;
            }
        }
        var convertedPath = await GetConvertedPreviewPathAsync(entry, context.Input.PreparedPath, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (convertedPath is null || !File.Exists(convertedPath) || !IsCurrentPreview(generation, token))
        {
            return null;
        }
        // Check actual cache/output bytes rather than inferring output selection from the converter's command.
        var converted = await FfmpegMediaProbe.ReadAsync(ffprobe, convertedPath, token).ConfigureAwait(false);
        if (!(psmf is null ? MatchesConvertedInventory(original!, converted) :
                PsmfPlaybackPolicy.MatchesConvertedInventory(psmf, converted.Tracks)))
        {
            throw new InvalidDataException("Converted preview has an unexpected audio/video track layout.");
        }
        var metadata = await NativeFileMediaProbe.ReadAsync(convertedPath, token).ConfigureAwait(false);
        if (metadata.AudioTrackCount != converted.Tracks.Count(track => track.Kind == DecodedMediaKind.Audio) ||
            metadata.VideoTrackCount != converted.Tracks.Count(track => track.Kind == DecodedMediaKind.Video))
        {
            throw new InvalidDataException("Windows did not admit every converted audio/video occurrence.");
        }
        token.ThrowIfCancellationRequested();
        return IsCurrentPreview(generation, token) ? PreparedMediaInput.FromFile(convertedPath) : null;
    }

    /// <summary>Requires complete unambiguous original occurrences and refuses any disabled present media kind.</summary>
    private static bool HasSoleEnabledNativeOccurrences(NativeMediaFinalDeclineContext context)
    {
        if (context.NativeTracks is not { Count: > 0 and <= 2 } tracks || context.NativeSelection is not { } selection)
        {
            return false;
        }
        if (tracks.Any(track => string.IsNullOrWhiteSpace(track.Id) || !Enum.IsDefined(track.Kind)) ||
            tracks.Select(track => track.Id).Distinct(StringComparer.Ordinal).Count() != tracks.Count)
        {
            return false;
        }
        var audio = tracks.Where(track => track.Kind == DecodedMediaKind.Audio).ToArray();
        var video = tracks.Where(track => track.Kind == DecodedMediaKind.Video).ToArray();
        return audio.Length <= 1 && video.Length <= 1 &&
               selection.AudioTrackId == audio.SingleOrDefault()?.Id &&
               selection.VideoTrackId == video.SingleOrDefault()?.Id;
    }

    /// <summary>Establishes sole actual source occurrences from all-stream metadata over the same retained bytes.</summary>
    /// <remarks>Unknown stream categories refuse recovery; a hidden extra audio or video occurrence cannot pass this gate.</remarks>
    private static bool MatchesSoleSourceInventory(NativeMediaFinalDeclineContext context, FfmpegMediaProbeResult source)
    {
        if (source.Tracks.Any(track => track.CodecType is not ("audio" or "video" or "subtitle" or "data" or "attachment")))
        {
            return false;
        }
        var observed = context.NativeTracks!;
        return source.Tracks.Count(track => track.Kind == DecodedMediaKind.Audio) ==
                   observed.Count(track => track.Kind == DecodedMediaKind.Audio) &&
               source.Tracks.Count(track => track.Kind == DecodedMediaKind.Video) ==
                   observed.Count(track => track.Kind == DecodedMediaKind.Video);
    }

    /// <summary>Checks the converter's actual single-occurrence AAC/H.264 output without inventing general source-track parity.</summary>
    private static bool MatchesConvertedInventory(FfmpegMediaProbeResult source, FfmpegMediaProbeResult converted) =>
        converted.Tracks.All(track => track.Kind switch
        {
            DecodedMediaKind.Audio => track.CodecName == "aac",
            DecodedMediaKind.Video => track.CodecName == "h264",
            _ => false
        }) &&
        converted.Tracks.Count(track => track.Kind == DecodedMediaKind.Audio) ==
            source.Tracks.Count(track => track.Kind == DecodedMediaKind.Audio) &&
        converted.Tracks.Count(track => track.Kind == DecodedMediaKind.Video) ==
            source.Tracks.Count(track => track.Kind == DecodedMediaKind.Video);

    /// <summary>Preserves the primary error and previously retained retry owners when callback cleanup also fails.</summary>
    private static void PreserveLateRecoveryRetirement(Exception failure, Exception cleanup, IAsyncDisposable owner)
    {
        var previousFailure = failure.Data[WindowsFirstMediaInput.CleanupFailureDataKey] as Exception;
        failure.Data[WindowsFirstMediaInput.CleanupFailureDataKey] = previousFailure is null
            ? cleanup : new AggregateException(previousFailure, cleanup);
        var previousOwner = failure.Data[WindowsFirstMediaInput.RetirementDataKey] as IAsyncDisposable;
        failure.Data[WindowsFirstMediaInput.RetirementDataKey] = previousOwner is null || ReferenceEquals(previousOwner, owner)
            ? owner : new MediaInputOwner(previousOwner, owner);
    }

    /// <summary>Blocks legacy recovery while the failed native/decoded attempt still carries unsafe retirement.</summary>
    /// <param name="failure">The exact final-decline exception, never an inferred message or broad unsupported error.</param>
    /// <returns>True when an existing cleanup failure or retry owner must remain on the original failure path.</returns>
    private static bool HasFailedInputRetirement(MediaDecoderProvidersDeclinedException failure) =>
        failure.Data.Contains(DecodedMediaProviderChain.CleanupFailureDataKey) ||
        failure.Data.Contains(DecodedMediaProviderChain.RetirementDataKey) ||
        failure.Data.Contains(WindowsFirstMediaInput.CleanupFailureDataKey) ||
        failure.Data.Contains(WindowsFirstMediaInput.RetirementDataKey);

    /// <summary>Closes the stage root without disposing playback's live lease, retaining failed final retirement for retry.</summary>
    /// <param name="stageOwner">The transferred stage root; the existing Shared input owns any remaining lease.</param>
    /// <param name="preparationFailure">Optional original failure whose identity is preserved when cleanup also fails.</param>
    /// <returns>Completion after root release; successful playback's final lease owns the eventual file retirement.</returns>
    private async Task RetirePreparedStageAsync(MediaInputOwner stageOwner, Exception? preparationFailure)
    {
        try
        {
            await stageOwner.DisposeAsync();
        }
        catch (Exception cleanup)
        {
            _retiredSourceOwners.Add(stageOwner);
            if (preparationFailure is null)
            {
                throw;
            }
            preparationFailure.Data[StagingRetirementKey] = stageOwner;
            preparationFailure.Data[WindowsFirstMediaInput.CleanupFailureDataKey] = cleanup;
        }
    }

    /// <summary>Preserves the activation captured before any preparation instead of autoplaying a revisited pane.</summary>
    private bool ShouldAutoPlay(long? activation)
        => _view.VideoPlayer.IsPresentationActive && activation == _view.VideoPlayer.PresentationVersion;

    /// <summary>Moves size observation to the current shared player after fallback or decoded presentation replacement.</summary>
    private void SharedPlayerReplaced(object? sender, EventArgs args)
    {
        ObserveSharedPlayer(_sharedMedia.Player);
        if (!_disposed)
        {
            MediaOpened?.Invoke();
        }
    }

    /// <summary>Moves the size notification subscription, including a player already retired during native fallback.</summary>
    private void ObserveSharedPlayer(MediaPlayer? player)
    {
        var previous = _sharedObservedPlayer;
        _sharedObservedPlayer = null;
        DetachPlaybackTrace(previous);
        if (previous is not null)
        {
            try { previous.MediaOpened -= MediaPlayer_MediaOpened; }
            catch (ObjectDisposedException) { /* Shared already closed the previous native player. */ }
            catch (System.Runtime.InteropServices.COMException error) when (error.HResult == unchecked((int)0x80000013))
            {
                // RO_E_CLOSED is expected when fallback retired the former native source before notifying us.
            }
        }
        _sharedObservedPlayer = player;
        if (player is not null)
        {
            player.MediaOpened += MediaPlayer_MediaOpened;
            AttachPlaybackTrace(player);
        }
    }

    /// <summary>Wraps an original native/codec diagnostic in the current window's live preview caption.</summary>
    /// <param name="sender">The existing native session whose failure has already passed its source-generation guards.</param>
    /// <param name="message">The unchanged decoder or platform diagnostic, retained as a display argument.</param>
    private void SharedPlaybackFailed(object? sender, string message)
    {
        if (!_disposed)
        {
            ShowPreviewError("VideoPreview.Error", message);
        }
    }

    /// <summary>Publishes source data and live unknown metadata without replacing the retained playback session.</summary>
    /// <param name="entry">The accepted source row whose display values are captured before asynchronous preparation.</param>
    private void ShowPreviewShell(SfdFileEntry entry)
    {
        _view.PreviewLoading.IsActive = true;
        _view.VideoPlaceholderPanel.Visibility = Visibility.Collapsed;
        LiveText.SetValue(_view.PreviewErrorText, TextBlock.TextProperty, string.Empty);
        _view.PreviewErrorText.Visibility = Visibility.Collapsed;

        LiveText.SetValue(_view.PreviewFileNameText, TextBlock.TextProperty, entry.FileName);
        object resolution = string.IsNullOrWhiteSpace(entry.ResolutionDisplay)
            ? new ResourceArgument("VideoBrowser.ValueUnknown")
            : entry.ResolutionDisplay;
        object duration = string.IsNullOrWhiteSpace(entry.DurationDisplay)
            ? new ResourceArgument("VideoBrowser.ValueUnknown")
            : entry.DurationDisplay;
        object size = string.IsNullOrWhiteSpace(entry.SizeDisplay)
            ? new ResourceArgument("VideoBrowser.ValueUnknown")
            : entry.SizeDisplay;
        LiveText.Bind(_view.PreviewInfoText, TextBlock.TextProperty,
            "VideoPreview.Metadata", resolution, duration, size);
    }

    /// <summary>Lets Shared drain native requests before detaching its player and retiring the retained source.</summary>
    private void StopPlayback()
    {
        ObserveSharedPlayer(null);
        _playbackRetirement = _sharedMedia.ClearAsync().AsTask();
        _ = ObserveRetirementAsync(_playbackRetirement);
    }

    /// <summary>Observes the current shared player without issuing playback or seek commands.</summary>
    /// <param name="player">The newly published native owner.</param>
    private void AttachPlaybackTrace(MediaPlayer player)
    {
        if (!_tracePlayback)
        {
            return;
        }
        _traceSession = player.PlaybackSession;
        _traceSession.PlaybackStateChanged += TracePlaybackStateChanged;
        _traceSession.SeekCompleted += TraceSeekCompleted;
        player.MediaFailed += TraceMediaFailed;
        _traceCommandManager = player.CommandManager;
        _traceCommandManager.PlayReceived += TracePlayReceived;
        _traceCommandManager.PauseReceived += TracePauseReceived;
        _traceCommandManager.PositionReceived += TracePositionReceived;
        _traceTemplateScans = 0;
        _view.VideoPlayer.LayoutUpdated += TraceTransportLayoutUpdated;
        TraceTransportLayoutUpdated(null, null);
    }

    /// <summary>Retires bounded diagnostics even when Shared already closed the previous native player.</summary>
    /// <param name="player">The previous observed player, possibly already closed by native fallback.</param>
    private void DetachPlaybackTrace(MediaPlayer? player)
    {
        var session = _traceSession;
        var commands = _traceCommandManager;
        _traceSession = null;
        _traceCommandManager = null;
        _view.VideoPlayer.LayoutUpdated -= TraceTransportLayoutUpdated;
        foreach (var button in _traceButtons)
        {
            button.Click -= TraceTransportClick;
            button.RemoveHandler(UIElement.PointerPressedEvent, new PointerEventHandler(TraceTransportPointerPressed));
            button.RemoveHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(TraceTransportPointerReleased));
        }
        _traceButtons.Clear();
        try
        {
            if (session is not null)
            {
                session.PlaybackStateChanged -= TracePlaybackStateChanged;
                session.SeekCompleted -= TraceSeekCompleted;
            }
            if (commands is not null)
            {
                commands.PlayReceived -= TracePlayReceived;
                commands.PauseReceived -= TracePauseReceived;
                commands.PositionReceived -= TracePositionReceived;
            }
            if (player is not null && _tracePlayback)
            {
                player.MediaFailed -= TraceMediaFailed;
            }
        }
        catch (ObjectDisposedException) { /* Shared already closed the previous native player. */ }
        catch (System.Runtime.InteropServices.COMException error) when (error.HResult == unchecked((int)0x80000013))
        {
            // RO_E_CLOSED is expected after Shared fallback retires the native source.
        }
        if (_bufferedPlaybackTrace is not null)
        {
            PlaybackTrace[] records;
            lock (_bufferedPlaybackTrace)
            {
                records = [.. _bufferedPlaybackTrace];
                _bufferedPlaybackTrace.Clear();
            }
            foreach (var record in records)
            {
                WritePlaybackTrace(record);
            }
        }
    }

    /// <summary>Updates the native viewport size only for the source still owned by this controller.</summary>
    private void MediaPlayer_MediaOpened(MediaPlayer sender, object args)
    {
        _view.VideoPlayer.DispatcherQueue.TryEnqueue(() =>
        {
            if (!_disposed && ReferenceEquals(sender, _sharedMedia.Player))
            {
                MediaOpened?.Invoke();
            }
        });
    }

    /// <summary>Observes the owned player's native state only in an explicitly requested diagnostic run.</summary>
    /// <param name="sender">The playback session producing the state notification.</param>
    /// <param name="args">The platform's unused payload.</param>
    private void TracePlaybackStateChanged(MediaPlaybackSession sender, object args) => TracePlayback(sender, "state");

    /// <summary>Records native seek completion separately from the transport slider's requested value.</summary>
    /// <param name="sender">The playback session which completed its seek.</param>
    /// <param name="args">The platform's unused payload.</param>
    private void TraceSeekCompleted(MediaPlaybackSession sender, object args) => TracePlayback(sender, "seek-completed");

    /// <summary>Finds the retained stock Play buttons for a bounded, explicitly enabled input diagnostic.</summary>
    /// <param name="sender">The presentation owner publishing layout, or null for the initial scan.</param>
    /// <param name="args">The platform's unused layout payload.</param>
    /// <remarks>At most 32 layout scans visit 512 native visual nodes each. Handlers detach when their player retires.</remarks>
    private void TraceTransportLayoutUpdated(object? sender, object? args)
    {
        if (_disposed || _traceSession is null || ++_traceTemplateScans > 32)
        {
            _view.VideoPlayer.LayoutUpdated -= TraceTransportLayoutUpdated;
            return;
        }
        var pending = new Stack<DependencyObject>();
        pending.Push(_view.VideoPlayer.TransportControls);
        var visited = 0;
        while (pending.Count > 0 && visited++ < 512)
        {
            var node = pending.Pop();
            if (node is ButtonBase { Name: "PlayPauseButton" or "PlayPauseButtonOnLeft" } button)
            {
                _traceButtons.Add(button);
                button.Click += TraceTransportClick;
                button.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(TraceTransportPointerPressed), true);
                button.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(TraceTransportPointerReleased), true);
            }
            var children = VisualTreeHelper.GetChildrenCount(node);
            for (var index = 0; index < children && pending.Count < 512; index++)
            {
                pending.Push(VisualTreeHelper.GetChild(node, index));
            }
        }
        if (_traceButtons.Count > 0)
        {
            _view.VideoPlayer.LayoutUpdated -= TraceTransportLayoutUpdated;
            TracePlayback(_traceSession, "buttons-attached");
        }
    }

    /// <summary>Records the actual stock button Click event without issuing or altering a command.</summary>
    /// <param name="sender">The stock Play/Pause button currently attached to this player.</param>
    /// <param name="args">The native click payload.</param>
    private void TraceTransportClick(object sender, RoutedEventArgs args) => TraceTransportInput(sender, "button-click");

    /// <summary>Observes native press routing even when the stock button handles the event.</summary>
    /// <param name="sender">The attached stock button.</param>
    /// <param name="args">The native pointer event; its handled state is preserved.</param>
    private void TraceTransportPointerPressed(object sender, PointerRoutedEventArgs args) => TraceTransportInput(sender, "button-pressed");

    /// <summary>Observes native release routing even when the stock button handles the event.</summary>
    /// <param name="sender">The attached stock button.</param>
    /// <param name="args">The native pointer event; its handled state is preserved.</param>
    private void TraceTransportPointerReleased(object sender, PointerRoutedEventArgs args) => TraceTransportInput(sender, "button-released");

    /// <summary>Rejects input notifications from retired template buttons or a retired player.</summary>
    /// <param name="sender">The native button publishing the event.</param>
    /// <param name="eventName">A fixed diagnostic event label.</param>
    private void TraceTransportInput(object sender, string eventName)
    {
        if (sender is ButtonBase button && _traceButtons.Contains(button) && _traceSession is { } session)
        {
            TracePlayback(session, eventName);
        }
    }

    /// <summary>Records receipt of a native Play command without handling or delaying it.</summary>
    /// <param name="sender">The command manager associated with the still-owned player.</param>
    /// <param name="args">The command payload, left unchanged for normal SDK processing.</param>
    private void TracePlayReceived(MediaPlaybackCommandManager sender, MediaPlaybackCommandManagerPlayReceivedEventArgs args) =>
        TraceCommand(sender, "command-play-received");

    /// <summary>Records a native Pause command without modifying SDK command processing.</summary>
    /// <param name="sender">The command manager associated with the still-owned player.</param>
    /// <param name="args">The unmodified native command payload.</param>
    private void TracePauseReceived(MediaPlaybackCommandManager sender, MediaPlaybackCommandManagerPauseReceivedEventArgs args) =>
        TraceCommand(sender, "command-pause-received");

    /// <summary>Records the requested native seek position separately from completion.</summary>
    /// <param name="sender">The command manager associated with the still-owned player.</param>
    /// <param name="args">The unmodified command and its requested position.</param>
    private void TracePositionReceived(MediaPlaybackCommandManager sender, MediaPlaybackCommandManagerPositionReceivedEventArgs args) =>
        TraceCommand(sender, "command-position-received", args.Position.TotalSeconds);

    /// <summary>Rejects command callbacks from a retired player before recording diagnostic state.</summary>
    /// <param name="sender">The native command manager producing the callback.</param>
    /// <param name="eventName">A fixed native command diagnostic label.</param>
    /// <param name="requestedPosition">The requested seek position, when present.</param>
    private void TraceCommand(MediaPlaybackCommandManager sender, string eventName, double? requestedPosition = null)
    {
        if (ReferenceEquals(sender, _traceCommandManager) && _traceSession is { } session)
        {
            TracePlayback(session, eventName, requestedPosition);
        }
    }

    /// <summary>Records native failure classification without changing the user's existing error flow.</summary>
    /// <param name="sender">The player reporting failure.</param>
    /// <param name="args">The native error classification; no source path or exception message is emitted.</param>
    private void TraceMediaFailed(MediaPlayer sender, MediaPlayerFailedEventArgs args)
    {
        if (ReferenceEquals(sender, _sharedMedia.Player) && _traceSession is { } session)
        {
            TracePlayback(session, "failed-" + args.Error);
        }
    }

    /// <summary>Writes at most 512 invariant native state records for this controller's lifetime.</summary>
    /// <param name="session">The exact still-owned session; retired callbacks are ignored.</param>
    /// <param name="eventName">The fixed event or native failure classification.</param>
    /// <param name="requestedPosition">An optional native seek command position.</param>
    /// <remarks>Mode buffered retains value records until player retirement; mode 1 writes immediately. All handlers detach before disposal.</remarks>
    private void TracePlayback(MediaPlaybackSession session, string eventName, double? requestedPosition = null)
    {
        if (!_tracePlayback || _disposed || !ReferenceEquals(session, _traceSession) ||
            Volatile.Read(ref _tracePlaybackEvents) >= 512 || Interlocked.Increment(ref _tracePlaybackEvents) > 512)
        {
            return;
        }
        try
        {
            var record = new PlaybackTrace(DateTime.UtcNow, eventName, session.PlaybackState,
                session.Position.TotalSeconds, session.PlaybackRate,
                _traceCommandManager?.PlayBehavior.IsEnabled, requestedPosition);
            if (_bufferedPlaybackTrace is not null)
            {
                lock (_bufferedPlaybackTrace)
                {
                    if (ReferenceEquals(session, _traceSession))
                    {
                        _bufferedPlaybackTrace.Add(record);
                    }
                }
                return;
            }
            WritePlaybackTrace(record);
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException or System.Runtime.InteropServices.COMException)
        {
            // A late native callback or unavailable diagnostic stream must not alter playback.
        }
    }

    /// <summary>Serializes captured diagnostic values after their native owner may have retired.</summary>
    /// <param name="record">One bounded native state snapshot.</param>
    private static void WritePlaybackTrace(PlaybackTrace record)
    {
        try
        {
            Console.Error.WriteLine(string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"NMT_VID_PLAYER\t{record.Utc:O}\t{record.Event}\t{record.State}\t{record.Position}\t{record.Rate}\t{record.PlayEnabled}\t{record.RequestedPosition}"));
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException)
        {
            // Optional buffered evidence must not interrupt source retirement.
        }
    }

    private readonly record struct PlaybackTrace(DateTime Utc, string Event, MediaPlaybackState State,
        double Position, double Rate, bool? PlayEnabled, double? RequestedPosition);

    /// <summary>Refreshes only the existing error display while native playback and diagnostic ownership stay unchanged.</summary>
    /// <param name="resourceKey">The application presentation message to retain across language changes.</param>
    /// <param name="arguments">Original source values or decoder diagnostics, never interpreted as resource identifiers.</param>
    private void ShowPreviewError(string resourceKey, params object?[] arguments)
    {
        if (_disposed)
        {
            return;
        }

        _view.PreviewLoading.IsActive = false;
        _view.VideoPlaceholderPanel.Visibility = Visibility.Visible;
        LiveText.Bind(_view.PreviewErrorText, TextBlock.TextProperty, resourceKey, arguments);
        _view.PreviewErrorText.Visibility = Visibility.Visible;
    }

}
