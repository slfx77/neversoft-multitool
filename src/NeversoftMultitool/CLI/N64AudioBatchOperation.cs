// SPDX-License-Identifier: 0BSD

using Slfx77.Multitool.Core.Operations;

namespace NeversoftMultitool.CLI;

/// <summary>Delegates ordered N64 reference publication and the original recoverable-failure policy to Shared.</summary>
/// <remarks>All catalog ordinals participate, including unavailable rows. The session, catalog, protected sources
/// and output transaction remain caller-owned. Shared retains O(row count) plan/result metadata, with no PCM copies.</remarks>
internal sealed class N64AudioBatchOperation : IExecutableOperation<int, bool>
{
    private readonly Func<int, CancellationToken, bool> _publish;
    private readonly CancellationToken _jobToken;

    /// <summary>Captures the existing synchronous publication and the original job token without taking ownership.</summary>
    /// <param name="publish">Publishes one original ordinal, returning false for an unavailable row.</param>
    /// <param name="jobToken">The token checked before every row and forwarded unchanged to publication.</param>
    private N64AudioBatchOperation(Func<int, CancellationToken, bool> publish, CancellationToken jobToken)
    {
        _publish = publish;
        _jobToken = jobToken;
    }

    /// <summary>Runs all original ordinals and accounts for each normal or recoverable result before the next row.</summary>
    /// <param name="count">The complete catalog row count, including unavailable entries.</param>
    /// <param name="publish">The borrowed synchronous source/publication adapter.</param>
    /// <param name="completed">The original success count or failure-report update; observer errors propagate.</param>
    /// <param name="cancellationToken">The original conversion token, independent of Shared's scheduling checks.</param>
    /// <returns>Ordered Shared outcomes containing the original recoverable exception instances.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The count is negative.</exception>
    /// <exception cref="ArgumentNullException">A callback is null.</exception>
    /// <exception cref="OperationCanceledException">The original job or publication cancels.</exception>
    /// <remarks>The existing caller performs its final cancellation check before publishing a completed catalog.
    /// Shared scheduling uses None so a normally returned final WAV is counted first, exactly as before.
    /// Every callback completes synchronously; this bridge is restricted to existing CLI/background execution.</remarks>
    internal static IReadOnlyList<SequentialOperationItemResult<int, OperationAttempt<bool>>> Execute(int count,
        Func<int, CancellationToken, bool> publish, Action<int, OperationAttempt<bool>> completed,
        CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        ArgumentNullException.ThrowIfNull(publish);
        ArgumentNullException.ThrowIfNull(completed);
        var recovered = new RecoverableOperation<int, bool>(new N64AudioBatchOperation(publish, cancellationToken),
            IsRecoverable);
        var operation = new SequentialOperation<int, OperationAttempt<bool>>(recovered);
        var request = new SequentialOperationRequest<int, OperationAttempt<bool>>(Enumerable.Range(0, count),
            completed: item => completed(item.Input, item.Result));
        return operation.ExecuteAsync(request, CancellationToken.None).GetAwaiter().GetResult();
    }

    /// <summary>Checks cancellation even for unavailable rows and preserves the exact synchronous publication result.</summary>
    /// <param name="request">The original catalog ordinal.</param>
    /// <param name="cancellationToken">Shared's scheduling token; the captured job token controls the actual work.</param>
    /// <returns>True after publication, or false for an unavailable row.</returns>
    /// <exception cref="Exception">Original publication and cancellation failures propagate to Shared's recovery policy.</exception>
    public Task<bool> ExecuteAsync(int request, CancellationToken cancellationToken = default)
    {
        _jobToken.ThrowIfCancellationRequested();
        return Task.FromResult(_publish(request, _jobToken));
    }

    /// <summary>Retains the six exception families historically recorded as per-row failures by ExportAll.</summary>
    /// <param name="error">The original non-cancellation publication failure.</param>
    /// <returns>True only for the original recoverable families; all other failures stop the batch.</returns>
    private static bool IsRecoverable(Exception error) => error is InvalidDataException or IOException
        or UnauthorizedAccessException or NotSupportedException or ArgumentException or OverflowException;
}
