// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool;

/// <summary>
///     Visits every part a Files view releases, keeping each failure, so one failing part does not keep the others
///     alive; the failures are rethrown together at the end.
/// </summary>
/// <remarks>Steps run in the order given, on the caller's context.</remarks>
internal sealed class FilesCleanup
{
    private readonly List<Exception> _failures = [];

    /// <summary>Runs one step and keeps its failure.</summary>
    /// <param name="step">The step.</param>
    internal void Run(Action step)
    {
        try
        {
            step();
        }
        catch (Exception error)
        {
            _failures.Add(error);
        }
    }

    /// <summary>Runs one asynchronous step and keeps its failure.</summary>
    /// <param name="step">The step.</param>
    /// <returns>Completion after the step settled.</returns>
    internal async Task RunAsync(Func<Task> step)
    {
        try
        {
            await step();
        }
        catch (Exception error)
        {
            _failures.Add(error);
        }
    }

    /// <summary>Rethrows the kept failures together, if any.</summary>
    /// <param name="message">What could not be released.</param>
    /// <exception cref="AggregateException">A step failed.</exception>
    internal void ThrowIfFailed(string message)
    {
        if (_failures.Count > 0)
        {
            throw new AggregateException(message, _failures);
        }
    }
}
