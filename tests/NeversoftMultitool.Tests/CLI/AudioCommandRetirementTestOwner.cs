namespace NeversoftMultitool.Tests.CLI;

/// <summary>Records retirement attempts and awaits test-controlled completions without starting a decoder.</summary>
internal sealed class AudioCommandRetirementTestOwner : IAsyncDisposable
{
    private readonly List<string> _order;
    private readonly Queue<Task> _completions;
    private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Retains the declared attempt completions in order, using immediate success after they are consumed.</summary>
    /// <param name="order">The shared retirement and reporting sequence observed by the test.</param>
    /// <param name="completions">Independent pending, failed or completed attempts, copied before retirement starts.</param>
    internal AudioCommandRetirementTestOwner(List<string> order, params Task[] completions)
    {
        ArgumentNullException.ThrowIfNull(order);
        ArgumentNullException.ThrowIfNull(completions);
        foreach (var completion in completions)
        {
            ArgumentNullException.ThrowIfNull(completion);
        }
        _order = order;
        _completions = new Queue<Task>(completions);
    }

    /// <summary>Gets completion after the first retirement attempt has been recorded.</summary>
    internal Task Started => _started.Task;

    /// <summary>Gets the actual attempted retirement count, including failed attempts.</summary>
    internal int Attempts { get; private set; }

    /// <summary>Gets the count of attempts whose controlled completion succeeded.</summary>
    internal int SuccessfulDisposals { get; private set; }

    /// <summary>Records one attempt and awaits its declared completion before reporting successful retirement.</summary>
    /// <returns>The same controlled completion, preserving an injected cleanup failure when it faults.</returns>
    public async ValueTask DisposeAsync()
    {
        _order.Add("retire");
        Attempts++;
        _started.TrySetResult();
        if (_completions.TryDequeue(out var completion))
        {
            await completion.ConfigureAwait(false);
        }
        SuccessfulDisposals++;
    }
}
