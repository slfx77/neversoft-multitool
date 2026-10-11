namespace NeversoftMultitool.Tests.Core.Formats.Script;

/// <summary>Observes parser reads and ownership while optionally denying all seek and length access.</summary>
/// <param name="bytes">Original encoded input retained by the fixture's private cursor.</param>
/// <param name="seekable">Whether length and position are available to the parser.</param>
/// <param name="maximumRead">Largest permitted successful read, allowing deterministic short-read coverage.</param>
internal sealed class ScriptParserObservedStream(byte[] bytes, bool seekable, int maximumRead = int.MaxValue) : Stream
{
    private readonly MemoryStream _contents = new(bytes, writable: false);
    private readonly int _maximumRead = maximumRead > 0 ? maximumRead
        : throw new ArgumentOutOfRangeException(nameof(maximumRead));

    /// <summary>Gets whether the parser released its owned original cursor.</summary>
    internal bool IsDisposed { get; private set; }

    /// <summary>Gets the number of admitted read calls, including a read that throws.</summary>
    internal int ReadCalls { get; private set; }

    /// <summary>Gets the greatest requested input buffer size.</summary>
    internal int MaximumRequested { get; private set; }

    /// <summary>Gets the actual byte count consumed without exposing stream length or position.</summary>
    internal long Consumed { get; private set; }

    /// <summary>Gets or sets an observation or failure callback invoked before an input read.</summary>
    internal Action? BeforeRead { get; set; }

    /// <summary>Gets or sets a callback invoked after an input read and before returning its result.</summary>
    internal Action? AfterRead { get; set; }

    /// <summary>Gets whether the original cursor remains readable.</summary>
    public override bool CanRead => !IsDisposed;

    /// <summary>Gets whether this fixture permits original parser offset reads.</summary>
    public override bool CanSeek => seekable && !IsDisposed;

    /// <summary>Gets false because parser inputs are read-only.</summary>
    public override bool CanWrite => false;

    /// <summary>Gets the extent for seekable fixtures, rejecting length probes for forward input.</summary>
    public override long Length => seekable ? _contents.Length : throw new NotSupportedException();

    /// <summary>Gets or sets the cursor only for fixtures that explicitly support seeking.</summary>
    public override long Position
    {
        get => seekable ? _contents.Position : throw new NotSupportedException();
        set
        {
            if (!seekable)
            {
                throw new NotSupportedException();
            }
            _contents.Position = value;
        }
    }

    /// <summary>Routes array reads through the same observed bounded read implementation.</summary>
    /// <param name="buffer">The caller's destination.</param>
    /// <param name="offset">The start of the destination range.</param>
    /// <param name="count">The maximum permitted returned byte count.</param>
    /// <returns>The bytes copied from the original cursor.</returns>
    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    /// <summary>Records requested read bounds and permits deterministic source failures or cancellation.</summary>
    /// <param name="buffer">The caller's bounded destination.</param>
    /// <returns>The original bytes read, or zero at actual EOF.</returns>
    public override int Read(Span<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        ReadCalls++;
        MaximumRequested = Math.Max(MaximumRequested, buffer.Length);
        BeforeRead?.Invoke();
        var read = _contents.Read(buffer[..Math.Min(buffer.Length, _maximumRead)]);
        Consumed += read;
        AfterRead?.Invoke();
        return read;
    }

    /// <summary>Permits parser offset changes only for seekable fixtures.</summary>
    /// <param name="offset">The original requested offset.</param>
    /// <param name="origin">The reference point for the offset.</param>
    /// <returns>The resulting original cursor position.</returns>
    public override long Seek(long offset, SeekOrigin origin)
    {
        if (!seekable)
        {
            throw new NotSupportedException();
        }
        return _contents.Seek(offset, origin);
    }

    /// <summary>Rejects flushing because the input is read-only.</summary>
    public override void Flush() => throw new NotSupportedException();

    /// <summary>Rejects resizing the original input.</summary>
    /// <param name="value">The unsupported requested size.</param>
    public override void SetLength(long value) => throw new NotSupportedException();

    /// <summary>Rejects writes to the original input.</summary>
    /// <param name="buffer">The unsupported source bytes.</param>
    /// <param name="offset">The source offset.</param>
    /// <param name="count">The requested byte count.</param>
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    /// <summary>Records cleanup before retiring the fixture's private byte cursor.</summary>
    /// <param name="disposing">Whether managed resources must be released.</param>
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            IsDisposed = true;
            _contents.Dispose();
        }
        base.Dispose(disposing);
    }
}
