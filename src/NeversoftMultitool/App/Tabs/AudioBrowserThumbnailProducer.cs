using System.Runtime.ExceptionServices;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Audio;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Caching;
using Slfx77.Multitool.Core.Documents;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Core.Playback;
using Slfx77.Multitool.Core.Workflows;
using Slfx77.Multitool.Media.Playback;
using Slfx77.Multitool.WinUI.Images;
using Slfx77.Multitool.WinUI.Playback;

namespace NeversoftMultitool;

/// <summary>Produces optional encoded-file artwork without opening banks or borrowing the active playback session.</summary>
internal sealed class AudioBrowserThumbnailProducer : IAsyncDisposable
{
    private const long MaximumStagedBytes = 128L * 1024 * 1024;
    private const string RetirementDataKey = "AudioBrowserThumbnailProducer.Retirement";
    private const string PreparedRetirementDataKey = "AudioBrowserThumbnailProducer.PreparedRetirement";
    private const string CleanupFailureDataKey = "AudioBrowserThumbnailProducer.CleanupFailure";
    private static readonly IReadOnlyList<IReadOnlyList<string>> RetirementStages =
    [
        [WindowsFirstMediaInput.RetirementDataKey, DecodedMediaProviderChain.RetirementDataKey],
        [AudioPlaybackPreparation.RetirementDataKey, PreparedRetirementDataKey]
    ];
    private static readonly IReadOnlyList<string> PreparationFailureKeys =
    [
        WindowsFirstMediaInput.CleanupFailureDataKey, DecodedMediaProviderChain.CleanupFailureDataKey,
        AudioPlaybackPreparation.CleanupFailureDataKey, CleanupFailureDataKey
    ];
    private static readonly RetainedWorkflowOperationMessages Messages = new(
        "No audio artwork preparation is active.", "Audio artwork preparation already drained.",
        "Audio artwork inputs failed.", "Audio artwork preparation and input cleanup failed.",
        "Audio artwork input cleanup reporting failed.", "Audio artwork input retirement retry failed.",
        "Audio artwork input retirement failed.");
    private readonly ExploreSourceLifetime _source;
    private readonly ApplicationThumbnailCache? _cache;
    private readonly DecodedMediaProviderChain _decoders;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly RetainedWorkflowOperation _inputs;
#pragma warning disable S1450 // Assigned by the constructor-registered workflow callback and read after the awaited worker action.
    private Exception? _reportedFailure;
#pragma warning restore S1450
    private bool _cleanupPending;
    private volatile bool _stopping;

    /// <summary>Borrows the completed catalog and window services; the presentation retains their source lease.</summary>
    /// <param name="source">The exact source owning all admitted rows.</param>
    /// <param name="cache">The existing bounded application cache.</param>
    /// <param name="decoders">The existing Windows-first fallback chain.</param>
    internal AudioBrowserThumbnailProducer(ExploreSourceLifetime source, ApplicationThumbnailCache? cache,
        DecodedMediaProviderChain decoders)
    {
        _source = source;
        _cache = cache;
        _decoders = decoders;
        _inputs = RetainedWorkflowOperation.CreateBatchProjected(ProjectFailure,
            static () => { }, error => _reportedFailure = error, static () => { }, Messages);
    }

    /// <summary>Admits ordinary encoded files only, bounding temporary archive extraction independently of playback.</summary>
    /// <param name="entry">The original file row.</param>
    /// <returns>Whether artwork can be attempted without decoding a bank or synthesized sample.</returns>
    internal static bool IsEligible(AudioFileEntry entry) => !entry.IsExpandable && entry.AudioNotice is null
        && AudioPlaybackPreparation.IsNativeCandidate(entry.AudioFormat) && entry.Size > 0
        && (entry.Source.FileSystemPath is not null || entry.Size <= MaximumStagedBytes);

    /// <summary>Runs only on Shared's bounded worker; no UI dispatch, audition or tile playback is performed.</summary>
    /// <param name="entry">An original file or sample occurrence.</param>
    /// <param name="pixels">The maximum thumbnail dimension supplied by Shared.</param>
    /// <param name="token">The source-linked worker cancellation.</param>
    /// <returns>Owned artwork and metadata, or a music-note fallback with a current diagnostic.</returns>
    internal ThumbnailContent Produce(IListEntry entry, int pixels, CancellationToken token)
    {
        if (entry is not AudioFileEntry parent || !IsEligible(parent))
        {
            return new ThumbnailContent(null);
        }
        try { return ProduceAsync(parent, pixels, token).ConfigureAwait(false).GetAwaiter().GetResult(); }
        catch (OperationCanceledException) { throw; }
        catch (Exception error)
        {
            System.Diagnostics.Trace.TraceError("Audio artwork failed: {0}", error);
            return new ThumbnailContent(null, [DocumentText.Resource("AudioBrowser.ArtworkFailed", error.Message)]);
        }
    }

    /// <summary>Serializes artwork preparation while Shared retains each action's exact source behind failed inputs.</summary>
    /// <param name="entry">An eligible original encoded file.</param>
    /// <param name="pixels">The requested thumbnail bound.</param>
    /// <param name="token">Cancels waiting, staging and optional artwork decoding.</param>
    /// <returns>Independent pixels after prepared-input retirement.</returns>
    /// <remarks>A failed input remains owned by Shared until explicit disposal retries it. New disk preparation
    /// stays closed while that retirement is pending, preserving the existing bounded-failure policy.</remarks>
    private async Task<ThumbnailContent> ProduceAsync(AudioFileEntry entry, int pixels, CancellationToken token)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_stopping, this);
            if (_cleanupPending)
            {
                throw new InvalidOperationException("Audio artwork input retirement is pending.");
            }
            _source.Snapshot.CancellationToken.ThrowIfCancellationRequested();
            _reportedFailure = null;
            Exception? actionFailure = null;
            ThumbnailContent? result = null;
            await _inputs.RunAsync(_source.AcquireLease, async () =>
            {
                try { result = await ReadPreparedAsync(entry, pixels, token).ConfigureAwait(false); }
                catch (Exception error) { actionFailure = error; throw; }
            }).ConfigureAwait(false);
            if (_reportedFailure is { } failure)
            {
                // Source acquisition/release and projection failures also require an explicit retirement boundary.
                if (!ReferenceEquals(failure, actionFailure))
                {
                    _cleanupPending = true;
                }
                ExceptionDispatchInfo.Throw(failure);
            }
            return result ?? throw new InvalidOperationException("Audio artwork preparation was not admitted.");
        }
        finally { _gate.Release(); }
    }

    /// <summary>Transfers only prepared media to Shared; the enclosing action retains its source until child cleanup succeeds.</summary>
    /// <param name="entry">The unchanged original occurrence and metadata.</param>
    /// <param name="pixels">The bounded thumbnail dimension supplied by Shared.</param>
    /// <param name="token">Cancels staging and native or fallback artwork preparation.</param>
    /// <returns>Owned artwork and metadata after successful prepared-input retirement.</returns>
    private async Task<ThumbnailContent> ReadPreparedAsync(AudioFileEntry entry, int pixels, CancellationToken token)
    {
        PreparedMediaFile? preparedInput = null;
        ThumbnailContent? result = null;
        Exception? failure = null;
        try
        {
            var reference = GetReference(entry);
            var path = entry.Source.FileSystemPath;
            if (path is null)
            {
                var prepared = await AudioPlaybackPreparation.PrepareAsync(entry.Source, entry.FileName,
                    entry.Size, token).ConfigureAwait(false);
                preparedInput = prepared;
                path = prepared.FilePath;
            }
            var input = new MediaDecoderInput(path, entry.FileName, reference);
            IAsyncDisposable transferred = preparedInput is null ? new MediaInputOwner() : preparedInput;
            preparedInput = null; // Shared takes ownership on entry, including unsupported and canceled admission.
            var captured = await WindowsFirstMediaThumbnail.ReadAsync(input, transferred, _decoders, pixels, _cache, token)
                .ConfigureAwait(false);
            result = new ThumbnailContent(captured.Poster,
                captured.PosterFailure is { } error ? [DocumentText.Resource("AudioBrowser.ArtworkFailed", error.Message)] : null,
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
        return result ?? throw new InvalidOperationException("Audio artwork capture returned no result.");
    }

    /// <summary>Collects complete nested failure graphs once, retaining native children before prepared files and source leases.</summary>
    /// <param name="error">The completed original preparation or capture failure.</param>
    /// <returns>The shared retryable prerequisite owner, or null for an ordinary unsupported or read failure.</returns>
    private IAsyncDisposable? ProjectFailure(Exception error)
    {
        try
        {
            var owner = AssetInputRetirement.GetRetirement(error, RetirementDataKey,
                RetirementStages, PreparationFailureKeys);
            _cleanupPending |= owner is not null;
            return owner;
        }
        catch { _cleanupPending = true; throw; }
    }

    /// <summary>Uses exact archive occurrences or a validated path under the retained loose-file source.</summary>
    /// <param name="entry">The original source-bearing file row.</param>
    /// <returns>A stable cache identity including complete nested occurrence ancestry.</returns>
    private AssetReference GetReference(AudioFileEntry entry)
    {
        if (entry.Source is ArchiveAssetSource archive)
        {
            return _source.GetReference(archive);
        }
        if (entry.Source.FileSystemPath is not { } path || _source.Snapshot.Source is not FolderAssetSource folder)
        {
            throw new NotSupportedException("The audio artwork source has no retained occurrence identity.");
        }
        return new AssetReference(folder.Id, Path.GetRelativePath(new Uri(folder.Id).LocalPath, Path.GetFullPath(path)));
    }

    /// <summary>Stops admission and retries failed native/file cleanup before its presentation releases the root lease.</summary>
    /// <returns>Completion after all prepared sources retire; failed handles remain available for another call.</returns>
    public async ValueTask DisposeAsync()
    {
        _stopping = true;
        await _gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try { await _inputs.DisposeAsync().ConfigureAwait(false); }
        finally { _gate.Release(); }
    }
}
