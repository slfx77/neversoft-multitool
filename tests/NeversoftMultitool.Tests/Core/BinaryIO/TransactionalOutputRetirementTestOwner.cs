namespace NeversoftMultitool.Tests.Core.BinaryIO;

/// <summary>Records attempted and completed prerequisite retirement without hiding duplicate owner invocations.</summary>
internal sealed class TransactionalOutputRetirementTestOwner : IAsyncDisposable
{
    private readonly Func<ValueTask>? _beforeRetirement;
    private int _attempts;
    private int _completedRetirements;

    /// <summary>Creates a counted prerequisite that can wait or fail before retirement completes.</summary>
    /// <param name="beforeRetirement">An optional callback representing unfinished prerequisite retirement.</param>
    internal TransactionalOutputRetirementTestOwner(Func<ValueTask>? beforeRetirement = null)
    {
        _beforeRetirement = beforeRetirement;
    }

    /// <summary>The number of attempted retirements, including failed attempts.</summary>
    internal int Attempts => Volatile.Read(ref _attempts);

    /// <summary>The number of retirements whose prerequisite callback completed successfully.</summary>
    internal int CompletedRetirements => Volatile.Read(ref _completedRetirements);

    /// <summary>Counts an attempt and completes retirement only after the prerequisite callback succeeds.</summary>
    /// <returns>Completion after the supplied prerequisite finishes.</returns>
    /// <exception cref="Exception">The prerequisite fails; completed-retirement count remains unchanged.</exception>
    public async ValueTask DisposeAsync()
    {
        Interlocked.Increment(ref _attempts);
        if (_beforeRetirement is not null)
        {
            await _beforeRetirement().ConfigureAwait(false);
        }
        Interlocked.Increment(ref _completedRetirements);
    }
}
