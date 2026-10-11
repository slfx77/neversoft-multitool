namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Observes short reads and exact audio-payload access without changing the parser's seekable source contract.</summary>
internal sealed class Vid1AudioStreamingInput(byte[] data, IReadOnlyList<int> payloadOffsets, int maximumRead = 3)
    : MemoryStream(data, writable: false)
{
    /// <summary>Whether any attempt to consume audio bytes must fail the probe.</summary>
    internal bool RejectPayloads { get; set; }
    /// <summary>Whether the first payload read reports an actual source I/O failure.</summary>
    internal bool FailOnPayload { get; set; }
    /// <summary>Whether the borrowed source was retired.</summary>
    internal bool IsDisposed { get; private set; }
    /// <summary>The largest requested read, independent of short-read delivery.</summary>
    internal int MaximumRequested { get; private set; }
    /// <summary>The number of source read attempts, including short reads and failures.</summary>
    internal int ReadCalls { get; private set; }
    /// <summary>Distinct original payloads touched, in first-read order.</summary>
    internal List<int> TouchedPayloads { get; } = [];

    /// <inheritdoc />
    public override int Read(Span<byte> buffer)
    {
        ReadCalls++;
        MaximumRequested = Math.Max(MaximumRequested, buffer.Length);
        var count = Math.Min(maximumRead, buffer.Length);
        foreach (var offset in payloadOffsets)
        {
            if (Position < offset + 4 && Position + count > offset)
            {
                if (RejectPayloads)
                {
                    throw new InvalidDataException("Probe read audio payload.");
                }

                if (!TouchedPayloads.Contains(offset))
                {
                    TouchedPayloads.Add(offset);
                }

                if (FailOnPayload)
                {
                    throw new IOException("Observed source failure.");
                }
            }
        }

        var bytes = new byte[count];
        var read = base.Read(bytes, 0, count);
        bytes.AsSpan(0, read).CopyTo(buffer);
        return read;
    }

    /// <inheritdoc />
    public override int Read(byte[] buffer, int offset, int count)
    {
        return Read(buffer.AsSpan(offset, count));
    }

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        IsDisposed = true;
        base.Dispose(disposing);
    }
}
