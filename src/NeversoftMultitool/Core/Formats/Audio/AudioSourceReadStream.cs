using System.Runtime.ExceptionServices;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Observes borrowed audio-source failures so decoder catches cannot turn source errors into format results.</summary>
/// <param name="source">The readable cursor owned and serialized by the conversion adapter.</param>
/// <param name="allowSeek">Whether to expose the source's existing seek capability; false retains forward-only copying.</param>
/// <remarks>No payload buffer, source lease or disposal ownership is added. Calls are sequential;
/// disposing this wrapper never disposes the borrowed source.</remarks>
/// <exception cref="ArgumentNullException">The borrowed source is null.</exception>
internal sealed class AudioSourceReadStream(Stream source, bool allowSeek = false) : Stream
{
    private readonly Stream _source = source ?? throw new ArgumentNullException(nameof(source));
    private ExceptionDispatchInfo? _sourceFailure;

    /// <summary>Gets the borrowed source's current read capability.</summary>
    public override bool CanRead => _source.CanRead;

    /// <summary>Gets whether seeking was requested and the borrowed source supports it.</summary>
    public override bool CanSeek => allowSeek && _source.CanSeek;

    /// <summary>Gets false because the observer never permits source mutation.</summary>
    public override bool CanWrite => false;

    /// <summary>Gets the original source length only when seek access is enabled and supported.</summary>
    /// <remarks>Length observation delegates to the source and retains its original failure for later reporting.</remarks>
    /// <exception cref="NotSupportedException">Seeking is disabled or unsupported by the borrowed source.</exception>
    public override long Length
    {
        get
        {
            RequireSeeking();
            try
            {
                return _source.Length;
            }
            catch (Exception error)
            {
                CaptureFailure(error);
                throw;
            }
        }
    }

    /// <summary>Gets or sets the original cursor position only when seek access is enabled and supported.</summary>
    /// <remarks>Both accessors retain source failures. Setting the position moves the borrowed cursor directly,
    /// without adding an independent position or restoring it afterward.</remarks>
    /// <exception cref="NotSupportedException">Seeking is disabled or unsupported by the borrowed source.</exception>
    public override long Position
    {
        get
        {
            RequireSeeking();
            try
            {
                return _source.Position;
            }
            catch (Exception error)
            {
                CaptureFailure(error);
                throw;
            }
        }
        set
        {
            RequireSeeking();
            try
            {
                _source.Position = value;
            }
            catch (Exception error)
            {
                CaptureFailure(error);
                throw;
            }
        }
    }

    /// <summary>Preserves the WAV/WMA observation boundary, including combined staging or cleanup failures.</summary>
    /// <param name="operationFailure">The existing operation exception, possibly combining source and cleanup failures.</param>
    internal void ThrowIfReadFailed(Exception operationFailure) => ThrowIfSourceFailed(operationFailure);

    /// <summary>Rethrows a recorded source failure after a decoder catches it, or retains the caller's combined failure.</summary>
    /// <param name="operationFailure">Null rethrows the original; a different exception preserves existing staging/cancellation context.</param>
    /// <remarks>Without a recorded source failure this method returns, leaving ordinary decoder/output failures to the caller.</remarks>
    internal void ThrowIfSourceFailed(Exception? operationFailure = null)
    {
        if (_sourceFailure is not { } failure)
        {
            return;
        }

        if (operationFailure is null || ReferenceEquals(operationFailure, failure.SourceException))
        {
            failure.Throw();
        }

        ExceptionDispatchInfo.Capture(operationFailure).Throw();
    }

    /// <summary>Reads into the caller's array through the same observed synchronous source operation.</summary>
    /// <param name="buffer">Borrowed destination array.</param>
    /// <param name="offset">The destination start offset.</param>
    /// <param name="count">The maximum requested byte count.</param>
    /// <returns>The source's unchanged read count.</returns>
    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    /// <summary>Forwards a synchronous read without buffering and records the first original source exception.</summary>
    /// <param name="buffer">The borrowed destination span.</param>
    /// <returns>The source's unchanged read count.</returns>
    public override int Read(Span<byte> buffer)
    {
        try
        {
            return _source.Read(buffer);
        }
        catch (Exception error)
        {
            CaptureFailure(error);
            throw;
        }
    }

    /// <summary>Reads asynchronously into an array through the same observed memory-based source operation.</summary>
    /// <param name="buffer">Borrowed destination array.</param>
    /// <param name="offset">The destination start offset.</param>
    /// <param name="count">The maximum requested byte count.</param>
    /// <param name="cancellationToken">The unchanged caller token.</param>
    /// <returns>The observed source read task.</returns>
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    /// <summary>Forwards asynchronous reads and retains source and cancellation exception identity.</summary>
    /// <param name="buffer">The caller's borrowed destination memory.</param>
    /// <param name="cancellationToken">The unchanged source-read token.</param>
    /// <returns>The source's unchanged read count after the read completes.</returns>
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer,
        CancellationToken cancellationToken = default)
    {
        try
        {
            return await _source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            CaptureFailure(error);
            throw;
        }
    }

    /// <summary>Rejects flushing because the observer has no writable buffer.</summary>
    /// <exception cref="NotSupportedException">Always thrown without recording a source failure.</exception>
    public override void Flush() => throw new NotSupportedException();

    /// <summary>Moves the borrowed source directly when its seek capability was explicitly enabled.</summary>
    /// <param name="offset">The source-relative seek displacement.</param>
    /// <param name="origin">The unchanged source reference point.</param>
    /// <returns>The position reported by the original source.</returns>
    /// <exception cref="NotSupportedException">Seeking is disabled or unsupported by the borrowed source.</exception>
    public override long Seek(long offset, SeekOrigin origin)
    {
        RequireSeeking();
        try
        {
            return _source.Seek(offset, origin);
        }
        catch (Exception error)
        {
            CaptureFailure(error);
            throw;
        }
    }

    /// <summary>Rejects changing the borrowed input's length.</summary>
    /// <param name="value">The unsupported requested length.</param>
    /// <exception cref="NotSupportedException">Always thrown without recording a source failure.</exception>
    public override void SetLength(long value) => throw new NotSupportedException();

    /// <summary>Rejects source writes without invoking or blaming the borrowed source.</summary>
    /// <param name="buffer">The unsupported source bytes.</param>
    /// <param name="offset">The requested buffer offset.</param>
    /// <param name="count">The requested write length.</param>
    /// <exception cref="NotSupportedException">Always thrown without recording a source failure.</exception>
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    /// <summary>Retains the first source exception and attaches distinct later failures without replacing its identity.</summary>
    /// <param name="error">The original exception raised by one delegated source operation.</param>
    /// <remarks>Secondary aggregate leaves remain observable even when a parser catches its own read/restore aggregate.
    /// Repeated exception instances and the original failure are never added as followups.</remarks>
    private void CaptureFailure(Exception error)
    {
        if (_sourceFailure is not { } recorded)
        {
            _sourceFailure = ExceptionDispatchInfo.Capture(error);
            return;
        }

        var original = recorded.SourceException;
        if (ReferenceEquals(error, original))
        {
            return;
        }

        const string followupKey = "AudioSourceReadStream.FollowupFailure";
        var previous = original.Data[followupKey] as Exception;
        List<Exception> followups;
        if (previous is AggregateException priorAggregate)
        {
            followups = priorAggregate.Flatten().InnerExceptions.ToList();
        }
        else if (previous is not null)
        {
            followups = [previous];
        }
        else
        {
            followups = [];
        }

        IReadOnlyList<Exception> candidates = error is AggregateException aggregate
            ? aggregate.Flatten().InnerExceptions : new[] { error };
        foreach (var candidate in candidates.Where(candidate => !ReferenceEquals(candidate, original)
                     && !followups.Any(retained => ReferenceEquals(retained, candidate))))
        {
            followups.Add(candidate);
        }

        if (followups.Count != 0)
        {
            original.Data[followupKey] = followups.Count == 1 ? followups[0]
                : new AggregateException("Subsequent audio source operations failed.", followups);
        }
    }

    /// <summary>Rejects unavailable seek access before delegating any source metadata or cursor mutation.</summary>
    /// <exception cref="NotSupportedException">Seek access is disabled or the source is not seekable.</exception>
    private void RequireSeeking()
    {
        if (!CanSeek)
        {
            throw new NotSupportedException("The audio source observer does not expose seeking.");
        }
    }
}
