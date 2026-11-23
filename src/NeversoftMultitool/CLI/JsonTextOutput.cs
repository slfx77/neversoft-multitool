// SPDX-License-Identifier: 0BSD

using System.Buffers;
using System.Text;

namespace NeversoftMultitool.CLI;

/// <summary>Streams UTF-8 from JSON formatters and document writers to a borrowed CLI text output.</summary>
internal sealed class JsonTextOutput(TextWriter output) : Stream, IBufferWriter<byte>
{
    private readonly ArrayBufferWriter<byte> _bytes = new();
    private readonly Decoder _decoder = Encoding.UTF8.GetDecoder();
    private bool _disposed;

    public void Advance(int count)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _bytes.Advance(count);
        Write(_bytes.WrittenSpan);
        _bytes.ResetWrittenCount();
    }

    public override bool CanRead => false;
    public override bool CanSeek => false;
    public override bool CanWrite => !_disposed;
    public override long Length => throw new NotSupportedException();
    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override void Write(byte[] buffer, int offset, int count)
    {
        ValidateBufferArguments(buffer, offset, count);
        Write(buffer.AsSpan(offset, count));
    }

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Span<char> chars = stackalloc char[1024];
        while (!buffer.IsEmpty)
        {
            _decoder.Convert(buffer, chars, false, out var read, out var written, out _);
            output.Write(chars[..written]);
            buffer = buffer[read..];
        }
    }

    public Memory<byte> GetMemory(int sizeHint = 0)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _bytes.GetMemory(sizeHint);
    }

    public Span<byte> GetSpan(int sizeHint = 0)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _bytes.GetSpan(sizeHint);
    }

    public override void Flush()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        output.Flush();
    }

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        _disposed = true;
        base.Dispose(disposing);
    }
}
