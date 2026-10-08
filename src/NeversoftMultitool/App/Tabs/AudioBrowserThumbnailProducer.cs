using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Audio;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Caching;
using Slfx77.Multitool.Core.Documents;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Core.Playback;
using Slfx77.Multitool.Media.Playback;
using Slfx77.Multitool.WinUI.Images;
using Slfx77.Multitool.WinUI.Playback;

namespace NeversoftMultitool;

/// <summary>Produces optional encoded-file artwork without opening banks or borrowing the active playback session.</summary>
internal sealed class AudioBrowserThumbnailProducer : IAsyncDisposable
{
    private const long MaximumStagedBytes = 128L * 1024 * 1024;
    private readonly ExploreSourceLifetime _source;
    private readonly ApplicationThumbnailCache? _cache;
    private readonly DecodedMediaProviderChain _decoders;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly List<MediaInputOwner> _retiring = [];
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

    /// <summary>Serializes native admission and preserves failed prepared-input cleanup before releasing source leases.</summary>
    /// <param name="entry">An eligible original encoded file.</param>
    /// <param name="pixels">The requested thumbnail bound.</param>
    /// <param name="token">Cancels waiting, staging and optional artwork decoding.</param>
    /// <returns>Independent pixels after prepared-input retirement.</returns>
    private async Task<ThumbnailContent> ProduceAsync(AudioFileEntry entry, int pixels, CancellationToken token)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_stopping, this);
            if (_retiring.Count > 0)
            {
                throw new InvalidOperationException("Audio artwork input retirement is pending.");
            }
            _source.Snapshot.CancellationToken.ThrowIfCancellationRequested();
            MediaInputLease? lease = _source.AcquireLease();
            PreparedMediaFile? prepared = null;
            try
            {
                var reference = GetReference(entry);
                var path = entry.Source.FileSystemPath;
                if (path is null)
                {
                    prepared = await AudioPlaybackPreparation.PrepareAsync(entry.Source, entry.FileName,
                        entry.Size, token).ConfigureAwait(false);
                    path = prepared.FilePath;
                }
                var input = new MediaDecoderInput(path, entry.FileName, reference);
                var ownership = prepared is null ? new MediaInputOwner(lease) : new MediaInputOwner(prepared, lease);
                prepared = null;
                lease = null;
                var result = await WindowsFirstMediaThumbnail.ReadAsync(input, ownership, _decoders, pixels, _cache, token)
                    .ConfigureAwait(false);
                return new ThumbnailContent(result.Poster,
                    result.PosterFailure is { } error ? [DocumentText.Resource("AudioBrowser.ArtworkFailed", error.Message)] : null,
                    result.Metadata);
            }
            catch (Exception failure)
            {
                List<IAsyncDisposable> owners = [];
                foreach (var key in new[] { AudioPlaybackPreparation.RetirementDataKey,
                    WindowsFirstMediaInput.RetirementDataKey, DecodedMediaProviderChain.RetirementDataKey })
                {
                    if (failure.Data[key] is IAsyncDisposable owner && !owners.Contains(owner))
                    {
                        owners.Add(owner);
                    }
                }
                if (prepared is not null)
                {
                    owners.Add(prepared);
                }
                if (lease is not null)
                {
                    owners.Add(lease);
                }
                if (owners.Count > 0)
                {
                    var retirement = new MediaInputOwner([.. owners]);
                    _retiring.Add(retirement);
                    // Failed prerequisite cleanup remains retained for an explicit presentation retirement attempt.
                    if (failure.Data[AudioPlaybackPreparation.RetirementDataKey] is null
                        && failure.Data[WindowsFirstMediaInput.RetirementDataKey] is null
                        && failure.Data[DecodedMediaProviderChain.RetirementDataKey] is null)
                    {
                        try { await retirement.DisposeAsync().ConfigureAwait(false); _retiring.Remove(retirement); }
                        catch (Exception cleanup) { throw new AggregateException(failure, cleanup); }
                    }
                }
                throw;
            }
        }
        finally { _gate.Release(); }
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
        try
        {
            foreach (var owner in _retiring.ToArray())
            {
                await owner.DisposeAsync().ConfigureAwait(false);
                _retiring.Remove(owner);
            }
        }
        finally { _gate.Release(); }
    }
}
