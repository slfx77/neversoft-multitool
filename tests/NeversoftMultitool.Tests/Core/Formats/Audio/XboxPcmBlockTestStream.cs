using System.Buffers.Binary;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Generates RIFF headers and independent zero-nibble Xbox ADPCM blocks without allocating the payload.</summary>
internal sealed class XboxPcmBlockTestStream : Stream
{
    private readonly int _blocks;
    private readonly int _channels;
    private readonly int _maximumReadBytes;
    private readonly bool _seekable;
    private readonly long _encodedLength;
    private readonly byte[] _trailingBytes;
    private long _position;

    /// <summary>Creates a virtual complete source with a small mutable header for malformed-admission fixtures.</summary>
    /// <param name="blocks">Number of complete independently seeded ADPCM blocks.</param>
    /// <param name="channels">One or two channel headers followed by interleaved four-byte payload words.</param>
    /// <param name="seekable">Whether the caller may inspect or move source coordinates.</param>
    /// <param name="tailBytes">Incomplete encoded tail bytes, which must not produce decoded frames.</param>
    /// <param name="maximumReadBytes">Maximum actual bytes returned by any read, independent of requested size.</param>
    /// <param name="trailingBytes">Optional garbage after the declared data chunk.</param>
    internal XboxPcmBlockTestStream(int blocks, int channels = 1, bool seekable = true,
        int tailBytes = 0, int maximumReadBytes = 11, byte[]? trailingBytes = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(blocks);
        ArgumentOutOfRangeException.ThrowIfNegative(tailBytes);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumReadBytes);
        if (channels is not (1 or 2))
        {
            throw new ArgumentOutOfRangeException(nameof(channels));
        }
        _blocks = blocks;
        _channels = channels;
        _seekable = seekable;
        _maximumReadBytes = maximumReadBytes;
        _encodedLength = (long)blocks * channels * 36 + tailBytes;
        _trailingBytes = trailingBytes?.ToArray() ?? [];
        Header = new byte[48];
        "RIFF"u8.CopyTo(Header);
        BinaryPrimitives.WriteUInt32LittleEndian(Header.AsSpan(4), checked((uint)(40 + _encodedLength + _trailingBytes.Length)));
        "WAVEfmt "u8.CopyTo(Header.AsSpan(8));
        BinaryPrimitives.WriteUInt32LittleEndian(Header.AsSpan(16), 20);
        BinaryPrimitives.WriteUInt16LittleEndian(Header.AsSpan(20), 0x0069);
        BinaryPrimitives.WriteUInt16LittleEndian(Header.AsSpan(22), (ushort)channels);
        BinaryPrimitives.WriteInt32LittleEndian(Header.AsSpan(24), 22050);
        BinaryPrimitives.WriteInt32LittleEndian(Header.AsSpan(28), 22050 * 36 * channels / 64);
        BinaryPrimitives.WriteUInt16LittleEndian(Header.AsSpan(32), (ushort)(36 * channels));
        BinaryPrimitives.WriteUInt16LittleEndian(Header.AsSpan(34), 4);
        BinaryPrimitives.WriteUInt16LittleEndian(Header.AsSpan(36), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(Header.AsSpan(38), 64);
        "data"u8.CopyTo(Header.AsSpan(40));
        BinaryPrimitives.WriteUInt32LittleEndian(Header.AsSpan(44), checked((uint)_encodedLength));
    }

    /// <summary>Gets the small fixture header, which tests may deliberately corrupt before opening the source.</summary>
    internal byte[] Header { get; }

    /// <summary>Gets the largest buffer requested by source consumers.</summary>
    internal int MaximumRequestedBytes { get; private set; }

    /// <summary>Gets total actual bytes read, including repeated header reads.</summary>
    internal long BytesRead { get; private set; }

    /// <summary>Gets requests that reached encoded body bytes, including deliberately rejected requests.</summary>
    internal int BodyReadAttempts { get; private set; }

    /// <summary>Gets whether the request owner successfully closed this cursor.</summary>
    internal bool Closed { get; private set; }

    /// <summary>Gets or initializes a block whose channel header carries the invalid step index 89.</summary>
    internal int InvalidBlock { get; init; } = -1;

    /// <summary>Gets or initializes the channel containing the deliberately invalid step index.</summary>
    internal int InvalidChannel { get; init; }

    /// <summary>Gets or initializes a guard preventing oversized-admission tests from generating any body.</summary>
    internal bool RejectBodyReads { get; init; }

    /// <summary>Gets or initializes an observer injecting source failure or cancellation after a controlled read.</summary>
    internal Action? AfterRead { get; init; }

    /// <summary>Gets or initializes the exact close failure retained across explicit retirement retries.</summary>
    internal IOException? CloseFailure { get; init; }

    /// <summary>Gets or sets how many close attempts must fail before successful cursor retirement.</summary>
    internal int CloseFailuresRemaining { get; set; }

    /// <summary>Whether this immutable virtual source remains readable.</summary>
    public override bool CanRead => !Closed;

    /// <summary>Whether source coordinates remain available.</summary>
    public override bool CanSeek => !Closed && _seekable;

    /// <summary>False because fixture writes are never admitted.</summary>
    public override bool CanWrite => false;

    /// <summary>Gets the virtual extent only for a seekable source.</summary>
    /// <exception cref="NotSupportedException">A forward-only source's length was queried.</exception>
    public override long Length
    {
        get
        {
            RequireSeeking();
            return Header.Length + _encodedLength + _trailingBytes.Length;
        }
    }

    /// <summary>Gets or assigns the coordinate only for a seekable source.</summary>
    /// <exception cref="NotSupportedException">Forward-only positioning was requested.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The supplied position is negative.</exception>
    public override long Position
    {
        get
        {
            RequireSeeking();
            return _position;
        }
        set
        {
            RequireSeeking();
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            _position = value;
        }
    }

    /// <summary>Validates an array range and delegates the same deliberately short generated read.</summary>
    /// <param name="buffer">Borrowed destination.</param>
    /// <param name="offset">Destination start.</param>
    /// <param name="count">Requested byte ceiling.</param>
    /// <returns>The generated byte count.</returns>
    public override int Read(byte[] buffer, int offset, int count)
    {
        ValidateBufferArguments(buffer, offset, count);
        return Read(buffer.AsSpan(offset, count));
    }

    /// <summary>Generates only the requested bounded bytes, then invokes the controlled failure observer.</summary>
    /// <param name="buffer">Borrowed destination.</param>
    /// <returns>The actual short read, or zero at the virtual end.</returns>
    /// <exception cref="InvalidOperationException">An oversized-input test attempted an encoded body read.</exception>
    public override int Read(Span<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(Closed, this);
        MaximumRequestedBytes = Math.Max(MaximumRequestedBytes, buffer.Length);
        var remaining = Header.Length + _encodedLength + _trailingBytes.Length - _position;
        var count = (int)Math.Min(Math.Min(buffer.Length, _maximumReadBytes), Math.Max(0, remaining));
        if (_position < Header.Length + _encodedLength && _position + count > Header.Length)
        {
            BodyReadAttempts++;
            if (RejectBodyReads)
            {
                throw new InvalidOperationException("Oversized PCM admission must precede encoded body reads.");
            }
        }
        for (var index = 0; index < count; index++)
        {
            buffer[index] = ByteAt(_position + index);
        }
        _position += count;
        BytesRead += count;
        if (count > 0)
        {
            AfterRead?.Invoke();
        }
        return count;
    }

    /// <summary>Checks the original read token and performs the same bounded generation without scheduling another worker.</summary>
    /// <param name="buffer">Borrowed destination.</param>
    /// <param name="cancellationToken">Cancels admission before generating any bytes.</param>
    /// <returns>The generated byte count.</returns>
    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(Read(buffer.Span));
    }

    /// <summary>Moves a seekable coordinate without generating intervening bytes.</summary>
    /// <param name="offset">Requested relative movement.</param>
    /// <param name="origin">Coordinate origin.</param>
    /// <returns>The new position.</returns>
    public override long Seek(long offset, SeekOrigin origin)
    {
        RequireSeeking();
        Position = checked((origin switch
        {
            SeekOrigin.Begin => 0,
            SeekOrigin.Current => _position,
            SeekOrigin.End => Length,
            _ => throw new ArgumentOutOfRangeException(nameof(origin))
        }) + offset);
        return _position;
    }

    /// <summary>Performs no work for this read-only generated source.</summary>
    public override void Flush() { }

    /// <summary>Rejects resizing the immutable virtual payload.</summary>
    /// <param name="value">Forbidden length.</param>
    /// <exception cref="NotSupportedException">Writes are unsupported.</exception>
    public override void SetLength(long value) => throw new NotSupportedException();

    /// <summary>Rejects writing to the immutable virtual payload.</summary>
    /// <param name="buffer">Forbidden source bytes.</param>
    /// <param name="offset">Their start.</param>
    /// <param name="count">Their length.</param>
    /// <exception cref="NotSupportedException">Writes are unsupported.</exception>
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    /// <summary>Retains the cursor across requested close failures and closes it once when retry succeeds.</summary>
    /// <param name="disposing">Whether managed resources are being retired.</param>
    protected override void Dispose(bool disposing)
    {
        if (disposing && !Closed)
        {
            if (CloseFailuresRemaining > 0 && CloseFailure is { } failure)
            {
                CloseFailuresRemaining--;
                throw failure;
            }
            Closed = true;
        }
        base.Dispose(disposing);
    }

    /// <summary>Produces a single independently authored header, block, partial-tail or trailing byte.</summary>
    /// <param name="position">The absolute virtual byte coordinate.</param>
    /// <returns>The synthetic byte, with no payload-sized backing allocation.</returns>
    private byte ByteAt(long position)
    {
        if (position < Header.Length)
        {
            return Header[(int)position];
        }
        var encodedPosition = position - Header.Length;
        if (encodedPosition >= _encodedLength)
        {
            return _trailingBytes[(int)(encodedPosition - _encodedLength)];
        }
        var block = encodedPosition / (36 * _channels);
        if (block >= _blocks)
        {
            return 0xA5;
        }
        var lane = encodedPosition % (36 * _channels);
        if (lane >= 4 * _channels)
        {
            return 0;
        }
        var channel = (int)(lane / 4);
        var laneByte = (int)(lane % 4);
        var predictor = (short)((channel == 0 ? 1000 : -2000) + block % 2000);
        return laneByte switch
        {
            0 => unchecked((byte)predictor),
            1 => unchecked((byte)(predictor >> 8)),
            2 when block == InvalidBlock && channel == InvalidChannel => 89,
            _ => 0
        };
    }

    /// <summary>Rejects forbidden metadata access without allocating or reading the virtual payload.</summary>
    /// <exception cref="NotSupportedException">The original source is forward-only.</exception>
    private void RequireSeeking()
    {
        ObjectDisposedException.ThrowIf(Closed, this);
        if (!_seekable)
        {
            throw new NotSupportedException("This virtual PCM source is forward-only.");
        }
    }
}
