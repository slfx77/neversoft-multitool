namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Borrows bytes or one seekable cursor for the strict late-platform audio metadata parser.</summary>
/// <remarks>The caller owns and serializes the cursor. Reads allocate no payload buffers and never dispose either input.</remarks>
internal readonly ref struct LatePlatformAudioReader
{
    private readonly ReadOnlySpan<byte> _bytes;
    private readonly Stream? _stream;
    private readonly CancellationToken _cancellationToken;

    /// <summary>Borrows existing bytes without copying them or changing their lifetime.</summary>
    /// <param name="bytes">The original complete payload or selected MPEG payload span.</param>
    /// <param name="cancellationToken">The original probe lifetime, checked before each read.</param>
    internal LatePlatformAudioReader(ReadOnlySpan<byte> bytes, CancellationToken cancellationToken)
    {
        _bytes = bytes;
        _stream = null;
        _cancellationToken = cancellationToken;
        Length = bytes.Length;
    }

    /// <summary>Borrows a readable seekable cursor with zero-based parser coordinates.</summary>
    /// <param name="stream">The cursor whose owner remains retained until probing and cleanup finish.</param>
    /// <param name="cancellationToken">Cancels bounded reads without replacing the caller's token.</param>
    /// <exception cref="ArgumentNullException">The cursor is null.</exception>
    /// <exception cref="ArgumentException">The cursor cannot read or seek.</exception>
    /// <exception cref="IOException">The cursor's length cannot be read.</exception>
    internal LatePlatformAudioReader(Stream stream, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanRead || !stream.CanSeek)
        {
            throw new ArgumentException("Late-platform audio metadata requires a readable seekable cursor.", nameof(stream));
        }
        _bytes = default;
        _stream = stream;
        _cancellationToken = cancellationToken;
        Length = stream.Length;
    }

    /// <summary>Gets the original byte extent without interpreting any format-specific length fields.</summary>
    internal long Length { get; }

    /// <summary>Reads one bounded metadata range, distinguishing a short payload from actual source failures.</summary>
    /// <param name="offset">The zero-based position inside the borrowed input.</param>
    /// <param name="destination">The caller-owned fixed-size metadata buffer.</param>
    /// <returns>True when the complete range was read; false when it lies outside or ends before the declared extent.</returns>
    /// <exception cref="OperationCanceledException">The original probe token is canceled.</exception>
    /// <exception cref="IOException">The source itself reports a read or seek failure.</exception>
    internal bool TryRead(long offset, scoped Span<byte> destination)
    {
        _cancellationToken.ThrowIfCancellationRequested();
        if (offset < 0 || offset > Length || destination.Length > Length - offset)
        {
            return false;
        }
        if (_stream is null)
        {
            _bytes.Slice((int)offset, destination.Length).CopyTo(destination);
            return true;
        }

        _stream.Position = offset;
        var completed = 0;
        while (completed < destination.Length)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            var read = _stream.Read(destination[completed..]);
            if (read == 0)
            {
                return false;
            }
            completed += read;
        }
        _cancellationToken.ThrowIfCancellationRequested();
        return true;
    }
}
