namespace NeversoftMultitool.Tests.Core.Formats.Script;

/// <summary>Observes parser cleanup and emulates a sequential cursor without length or position access.</summary>
internal sealed class ScriptParserObservedStream(byte[] bytes, bool seekable) : MemoryStream(bytes, writable: false)
{
    /// <summary>Whether the parser released its original input cursor.</summary>
    internal bool IsDisposed { get; private set; }

    /// <summary>Exposes the selected cursor capability only while the stream remains open.</summary>
    public override bool CanSeek => seekable && base.CanSeek;

    /// <summary>Rejects length probes on the sequential path so accidental direct TRG parsing fails.</summary>
    public override long Length => seekable ? base.Length : throw new NotSupportedException();

    /// <summary>Rejects position access on the sequential path so parser buffering remains necessary.</summary>
    public override long Position
    {
        get => seekable ? base.Position : throw new NotSupportedException();
        set
        {
            if (!seekable)
            {
                throw new NotSupportedException();
            }
            base.Position = value;
        }
    }

    /// <summary>Permits offset-based node reads only on the seekable fixture path.</summary>
    public override long Seek(long offset, SeekOrigin loc)
    {
        if (!seekable)
        {
            throw new NotSupportedException();
        }
        return base.Seek(offset, loc);
    }

    /// <summary>Records cleanup before releasing the underlying read-only memory cursor.</summary>
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            IsDisposed = true;
        }
        base.Dispose(disposing);
    }
}
