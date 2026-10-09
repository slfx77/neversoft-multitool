using System.Runtime.ExceptionServices;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Forwards reads without owning the cursor, preserving source failures across staged output handling.</summary>
/// <param name="source">The readable cursor owned by the conversion adapter.</param>
/// <remarks>No payload buffer, source lease or disposal ownership is added. Calls are sequential;
/// disposing this wrapper never disposes the borrowed source.</remarks>
internal sealed class WaveSourceReadStream(Stream source) : Stream
{
    private ExceptionDispatchInfo? _readFailure;

    /// <inheritdoc />
    public override bool CanRead => source.CanRead;
    /// <inheritdoc />
    public override bool CanSeek => false;
    /// <inheritdoc />
    public override bool CanWrite => false;
    /// <inheritdoc />
    public override long Length => throw new NotSupportedException();
    /// <inheritdoc />
    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    /// <summary>Preserves a source failure's identity and stack, retaining any staging cleanup failure combined with it.</summary>
    /// <param name="operationFailure">The exception returned by shared staging, possibly including cleanup failure.</param>
    internal void ThrowIfReadFailed(Exception operationFailure)
    {
        if (_readFailure is not { } failure)
        {
            return;
        }

        if (ReferenceEquals(operationFailure, failure.SourceException))
        {
            failure.Throw();
        }

        ExceptionDispatchInfo.Capture(operationFailure).Throw();
    }

    /// <inheritdoc />
    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    /// <inheritdoc />
    public override int Read(Span<byte> buffer)
    {
        try
        {
            return source.Read(buffer);
        }
        catch (Exception error)
        {
            _readFailure ??= ExceptionDispatchInfo.Capture(error);
            throw;
        }
    }

    /// <inheritdoc />
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    /// <inheritdoc />
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer,
        CancellationToken cancellationToken = default)
    {
        try
        {
            return await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            _readFailure ??= ExceptionDispatchInfo.Capture(error);
            throw;
        }
    }

    /// <inheritdoc />
    public override void Flush() => throw new NotSupportedException();
    /// <inheritdoc />
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    /// <inheritdoc />
    public override void SetLength(long value) => throw new NotSupportedException();
    /// <inheritdoc />
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
