// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Replays bounded authored packet bytes across a large seekable PSMF extent without allocating or storing the movie.</summary>
internal sealed class PsmfGeneratedInput : Stream
{
    private readonly byte[] _header = new byte[16];
    private readonly int _maximumRead;
    private readonly byte[] _packet;
    private readonly int _packetExtent;
    private readonly bool _rejectGeneratedBody;
    private readonly byte[] _tail;
    private readonly long _tailOffset;
    private long _position;

    /// <summary>Authors only the PSMF header and borrows one small repeatable packet and optional terminal packet listing.</summary>
    /// <param name="packet">The literal bytes repeated at each declared packet boundary.</param>
    /// <param name="repeatCount">The number of virtual occurrences of that packet.</param>
    /// <param name="tail">Small complete packet bytes following the repeated region.</param>
    /// <param name="maximumRead">Maximum bytes returned in one read, independent of the caller's requested size.</param>
    /// <param name="packetExtent">The complete logical packet extent, or null when all packet bytes are supplied.</param>
    /// <param name="rejectGeneratedBody">Whether touching generated rather than literal bytes proves an unwanted video-body read.</param>
    internal PsmfGeneratedInput(byte[] packet, int repeatCount, byte[]? tail = null, int maximumRead = 997,
        int? packetExtent = null, bool rejectGeneratedBody = false)
    {
        ArgumentNullException.ThrowIfNull(packet);
        ArgumentOutOfRangeException.ThrowIfNegative(repeatCount);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumRead);
        _packet = packet;
        _packetExtent = packetExtent ?? packet.Length;
        ArgumentOutOfRangeException.ThrowIfLessThan(_packetExtent, packet.Length);
        if (repeatCount > 0)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(_packetExtent);
        }
        _tail = tail ?? [];
        _maximumRead = maximumRead;
        _rejectGeneratedBody = rejectGeneratedBody;
        _tailOffset = checked(16L + (long)_packetExtent * repeatCount);
        Length = checked(_tailOffset + _tail.Length);
        "PSMF"u8.CopyTo(_header);
        BinaryPrimitives.WriteUInt32BigEndian(_header.AsSpan(8), 16);
        BinaryPrimitives.WriteUInt32BigEndian(_header.AsSpan(12), checked((uint)(Length - 16)));
    }

    /// <summary>The largest requested read, including requests fragmented by this cursor.</summary>
    internal int MaximumRequested { get; private set; }

    /// <summary>The actual delivered bytes, excluding complete video bodies skipped by seeking.</summary>
    internal long BytesRead { get; private set; }

    /// <summary>The number of new passes observed when an advanced cursor returns to its PSMF header.</summary>
    internal int Rewinds { get; private set; }

    /// <summary>Whether the caller incorrectly retired this borrowed input.</summary>
    internal bool Closed { get; private set; }

    /// <summary>Optional deterministic cancellation or second-pass observation after actual source delivery.</summary>
    internal Action<PsmfGeneratedInput>? AfterRead { get; set; }

    /// <inheritdoc />
    public override bool CanRead => !Closed;

    /// <inheritdoc />
    public override bool CanSeek => !Closed;

    /// <inheritdoc />
    public override bool CanWrite => false;

    /// <inheritdoc />
    public override long Length { get; }

    /// <inheritdoc />
    public override long Position
    {
        get => _position;
        set
        {
            ObjectDisposedException.ThrowIf(Closed, this);
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 0L);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, Length);
            if (value == 0 && _position != 0)
            {
                Rewinds++;
            }
            _position = value;
        }
    }

    /// <inheritdoc />
    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    /// <summary>Returns only one literal or generated segment at a time so header and PES reads can fragment independently.</summary>
    /// <param name="buffer">The caller-owned bounded destination.</param>
    /// <returns>The delivered fragment length, or zero at the declared end.</returns>
    public override int Read(Span<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(Closed, this);
        MaximumRequested = Math.Max(MaximumRequested, buffer.Length);
        var count = checked((int)Math.Min(Math.Min(buffer.Length, _maximumRead), Length - _position));
        if (count == 0)
        {
            return 0;
        }
        if (_position < _header.Length)
        {
            count = Math.Min(count, checked((int)(_header.Length - _position)));
            _header.AsSpan(checked((int)_position), count).CopyTo(buffer);
        }
        else if (_position < _tailOffset)
        {
            var offset = checked((int)((_position - _header.Length) % _packetExtent));
            count = Math.Min(count, _packetExtent - offset);
            if (offset < _packet.Length)
            {
                count = Math.Min(count, _packet.Length - offset);
                _packet.AsSpan(offset, count).CopyTo(buffer);
            }
            else
            {
                if (_rejectGeneratedBody)
                {
                    throw new IOException("The metadata reader touched a generated video payload.");
                }
                buffer[..count].Clear();
            }
        }
        else
        {
            _tail.AsSpan(checked((int)(_position - _tailOffset)), count).CopyTo(buffer);
        }
        _position += count;
        BytesRead += count;
        AfterRead?.Invoke(this);
        return count;
    }

    /// <inheritdoc />
    public override long Seek(long offset, SeekOrigin origin)
    {
        Position = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => checked(_position + offset),
            SeekOrigin.End => checked(Length + offset),
            _ => throw new ArgumentOutOfRangeException(nameof(origin))
        };
        return _position;
    }

    /// <summary>Records unexpected borrowed-cursor retirement without creating any file or process resource.</summary>
    /// <param name="disposing">Whether managed input access is being closed.</param>
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Closed = true;
        }
        base.Dispose(disposing);
    }

    /// <inheritdoc />
    public override void Flush() => throw new NotSupportedException();

    /// <inheritdoc />
    public override void SetLength(long value) => throw new NotSupportedException();

    /// <inheritdoc />
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
