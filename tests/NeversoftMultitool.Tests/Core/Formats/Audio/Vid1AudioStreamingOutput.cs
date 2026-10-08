namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Observes each bounded page write so tests can block the sink before any later payload is consumed.</summary>
internal sealed class Vid1AudioStreamingOutput(Action<byte[]> beforeWrite) : MemoryStream
{
    /// <summary>Whether the borrowed destination was retired.</summary>
    internal bool IsDisposed { get; private set; }

    /// <inheritdoc />
    public override void Write(ReadOnlySpan<byte> buffer)
    {
        var bytes = buffer.ToArray();
        beforeWrite(bytes);
        base.Write(bytes, 0, bytes.Length);
    }

    /// <inheritdoc />
    public override void Write(byte[] buffer, int offset, int count)
    {
        Write(buffer.AsSpan(offset, count));
    }

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        IsDisposed = true;
        base.Dispose(disposing);
    }
}
