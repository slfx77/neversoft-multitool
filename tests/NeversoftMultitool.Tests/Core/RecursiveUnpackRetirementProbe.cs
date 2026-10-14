namespace NeversoftMultitool.Tests.Core;

/// <summary>Records ordered cleanup attempts without allocating external resources or changing archive bytes.</summary>
internal sealed class RecursiveUnpackRetirementProbe : IAsyncDisposable
{
    private readonly string _name;
    private readonly List<string> _calls;
    private readonly Exception? _failure;

    /// <summary>Creates one independently observable prerequisite in a Shared retirement chain.</summary>
    /// <param name="name">The stable stage identity.</param>
    /// <param name="calls">The caller's sequential attempt log.</param>
    /// <param name="failure">The exact failure thrown by the requested initial attempts.</param>
    /// <param name="failures">How many explicit attempts fail before this stage completes.</param>
    internal RecursiveUnpackRetirementProbe(string name, List<string> calls, Exception? failure = null, int failures = 0)
    {
        _name = name;
        _calls = calls;
        _failure = failure;
        FailuresRemaining = failures;
    }

    /// <summary>The remaining deterministic failures; cleanup can clear this in a test's finally block.</summary>
    internal int FailuresRemaining { get; set; }

    /// <summary>Records the actual attempt, preserving the original exception identity.</summary>
    /// <returns>A completed attempt once all deliberately failing attempts have occurred.</returns>
    public ValueTask DisposeAsync()
    {
        _calls.Add(_name);
        if (FailuresRemaining > 0)
        {
            FailuresRemaining--;
            return ValueTask.FromException(_failure!);
        }
        return ValueTask.CompletedTask;
    }
}
