namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Provides a real encoded cursor with independently controlled read and retryable synchronous close failures.</summary>
/// <param name="bytes">The small encoded input retained by the test cursor.</param>
internal sealed class AudioRetirementTestStream(byte[] bytes) : MemoryStream(bytes, writable: false)
{
    /// <summary>Gets or sets the exact failure raised before an attempted input read.</summary>
    internal Exception? ReadFailure { get; init; }

    /// <summary>Gets or sets the exact failure raised by the requested synchronous close attempts.</summary>
    internal Exception? CloseFailure { get; init; }

    /// <summary>Gets or sets how many close attempts must fail before the original cursor can retire.</summary>
    internal int CloseFailuresRemaining { get; set; }

    /// <summary>Gets the actual synchronous close-attempt count, including failures.</summary>
    internal int DisposeAttempts { get; private set; }

    /// <summary>Gets whether the cursor's successful close has completed.</summary>
    internal bool Closed { get; private set; }

    /// <summary>Gets or sets the callback observing each actual close attempt before its failure or success.</summary>
    internal Action? BeforeClose { get; set; }

    /// <inheritdoc />
    public override int Read(byte[] buffer, int offset, int count)
    {
        ValidateBufferArguments(buffer, offset, count);
        if (ReadFailure is { } failure)
        {
            throw failure;
        }

        return base.Read(buffer, offset, count);
    }

    /// <inheritdoc />
    public override int Read(Span<byte> buffer)
    {
        if (ReadFailure is { } failure)
        {
            throw failure;
        }

        return base.Read(buffer);
    }

    /// <summary>Retries the same synchronous cursor close without closing it when the requested attempt fails.</summary>
    /// <param name="disposing">Whether managed cursor retirement is requested.</param>
    protected override void Dispose(bool disposing)
    {
        if (disposing && !Closed)
        {
            DisposeAttempts++;
            BeforeClose?.Invoke();
            if (CloseFailuresRemaining > 0 && CloseFailure is { } failure)
            {
                CloseFailuresRemaining--;
                throw failure;
            }

            base.Dispose(disposing);
            Closed = true;
            return;
        }

        base.Dispose(disposing);
    }
}
