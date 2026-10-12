namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Counts helper retirement without hiding duplicate releases and permits an owning test to hold or fail drainage.</summary>
internal sealed class BlendModelExporterRetirementTestOwner : IAsyncDisposable
{
    private readonly Func<ValueTask> _retire;
    private readonly TaskCompletionSource _attemptStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _attempts;
    private int _completed;

    /// <summary>Captures the test's bounded retirement callback without starting its work.</summary>
    /// <param name="retire">Checks stage lifetime and completes or fails one helper-retirement attempt.</param>
    internal BlendModelExporterRetirementTestOwner(Func<ValueTask> retire)
    {
        ArgumentNullException.ThrowIfNull(retire);
        _retire = retire;
    }

    /// <summary>Gets completion after the first helper retirement attempt has been admitted.</summary>
    internal Task AttemptStarted => _attemptStarted.Task;

    /// <summary>Gets every attempted release, including failed attempts and any erroneous duplicate invocation.</summary>
    internal int Attempts => Volatile.Read(ref _attempts);

    /// <summary>Gets the releases which actually completed their retirement callback.</summary>
    internal int Completed => Volatile.Read(ref _completed);

    /// <summary>Counts the attempt and drains the supplied prerequisite before recording successful retirement.</summary>
    /// <returns>Completion after the exact callback succeeds; its original failure propagates unchanged.</returns>
    public async ValueTask DisposeAsync()
    {
        Interlocked.Increment(ref _attempts);
        _attemptStarted.TrySetResult();
        await _retire().ConfigureAwait(false);
        Interlocked.Increment(ref _completed);
    }
}
