namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Retains simulated child access until a controlled drain completes, optionally failing the first attempt.</summary>
internal sealed class AudioConversionRetirementTestOwner : IAsyncDisposable
{
    private readonly Action _assertRetained;
    private readonly Task _drain;
    private readonly Exception? _firstFailure;
    private readonly TaskCompletionSource _attemptStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _attempts;
    private int _completions;

    /// <summary>Creates a child owner whose retirement checks resource lifetime before and after drainage.</summary>
    /// <param name="assertRetained">Checks resources which remain accessible to the unfinished child.</param>
    /// <param name="drain">The controlled task which permits successful retirement.</param>
    /// <param name="firstFailure">An optional exact exception thrown by the first retirement attempt.</param>
    internal AudioConversionRetirementTestOwner(Action assertRetained, Task drain, Exception? firstFailure = null)
    {
        _assertRetained = assertRetained;
        _drain = drain;
        _firstFailure = firstFailure;
    }

    /// <summary>Gets completion of the first admitted retirement attempt, before its drain or failure.</summary>
    internal Task AttemptStarted => _attemptStarted.Task;

    /// <summary>Gets the number of attempts admitted before successful retirement.</summary>
    internal int Attempts => Volatile.Read(ref _attempts);

    /// <summary>Gets how many successful retirements released simulated child access.</summary>
    internal int Completions => Volatile.Read(ref _completions);

    /// <summary>Checks retained resources, awaits the controlled drain and releases child access once.</summary>
    /// <returns>Completion after release; a successful repeated call performs no additional work.</returns>
    /// <exception cref="Exception">The configured first failure or a resource-lifetime assertion fails.</exception>
    public async ValueTask DisposeAsync()
    {
        if (Completions != 0)
        {
            return;
        }
        var attempt = Interlocked.Increment(ref _attempts);
        _assertRetained();
        _attemptStarted.TrySetResult();
        if (attempt == 1 && _firstFailure is not null)
        {
            throw _firstFailure;
        }
        await _drain.ConfigureAwait(false);
        _assertRetained();
        Interlocked.Increment(ref _completions);
    }
}
