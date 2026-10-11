using System.Runtime.ExceptionServices;
using NeversoftMultitool.Core.Formats.Archives;
using Slfx77.Multitool.Core.IO;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Runs an existing seekable audio operation over an owned cursor without owning its asset or archive lease.</summary>
/// <remarks>
/// Seekable sources expose their remaining range without a payload copy. Forward-only sources use Shared's
/// delete-on-close seekable snapshot with one bounded copy buffer. All cursor access and retirement are synchronous
/// and serialized; callers retain the source and its lease until this operation returns or throws.
/// </remarks>
internal static class AudioSourceInput
{
    /// <summary>Identifies the cached owner of known failed input and snapshot retirement attempts.</summary>
    internal const string RetirementDataKey = "AudioSourceInput.Retirement";

    private static readonly Lock _retirementGate = new();

    /// <summary>Projects known retryable input prerequisites into one cached, ordered retirement owner.</summary>
    /// <param name="error">The original failure, including an optional original input-preparation failure.</param>
    /// <returns>The same cached owner on subsequent lookup, or null when no known disposable marker exists.</returns>
    /// <exception cref="ArgumentNullException">The failure is null.</exception>
    /// <remarks>
    /// The original source cursors precede completed snapshots and failed capture temporary files. Repeated
    /// markers retain one resource by reference identity. Lookup never disposes a resource or changes the
    /// existing failure markers; callers retain this owner before their borrowed source lease. Only this
    /// failure and its original InputPreparationFailure are examined, after marker publication is complete.
    /// </remarks>
    internal static IAsyncDisposable? GetRetirement(Exception error)
    {
        ArgumentNullException.ThrowIfNull(error);
        lock (_retirementGate)
        {
            if (error.Data[RetirementDataKey] is IAsyncDisposable cached)
            {
                return cached;
            }

            var failures = new List<Exception> { error };
            if (error.Data["AudioSourceInput.InputPreparationFailure"] is Exception preparationFailure
                && !ReferenceEquals(error, preparationFailure))
            {
                failures.Add(preparationFailure);
            }

            var resources = new HashSet<IDisposable>(ReferenceEqualityComparer.Instance);
            var owners = new List<IAsyncDisposable>();
            foreach (var failure in failures)
            {
                AddRetirementOwner(failure, "AudioSourceInput.InputRetirement", resources, owners);
            }

            foreach (var failure in failures)
            {
                AddRetirementOwner(failure, "AudioSourceInput.SnapshotRetirement", resources, owners);
                AddRetirementOwner(failure, "SeekableInputSnapshot.InputRetirement", resources, owners);
            }

            if (owners.Count == 0)
            {
                return null;
            }

            var owner = new MediaInputOwner([.. owners]);
            error.Data[RetirementDataKey] = owner;
            return owner;
        }
    }

    /// <summary>Opens one asset cursor, invokes the existing operation and retires every owned input component once.</summary>
    /// <typeparam name="TResult">The unchanged result type returned by the existing audio operation.</typeparam>
    /// <param name="source">The borrowed asset whose source or archive owner remains retained by the caller.</param>
    /// <param name="operation">The synchronous operation borrowing a readable seekable cursor positioned at zero.</param>
    /// <param name="cancellationToken">Cancels source preparation and the existing operation.</param>
    /// <returns>The operation result after all owned inputs have retired.</returns>
    /// <exception cref="ArgumentNullException">The source or operation is null.</exception>
    /// <exception cref="OperationCanceledException">Opening, preparation or conversion is canceled.</exception>
    /// <exception cref="IOException">Source access, temporary storage or owned-input retirement fails.</exception>
    /// <remarks>
    /// Original source exceptions retain their identity even when the operation normalizes them into a result.
    /// Independent follow-up and cleanup failures are attached to the original exception's Data. A first retirement
    /// failure after an ordinary result is propagated; any already published outputs remain under the operation's policy.
    /// If the operation returned a nonnull result before failure, Data["AudioSourceInput.OperationResult"] retains that
    /// result for diagnostics without interpreting its contents or changing the operation's result contract.
    /// </remarks>
    internal static TResult Execute<TResult>(AssetSource source, Func<Stream, TResult> operation,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(operation);
        cancellationToken.ThrowIfCancellationRequested();
        var input = source.OpenRead(cancellationToken);
        using var observed = new AudioSourceReadStream(input, allowSeek: true);
        BorrowedReadOnlyRangeStream? range = null;
        SeekableInputSnapshot? snapshot = null;
        TResult result = default!;
        var operationCompleted = false;
        Exception? failure = null;
        try
        {
            Stream operationInput;
            if (observed.CanSeek)
            {
                var position = observed.Position;
                var length = observed.Length;
                if (position < 0 || position > length)
                {
                    throw new IOException("The audio source position is outside its readable extent.");
                }

                range = new BorrowedReadOnlyRangeStream(observed, position, length - position, cancellationToken);
                operationInput = range;
            }
            else
            {
                snapshot = SeekableInputSnapshot.Create(observed, long.MaxValue, cancellationToken);
                operationInput = snapshot.Stream;
            }

            cancellationToken.ThrowIfCancellationRequested();
            result = operation(operationInput);
            operationCompleted = true;
            observed.ThrowIfSourceFailed();
            cancellationToken.ThrowIfCancellationRequested();
        }
        catch (Exception error)
        {
            failure = RestoreSourceFailure(observed, error);
        }
        finally
        {
            failure = RetireComponent(range, failure);
            failure = RetireComponent(snapshot, failure);
            failure = RetireComponent(input, failure);
        }

        if (failure is not null)
        {
            if (operationCompleted && result is not null)
            {
                failure.Data["AudioSourceInput.OperationResult"] = result;
            }

            ExceptionDispatchInfo.Capture(failure).Throw();
        }

        return result;
    }

    /// <summary>Fully captures an encoded input and retires its original cursor before decoder admission.</summary>
    /// <param name="source">The borrowed asset whose lease remains owned by the caller.</param>
    /// <param name="cancellationToken">Cancels opening and every bounded capture boundary.</param>
    /// <returns>One owning, completed snapshot positioned at zero.</returns>
    /// <exception cref="ArgumentNullException">The source is null.</exception>
    /// <exception cref="OperationCanceledException">Input preparation is canceled.</exception>
    /// <exception cref="IOException">Original input, temporary storage or cursor retirement fails.</exception>
    /// <remarks>Original cursor retirement precedes decoding. Its failure remains primary over an earlier
    /// preparation failure, retained in Data["AudioSourceInput.InputPreparationFailure"]. A failed cursor
    /// remains available under Data["AudioSourceInput.InputRetirement"]; snapshot cleanup retains the primary.</remarks>
    internal static SeekableInputSnapshot PrepareSnapshot(AssetSource source,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        cancellationToken.ThrowIfCancellationRequested();
        var input = source.OpenRead(cancellationToken);
        SeekableInputSnapshot? snapshot = null;
        Exception? failure = null;
        try
        {
            snapshot = SeekableInputSnapshot.Create(input, long.MaxValue, cancellationToken);
        }
        catch (Exception preparationFailure)
        {
            failure = preparationFailure;
        }

        try
        {
            input.Dispose();
        }
        catch (Exception closeFailure)
        {
            if (failure is not null && !ReferenceEquals(failure, closeFailure))
            {
                closeFailure.Data["AudioSourceInput.InputPreparationFailure"] = failure;
            }

            closeFailure.Data["AudioSourceInput.InputRetirement"] = input;
            failure = closeFailure;
        }

        if (failure is null)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
            }
            catch (OperationCanceledException canceled)
            {
                failure = canceled;
            }
        }

        if (failure is not null)
        {
            if (snapshot is not null)
            {
                RetireSnapshot(snapshot, failure);
            }

            ExceptionDispatchInfo.Capture(failure).Throw();
        }

        return snapshot!;
    }

    /// <summary>Retires a completed capture without replacing an active decoder or preparation failure.</summary>
    /// <param name="snapshot">The owning completed capture whose original source has already closed.</param>
    /// <param name="failure">The active failure, if any, to retain as primary.</param>
    /// <param name="result">An already returned operation result, retained only if retirement itself fails.</param>
    /// <remarks>A failed snapshot remains available under Data["AudioSourceInput.SnapshotRetirement"].
    /// Successful outputs and operation counts are not interpreted or changed.</remarks>
    internal static void RetireSnapshot(SeekableInputSnapshot snapshot, Exception? failure,
        object? result = null)
    {
        try
        {
            snapshot.Dispose();
        }
        catch (Exception cleanupFailure)
        {
            var primary = failure ?? cleanupFailure;
            primary.Data["AudioSourceInput.SnapshotRetirement"] = snapshot;
            if (failure is not null && !ReferenceEquals(failure, cleanupFailure))
            {
                const string cleanupKey = "AudioSourceInput.InputCleanupFailure";
                primary.Data[cleanupKey] = primary.Data[cleanupKey] is Exception previous
                    ? new AggregateException(previous, cleanupFailure) : cleanupFailure;
            }

            if (result is not null)
            {
                primary.Data["AudioSourceInput.OperationResult"] = result;
            }

            if (failure is null)
            {
                throw;
            }
        }
    }

    /// <summary>Retains one known synchronous prerequisite without duplicating an already recorded resource.</summary>
    /// <param name="error">The failure whose unchanged Data contains the known marker.</param>
    /// <param name="key">The existing retirement marker identifying the original resource.</param>
    /// <param name="resources">Reference identities already admitted to the ordered owner.</param>
    /// <param name="owners">Adapters in their required retirement order.</param>
    private static void AddRetirementOwner(Exception error, string key, HashSet<IDisposable> resources,
        List<IAsyncDisposable> owners)
    {
        if (error.Data[key] is IDisposable resource && resources.Add(resource))
        {
            owners.Add(new ExploreArchiveOwner(resource));
        }
    }

    /// <summary>Restores the first observed source exception while retaining independent range-restoration failures.</summary>
    /// <param name="observed">The nonowning observer retaining original source error identity.</param>
    /// <param name="operationFailure">The exception thrown by preparation or the existing audio operation.</param>
    /// <returns>The observed original exception with distinct diagnostics, or the unchanged operation exception.</returns>
    private static Exception RestoreSourceFailure(AudioSourceReadStream observed, Exception operationFailure)
    {
        Exception sourceFailure;
        try
        {
            observed.ThrowIfSourceFailed();
            return operationFailure;
        }
        catch (Exception error)
        {
            sourceFailure = error;
        }

        if (ReferenceEquals(sourceFailure, operationFailure))
        {
            return sourceFailure;
        }

        const string followupKey = "AudioSourceReadStream.FollowupFailure";
        var previous = sourceFailure.Data[followupKey] as Exception;
        IEnumerable<Exception> retained = previous switch
        {
            AggregateException previousAggregate => previousAggregate.Flatten().InnerExceptions,
            Exception retainedFailure => [retainedFailure],
            _ => []
        };
        IEnumerable<Exception> candidates = operationFailure is AggregateException aggregate
            ? aggregate.Flatten().InnerExceptions : [operationFailure];
        var followups = retained.Concat(candidates)
            .Where(error => !ReferenceEquals(error, sourceFailure))
            .Distinct<Exception>(ReferenceEqualityComparer.Instance).ToArray();
        if (followups.Length > 0)
        {
            sourceFailure.Data[followupKey] = followups.Length == 1 ? followups[0] : new AggregateException(followups);
        }

        return sourceFailure;
    }

    /// <summary>Attempts one owned-component retirement without replacing an existing failure or retrying disposal.</summary>
    /// <param name="component">The owned range, snapshot or original cursor, if preparation created it.</param>
    /// <param name="failure">The primary source, operation or earlier cleanup exception.</param>
    /// <returns>The existing exception with secondary cleanup attached, or a first retirement exception.</returns>
    private static Exception? RetireComponent(IDisposable? component, Exception? failure)
    {
        try
        {
            component?.Dispose();
        }
        catch (Exception cleanupFailure)
        {
            if (failure is null)
            {
                return cleanupFailure;
            }

            if (!ReferenceEquals(failure, cleanupFailure))
            {
                const string cleanupKey = "AudioSourceInput.InputCleanupFailure";
                failure.Data[cleanupKey] = failure.Data[cleanupKey] is Exception previous
                    ? new AggregateException(previous, cleanupFailure)
                    : cleanupFailure;
            }
        }

        return failure;
    }
}
