using System.Runtime.ExceptionServices;
using Slfx77.Multitool.Core.IO;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Core.Formats.Archives;

/// <summary>Owns one bounded temporary archive capture and retires its original stream before metadata or output admission.</summary>
/// <remarks>Capture is synchronous; the original no-token entry point remains noncancellable. Shared provides
/// bounded copying, delete-on-close storage and ordered retryable retirement. Callers serialize all access and
/// keep this holder before initialization so failed preparation remains reachable through their existing owner.</remarks>
internal sealed class ArchiveSnapshotPreparation : IAsyncDisposable
{
    private static readonly IReadOnlyList<IReadOnlyList<string>> PreparationRetirementStages =
        [[StreamingMediaProcess.RetirementDataKey], ["SeekableInputSnapshot.InputRetirement"]];
    private readonly Stream _source;
    private readonly string _formatName;
    private readonly MediaInputOwner _sourceOwner;
    private MediaInputOwner _retirement;
    private SeekableInputSnapshot? _snapshot;
    private ExceptionDispatchInfo? _pendingFailure;
    private bool _closing;

    /// <summary>Takes the validated original stream without reading or inspecting its extent.</summary>
    /// <param name="source">The original readable, seekable source, transferred only when construction succeeds.</param>
    /// <param name="formatName">The archive name used in capability and preparation diagnostics.</param>
    /// <exception cref="ArgumentNullException">The source is null.</exception>
    /// <exception cref="ArgumentException">The source cannot read or seek.</exception>
    internal ArchiveSnapshotPreparation(Stream source, string formatName = "CUT")
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(formatName);
        if (!source.CanRead || !source.CanSeek)
        {
            throw new ArgumentException($"{formatName} input must be readable and seekable.", nameof(source));
        }
        _source = source;
        _formatName = formatName;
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
                throw new InvalidOperationException($"The {_formatName} input has not completed preparation.");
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
        => Initialize(CancellationToken.None);

    /// <summary>Captures every original byte with bounded cancellation, then retires the original handle.</summary>
    /// <param name="cancellationToken">Cancels this admission only, without attaching a token to the captured stream.</param>
    /// <exception cref="OperationCanceledException">Capture or final admission was canceled.</exception>
    /// <remarks>All original errors and ordered retryable retirement markers follow the no-token entry point.</remarks>
    internal void Initialize(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_closing, this);
        cancellationToken.ThrowIfCancellationRequested();
        if (IsInitialized)
        {
            return;
        }
        _pendingFailure?.Throw();
        try
        {
            using var input = BorrowInput(_source, _formatName);
            _snapshot = SeekableInputSnapshot.Create(input, input.Length, cancellationToken);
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
        cancellationToken.ThrowIfCancellationRequested();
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

    /// <summary>Borrows the complete zero-based archive without changing its cursor or owning its lifetime.</summary>
    /// <param name="stream">The stable readable, seekable complete encoded input.</param>
    /// <param name="formatName">The format name used when reporting unsupported stream capabilities.</param>
    /// <returns>An independent bounded cursor over the original int-sized input envelope.</returns>
    /// <exception cref="ArgumentNullException">The source is null.</exception>
    /// <exception cref="ArgumentException">The source cannot read or seek.</exception>
    /// <exception cref="IOException">The input exceeds the original complete-capture length envelope.</exception>
    internal static BorrowedReadOnlyRangeStream BorrowInput(Stream stream, string formatName = "CUT")
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanRead || !stream.CanSeek)
        {
            throw new ArgumentException($"{formatName} input must be readable and seekable.", nameof(stream));
        }
        var length = stream.Length;
        if (length > int.MaxValue)
        {
            throw new IOException("The file is too long. This operation is currently limited to supporting files less than 2 gigabytes in size.");
        }
        return new BorrowedReadOnlyRangeStream(stream, 0, length);
    }

    /// <summary>Verifies every original encoded byte before metadata or output with one fixed-size admission buffer.</summary>
    /// <param name="input">The complete independent source range, rewound after successful admission.</param>
    /// <exception cref="IOException">An original source read or premature end prevents complete admission.</exception>
    /// <remarks>No cancellation checks are added to the old synchronous complete-file read boundary.
    /// Opaque members, ignored metadata and alignment bytes receive the same complete admission.</remarks>
    internal static void AdmitInput(Stream input)
    {
        input.Position = 0;
        var buffer = new byte[64 * 1024];
        var remaining = input.Length;
        while (remaining > 0)
        {
            var count = (int)Math.Min(buffer.Length, remaining);
            input.ReadExactly(buffer.AsSpan(0, count));
            remaining -= count;
        }
        input.Position = 0;
    }

    /// <summary>Completes a synchronous archive operation before releasing its retained input and pending outputs.</summary>
    /// <typeparam name="TResult">The operation's original result type.</typeparam>
    /// <param name="owner">The existing owner of the source or prepared capture.</param>
    /// <param name="operation">The synchronous operation borrowing that input.</param>
    /// <param name="cleanupFailureKey">The existing diagnostic key for a secondary retirement failure.</param>
    /// <returns>The result after successful input retirement.</returns>
    /// <remarks>Original errors remain primary when cleanup also fails; marked failures retain ordered owners for retry.</remarks>
    internal static TResult RunOwned<TResult>(IAsyncDisposable owner, Func<TResult> operation, string cleanupFailureKey)
    {
        var result = default(TResult)!;
        Exception? failure = null;
        try
        {
            result = operation();
        }
        catch (Exception error)
        {
            failure = error;
        }
        if (failure?.Data[StreamingMediaProcess.RetirementDataKey] is IAsyncDisposable upstream)
        {
            failure.Data[StreamingMediaProcess.RetirementDataKey] = new MediaInputOwner(upstream, owner);
        }
        else
        {
            try
            {
                RetireOwnerAsync(owner).GetAwaiter().GetResult();
            }
            catch (Exception cleanup)
            {
                if (failure is null)
                {
                    failure = cleanup;
                }
                else
                {
                    failure.Data[cleanupFailureKey] = cleanup;
                }
                failure.Data[StreamingMediaProcess.RetirementDataKey] = owner;
            }
        }
        if (failure is not null)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
        return result;
    }

    /// <summary>Awaits one fresh input retirement attempt, preserving retryable failures.</summary>
    /// <param name="owner">The existing input owner retained when its attempt fails.</param>
    /// <returns>Completion of the one ordered retirement attempt.</returns>
    private static async Task RetireOwnerAsync(IAsyncDisposable owner) => await owner.DisposeAsync().ConfigureAwait(false);
}
