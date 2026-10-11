namespace NeversoftMultitool.Tests.Core.Formats;

/// <summary>Records asynchronous retirement and optionally holds completion behind a test-controlled task.</summary>
/// <param name="name">The resource label recorded when retirement starts.</param>
/// <param name="order">The shared retirement order observed by the test.</param>
/// <param name="completion">An optional gate that must complete before the resource finishes retiring.</param>
internal sealed class AssetInputAsyncRetirementFixture(string name, List<string> order, Task? completion = null)
    : IAsyncDisposable
{
    private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Gets a task completed after the retirement attempt has been recorded.</summary>
    internal Task Started => _started.Task;

    /// <summary>Gets the number of attempted resource releases.</summary>
    internal int Attempts { get; private set; }

    /// <summary>Gets the number of completed resource releases.</summary>
    internal int SuccessfulDisposals { get; private set; }

    /// <summary>Records this retirement and waits for the optional completion gate before releasing the resource.</summary>
    /// <returns>Completion after the test-controlled gate has completed, or immediate completion without a gate.</returns>
    public async ValueTask DisposeAsync()
    {
        order.Add(name);
        Attempts++;
        _started.TrySetResult();
        if (completion is not null)
        {
            await completion.ConfigureAwait(false);
        }

        SuccessfulDisposals++;
    }
}
