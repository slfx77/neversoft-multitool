using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NeversoftMultitool.Core.Formats;
using Slfx77.Multitool.Core.Browsing;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Playback;
using Windows.Media.Core;
using Windows.Media.Playback;
using Slfx77.Multitool.WinUI.Playback;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using NeversoftMultitool.Core.Formats.Video;
using NeversoftMultitool.Core.Formats.Vid1;

namespace NeversoftMultitool;

/// <summary>Owns native preview preparation, source leases and retirement on the UI thread.</summary>
internal sealed class VideoConverterTabPreviewController : IDisposable, IAsyncDisposable
{
    private static readonly TimeSpan CacheMaxAge = TimeSpan.FromDays(30);
    private const string StagingRetirementKey = "NeversoftMultitool.VideoPreview.StagingRetirement";

    private readonly string _cacheDir;
    private readonly VideoPreviewView _view;
    private bool _disposed;
    private MediaPlayer? _mediaPlayer;
    private readonly NativeMediaSession _sharedMedia;
    private MediaPlayer? _sharedObservedPlayer;
    private DecodedMediaProviderChain? _decoders;
    private Task _playbackRetirement = Task.CompletedTask;
    private readonly List<IAsyncDisposable> _retiredSourceOwners = [];
    private CancellationTokenSource? _previewCts;
    private Task _previewTask = Task.CompletedTask;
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
    private readonly object _seekCommandSync = new();
    private Vid1MediaSource? _seekStream;
    private MediaPlaybackSession? _seekSession;
    private MediaPlaybackCommandManager? _seekCommands;
    private bool _seekHasStarted;
    private bool _seekPending;
    private bool _seekOverlapping;
    private bool _seekCompletionObserved;
    private (long SourceVersion, TimeSpan Target)? _earlySeekCompletion;
    private long _seekGeneration;
    private (long Seek, long Presentation, TimeSpan Target)? _pendingSeekPlay;
    private TimeSpan _seekRequestedPosition;
    private long _seekSourceVersion;

    public VideoConverterTabPreviewController(VideoPreviewView view)
    {
        _view = view;
        _sharedMedia = new NativeMediaSession(view.VideoPlayer);
        _sharedMedia.PlayerReplaced += SharedPlayerReplaced;
        _sharedMedia.Failed += SharedPlaybackFailed;
        _cacheDir = Path.Combine(view.TempDir, "cache");
        _ = Task.Run(PruneStaleCacheEntries);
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
            var session = (_sharedMedia.Player ?? _mediaPlayer)?.PlaybackSession;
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

        ArchiveVideoTempFile? staged = null;
        try
        {
            using (var input = entry.Source.OpenRead(token))
            {
                staged = await ArchiveVideoTempFile.WriteAsync("VideoPreview", entry.FileName, input, token)
                    .ConfigureAwait(false);
            }
            return staged;
        }
        catch (Exception failure)
        {
            // A source may fail during disposal after copying has completed.
            if (staged is not null)
            {
                try { await staged.DisposeAsync(); }
                catch (Exception cleanup)
                {
                    failure.Data[StagingRetirementKey] = staged;
                    failure.Data["NeversoftMultitool.VideoPreview.StagingCleanupFailure"] = cleanup;
                }
            }
            throw;
        }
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
        var cancellation = snapshot is null ? new CancellationTokenSource()
            : CancellationTokenSource.CreateLinkedTokenSource(snapshot.CancellationToken);
        var previousCancellation = _previewCts;
        var previousTask = _previewTask;
        var generation = checked(++_previewGeneration);
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _previewCts = cancellation;
        _previewTask = completion.Task;
        _ = CompletePreparationAsync(RunPreviewAsync(entry, ffmpegAvailable, snapshot, lease, autoplay,
            generation, cancellation, previousTask, previousCancellation), completion);
        return completion.Task;
    }

    /// <summary>Transfers terminal state only after the complete retained operation has finished.</summary>
    /// <param name="execution">The owned operation.</param><param name="completion">Its prepublished completion owner.</param>
    /// <returns>Completion after observing and transferring success, cancellation or failure.</returns>
    private static async Task CompletePreparationAsync(Task execution, TaskCompletionSource completion)
    {
        try
        {
            await execution.ConfigureAwait(false);
            completion.TrySetResult();
        }
        catch (OperationCanceledException exception) { completion.TrySetCanceled(exception.CancellationToken); }
        catch (Exception exception) { completion.TrySetException(exception); }
    }

    /// <summary>Serializes preparation behind its predecessor while retaining source ownership through all cleanup.</summary>
    /// <param name="entry">The accepted occurrence.</param><param name="ffmpegAvailable">The fallback capability.</param>
    /// <param name="snapshot">The matching source.</param><param name="lease">The already acquired source lease.</param>
    /// <param name="autoplay">The original pane activation, never refreshed after an await.</param>
    /// <param name="generation">The preview identity.</param><param name="cancellation">The source-linked token owner.</param>
    /// <param name="previousTask">The complete predecessor.</param><param name="previousCancellation">Its cancellation owner.</param>
    /// <returns>Completion after materialization/conversion and source release.</returns>
    private async Task RunPreviewAsync(SfdFileEntry entry, bool ffmpegAvailable, BrowserSnapshot? snapshot,
        BrowserLease? lease, long? autoplay, long generation, CancellationTokenSource cancellation,
        Task previousTask, CancellationTokenSource? previousCancellation)
    {
        var token = cancellation.Token;
        var sourceOwner = lease is null ? new MediaInputOwner() : new MediaInputOwner(lease);
        try
        {
            var priorCancellation = previousCancellation?.CancelAsync() ?? Task.CompletedTask;
            try { StopPlayback(); }
            finally
            {
                try { await Task.WhenAll(ObserveRetirementAsync(previousTask), priorCancellation, _playbackRetirement); }
                finally { previousCancellation?.Dispose(); }
                await RetrySourceRetirementsAsync();
            }
            token.ThrowIfCancellationRequested();
            if (!IsCurrentPreview(generation, token))
            {
                return;
            }
            if (entry.Source is ArchiveAssetSource archiveEntry &&
                (snapshot?.Source is not ExploreArchiveSource archive || !archive.Owns(archiveEntry)))
            {
                throw new InvalidOperationException("The archive entry does not belong to this preview source.");
            }
            var reference = snapshot is null ? null
                : VideoPosterReference.TryCreate(snapshot.Source, entry.Source, entry.RelativePath);
            await PreparePreviewAsync(entry, ffmpegAvailable, sourceOwner, reference, autoplay, generation, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception exception) { ShowCurrentPreviewError(generation, token, $"Preview error: {exception.Message}"); }
        finally
        {
            // The current token owns native fallback and decoding for the full selected-source lifetime.
            if (!ReferenceEquals(_previewCts, cancellation))
            {
                cancellation.Dispose();
            }
            try { await sourceOwner.DisposeAsync(); }
            catch (Exception cleanup)
            {
                _retiredSourceOwners.Add(sourceOwner);
                System.Diagnostics.Trace.TraceError("Video source retirement failed: {0}", cleanup);
                ShowCurrentPreviewError(generation, token, $"Source retirement failed: {cleanup.Message}");
            }
        }
    }

    /// <summary>Prepares direct or converted native media under the caller's complete operation lifetime.</summary>
    /// <param name="entry">The validated occurrence.</param><param name="ffmpegAvailable">The captured fallback capability.</param>
    /// <param name="sourceOwner">Existing source lifetime, retained independently by ongoing decoded playback.</param>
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

        if (OrdinalIsStr(entry.FileName))
        {
            await StartSharedStrPlaybackAsync(entry, sourceOwner, reference, autoplayVersion, generation, token);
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
            if (ex.Data[StagingRetirementKey] is IAsyncDisposable stagedOwner)
            {
                _retiredSourceOwners.Add(new MediaInputOwner(stagedOwner, sourceOwner.AcquireLease()));
            }
            ShowCurrentPreviewError(generation, token, $"Preview prep failed: {ex.Message}");
            return;
        }

        // The retained legacy VID preview fully materializes its media source, while
        // fallback conversion moves the result to the cache. The archive stage
        // is therefore needed only until this preview attempt completes.
        using var previewStage = stagedPreview;
        token.ThrowIfCancellationRequested();
        var previewPath = stagedPreview?.Path ?? entry.Source.FileSystemPath
            ?? throw new InvalidOperationException("The video source has no prepared input path.");

        if (OrdinalIsVid(entry.FileName)
            && await TryStartDirectVidPlaybackAsync(previewPath, autoplayVersion, generation, token))
        {
            return;
        }

        if (!IsCurrentPreview(generation, token))
        {
            return;
        }

        if (!ffmpegAvailable)
        {
            ShowCurrentPreviewError(generation, token, "ffmpeg required for preview");
            return;
        }

        // Converted previews cache on disk keyed by source identity, so a file
        // previewed in an earlier session plays instantly.
        var cachePath = GetPreviewCachePath(entry);
        string? mp4Path;
        if (File.Exists(cachePath))
        {
            mp4Path = cachePath;
        }
        else
        {
            var conversionTask = Task.Run(() =>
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

            try
            {
                mp4Path = await conversionTask;
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                if (!IsCurrentPreview(generation, token))
                {
                    return;
                }

                ShowCurrentPreviewError(generation, token, $"Preview error: {ex.Message}");
                return;
            }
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

        ShowCurrentPreviewError(generation, token, "Failed to convert for preview");
    }

    /// <summary>Stops playback immediately and observes retirement for legacy synchronous callers.</summary>
    public void ClearPreview() => _ = ObserveRetirementAsync(ClearPreviewAsync());

    /// <summary>Clears the current presentation and drains its complete preparation chain.</summary>
    /// <returns>The retained retirement task; its completion cannot clear a later selection.</returns>
    public Task ClearPreviewAsync() => _disposed ? _disposeTask ?? _previewTask : RetirePreviewAsync(clearShell: true);

    /// <summary>Publishes retirement before native callbacks can reenter selection or shutdown.</summary>
    /// <param name="clearShell">Whether to restore the empty presentation.</param><returns>The retained cleanup task.</returns>
    private Task RetirePreviewAsync(bool clearShell)
    {
        var previousTask = _previewTask;
        var previousCancellation = _previewCts;
        var generation = checked(++_previewGeneration);
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _previewCts = null;
        _previewTask = completion.Task;
        _ = CompletePreparationAsync(RunRetirementAsync(previousTask, previousCancellation, generation, clearShell), completion);
        return completion.Task;
    }

    /// <summary>Stops the player immediately, then waits for the full preceding operation and cancellation callbacks.</summary>
    /// <param name="previousTask">The preparation chain.</param><param name="previousCancellation">Its current cancellation owner.</param>
    /// <param name="generation">The empty-state identity.</param><param name="clearShell">Whether to reset the active controls.</param>
    /// <returns>Completion after source ownership has drained, including unexpected cleanup failures.</returns>
    private async Task RunRetirementAsync(Task previousTask, CancellationTokenSource? previousCancellation,
        long generation, bool clearShell)
    {
        var cancellation = previousCancellation?.CancelAsync() ?? Task.CompletedTask;
        try
        {
            StopPlayback();
            if (clearShell && !_disposed && generation == _previewGeneration)
            {
                _view.PreviewLoading.IsActive = false;
                _view.VideoPlaceholderPanel.Visibility = Visibility.Visible;
                _view.PreviewFileNameText.Text = string.Empty;
                _view.PreviewInfoText.Text = string.Empty;
                _view.PreviewErrorText.Visibility = Visibility.Collapsed;
            }
        }
        finally
        {
            try
            {
                try
                {
                    await Task.WhenAll(ObserveRetirementAsync(previousTask), cancellation, _playbackRetirement);
                }
                finally
                {
                    // A factory canceled during Clear can publish a failed cleanup handle while draining.
                    await _sharedMedia.ClearAsync();
                    await RetrySourceRetirementsAsync();
                }
            }
            finally { previousCancellation?.Dispose(); }
        }
    }

    /// <summary>Observes asynchronous failures without discarding the task retained by the controller.</summary>
    /// <param name="retirement">The already-started cleanup.</param><returns>Completion after any failure is recorded.</returns>
    private static async Task ObserveRetirementAsync(Task retirement)
    {
        try { await retirement; }
        catch (Exception exception) { System.Diagnostics.Trace.TraceError("Video preview retirement failed: {0}", exception); }
    }

    /// <summary>Retries failed source cleanup without losing the source or later prerequisites on another failure.</summary>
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

    /// <summary>Shows failures only for the current selection so retired sources cannot replace its status.</summary>
    /// <param name="generation">The preview identity.</param><param name="token">Its source-linked token.</param>
    /// <param name="message">The existing user-facing failure text.</param>
    private void ShowCurrentPreviewError(long generation, CancellationToken token, string message)
    {
        if (IsCurrentPreview(generation, token))
        {
            ShowPreviewError(message);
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

    /// <summary>Lets Windows admit STR before the shared FFmpeg/application codec chain and native delivery bridge.</summary>
    /// <param name="entry">The exact loose or archived occurrence.</param>
    /// <param name="sourceOwner">The retained original source; its lease remains until native decoding drains.</param>
    /// <param name="reference">The exact optional source occurrence, never a display-name identity.</param>
    /// <param name="autoplayVersion">Captured pane activation.</param><param name="generation">Selection identity.</param>
    /// <param name="token">Cancellation for the complete playback lifetime.</param>
    private async Task StartSharedStrPlaybackAsync(SfdFileEntry entry, MediaInputOwner sourceOwner, AssetReference? reference,
        long? autoplayVersion, long generation, CancellationToken token)
    {
        var decoders = _decoders ?? throw new InvalidOperationException("Video codec providers were not configured.");
        await _sharedMedia.ReplaceAsync(async preparationToken =>
        {
            var sourceRetention = sourceOwner.AcquireLease();
            IAsyncDisposable? retained = sourceRetention;
            try
            {
                var path = entry.Source.FileSystemPath;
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
                var input = new MediaDecoderInput(path, Path.GetFileName(entry.FileName), reference);
                var transferred = retained ?? throw new InvalidOperationException("Prepared video ownership was lost.");
                retained = null; // WindowsFirstMediaInput owns prerequisites on entry, including failed admission.
                return await WindowsFirstMediaInput.CreateAsync(input, transferred, decoders, preparationToken);
            }
            catch (Exception failure)
            {
                if (retained is not null)
                {
                    if (failure.Data[WindowsFirstMediaInput.RetirementDataKey] is IAsyncDisposable partial)
                    {
                        retained = new MediaInputOwner(partial, retained);
                    }
                    try { await retained.DisposeAsync(); }
                    catch (Exception cleanup)
                    {
                        failure.Data[WindowsFirstMediaInput.RetirementDataKey] = retained;
                        failure.Data[WindowsFirstMediaInput.CleanupFailureDataKey] = cleanup;
                    }
                }
                throw;
            }
        }, ShouldAutoPlay(autoplayVersion), token);
        if (IsCurrentPreview(generation, token))
        {
            _view.PreviewLoading.IsActive = false;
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
        }
    }

    /// <summary>Displays native admission and asynchronous decoder failures for the session's current selection.</summary>
    private void SharedPlaybackFailed(object? sender, string message)
    {
        if (!_disposed)
        {
            ShowPreviewError(message);
        }
    }

    /// <summary>Retains direct VID materialization and rejects media completed for a retired selection.</summary>
    /// <param name="filePath">The retained loose or staged input.</param><param name="autoplayVersion">Captured activation.</param>
    /// <param name="generation">The selected preview.</param><param name="cancellationToken">The source-linked token.</param>
    /// <returns>True when this selection accepts direct playback; false preserves the existing fallback path.</returns>
    private async Task<bool> TryStartDirectVidPlaybackAsync(string filePath, long? autoplayVersion, long generation, CancellationToken cancellationToken)
    {
        try
        {
            var prepared = await Task.Run(() =>
            {
                var source = Vid1MediaSource.Create(filePath, out var stream);
                return (Source: source, Stream: stream);
            }, cancellationToken);
            var mediaSource = prepared.Source;
            if (!IsCurrentPreview(generation, cancellationToken) || mediaSource == null)
            {
                mediaSource?.Dispose();
                return false;
            }

            _view.PreviewLoading.IsActive = false;
            StartPlayback(mediaSource, autoplayVersion, generation, cancellationToken, prepared.Stream);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch
        {
            return false;
        }
    }

    private void ShowPreviewShell(SfdFileEntry entry)
    {
        _view.PreviewLoading.IsActive = true;
        _view.VideoPlaceholderPanel.Visibility = Visibility.Collapsed;
        _view.PreviewErrorText.Visibility = Visibility.Collapsed;

        _view.PreviewFileNameText.Text = entry.FileName;
        var infoItems = new List<string>();
        if (!string.IsNullOrEmpty(entry.ResolutionDisplay))
        {
            infoItems.Add(entry.ResolutionDisplay);
        }

        if (!string.IsNullOrEmpty(entry.DurationDisplay))
        {
            infoItems.Add(entry.DurationDisplay);
        }

        if (!string.IsNullOrEmpty(entry.SizeDisplay))
        {
            infoItems.Add(entry.SizeDisplay);
        }

        _view.PreviewInfoText.Text = string.Join(" | ", infoItems);
    }

    /// <summary>Retains the decoded media source and autoplay policy with stock WinUI transport controls.</summary>
    /// <param name="source">The prepared source transferred to the player or disposed when stale.</param>
    /// <param name="autoplayVersion">The original pane activation.</param><param name="generation">The preview identity.</param>
    /// <param name="cancellationToken">Its source-linked token.</param><param name="nativeStream">The existing VID1 seek adapter.</param>
    private void StartPlayback(MediaSource source, long? autoplayVersion, long generation,
        CancellationToken cancellationToken, Vid1MediaSource? nativeStream = null)
    {
        if (!IsCurrentPreview(generation, cancellationToken))
        {
            source.Dispose();
            return;
        }

        StopPlayback();
        if (!IsCurrentPreview(generation, cancellationToken))
        {
            source.Dispose();
            return;
        }
        _mediaPlayer = new MediaPlayer { Volume = _view.VideoPlayer.Volume };
        _mediaPlayer.MediaOpened += MediaPlayer_MediaOpened;
        if (nativeStream is not null)
        {
            AttachSeekCommands(nativeStream, _mediaPlayer);
        }
        if (_tracePlayback)
        {
            _traceSession = _mediaPlayer.PlaybackSession;
            _traceSession.PlaybackStateChanged += TracePlaybackStateChanged;
            _traceSession.SeekCompleted += TraceSeekCompleted;
            _mediaPlayer.MediaFailed += TraceMediaFailed;
            _traceCommandManager = _mediaPlayer.CommandManager;
            _traceCommandManager.PlayReceived += TracePlayReceived;
            _traceCommandManager.PauseReceived += TracePauseReceived;
            _traceCommandManager.PositionReceived += TracePositionReceived;
        }
        _mediaPlayer.Source = source;
        _view.VideoPlayer.SetPlayer(_mediaPlayer);
        if (!IsCurrentPreview(generation, cancellationToken))
        {
            return;
        }
        if (_tracePlayback)
        {
            _traceTemplateScans = 0;
            _view.VideoPlayer.LayoutUpdated += TraceTransportLayoutUpdated;
            TraceTransportLayoutUpdated(null, null);
        }
        _view.VideoPlaceholderPanel.Visibility = Visibility.Collapsed;
        if (IsCurrentPreview(generation, cancellationToken) && _view.VideoPlayer.IsPresentationActive &&
            autoplayVersion == _view.VideoPlayer.PresentationVersion)
        {
            _mediaPlayer.Play();
        }
    }


    /// <summary>Detaches the stock media element before disposing this controller's native player.</summary>
    private void StopPlayback()
    {
        ObserveSharedPlayer(null);
        _playbackRetirement = _sharedMedia.ClearAsync().AsTask();
        _ = ObserveRetirementAsync(_playbackRetirement);
        DetachSeekCommands();
        _view.VideoPlayer.LayoutUpdated -= TraceTransportLayoutUpdated;
        foreach (var button in _traceButtons)
        {
            button.Click -= TraceTransportClick;
            button.RemoveHandler(UIElement.PointerPressedEvent, new PointerEventHandler(TraceTransportPointerPressed));
            button.RemoveHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(TraceTransportPointerReleased));
        }
        _traceButtons.Clear();
        if (_traceCommandManager is not null)
        {
            _traceCommandManager.PlayReceived -= TracePlayReceived;
            _traceCommandManager.PauseReceived -= TracePauseReceived;
            _traceCommandManager.PositionReceived -= TracePositionReceived;
            _traceCommandManager = null;
        }
        if (_mediaPlayer is not null)
        {
            // Shared drains decoded requests before detaching its player. Only the legacy VID owner detaches here.
            _view.VideoPlayer.SetPlayer(null);
            if (_traceSession is not null)
            {
                _traceSession.PlaybackStateChanged -= TracePlaybackStateChanged;
                _traceSession.SeekCompleted -= TraceSeekCompleted;
                _traceSession = null;
                _mediaPlayer.MediaFailed -= TraceMediaFailed;
            }
            _mediaPlayer.MediaOpened -= MediaPlayer_MediaOpened;
            _mediaPlayer.Pause();
            _mediaPlayer.Source = null;
        }
        _mediaPlayer?.Dispose();
        _mediaPlayer = null;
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

    /// <summary>Coordinates only this VID source's explicit native seeks with the SDK Play command.</summary>
    /// <param name="stream">The exact source publishing Starting; slider positions are not a seek proxy.</param>
    /// <param name="player">The player whose source has not yet been assigned.</param>
    private void AttachSeekCommands(Vid1MediaSource stream, MediaPlayer player)
    {
        lock (_seekCommandSync)
        {
            _seekStream = stream;
            _seekSession = player.PlaybackSession;
            _seekCommands = player.CommandManager;
            _seekHasStarted = false;
            _seekPending = false;
            _seekOverlapping = false;
            _seekCompletionObserved = false;
            _earlySeekCompletion = null;
            _seekGeneration++;
            stream.StartingRequested += SeekStreamStarting;
            stream.StartingReady += SeekStreamReady;
            _seekSession.SeekCompleted += SeekCommandCompleted;
            _seekCommands.PlayReceived += SeekPlayReceived;
            _seekCommands.PauseReceived += SeekPauseReceived;
            player.MediaFailed += SeekMediaFailed;
            _view.VideoPlayer.PresentationDeactivated += SeekPresentationDeactivated;
            _view.VideoPlayer.NativeStopRequested += SeekNativeStopRequested;
        }
    }

    /// <summary>Cancels the deferred command before retiring subscriptions or disposing its player.</summary>
    private void DetachSeekCommands()
    {
        lock (_seekCommandSync)
        {
            CompleteSeekPlayLocked(allow: false);
            if (_seekStream is not null)
            {
                _seekStream.StartingRequested -= SeekStreamStarting;
                _seekStream.StartingReady -= SeekStreamReady;
            }
            if (_seekSession is not null)
            {
                _seekSession.SeekCompleted -= SeekCommandCompleted;
            }
            if (_seekCommands is not null)
            {
                _seekCommands.PlayReceived -= SeekPlayReceived;
                _seekCommands.PauseReceived -= SeekPauseReceived;
            }
            if (_mediaPlayer is not null)
            {
                _mediaPlayer.MediaFailed -= SeekMediaFailed;
            }
            _view.VideoPlayer.PresentationDeactivated -= SeekPresentationDeactivated;
            _view.VideoPlayer.NativeStopRequested -= SeekNativeStopRequested;
            _seekStream = null;
            _seekSession = null;
            _seekCommands = null;
            _seekPending = false;
            _seekCompletionObserved = false;
            _earlySeekCompletion = null;
            _seekGeneration++;
        }
    }

    /// <summary>Starts a native request epoch, retaining only a received intent for its exact announced target.</summary>
    /// <param name="sender">The source announcing the request before applying it.</param>
    /// <param name="position">The native target; null continues the current stream.</param>
    /// <param name="version">The exact source request identity used to reject an earlier completion.</param>
    private void SeekStreamStarting(Vid1MediaSource sender, TimeSpan? position, long version)
    {
        lock (_seekCommandSync)
        {
            if (!ReferenceEquals(sender, _seekStream))
            {
                return;
            }
            var wasStarted = _seekHasStarted;
            _seekHasStarted = true;
            if (position is not { } target)
            {
                return;
            }
            // Native Position changes before a queued Starting reaches the stream. Preserve only
            // the command for that exact value, including the platform's same-target reannouncements.
            var forward = _pendingSeekPlay is { } pending && pending.Target == target ? _pendingSeekPlay : null;
            if (forward is null)
            {
                CompleteSeekPlayLocked(allow: false);
            }
            _seekRequestedPosition = target;
            _seekSourceVersion = version;
            // Intent cancellation does not complete a native seek. Preserve the stricter
            // completion-after-readiness rule when a request supersedes an unfinished one.
            _seekOverlapping = _seekPending;
            _seekCompletionObserved = !_seekOverlapping &&
                _earlySeekCompletion is { } early && early.SourceVersion == version && early.Target == target;
            _earlySeekCompletion = null;
            _seekGeneration++;
            _seekPending = wasStarted;
            if (forward is { } retained)
            {
                _pendingSeekPlay = (_seekGeneration, retained.Presentation, retained.Target);
            }
            if (_traceSession is { } session)
            {
                TracePlayback(session, forward is null ? "seek-announced" : "play-carried", target.TotalSeconds);
            }
        }
    }

    /// <summary>Handles and retains Play intent only while the same source's explicit seek is incomplete.</summary>
    /// <param name="sender">The owned native command manager.</param>
    /// <param name="args">The native command, marked handled synchronously only when a seek is pending.</param>
    private void SeekPlayReceived(MediaPlaybackCommandManager sender, MediaPlaybackCommandManagerPlayReceivedEventArgs args)
    {
        lock (_seekCommandSync)
        {
            if (!ReferenceEquals(sender, _seekCommands))
            {
                return;
            }
            CompleteSeekPlayLocked(allow: false);
            if (!_seekPending)
            {
                return;
            }
            // Holding an SDK command deferral also loses Play during a paused seek.
            // Suppress its default processing now; the exact intent is handled once after native completion.
            args.Handled = true;
            _pendingSeekPlay = (_seekGeneration, _view.VideoPlayer.PresentationVersion, _seekSession!.Position);
            if (_traceSession is { } session)
            {
                TracePlayback(session, "play-held");
            }
        }
    }

    /// <summary>Releases the retained Play intent on the UI thread after native seek completion.</summary>
    /// <param name="sender">The exact session which completed the operation.</param>
    /// <param name="args">The unused native notification payload.</param>
    private void SeekCommandCompleted(MediaPlaybackSession sender, object args)
    {
        long generation;
        lock (_seekCommandSync)
        {
            if (!ReferenceEquals(sender, _seekSession))
            {
                return;
            }
            var announced = _seekStream?.CurrentStartingRequest;
            if (announced is not null && announced.Version != _seekSourceVersion)
            {
                // Starting publishes its version before calling this controller. Native completion
                // can win our lock first; carry it only into that exact forthcoming standalone request.
                if (!_seekPending)
                {
                    _earlySeekCompletion = (announced.Version, announced.Position);
                    TracePlayback(sender, "seek-before-announcement", announced.Position.TotalSeconds);
                }
                return;
            }
            // A completion from the previous seek can arrive after the next Starting. It cannot
            // release a new intent until that source request has actually produced its target sample.
            if (_seekStream is null ||
                (_pendingSeekPlay is { } pending && pending.Target != _seekRequestedPosition))
            {
                if (_traceSession is { } session)
                {
                    TracePlayback(session, "seek-completion-ignored", _seekRequestedPosition.TotalSeconds);
                }
                return;
            }
            if (!_seekStream.IsStartingReady(_seekSourceVersion))
            {
                // A standalone seek to zero can complete before its source preroll.
                // An overlapping completion may belong to the preceding request; never retain it.
                _seekCompletionObserved = !_seekOverlapping;
                if (_traceSession is { } session)
                {
                    TracePlayback(session, _seekOverlapping ? "seek-completion-ignored" : "seek-awaiting-source", _seekRequestedPosition.TotalSeconds);
                }
                return;
            }
            _seekCompletionObserved = true;
            _seekPending = false;
            generation = _seekGeneration;
        }
        QueueSeekPlay(sender, generation);
    }

    /// <summary>Completes a standalone seek whose native completion preceded the target sample.</summary>
    /// <param name="sender">The exact source whose target sample was submitted.</param>
    /// <param name="version">The captured source request identity.</param>
    private void SeekStreamReady(Vid1MediaSource sender, long version)
    {
        MediaPlaybackSession session;
        long generation;
        lock (_seekCommandSync)
        {
            if (!ReferenceEquals(sender, _seekStream) || version != _seekSourceVersion ||
                !_seekCompletionObserved || _seekOverlapping || !sender.IsStartingReady(version) ||
                _seekSession is not { } currentSession)
            {
                return;
            }
            _seekPending = false;
            session = currentSession;
            generation = _seekGeneration;
            TracePlayback(session, "seek-source-joined", _seekRequestedPosition.TotalSeconds);
        }
        QueueSeekPlay(session, generation);
    }

    /// <summary>Rechecks native request and presentation identity on the owning dispatcher.</summary>
    /// <param name="sender">The exact player session captured at readiness.</param>
    /// <param name="generation">The completed explicit request generation.</param>
    private void QueueSeekPlay(MediaPlaybackSession sender, long generation)
    {
        if (!_view.VideoPlayer.DispatcherQueue.TryEnqueue(() => ReleaseSeekPlay(sender, generation)))
        {
            lock (_seekCommandSync)
            {
                if (ReferenceEquals(sender, _seekSession) && generation == _seekGeneration)
                {
                    CompleteSeekPlayLocked(allow: false);
                }
            }
        }
    }

    /// <summary>Validates source, seek and presentation identity immediately before handling the deferred command.</summary>
    /// <param name="session">The session captured at native completion.</param>
    /// <param name="generation">The explicit seek epoch captured at native completion.</param>
    private void ReleaseSeekPlay(MediaPlaybackSession session, long generation)
    {
        lock (_seekCommandSync)
        {
            if (!ReferenceEquals(session, _seekSession) || generation != _seekGeneration ||
                _pendingSeekPlay is not { } pending || pending.Seek != generation)
            {
                return;
            }
            CompleteSeekPlayLocked(!_disposed && _view.VideoPlayer.IsPresentationActive &&
                pending.Presentation == _view.VideoPlayer.PresentationVersion);
        }
    }

    /// <summary>Handles or retires the one outstanding Play intent exactly once under the ownership lock.</summary>
    /// <param name="allow">True handles this received command with one direct Play; false cancels it.</param>
    private void CompleteSeekPlayLocked(bool allow)
    {
        if (_pendingSeekPlay is not { } pending)
        {
            return;
        }
        _pendingSeekPlay = null;
        var player = _mediaPlayer;
        try
        {
            if (allow && player is not null && ReferenceEquals(player, _mediaPlayer) &&
                pending.Seek == _seekGeneration && pending.Target == _seekRequestedPosition &&
                _seekStream is not null && _seekStream.IsStartingReady(_seekSourceVersion) && !_seekPending && !_disposed &&
                _view.VideoPlayer.IsPresentationActive && pending.Presentation == _view.VideoPlayer.PresentationVersion)
            {
                player.Play();
                if (_traceSession is { } playingSession)
                {
                    TracePlayback(playingSession, "play-after-seek");
                }
            }
            if (_traceSession is { } session)
            {
                TracePlayback(session, allow ? "play-intent-handled" : "play-intent-cancel");
            }
        }
        catch (Exception exception) when (exception is ObjectDisposedException or System.Runtime.InteropServices.COMException)
        {
            // The platform can close a failed source concurrently with its final command retirement.
        }
    }

    /// <summary>Cancels a deferred Play when a later native Pause command is received.</summary>
    /// <param name="sender">The still-owned native command manager.</param>
    /// <param name="args">The Pause command, whose normal SDK processing remains unchanged.</param>
    private void SeekPauseReceived(MediaPlaybackCommandManager sender, MediaPlaybackCommandManagerPauseReceivedEventArgs args)
    {
        lock (_seekCommandSync)
        {
            if (ReferenceEquals(sender, _seekCommands))
            {
                CompleteSeekPlayLocked(allow: false);
            }
        }
    }

    /// <summary>Retires deferred intent when the retained media presentation departs.</summary>
    /// <param name="sender">The retained presentation which became inactive.</param>
    /// <param name="args">The unused presentation event payload.</param>
    private void SeekPresentationDeactivated(object? sender, EventArgs args)
    {
        lock (_seekCommandSync)
        {
            CompleteSeekPlayLocked(allow: false);
        }
    }

    /// <summary>Retires held intent for an explicit stock Stop, including an otherwise ambiguous seek to zero.</summary>
    /// <param name="sender">The current native presentation forwarding the stock activation.</param>
    /// <param name="args">The observation notification; the SDK has retained its normal Stop action.</param>
    private void SeekNativeStopRequested(object? sender, EventArgs args)
    {
        lock (_seekCommandSync)
        {
            CompleteSeekPlayLocked(allow: false);
            if (_traceSession is { } session)
            {
                TracePlayback(session, "stop-requested");
            }
        }
    }

    /// <summary>Retires deferred intent when the exact current player reports a source failure.</summary>
    /// <param name="sender">The player reporting source failure.</param>
    /// <param name="args">The native error, still available to the existing error flow.</param>
    private void SeekMediaFailed(MediaPlayer sender, MediaPlayerFailedEventArgs args)
    {
        lock (_seekCommandSync)
        {
            if (ReferenceEquals(sender, _mediaPlayer))
            {
                CompleteSeekPlayLocked(allow: false);
            }
        }
    }

    /// <summary>Updates the native viewport size only for the source still owned by this controller.</summary>
    private void MediaPlayer_MediaOpened(MediaPlayer sender, object args)
    {
        _view.VideoPlayer.DispatcherQueue.TryEnqueue(() =>
        {
            if (!_disposed && (ReferenceEquals(sender, _mediaPlayer) || ReferenceEquals(sender, _sharedMedia.Player)))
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
        if (ReferenceEquals(sender, _mediaPlayer) && _traceSession is { } session)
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

    private void ShowPreviewError(string message)
    {
        if (_disposed)
        {
            return;
        }

        _view.PreviewLoading.IsActive = false;
        _view.VideoPlaceholderPanel.Visibility = Visibility.Visible;
        _view.PreviewErrorText.Text = message;
        _view.PreviewErrorText.Visibility = Visibility.Visible;
    }

}
