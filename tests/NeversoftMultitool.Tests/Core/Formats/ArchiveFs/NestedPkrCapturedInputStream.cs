// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Tests.Core.Formats.ArchiveFs;

/// <summary>Observes fragmented original-cursor reads and rejects entry-sized capture requests.</summary>
/// <param name="bytes">Borrowed package bytes that remain mutable until successful capture.</param>
internal sealed class NestedPkrCapturedInputStream(byte[] bytes) : MemoryStream(bytes, writable: false)
{
    private readonly byte[] _readBuffer = new byte[4093];
    private bool _retired;

    /// <summary>Gets the number of original bytes successfully supplied to capture.</summary>
    internal long BytesRead { get; private set; }

    /// <summary>Gets the largest requested original read, checked against the 64 KiB capture contract.</summary>
    internal int MaximumRequest { get; private set; }

    /// <summary>Gets the number of original-cursor close attempts before successful retirement.</summary>
    internal int ReleaseAttempts { get; private set; }

    /// <summary>Gets or sets the remaining deterministic close failures before a successful explicit retry.</summary>
    internal int CloseFailures { get; set; }

    /// <summary>Gets the exact failure raised at the configured original read boundary.</summary>
    internal Exception? ReadFailure { get; init; }

    /// <summary>Gets the original position at which the next read must fail.</summary>
    internal int FailureOffset { get; init; }

    /// <summary>Gets the exact original-cursor retirement failure shared by all configured failed attempts.</summary>
    internal IOException CloseFailure { get; } = new("Original nested PKR cursor refused retirement.");

    /// <summary>Gets the callback invoked after each successful nonempty original read.</summary>
    internal Action? AfterRead { get; init; }

    /// <summary>Gets the callback invoked after the first successful original-cursor close.</summary>
    internal Action? AfterClose { get; init; }

    /// <summary>Supplies at most one fixed fragment and rejects requests exceeding the shared capture window.</summary>
    /// <param name="buffer">The caller-owned destination.</param>
    /// <returns>The next original fragment, or zero at EOF.</returns>
    /// <exception cref="InvalidOperationException">The caller requests more than 64 KiB at once.</exception>
    public override int Read(Span<byte> buffer)
    {
        MaximumRequest = Math.Max(MaximumRequest, buffer.Length);
        if (buffer.Length > 64 * 1024)
        {
            throw new InvalidOperationException("Nested PKR capture requested more than 64 KiB.");
        }
        if (ReadFailure is not null && Position >= FailureOffset)
        {
            throw ReadFailure;
        }
        var count = base.Read(_readBuffer, 0, Math.Min(_readBuffer.Length, buffer.Length));
        _readBuffer.AsSpan(0, count).CopyTo(buffer);
        BytesRead += count;
        if (count > 0)
        {
            AfterRead?.Invoke();
        }
        return count;
    }

    /// <summary>Routes array reads through the same fragmented, bounded original-cursor observation.</summary>
    /// <param name="buffer">The caller-owned destination array.</param>
    /// <param name="offset">The first destination index.</param>
    /// <param name="count">The maximum requested original bytes.</param>
    /// <returns>The next original fragment.</returns>
    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    /// <summary>Records retryable original-close failures without marking a still-readable cursor retired.</summary>
    /// <param name="disposing">Whether managed original-cursor ownership is being released.</param>
    protected override void Dispose(bool disposing)
    {
        if (disposing && !_retired)
        {
            ReleaseAttempts++;
            if (CloseFailures > 0)
            {
                CloseFailures--;
                throw CloseFailure;
            }
            _retired = true;
            base.Dispose(true);
            AfterClose?.Invoke();
        }
        else
        {
            base.Dispose(disposing);
        }
    }
}
