// SPDX-License-Identifier: 0BSD

using System.Collections.Concurrent;
using NeversoftMultitool.Core.Formats.Video;

namespace NeversoftMultitool.CLI;

/// <summary>Shares the existing video CLI cleanup boundary and command-local failed-owner retention.</summary>
/// <remarks>This adapter owns no process, source or new resource graph. It keeps exact Shared owners reachable
/// across command exception normalization and retries them before the same command admits another input.</remarks>
internal sealed class VideoCommandRetirement
{
    private readonly ConcurrentDictionary<IAsyncDisposable, byte> _pending = new(ReferenceEqualityComparer.Instance);
    private readonly string _pendingRetirementDataKey;

    /// <summary>Creates one command-local holder using that command's existing or explicitly assigned marker key.</summary>
    /// <param name="pendingRetirementDataKey">The key publishing failed cleanup without replacing the original error.</param>
    internal VideoCommandRetirement(string pendingRetirementDataKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pendingRetirementDataKey);
        _pendingRetirementDataKey = pendingRetirementDataKey;
    }

    /// <summary>Retries earlier command-owned failures before invoking a callback that reads the next invocation's inputs.</summary>
    /// <param name="invoke">The original input extraction and command body, including its own batch retirement boundary.</param>
    /// <param name="cancellationToken">The new invocation's admission token, never supplied to old owner disposal.</param>
    /// <returns>The unchanged command result after prior failed inputs retire.</returns>
    /// <remarks>The callback's original error escapes. If its batch cleanup failed, this same command keeps the
    /// exact pending owner before an outer command-line handler can normalize that error.</remarks>
    internal async Task<int> InvokeAsync(Func<int> invoke, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(invoke);
        await RetryPendingAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return invoke();
        }
        catch (Exception failure)
        {
            if (failure.Data[_pendingRetirementDataKey] is IAsyncDisposable owner)
            {
                _pending.TryAdd(owner, 0);
            }
            throw;
        }
    }

    /// <summary>Runs an existing batch/reporting callback and attempts its marked retirement before error propagation.</summary>
    /// <param name="operation">The original synchronous operation, never retried by this adapter.</param>
    /// <param name="pendingRetirementDataKey">The command-specific key retaining an unfinished original owner.</param>
    /// <param name="cleanupFailureDataKey">The command-specific key accumulating independent cleanup diagnostics.</param>
    /// <remarks>The same operation error and token survive one cleanup attempt. Failed cleanup stays reachable;
    /// only already-owned prerequisites are touched, and no later source is admitted by this method.</remarks>
    internal static void Execute(Action operation, string pendingRetirementDataKey, string cleanupFailureDataKey)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentException.ThrowIfNullOrWhiteSpace(pendingRetirementDataKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(cleanupFailureDataKey);
        try
        {
            operation();
        }
        catch (Exception failure)
        {
            if (VideoConversionOperation.GetRetirement(failure) is { } owner)
            {
                try
                {
                    owner.DisposeAsync().AsTask().GetAwaiter().GetResult();
                }
                catch (Exception cleanup)
                {
                    failure.Data[pendingRetirementDataKey] = owner;
                    if (!ReferenceEquals(failure, cleanup))
                    {
                        var previous = failure.Data[cleanupFailureDataKey] as Exception;
                        failure.Data[cleanupFailureDataKey] = previous is null
                            ? cleanup
                            : new AggregateException(previous, cleanup);
                    }
                }
            }
            throw;
        }
    }

    /// <summary>Retries a snapshot of this command's unfinished owners, removing each only after successful cleanup.</summary>
    /// <param name="cancellationToken">Rejects new admission before and between original owner attempts.</param>
    /// <returns>Completion after captured owners retire; a failed owner stays available for the next invocation.</returns>
    /// <remarks>Independent pending owners have no imposed order; each existing owner retains its own resource order.
    /// Dictionary snapshots do not globally serialize concurrent command invocations.</remarks>
    private async Task RetryPendingAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        foreach (var owner in _pending.Keys)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await owner.DisposeAsync().ConfigureAwait(false);
            _pending.TryRemove(owner, out _);
        }
    }
}
