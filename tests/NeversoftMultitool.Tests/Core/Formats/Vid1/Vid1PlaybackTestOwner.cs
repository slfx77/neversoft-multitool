namespace NeversoftMultitool.Tests.Core.Formats.Vid1;

/// <summary>Owns a synthetic decoder output and prerequisite, retaining both across an explicitly injected cleanup failure.</summary>
internal sealed class Vid1PlaybackTestOwner(Vid1PlaybackTestStream output, IAsyncDisposable? prerequisite = null) : IAsyncDisposable
{
    private bool _released;

    /// <summary>The number of attempted releases before final successful retirement.</summary>
    internal int DisposeAttempts { get; private set; }
    /// <summary>How many attempts must fail while leaving both owned resources alive.</summary>
    internal int FailuresRemaining { get; set; }
    /// <summary>The original failure whose identity must survive adapter cleanup and retry.</summary>
    internal IOException Failure { get; } = new("Synthetic streaming audio owner cleanup failure.");
    /// <summary>An optional assertion performed before the output or prerequisite can be released.</summary>
    internal Action? BeforeRelease { get; init; }

    /// <summary>Retires only once and releases the prerequisite after the borrowed output has closed.</summary>
    public async ValueTask DisposeAsync()
    {
        if (_released)
        {
            return;
        }
        DisposeAttempts++;
        if (FailuresRemaining > 0)
        {
            FailuresRemaining--;
            throw Failure;
        }
        BeforeRelease?.Invoke();
        await output.DisposeAsync();
        if (prerequisite is not null)
        {
            await prerequisite.DisposeAsync();
        }
        _released = true;
    }
}
