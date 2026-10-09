namespace NeversoftMultitool.Tests.Core.Formats.Rle;

/// <summary>Counts real forward-only reads and disposal without exposing the underlying stream's length or position.</summary>
/// <param name="input">The original fixture cursor, owned and disposed by this wrapper.</param>
internal sealed class BitmapGifPreviewBudgetReadStream(Stream input) : Stream
{
    /// <summary>Gets the number of encoded bytes actually consumed from the original cursor.</summary>
    internal int ConsumedBytes { get; private set; }

    /// <summary>Gets the largest buffer requested by the reader, independently of returned bytes.</summary>
    internal int LargestRequest { get; private set; }

    /// <summary>Gets the number of explicit disposal calls made by the request owner.</summary>
    internal int DisposeCalls { get; private set; }

    /// <inheritdoc />
    public override bool CanRead => DisposeCalls == 0 && input.CanRead;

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

    /// <inheritdoc />
    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    /// <inheritdoc />
    public override int Read(Span<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(DisposeCalls > 0, this);
        LargestRequest = Math.Max(LargestRequest, buffer.Length);
        var count = input.Read(buffer);
        ConsumedBytes += count;
        return count;
    }

    /// <inheritdoc />
    public override int ReadByte()
    {
        Span<byte> one = stackalloc byte[1];
        return Read(one) == 0 ? -1 : one[0];
    }

    /// <inheritdoc />
    public override void Flush() => throw new NotSupportedException();

    /// <inheritdoc />
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    /// <inheritdoc />
    public override void SetLength(long value) => throw new NotSupportedException();

    /// <inheritdoc />
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            DisposeCalls++;
            if (DisposeCalls == 1)
            {
                input.Dispose();
            }
        }
        base.Dispose(disposing);
    }
}
