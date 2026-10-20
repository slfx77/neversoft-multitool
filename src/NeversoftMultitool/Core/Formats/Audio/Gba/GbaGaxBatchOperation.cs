// SPDX-License-Identifier: 0BSD
using Slfx77.Multitool.Core.Operations;

namespace NeversoftMultitool.Core.Formats.Audio.Gba;

/// <summary>Delegates ordered GAX cue execution to Shared while preserving the original before-cue cancellation policy.</summary>
/// <remarks>ROM bytes, discovered metadata, source leases and output policy remain borrowed from the caller.
/// A normal final cue is accounted for even if its publication requests cancellation; the next cue observes it.
/// Shared retains O(cue count) ordinal-plan and result metadata. No PCM is copied here; per-cue rendering and
/// publication costs remain with the original converter.</remarks>
internal sealed class GbaGaxBatchOperation : IExecutableOperation<int, AudioConvertResult>
{
    private readonly Func<int, CancellationToken, AudioConvertResult> _convert;
    private readonly CancellationToken _jobToken;

    /// <summary>Captures one synchronous cue adapter and the caller's existing cancellation token.</summary>
    /// <param name="convert">The original cue conversion, including its exact source and output plan.</param>
    /// <param name="jobToken">The token checked before each cue and passed unchanged into the converter.</param>
    private GbaGaxBatchOperation(Func<int, CancellationToken, AudioConvertResult> convert,
        CancellationToken jobToken)
    {
        _convert = convert;
        _jobToken = jobToken;
    }

    /// <summary>Runs a finite cue plan in original order, retaining successful returns before caller accounting.</summary>
    /// <param name="count">The original cue count; an empty selection performs no cancellation check or conversion.</param>
    /// <param name="convert">The borrowed synchronous adapter invoked with the original ordinal and job token.</param>
    /// <param name="completed">The original count or diagnostic callback, invoked after every normal cue return.</param>
    /// <param name="cancellationToken">The existing job token observed before cues and inside their converters.</param>
    /// <returns>Shared's ordered immutable occurrence results, including normally returned no-content outcomes.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The cue count is negative.</exception>
    /// <exception cref="ArgumentNullException">A conversion or accounting callback is null.</exception>
    /// <exception cref="Exception">The original conversion or accounting failure propagates; earlier outputs remain.</exception>
    /// <remarks>Call from the existing CLI or background worker. Only Shared's additional post-return cancellation
    /// checks receive None; the handler retains the actual job token. This preserves final-cue accounting and avoids
    /// inventing cancellation for an empty selection, without a second cancellation or resource owner.
    /// Every handler and observer completes synchronously, so this bridge never waits for asynchronous UI work.
    /// It must remain restricted to the existing CLI and background-worker callers.</remarks>
    internal static IReadOnlyList<SequentialOperationItemResult<int, AudioConvertResult>> Execute(int count,
        Func<int, CancellationToken, AudioConvertResult> convert, Action<int, AudioConvertResult> completed,
        CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        ArgumentNullException.ThrowIfNull(convert);
        ArgumentNullException.ThrowIfNull(completed);
        var operation = new SequentialOperation<int, AudioConvertResult>(new GbaGaxBatchOperation(convert,
            cancellationToken));
        var request = new SequentialOperationRequest<int, AudioConvertResult>(Enumerable.Range(0, count),
            completed: item => completed(item.Input, item.Result));
        return operation.ExecuteAsync(request, CancellationToken.None).GetAwaiter().GetResult();
    }

    /// <summary>Checks the actual job token immediately before the existing converter and preserves its normal return.</summary>
    /// <param name="request">The original zero-based cue ordinal.</param>
    /// <param name="cancellationToken">Shared's noncancelable scheduling token; the captured job token controls conversion.</param>
    /// <returns>The exact synchronous converter result without a new after-return cancellation check.</returns>
    /// <exception cref="Exception">The original cancellation or conversion failure propagates unchanged.</exception>
    public Task<AudioConvertResult> ExecuteAsync(int request, CancellationToken cancellationToken = default)
    {
        _jobToken.ThrowIfCancellationRequested();
        return Task.FromResult(_convert(request, _jobToken));
    }
}
