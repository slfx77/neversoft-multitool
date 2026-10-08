namespace NeversoftMultitool.Tests.Core.Formats.Video;

/// <summary>Observes bounded asynchronous probes over synthetic headers without allocating advertised payloads.</summary>
internal sealed class FfmpegPosterProbeStream : MemoryStream
{
    /// <summary>Borrows the fixture bytes and optionally advertises a larger logical source.</summary>
    /// <param name="data">Test-owned physical bytes.</param>
    /// <param name="reportedLength">Logical source length, or null to use the physical length.</param>
    internal FfmpegPosterProbeStream(byte[] data, long? reportedLength = null) : base(data, writable: false)
    {
        ReportedLength = reportedLength;
    }

    /// <summary>Optional logical length, independently adjustable to simulate a resizing source.</summary>
    internal long? ReportedLength { get; set; }
    /// <summary>Largest successful read allowed by the synthetic source.</summary>
    internal int MaximumRead { get; init; } = int.MaxValue;
    /// <summary>Whether the stream advertises seeking.</summary>
    internal bool AllowSeek { get; init; } = true;
    /// <summary>Whether the stream advertises reading.</summary>
    internal bool AllowRead { get; init; } = true;
    /// <summary>Position whose restoration should fail when the test enables the failure.</summary>
    internal long RestorePosition { get; init; } = 7;
    /// <summary>Enables a deterministic position-restore failure.</summary>
    internal bool FailRestore { get; set; }
    /// <summary>Optional error thrown instead of reading fixture bytes.</summary>
    internal IOException? ReadFailure { get; init; }
    /// <summary>Action invoked immediately after each successful physical read.</summary>
    internal Action? AfterRead { get; init; }
    /// <summary>Total bytes copied into the probe buffer.</summary>
    internal int BytesRead { get; private set; }
    /// <summary>Largest caller read request, including requests that reach EOF.</summary>
    internal int MaximumRequest { get; private set; }
    /// <summary>Whether any consumer disposed this borrowed input.</summary>
    internal bool WasDisposed { get; private set; }

    /// <inheritdoc />
    public override bool CanRead => AllowRead && base.CanRead;
    /// <inheritdoc />
    public override bool CanSeek => AllowSeek && base.CanSeek;
    /// <inheritdoc />
    public override long Length => ReportedLength ?? base.Length;
    /// <inheritdoc />
    public override long Position
    {
        get => base.Position;
        set
        {
            if (FailRestore && value == RestorePosition)
                throw new IOException("Synthetic position restore failure.");
            base.Position = value;
        }
    }

    /// <summary>Copies a bounded physical prefix, records observations, and invokes the optional test action.</summary>
    /// <param name="buffer">Destination supplied by production admission.</param>
    /// <param name="cancellationToken">Caller token checked before copying.</param>
    /// <returns>The physical number of bytes copied, including zero at EOF.</returns>
    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        MaximumRequest = Math.Max(MaximumRequest, buffer.Length);
        if (ReadFailure is not null) throw ReadFailure;
        var count = base.Read(buffer.Span[..Math.Min(MaximumRead, buffer.Length)]);
        BytesRead += count;
        AfterRead?.Invoke();
        return ValueTask.FromResult(count);
    }

    /// <summary>Records disposal while retaining the underlying memory stream's cleanup behavior.</summary>
    /// <param name="disposing">Whether managed resources are being disposed.</param>
    protected override void Dispose(bool disposing)
    {
        WasDisposed = true;
        base.Dispose(disposing);
    }
}
