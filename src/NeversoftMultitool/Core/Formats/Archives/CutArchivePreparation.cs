using System.Runtime.ExceptionServices;
using Slfx77.Multitool.Core.IO;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Core.Formats.Archives;

/// <summary>Owns one bounded temporary CUT capture and retires its original stream before metadata or output admission.</summary>
/// <remarks>Capture is synchronous and noncancellable, matching the old complete-file read. Shared provides
/// bounded copying, delete-on-close storage and ordered retryable retirement. Callers serialize all access and
/// keep this holder before initialization so failed preparation remains reachable through their existing owner.</remarks>
internal sealed class CutArchivePreparation : IAsyncDisposable
{
    private static readonly IReadOnlyList<IReadOnlyList<string>> PreparationRetirementStages =
        [[StreamingMediaProcess.RetirementDataKey], ["SeekableInputSnapshot.InputRetirement"]];
    private readonly Stream _source;
    private readonly MediaInputOwner _sourceOwner;
    private MediaInputOwner _retirement;
    private SeekableInputSnapshot? _snapshot;
    private ExceptionDispatchInfo? _pendingFailure;
    private bool _closing;

    /// <summary>Takes the validated original stream without reading or inspecting its extent.</summary>
    /// <param name="source">The original readable, seekable source, transferred only when construction succeeds.</param>
    /// <exception cref="ArgumentNullException">The source is null.</exception>
    /// <exception cref="ArgumentException">The source cannot read or seek.</exception>
    internal CutArchivePreparation(Stream source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (!source.CanRead || !source.CanSeek)
        {
            throw new ArgumentException("CUT input must be readable and seekable.", nameof(source));
        }
        _source = source;
        _sourceOwner = new MediaInputOwner(source);
        _retirement = _sourceOwner;
    }

    /// <summary>Whether complete capture and original-source retirement have both succeeded.</summary>
    internal bool IsInitialized { get; private set; }

    /// <summary>The stable complete snapshot cursor, available only after the original source has retired.</summary>
    /// <exception cref="ObjectDisposedException">Retirement of this holder has begun.</exception>
    /// <exception cref="InvalidOperationException">Capture or original-source retirement has not completed.</exception>
    internal Stream Stream
    {
        get
        {
            ObjectDisposedException.ThrowIf(_closing, this);
            if (!IsInitialized)
            {
                throw new InvalidOperationException("The CUT input has not completed preparation.");
            }
            return _snapshot!.Stream;
        }
    }

    /// <summary>Captures every original byte once, then closes the original handle before any parser or output runs.</summary>
    /// <exception cref="IOException">The legacy int-sized envelope, complete admission or source retirement fails.</exception>
    /// <exception cref="UnauthorizedAccessException">Private temporary storage cannot be accessed.</exception>
    /// <exception cref="ObjectDisposedException">Holder retirement has begun.</exception>
    /// <remarks>Metadata does not trust a shortened capture: the borrowed range rejects an early source EOF.
    /// Marked factory failures keep upstream and partial temporary owners before the original source. A failed
    /// source close is never immediately retried during preparation; callers explicitly retry holder retirement.</remarks>
    internal void Initialize()
    {
        ObjectDisposedException.ThrowIf(_closing, this);
        if (IsInitialized)
        {
            return;
        }
        _pendingFailure?.Throw();
        try
        {
            using var input = CutArchive.BorrowInput(_source);
            _snapshot = SeekableInputSnapshot.Create(input, input.Length, CancellationToken.None);
            _retirement = new MediaInputOwner(new ExploreArchiveOwner(_snapshot), _sourceOwner);
        }
        catch (Exception failure)
        {
            var pending = AssetInputRetirement.GetRetirement(failure, "CutArchivePreparation.InputRetirement",
                PreparationRetirementStages, []);
            if (pending is not null)
            {
                _retirement = new MediaInputOwner(pending, _retirement);
                failure.Data[StreamingMediaProcess.RetirementDataKey] = _retirement;
                _pendingFailure = ExceptionDispatchInfo.Capture(failure);
            }
            throw;
        }
        try
        {
            RetireOriginalAsync().GetAwaiter().GetResult();
        }
        catch (Exception failure)
        {
            var pending = AssetInputRetirement.GetRetirement(failure, "CutArchivePreparation.SourceRetirement",
                PreparationRetirementStages, []);
            if (pending is not null)
            {
                _retirement = new MediaInputOwner(pending, _retirement);
            }
            failure.Data[StreamingMediaProcess.RetirementDataKey] = _retirement;
            _pendingFailure = ExceptionDispatchInfo.Capture(failure);
            throw;
        }
        IsInitialized = true;
    }

    /// <summary>Awaits one fresh Shared original-source retirement attempt without double-consuming its ValueTask.</summary>
    /// <returns>The original close attempt, including its retryable failure.</returns>
    private async Task RetireOriginalAsync() => await _sourceOwner.DisposeAsync().ConfigureAwait(false);

    /// <summary>Closes admission and drains pending prerequisites, private snapshot and original source in order.</summary>
    /// <returns>The existing Shared retirement attempt; failures remain retryable through this same holder.</returns>
    public ValueTask DisposeAsync()
    {
        _closing = true;
        return _retirement.DisposeAsync();
    }
}
