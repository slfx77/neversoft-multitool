namespace NeversoftMultitool.Tests.Core.Formats.Vid1;

/// <summary>Retains a real VID1 file handle while exposing deterministic marker-read and retryable close failures.</summary>
internal sealed class Vid1ProviderTestFileStream : FileStream
{
    /// <summary>Opens the original generated fixture with the provider's existing access/sharing/options.</summary>
    /// <param name="path">The immutable generated input file.</param>
    internal Vid1ProviderTestFileStream(string path)
        : base(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan) { }

    /// <summary>The exact optional failure raised before marker bytes are returned.</summary>
    internal IOException? ReadFailure { get; init; }

    /// <summary>The optional synchronous observer after the real marker read completes.</summary>
    internal Action<int>? AfterRead { get; init; }

    /// <summary>The number of real asynchronous retirement attempts that fail before closing the handle.</summary>
    internal int FailedDisposeAttempts { get; init; }

    /// <summary>The exact repeated close failure, leaving the real handle open for a later explicit retry.</summary>
    internal IOException DisposeFailure { get; } = new("VID1 file retirement failed.");

    /// <summary>The observer invoked before each actual asynchronous close attempt.</summary>
    internal Action<int>? OnDispose { get; init; }

    /// <summary>The asynchronous close attempt count; synchronous test-finally cleanup is separate.</summary>
    internal int DisposeAttempts { get; private set; }

    /// <summary>Whether a successful asynchronous close has completed.</summary>
    internal bool IsDisposed { get; private set; }

    /// <summary>Preserves the real handle/read implementation while injecting an exact marker-read boundary failure.</summary>
    /// <param name="buffer">The caller's marker destination.</param>
    /// <param name="cancellationToken">The original read token.</param>
    /// <returns>The real read count unless the configured failure/observer interrupts it.</returns>
    /// <exception cref="IOException">The configured original marker read failed.</exception>
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (ReadFailure is not null)
        {
            throw ReadFailure;
        }
        var count = await base.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        AfterRead?.Invoke(count);
        return count;
    }

    /// <summary>Fails before base close when requested, retaining the actual file and SafeFileHandle for retry.</summary>
    /// <returns>Completion after the real file closes successfully.</returns>
    /// <exception cref="IOException">The configured retirement attempt must fail.</exception>
    public override async ValueTask DisposeAsync()
    {
        if (IsDisposed)
        {
            return;
        }
        DisposeAttempts++;
        OnDispose?.Invoke(DisposeAttempts);
        if (DisposeAttempts <= FailedDisposeAttempts)
        {
            throw DisposeFailure;
        }
        await base.DisposeAsync().ConfigureAwait(false);
        IsDisposed = true;
    }
}
