using System.Buffers.Binary;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Generates independent SPU, chunked stereo and KVAG inputs without an encoded-payload backing array.</summary>
internal sealed class VagConversionTestStream : Stream
{
    internal const int StereoChunkBytes = 0x18000;
    private readonly string _kind;
    private readonly long _payloadBytes;
    private readonly bool _seekable;
    private readonly int _maximumReadBytes;
    private long _position;

    /// <summary>Creates one virtual original source with deliberately short reads.</summary>
    /// <param name="kind">VAGp, raw SPU, stereo music or KVAG fixture kind.</param>
    /// <param name="payloadBytes">Actual encoded extent after the optional header.</param>
    /// <param name="seekable">Whether original source coordinates may be inspected.</param>
    /// <param name="maximumReadBytes">Maximum actual read length, independent of the requested buffer.</param>
    internal VagConversionTestStream(string kind, long payloadBytes, bool seekable = true, int maximumReadBytes = 4096)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(payloadBytes);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumReadBytes);
        _kind = kind;
        _payloadBytes = payloadBytes;
        _seekable = seekable;
        _maximumReadBytes = maximumReadBytes;
        Header = kind switch { "vagp" => new byte[48], "kvag" => new byte[14], _ => [] };
        if (kind == "vagp")
        {
            "VAGp"u8.CopyTo(Header);
            BinaryPrimitives.WriteInt32BigEndian(Header.AsSpan(4), 0x20);
            BinaryPrimitives.WriteInt32BigEndian(Header.AsSpan(12), checked((int)payloadBytes));
            BinaryPrimitives.WriteInt32BigEndian(Header.AsSpan(16), 32000);
        }
        else if (kind == "kvag")
        {
            "KVAG"u8.CopyTo(Header);
            BinaryPrimitives.WriteUInt32LittleEndian(Header.AsSpan(4), checked((uint)payloadBytes));
            BinaryPrimitives.WriteInt32LittleEndian(Header.AsSpan(8), 22050);
        }
    }

    /// <summary>Gets the small mutable format header for admission and stereo-field fixtures.</summary>
    internal byte[] Header { get; }

    /// <summary>Gets or initializes the independently authored mono SPU shift/filter byte.</summary>
    internal byte SpuHeaderByte { get; init; } = 0x0C;

    /// <summary>Gets or initializes mono SPU nibbles, or the high-first KVAG packed byte.</summary>
    internal byte PackedByte { get; init; } = 0x21;

    /// <summary>Gets or initializes the first end-marked mono or left-channel block.</summary>
    internal long EndLeft { get; init; } = -1;

    /// <summary>Gets or initializes the first end-marked right-channel block.</summary>
    internal long EndRight { get; init; } = -1;

    /// <summary>Gets or initializes a guard against body reads after rejected size admission.</summary>
    internal long ReadableLimit { get; init; } = long.MaxValue;

    /// <summary>Gets or initializes a source read observer for exact failure and cancellation injection.</summary>
    internal Action? AfterRead { get; init; }

    /// <summary>Gets or initializes the exact injected cursor-close failure.</summary>
    internal IOException? CloseFailure { get; init; }

    /// <summary>Gets or sets failed close attempts before explicit retirement can succeed.</summary>
    internal int CloseFailuresRemaining { get; set; }

    /// <summary>Gets the largest requested source buffer.</summary>
    internal int MaximumRequestedBytes { get; private set; }

    /// <summary>Gets actual bytes read, including repeated preparation and metadata passes.</summary>
    internal long BytesRead { get; private set; }

    /// <summary>Gets successful retirement of this exact cursor.</summary>
    internal bool Closed { get; private set; }

    /// <summary>Whether this immutable virtual source remains readable.</summary>
    public override bool CanRead => !Closed;

    /// <summary>Whether original coordinates are available.</summary>
    public override bool CanSeek => !Closed && _seekable;

    /// <summary>False because virtual input writes are forbidden.</summary>
    public override bool CanWrite => false;

    /// <summary>Gets the complete encoded extent only for a seekable original source.</summary>
    public override long Length
    {
        get
        {
            RequireSeeking();
            return Header.Length + _payloadBytes;
        }
    }

    /// <summary>Gets or assigns the coordinate only for seekable original sources.</summary>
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

    /// <summary>Validates an array destination and delegates the same bounded generated read.</summary>
    /// <param name="buffer">Borrowed destination.</param>
    /// <param name="offset">Destination start.</param>
    /// <param name="count">Requested byte ceiling.</param>
    /// <returns>The actual generated count.</returns>
    public override int Read(byte[] buffer, int offset, int count)
    {
        ValidateBufferArguments(buffer, offset, count);
        return Read(buffer.AsSpan(offset, count));
    }

    /// <summary>Generates exact header and codec bytes in short bounded reads.</summary>
    /// <param name="buffer">Borrowed destination.</param>
    /// <returns>The actual generated count, or zero at the virtual end.</returns>
    /// <exception cref="InvalidOperationException">A rejected-size fixture attempted forbidden payload generation.</exception>
    public override int Read(Span<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(Closed, this);
        MaximumRequestedBytes = Math.Max(MaximumRequestedBytes, buffer.Length);
        var count = (int)Math.Min(Math.Min(buffer.Length, _maximumReadBytes), Math.Max(0, Header.Length + _payloadBytes - _position));
        if (_position + count > ReadableLimit)
        {
            throw new InvalidOperationException("Rejected VAG/KVAG admission must not generate its complete body.");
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

    /// <summary>Checks the original token and generates the same bounded read without another worker.</summary>
    /// <param name="buffer">Borrowed destination.</param>
    /// <param name="cancellationToken">Prevents reading when canceled.</param>
    /// <returns>The actual byte count.</returns>
    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(Read(buffer.Span));
    }

    /// <summary>Moves a permitted coordinate without generating skipped bytes.</summary>
    /// <param name="offset">Relative movement.</param>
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

    /// <summary>Performs no work on immutable input.</summary>
    public override void Flush() { }

    /// <summary>Rejects resizing generated input.</summary>
    /// <param name="value">Forbidden length.</param>
    public override void SetLength(long value) => throw new NotSupportedException();

    /// <summary>Rejects changing generated bytes.</summary>
    /// <param name="buffer">Forbidden bytes.</param>
    /// <param name="offset">Their start.</param>
    /// <param name="count">Their count.</param>
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    /// <summary>Retains the exact cursor across requested failures and marks it closed after successful retry.</summary>
    /// <param name="disposing">Whether managed retirement was requested.</param>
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

    /// <summary>Produces a single independently authored header, mono block, stereo lane or KVAG byte.</summary>
    /// <param name="position">Absolute input coordinate.</param>
    /// <returns>The synthetic byte with no encoded-payload backing allocation.</returns>
    private byte ByteAt(long position)
    {
        if (position < Header.Length)
        {
            return Header[(int)position];
        }
        var payloadPosition = position - Header.Length;
        if (_kind == "kvag")
        {
            return PackedByte;
        }
        var channel = 0;
        var channelPosition = payloadPosition;
        if (_kind == "stereo")
        {
            var chunk = payloadPosition / StereoChunkBytes;
            channel = (int)(chunk % 2);
            channelPosition = chunk / 2 * StereoChunkBytes + payloadPosition % StereoChunkBytes;
        }
        var block = channelPosition / 16;
        var blockByte = channelPosition % 16;
        if (blockByte == 0)
        {
            return _kind == "stereo" ? (byte)0x03 : SpuHeaderByte;
        }
        if (blockByte == 1)
        {
            var endBlock = channel == 0 ? EndLeft : EndRight;
            return block == endBlock ? (byte)1 : (byte)0;
        }
        if (_kind != "stereo")
        {
            return PackedByte;
        }
        var loud = block / 100 % 2 == 0;
        if (channel == 0)
        {
            return loud ? (byte)0x77 : (byte)0x11;
        }
        return loud ? (byte)0x99 : (byte)0xFF;
    }

    /// <summary>Rejects closed or forward-only coordinate access.</summary>
    private void RequireSeeking()
    {
        ObjectDisposedException.ThrowIf(Closed, this);
        if (!_seekable)
        {
            throw new NotSupportedException("This VAG fixture is forward-only.");
        }
    }
}
