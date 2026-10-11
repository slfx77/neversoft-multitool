namespace NeversoftMultitool.Tests.Core.Formats.Video;

/// <summary>Produces bounded synthetic headers and zero-filled virtual bodies with observable reads and retryable disposal.</summary>
internal sealed class ArchiveVideoAdmissionStream : Stream
{
    private readonly byte[] _prefix;
    private readonly long _length;
    private readonly bool _seekable;
    private readonly bool _lengthKnown;
    private readonly int _chunkBytes;
    private long _position;

    /// <summary>Creates a cursor without allocating its optional virtual body.</summary>
    /// <param name="prefix">The owned fixture prefix, never modified by the cursor.</param>
    /// <param name="length">The total logical length, or the prefix length when null.</param>
    /// <param name="seekable">Whether position and seeking are available.</param>
    /// <param name="lengthKnown">Whether the length property is available.</param>
    /// <param name="chunkBytes">The maximum bytes returned by one read.</param>
    /// <exception cref="ArgumentNullException">The prefix is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The length excludes the prefix or the chunk size is not positive.</exception>
    internal ArchiveVideoAdmissionStream(byte[] prefix, long? length = null, bool seekable = true,
        bool lengthKnown = true, int chunkBytes = int.MaxValue)
    {
        ArgumentNullException.ThrowIfNull(prefix);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(chunkBytes);
        _length = length ?? prefix.Length;
        if (_length < prefix.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(length));
        }
        _prefix = prefix;
        _seekable = seekable;
        _lengthKnown = lengthKnown;
        _chunkBytes = chunkBytes;
    }

    /// <summary>Gets or initializes the exact read failure injected before any bytes are returned.</summary>
    internal IOException? ReadFailure { get; init; }

    /// <summary>Gets or initializes the largest extent that may be read before a body-read failure.</summary>
    internal long ReadBudget { get; init; } = long.MaxValue;

    /// <summary>Gets or initializes the callback invoked after the first successful read.</summary>
    internal Action? AfterFirstRead { get; init; }

    /// <summary>Gets or initializes the number of disposal attempts that fail before succeeding.</summary>
    internal int FailedDisposeAttempts { get; init; }

    /// <summary>Gets or initializes the exact exception thrown by a configured failed disposal.</summary>
    internal IOException DisposeFailure { get; init; } = new("Admission cursor retirement failed.");

    /// <summary>Gets or initializes the observer of each actual disposal attempt.</summary>
    internal Action<int>? OnDispose { get; init; }

    /// <summary>Gets the bytes returned across all reads.</summary>
    internal long BytesRead { get; private set; }

    /// <summary>Gets the number of reads, including EOF and failed reads.</summary>
    internal int ReadAttempts { get; private set; }

    /// <summary>Gets the largest requested read buffer.</summary>
    internal int MaximumRequestedBytes { get; private set; }

    /// <summary>Gets the original token from the most recent asynchronous read.</summary>
    internal CancellationToken ReadToken { get; private set; }

    /// <summary>Gets the number of actual disposal attempts.</summary>
    internal int DisposeAttempts { get; private set; }

    /// <summary>Gets whether disposal has completed successfully.</summary>
    internal bool IsDisposed { get; private set; }

    /// <summary>Gets whether reading is still admitted.</summary>
    public override bool CanRead => !IsDisposed;

    /// <summary>Gets whether this fixture supports repositioning.</summary>
    public override bool CanSeek => _seekable && !IsDisposed;

    /// <summary>Gets whether writing is supported, which is always false.</summary>
    public override bool CanWrite => false;

    /// <summary>Gets the logical extent when configured as known.</summary>
    /// <exception cref="NotSupportedException">The source deliberately hides its length.</exception>
    public override long Length => _lengthKnown ? _length : throw new NotSupportedException();

    /// <summary>Gets or sets a valid logical position on seekable fixtures.</summary>
    /// <exception cref="NotSupportedException">The source is forward-only.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The requested position is outside the logical extent.</exception>
    public override long Position
    {
        get
        {
            if (!_seekable)
            {
                throw new NotSupportedException();
            }
            return _position;
        }
        set
        {
            if (!_seekable)
            {
                throw new NotSupportedException();
            }
            if (value < 0 || value > _length)
            {
                throw new ArgumentOutOfRangeException(nameof(value));
            }
            _position = value;
        }
    }

    /// <summary>Returns a bounded span from the prefix and virtual zero-filled body.</summary>
    /// <param name="buffer">The borrowed destination.</param>
    /// <returns>The read count, or zero at EOF.</returns>
    /// <exception cref="IOException">The configured failure or read budget is reached.</exception>
    public override int Read(Span<byte> buffer) => ReadCore(buffer);

    /// <summary>Reads into the caller's array without allocating another payload.</summary>
    /// <param name="buffer">The borrowed destination.</param>
    /// <param name="offset">The first destination position.</param>
    /// <param name="count">The maximum requested bytes.</param>
    /// <returns>The bounded read count.</returns>
    public override int Read(byte[] buffer, int offset, int count) => ReadCore(buffer.AsSpan(offset, count));

    /// <summary>Records the exact caller token and performs the same bounded read as snapshot preparation.</summary>
    /// <param name="buffer">The borrowed destination.</param>
    /// <param name="cancellationToken">The original admission token.</param>
    /// <returns>The completed read or its original failure.</returns>
    /// <exception cref="OperationCanceledException">The token is already canceled.</exception>
    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        ReadToken = cancellationToken;
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(ReadCore(buffer.Span));
    }

    /// <summary>Fills only the admitted destination, observing failures and first-read cancellation deterministically.</summary>
    /// <param name="buffer">The bounded borrowed destination.</param>
    /// <returns>The bytes returned from the current position.</returns>
    /// <exception cref="ObjectDisposedException">Retirement already completed.</exception>
    /// <exception cref="IOException">A configured failure or forbidden body read occurs.</exception>
    private int ReadCore(Span<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        ReadAttempts++;
        MaximumRequestedBytes = Math.Max(MaximumRequestedBytes, buffer.Length);
        if (ReadFailure is not null)
        {
            throw ReadFailure;
        }
        var count = (int)Math.Min(Math.Min(buffer.Length, _chunkBytes), _length - _position);
        if (count > ReadBudget - _position)
        {
            throw new IOException("Admission read beyond its permitted header extent.");
        }
        buffer[..count].Clear();
        if (_position < _prefix.Length)
        {
            var copied = Math.Min(count, _prefix.Length - (int)_position);
            _prefix.AsSpan((int)_position, copied).CopyTo(buffer);
        }
        _position += count;
        BytesRead += count;
        if (ReadAttempts == 1)
        {
            AfterFirstRead?.Invoke();
        }
        return count;
    }

    /// <summary>Repositions a seekable fixture within its virtual extent.</summary>
    /// <param name="offset">The signed position offset.</param>
    /// <param name="origin">The position from which the offset is measured.</param>
    /// <returns>The resulting logical position.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The origin or resulting position is invalid.</exception>
    public override long Seek(long offset, SeekOrigin origin)
    {
        Position = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => checked(_position + offset),
            SeekOrigin.End => checked(_length + offset),
            _ => throw new ArgumentOutOfRangeException(nameof(origin))
        };
        return Position;
    }

    /// <summary>Rejects flushing a read-only fixture.</summary>
    /// <exception cref="NotSupportedException">The operation is unsupported.</exception>
    public override void Flush() => throw new NotSupportedException();

    /// <summary>Rejects changing the logical extent.</summary>
    /// <param name="value">The unused new extent.</param>
    /// <exception cref="NotSupportedException">The fixture is read-only.</exception>
    public override void SetLength(long value) => throw new NotSupportedException();

    /// <summary>Rejects writing into the fixture.</summary>
    /// <param name="buffer">The unused input.</param>
    /// <param name="offset">The unused offset.</param>
    /// <param name="count">The unused count.</param>
    /// <exception cref="NotSupportedException">The fixture is read-only.</exception>
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    /// <summary>Records real disposal attempts and preserves the cursor for retry when cleanup fails.</summary>
    /// <param name="disposing">Whether managed cleanup was requested.</param>
    /// <exception cref="IOException">The configured attempt must fail.</exception>
    protected override void Dispose(bool disposing)
    {
        if (disposing && !IsDisposed)
        {
            DisposeAttempts++;
            OnDispose?.Invoke(DisposeAttempts);
            if (DisposeAttempts <= FailedDisposeAttempts)
            {
                throw DisposeFailure;
            }
            IsDisposed = true;
        }
        base.Dispose(disposing);
    }
}
