// SPDX-License-Identifier: 0BSD

using Slfx77.Multitool.Core.IO;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Exposes one raw bank allocation with the decoder header assembled from its original script.</summary>
internal sealed class NintendoSfxSampleStream(Stream bank, NintendoSfxSample sample, byte[] header) : Stream
{
    private readonly BorrowedReadOnlyRangeStream _payload = new(bank, sample.Offset, sample.EncodedLength);
    private long _position;
    private bool _disposed;

    public override bool CanRead => !_disposed;
    public override bool CanSeek => !_disposed;
    public override bool CanWrite => false;
    public override long Length { get; } = header.LongLength + sample.EncodedLength;
    public override long Position
    {
        get => _position;
        set
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (value < 0 || value > Length)
            {
                throw new ArgumentOutOfRangeException(nameof(value));
            }
            _position = value;
        }
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var copied = 0;
        if (_position < header.Length)
        {
            copied = Math.Min(buffer.Length, header.Length - (int)_position);
            header.AsSpan((int)_position, copied).CopyTo(buffer);
            _position += copied;
        }
        if (copied == buffer.Length || _position == Length)
        {
            return copied;
        }

        _payload.Position = _position - header.Length;
        var read = _payload.Read(buffer[copied..]);
        _position += read;
        return copied + read;
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        Position = checked(offset + (origin switch
        {
            SeekOrigin.Begin => 0,
            SeekOrigin.Current => Position,
            SeekOrigin.End => Length,
            _ => throw new ArgumentOutOfRangeException(nameof(origin))
        }));
        return Position;
    }

    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            _payload.Dispose();
        }
        base.Dispose(disposing);
    }
}
