// SPDX-License-Identifier: 0BSD

using System.Runtime.ExceptionServices;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Audio;
using NeversoftMultitool.Core.Formats.Video;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Browsing;
using Slfx77.Multitool.Core.Caching;
using Slfx77.Multitool.Core.Documents;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Core.Workflows;
using Slfx77.Multitool.Media.Playback;
using Slfx77.Multitool.WinUI.Images;
using Slfx77.Multitool.WinUI.Playback;

namespace NeversoftMultitool;

/// <summary>Adapts admitted original video files to Shared Windows-first poster processing and retained input ownership.</summary>
/// <remarks>Only bounded thumbnail workers call Produce. Mutable preparation is serialized; no interactive player,
/// XAML access or whole-video transcoding is used. The loader drains workers before disposing this decoder owner.</remarks>
internal sealed class VideoBrowserThumbnailProducer : IAsyncDisposable
{
    /// <summary>The existing per-request archive snapshot ceiling; direct immutable loose files need no copy.</summary>
    internal const long MaximumStagedBytes = 512L * 1024 * 1024;

    private const string RetirementDataKey = "VideoBrowserThumbnailProducer.Retirement";
    private const string PreparedRetirementDataKey = "VideoBrowserThumbnailProducer.PreparedRetirement";
    private const string CleanupFailureDataKey = "VideoBrowserThumbnailProducer.CleanupFailure";
    private static readonly IReadOnlyList<IReadOnlyList<string>> RetirementStages =
    [
        [WindowsFirstMediaInput.RetirementDataKey, DecodedMediaProviderChain.RetirementDataKey],
        [AudioPlaybackPreparation.RetirementDataKey, PreparedRetirementDataKey]
    ];
    private static readonly RetainedWorkflowOperationMessages Messages = new(
        "No video poster preparation is active.", "Video poster preparation already drained.",
        "Video poster inputs failed.", "Video poster preparation and input cleanup failed.",
        "Video poster input cleanup reporting failed.", "Video poster input retirement retry failed.",
        "Video poster input retirement failed.");
    private readonly BrowserSnapshot _snapshot;
    private readonly ApplicationThumbnailCache _cache;
    private readonly DecodedMediaProviderChain _decoders;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly RetainedWorkflowOperation _inputs;
#pragma warning disable S1450 // Assigned by the constructor-registered workflow callback and read after the awaited worker action.
    private Exception? _reportedFailure;
#pragma warning restore S1450
    private bool _cleanupPending;
    private volatile bool _stopping;

    /// <summary>Borrows the exact source opening and existing window services without opening bytes or discovering tools.</summary>
    /// <param name="snapshot">The original browser generation retained independently by the loader.</param>
    /// <param name="cache">The existing bounded per-application thumbnail cache.</param>
    /// <param name="decoders">The window's ordered optional FFmpeg and application providers.</param>
    internal VideoBrowserThumbnailProducer(BrowserSnapshot snapshot, ApplicationThumbnailCache cache,
        DecodedMediaProviderChain decoders)
    {
        _snapshot = snapshot;
        _cache = cache;
        _decoders = decoders;
        _inputs = RetainedWorkflowOperation.CreateBatchProjected(ProjectFailure,
            static () => { }, error => _reportedFailure = error, static () => { }, Messages);
    }

    /// <summary>Invokes the shared native/fallback capture on a dedicated bounded worker and retains its diagnostics.</summary>
    /// <param name="entry">The exact original loose-file or archive row admitted by the browser.</param>
    /// <param name="reference">The validated original source occurrence, including archive identity.</param>
    /// <param name="pixels">The shared square poster bound.</param>
    /// <param name="token">The worker's source-linked cancellation token.</param>
    /// <returns>Owned pixels and metadata after successful input retirement, or a diagnostic film-icon fallback.</returns>
    internal ThumbnailContent Produce(SfdFileEntry entry, AssetReference reference, int pixels, CancellationToken token)
    {
        try { return ProduceAsync(entry, reference, pixels, token).ConfigureAwait(false).GetAwaiter().GetResult(); }
        catch (OperationCanceledException) { throw; }
        catch (Exception error)
        {
            System.Diagnostics.Trace.TraceError("Video poster failed: {0}", error);
            return new ThumbnailContent(null, [DocumentText.Raw(error.Message)]);
        }
    }

    /// <summary>Serializes preparation and transfers the exact source lease to Shared before the action can yield.</summary>
    /// <param name="entry">The original admitted file.</param>
    /// <param name="reference">Its source-qualified occurrence.</param>
    /// <param name="pixels">The requested poster dimension.</param>
    /// <param name="token">Cancels waiting, preparation and native capture.</param>
    /// <returns>The original Shared capture result mapped to the existing thumbnail contract.</returns>
    private async Task<ThumbnailContent> ProduceAsync(SfdFileEntry entry, AssetReference reference,
        int pixels, CancellationToken token)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_stopping, this);
            if (_cleanupPending)
            {
                throw new NotSupportedException("Video poster input retirement is pending.");
            }
            _snapshot.CancellationToken.ThrowIfCancellationRequested();
            _reportedFailure = null;
            Exception? actionFailure = null;
            ThumbnailContent? result = null;
            await _inputs.RunAsync(() => VideoSourceRetention.Acquire([entry], _snapshot), async () =>
            {
                try { result = await ReadPreparedAsync(entry, reference, pixels, token).ConfigureAwait(false); }
                catch (Exception error) { actionFailure = error; throw; }
            }).ConfigureAwait(false);
            if (_reportedFailure is { } failure)
            {
                // A factory/release/projection failure differs from the exact original action error.
                // Conservatively stop further disk preparation until explicit source retirement retries it.
                if (!ReferenceEquals(failure, actionFailure))
                {
                    _cleanupPending = true;
                }
                ExceptionDispatchInfo.Throw(failure);
            }
            return result ?? throw new InvalidOperationException("Video poster preparation was not admitted.");
        }
        finally { _gate.Release(); }
    }

    /// <summary>Preserves NMT's bounded format gate, then delegates codec choice, poster timing, metadata and caching.</summary>
    /// <param name="entry">The original entry; archive staging reads that exact existing source.</param>
    /// <param name="reference">The immutable identity passed unchanged into the shared cache.</param>
    /// <param name="pixels">The requested device-pixel bound.</param>
    /// <param name="token">Cancels staged copying, header validation and capture.</param>
    /// <returns>Shared pixels and media metadata, with any independent capture failure retained as diagnostics.</returns>
    /// <remarks>The outer retained action owns the source. Guard/file cleanup precedes its lease even after failure.</remarks>
    private async Task<ThumbnailContent> ReadPreparedAsync(SfdFileEntry entry, AssetReference reference,
        int pixels, CancellationToken token)
    {
        IAsyncDisposable? preparedInput = null;
        ThumbnailContent? result = null;
        Exception? failure = null;
        try
        {
            var path = entry.Source.FileSystemPath;
            if (path is null)
            {
                if (entry.Source is not ArchiveAssetSource archive || archive.Entry.Size < 0
                    || archive.Entry.Size > MaximumStagedBytes)
                {
                    throw new NotSupportedException("Video poster input exceeds the private snapshot disk limit.");
                }
                var prepared = await AudioPlaybackPreparation.PrepareAsync(entry.Source, entry.FileName,
                    archive.Entry.Size, token).ConfigureAwait(false);
                preparedInput = prepared;
                path = prepared.FilePath;
            }
            // Keep the content-admission read guard through capture so a loose file cannot change between them.
            var guard = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
                4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
            preparedInput = preparedInput is null ? new MediaInputOwner(guard)
                : new MediaInputOwner(guard, preparedInput);
            if (!await FfmpegVideoFormats.IsPosterInputAsync(guard, entry.FileName, token).ConfigureAwait(false))
            {
                throw new NotSupportedException("The captured video does not match its supported poster format.");
            }
            var input = new MediaDecoderInput(Path.GetFullPath(path), entry.FileName, reference);
            var transferred = preparedInput;
            preparedInput = null; // Shared takes ownership on entry, including unsupported/canceled admission.
            var captured = await WindowsFirstMediaThumbnail.ReadAsync(input, transferred, _decoders,
                pixels, _cache, token).ConfigureAwait(false);
            result = new ThumbnailContent(captured.Poster,
                captured.PosterFailure is { } error ? [DocumentText.Raw(error.Message)] : null,
                captured.Metadata);
        }
        catch (Exception error) { failure = error; }
        if (preparedInput is not null)
        {
            try { await preparedInput.DisposeAsync().ConfigureAwait(false); }
            catch (Exception cleanup)
            {
                failure ??= cleanup;
                failure.Data[PreparedRetirementDataKey] = preparedInput;
                if (!ReferenceEquals(failure, cleanup))
                {
                    failure.Data[CleanupFailureDataKey] = cleanup;
                }
            }
        }
        if (failure is not null)
        {
            ExceptionDispatchInfo.Throw(failure);
        }
        return result ?? throw new InvalidOperationException("Video poster capture returned no result.");
    }

    /// <summary>Projects fully published failure markers once before Shared places its exact source lease last.</summary>
    /// <param name="error">The original complete preparation/capture failure graph.</param>
    /// <returns>The existing ordered retryable prerequisites, or null for an ordinary unsupported or read failure.</returns>
    private IAsyncDisposable? ProjectFailure(Exception error)
    {
        try
        {
            var owner = AssetInputRetirement.GetRetirement(error, RetirementDataKey, RetirementStages, []);
            _cleanupPending |= owner is not null;
            return owner;
        }
        catch { _cleanupPending = true; throw; }
    }

    /// <summary>Closes admission and retries retained child cleanup before the loader releases its original source.</summary>
    /// <returns>Completion after the active worker and failed prepared/native inputs drain; repeated calls retry failures.</returns>
    public async ValueTask DisposeAsync()
    {
        _stopping = true;
        await _gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try { await _inputs.DisposeAsync().ConfigureAwait(false); }
        finally { _gate.Release(); }
    }
}
