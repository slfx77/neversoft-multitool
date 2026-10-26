using System.Runtime.ExceptionServices;
using NeversoftMultitool.Core.Formats.Archives;
using Slfx77.Multitool.Core.IO;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Core.Playback;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Runs an audio operation over an owned readable cursor without owning its asset or archive lease.</summary>
/// <remarks>
/// Seekable sources expose their remaining range without a payload copy. Forward-only sources use Shared's
/// delete-on-close seekable snapshot when seeking is required; readable operations consume their original cursor.
/// Cursor access is synchronous and serialized.
/// Marked process and prepared-storage failures retain prerequisites for ordered asynchronous retirement; callers retain the source
/// and its lease until the operation and any marked retirement complete.
/// </remarks>
internal static class AudioSourceInput
{
    /// <summary>Identifies the cached owner of known failed input and snapshot retirement attempts.</summary>
    internal const string RetirementDataKey = "AudioSourceInput.Retirement";

    private static readonly IReadOnlyList<IReadOnlyList<string>> RetirementOwnerStages =
    [
        [StreamingMediaProcess.RetirementDataKey],
        [PreparedMediaFile.RetirementDataKey],
        ["AudioSourceInput.InputRetirement"],
        ["AudioSourceInput.SnapshotRetirement", "SeekableInputSnapshot.InputRetirement"],
        [DeferredInputRetirementDataKey]
    ];
    private const string DeferredInputRetirementDataKey = "AudioSourceInput.DeferredInputRetirement";
    private static readonly IReadOnlyList<IReadOnlyList<string>> PreparedOwnerStages =
        [[PreparedMediaFile.RetirementDataKey]];
    private static readonly IReadOnlyList<IReadOnlyList<string>> ProcessOwnerStages =
        [[StreamingMediaProcess.RetirementDataKey]];
    private static readonly string[] PreparationKeys = ["AudioSourceInput.InputPreparationFailure"];

    /// <summary>Projects known retryable input prerequisites into one cached, ordered retirement owner.</summary>
    /// <param name="error">The original failure, including an optional original input-preparation failure.</param>
    /// <returns>The same cached owner on subsequent lookup, or null when no known disposable marker exists.</returns>
    /// <exception cref="ArgumentNullException">The failure is null.</exception>
    /// <remarks>
    /// Marked process retirement precedes failed prepared storage and every input prerequisite. Without those markers,
    /// the original source cursors precede completed snapshots and failed capture temporary files. Repeated
    /// markers retain one resource by reference identity. Lookup never disposes a resource or changes the
    /// existing failure markers; callers retain this owner before their borrowed source lease. Only this
    /// failure, known InputPreparationFailure links and aggregate children are examined after marker publication is complete.
    /// </remarks>
    internal static IAsyncDisposable? GetRetirement(Exception error)
        => AssetInputRetirement.GetRetirement(error, RetirementDataKey, RetirementOwnerStages, PreparationKeys);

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
    /// A marked process failure retains its borrowed range or snapshot, observer and source cursor behind the
    /// upstream process owner. Failed prepared storage also gates every owned input without retrying it here.
    /// Obtain the completed failure's retirement owner before releasing the source lease.
    /// </remarks>
    internal static TResult Execute<TResult>(AssetSource source, Func<Stream, TResult> operation,
        CancellationToken cancellationToken = default)
    {
        return ExecuteCore(source, operation, requireSeekable: true, maximumInputBytes: long.MaxValue, cancellationToken);
    }

    /// <summary>Runs the existing owned seekable operation with a caller-specific remaining-input bound.</summary>
    /// <typeparam name="TResult">The unchanged operation result.</typeparam>
    /// <param name="source">The borrowed asset; only its newly opened cursor is owned here.</param>
    /// <param name="operation">The operation borrowing the admitted zero-based seekable input.</param>
    /// <param name="maximumInputBytes">The nonnegative maximum remaining encoded extent, independent of decoded output limits.</param>
    /// <param name="cancellationToken">Cancels admission, capture, the operation and existing retirement.</param>
    /// <returns>The operation result after the same source-observation and ordered retirement boundary as the uncapped entry.</returns>
    /// <exception cref="ArgumentNullException">The source or operation is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The requested input limit is negative.</exception>
    /// <exception cref="IOException">A known extent exceeds the limit, source access fails or input retirement fails.</exception>
    /// <exception cref="NotSupportedException">A forward-only capture exceeds Shared's requested byte limit.</exception>
    /// <exception cref="OperationCanceledException">The original request is canceled.</exception>
    /// <remarks>Known extents reject before body reads. Unknown extents use the existing bounded snapshot, including
    /// its one-byte overflow probe. Original source exceptions and independent cleanup diagnostics remain observable.</remarks>
    internal static TResult Execute<TResult>(AssetSource source, Func<Stream, TResult> operation,
        long maximumInputBytes, CancellationToken cancellationToken = default)
    {
        return ExecuteCore(source, operation, requireSeekable: true, maximumInputBytes, cancellationToken);
    }

    /// <summary>Runs metadata or another readable operation without snapshotting a forward-only source.</summary>
    /// <typeparam name="TResult">The unchanged operation result, also retained after failed cursor retirement.</typeparam>
    /// <param name="source">The borrowed asset whose source or archive lease remains retained by the caller.</param>
    /// <param name="operation">The synchronous reader; seekable inputs are normalized to a zero-based remaining range.</param>
    /// <param name="cancellationToken">Cancels opening and the reader's bounded operations.</param>
    /// <returns>The operation result after the same owned cursor retirement as the seekable entry point.</returns>
    /// <exception cref="ArgumentNullException">The source or operation is null.</exception>
    /// <exception cref="OperationCanceledException">The request is canceled.</exception>
    /// <exception cref="IOException">Original source access or owned-cursor retirement fails.</exception>
    /// <remarks>Retains the existing source-failure identity, ordered retirement and OperationResult diagnostics.
    /// Forward-only readers must check the token at their bounded read boundaries and never query Position or Length.</remarks>
    internal static TResult ExecuteReadable<TResult>(AssetSource source, Func<Stream, TResult> operation,
        CancellationToken cancellationToken = default)
    {
        return ExecuteCore(source, operation, requireSeekable: false, maximumInputBytes: long.MaxValue, cancellationToken);
    }

    /// <summary>Uses one source owner, observer and retirement implementation for seekable and readable operations.</summary>
    /// <typeparam name="TResult">The caller's existing operation result.</typeparam>
    /// <param name="source">The borrowed original asset occurrence.</param>
    /// <param name="operation">The synchronous operation borrowing the prepared readable cursor.</param>
    /// <param name="requireSeekable">Whether a forward-only input requires the existing Shared seekable snapshot.</param>
    /// <param name="maximumInputBytes">The caller's limit checked before borrowing or snapshotting the remaining input.</param>
    /// <param name="cancellationToken">The original opening, reading and retirement request token.</param>
    /// <returns>The existing result after retirement, or the original failure with retained prerequisites.</returns>
    /// <exception cref="ArgumentNullException">The source or operation is null.</exception>
    /// <exception cref="OperationCanceledException">The request is canceled.</exception>
    /// <exception cref="IOException">Source access, required preparation or owned-input retirement fails.</exception>
    /// <exception cref="NotSupportedException">A forward-only capture exceeds the requested snapshot limit.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The input limit is negative.</exception>
    private static TResult ExecuteCore<TResult>(AssetSource source, Func<Stream, TResult> operation,
        bool requireSeekable, long maximumInputBytes, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentOutOfRangeException.ThrowIfNegative(maximumInputBytes);
        cancellationToken.ThrowIfCancellationRequested();
        var input = source.OpenRead(cancellationToken);
#pragma warning disable CA2000 // RetireComponent disposes this observer, or the deferred prerequisite owner retains it until upstream retirement.
        var observed = new AudioSourceReadStream(input, allowSeek: true);
#pragma warning restore CA2000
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

                if (length - position > maximumInputBytes)
                {
                    throw new IOException($"The audio source exceeds its {maximumInputBytes}-byte input limit.");
                }

#pragma warning disable CA2000 // RetireComponent disposes this range, or the deferred prerequisite owner retains it until upstream retirement.
                range = new BorrowedReadOnlyRangeStream(observed, position, length - position, cancellationToken);
#pragma warning restore CA2000
                operationInput = range;
            }
            else if (requireSeekable)
            {
#pragma warning disable CA2000 // RetireComponent disposes this snapshot, or the deferred prerequisite owner retains it until upstream retirement.
                snapshot = SeekableInputSnapshot.Create(observed, maximumInputBytes, cancellationToken);
#pragma warning restore CA2000
                operationInput = snapshot.Stream;
            }
            else
            {
                operationInput = observed;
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
            var pendingPreparation = failure is null ? null : GetPreparedRetirement(failure);
            if (failure is not null && (AudioProcessRetirement.HasRetirement(failure) || pendingPreparation is not null))
            {
                var prerequisites = new List<IAsyncDisposable>(5);
                if (pendingPreparation is not null && AudioProcessRetirement.HasRetirement(failure))
                {
                    prerequisites.Add(pendingPreparation);
                }
                if (range is not null)
                {
                    prerequisites.Add(new ExploreArchiveOwner(range));
                }
                if (snapshot is not null)
                {
                    prerequisites.Add(new ExploreArchiveOwner(snapshot));
                }
                prerequisites.Add(new ExploreArchiveOwner(observed));
                prerequisites.Add(new ExploreArchiveOwner(input));
#pragma warning disable CA2000 // Transferred to the process marker or prepared-storage marker below; inputs must survive upstream retirement.
                var inputs = new MediaInputOwner([.. prerequisites]);
#pragma warning restore CA2000
                if (!AudioProcessRetirement.RetainPrerequisite(failure, inputs))
                {
                    RetainPreparedPrerequisite(failure, inputs);
                }
            }
            else
            {
                failure = RetireComponent(range, failure, "AudioSourceInput.InputRetirement");
                failure = RetireComponent(snapshot, failure, "AudioSourceInput.SnapshotRetirement");
                failure = RetireComponent(observed, failure, "AudioSourceInput.InputRetirement");
                failure = RetireComponent(input, failure, "AudioSourceInput.InputRetirement");
            }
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
    /// remains available under Data["AudioSourceInput.InputRetirement"]; snapshot cleanup retains the primary.
    /// Declared failed prepared storage defers original-input and completed-snapshot retirement without another attempt.</remarks>
    internal static SeekableInputSnapshot PrepareSnapshot(AssetSource source,
        CancellationToken cancellationToken = default) =>
        PrepareSnapshot(source, long.MaxValue, cancellationToken);

    /// <summary>Captures a complete encoded input under the caller's existing byte limit.</summary>
    /// <param name="source">The borrowed asset whose lease remains owned by the caller.</param>
    /// <param name="maximumInputBytes">The nonnegative maximum captured extent; overflow probes at most one additional byte.</param>
    /// <param name="cancellationToken">Cancels opening and every bounded capture boundary.</param>
    /// <returns>One owning, completed snapshot positioned at zero after original-cursor retirement.</returns>
    /// <exception cref="ArgumentNullException">The source is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The input limit is negative.</exception>
    /// <exception cref="NotSupportedException">The complete input exceeds the requested byte limit.</exception>
    /// <exception cref="OperationCanceledException">Input preparation is canceled.</exception>
    /// <exception cref="IOException">Original input, temporary storage or cursor retirement fails.</exception>
    /// <remarks>Preserves the uncapped overload's original failure identity, close priority and retryable retirement markers.</remarks>
    internal static SeekableInputSnapshot PrepareSnapshot(AssetSource source, long maximumInputBytes,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentOutOfRangeException.ThrowIfNegative(maximumInputBytes);
        cancellationToken.ThrowIfCancellationRequested();
        var input = source.OpenRead(cancellationToken);
        SeekableInputSnapshot? snapshot = null;
        Exception? failure = null;
        try
        {
            snapshot = SeekableInputSnapshot.Create(input, maximumInputBytes, cancellationToken);
        }
        catch (Exception preparationFailure)
        {
            failure = preparationFailure;
        }

#pragma warning disable CA2000 // The adapter is retained behind prepared storage, or input is disposed directly below; it owns no separate resource.
        if (failure is null || !RetainPreparedPrerequisite(failure, new ExploreArchiveOwner(input)))
#pragma warning restore CA2000
        {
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
    /// <remarks>A marked process retains this snapshot behind its upstream owner without attempting disposal.
    /// Failed prepared storage also gates this exact snapshot without another cleanup attempt.
    /// Otherwise a failed snapshot remains available under Data["AudioSourceInput.SnapshotRetirement"].
    /// Successful outputs and operation counts are not interpreted or changed.</remarks>
    internal static void RetireSnapshot(SeekableInputSnapshot snapshot, Exception? failure,
        object? result = null)
    {
        if (failure is not null && AudioProcessRetirement.HasRetirement(failure))
        {
            var pendingPreparation = GetPreparedRetirement(failure);
#pragma warning disable CA2000 // Transferred to the established process owner below, directly or through the combined prerequisite owner.
            IAsyncDisposable retiredSnapshot = new ExploreArchiveOwner(snapshot);
#pragma warning restore CA2000
#pragma warning disable CA2000 // The combined owner is retained in the process exception marker, preserving preparation-before-snapshot retirement.
            AudioProcessRetirement.RetainPrerequisite(failure, pendingPreparation is null
                ? retiredSnapshot : new MediaInputOwner(pendingPreparation, retiredSnapshot));
#pragma warning restore CA2000
            return;
        }
#pragma warning disable CA2000 // The adapter is retained behind prepared storage, or snapshot is disposed directly below; no separate resource is owned.
        if (failure is not null && RetainPreparedPrerequisite(failure, new ExploreArchiveOwner(snapshot)))
#pragma warning restore CA2000
        {
            return;
        }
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

    /// <summary>Restores the first observed source exception while retaining independent range-restoration failures.</summary>
    /// <param name="observed">The nonowning observer retaining original source error identity.</param>
    /// <param name="operationFailure">The exception thrown by preparation or the existing audio operation.</param>
    /// <returns>The observed original exception with distinct diagnostics and upstream ownership, or the unchanged operation exception.</returns>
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

        if (operationFailure is AggregateException
            || operationFailure.Data["AudioSourceInput.InputPreparationFailure"] is Exception)
        {
            // Join only completed upstream process markers; repeated source children are reference-deduplicated.
            var processGraph = new AggregateException(sourceFailure, operationFailure);
            var processes = AssetInputRetirement.GetRetirement(processGraph,
                "AudioSourceInput.OperationProcessRetirement", ProcessOwnerStages, PreparationKeys);
            if (processes is not null)
            {
                sourceFailure.Data[StreamingMediaProcess.RetirementDataKey] = processes;
            }
        }
        else if (operationFailure.Data[StreamingMediaProcess.RetirementDataKey] is IAsyncDisposable upstream)
        {
            if (!AudioProcessRetirement.HasRetirement(sourceFailure))
            {
                sourceFailure.Data[StreamingMediaProcess.RetirementDataKey] = upstream;
            }
            else if (!ReferenceEquals(sourceFailure.Data[StreamingMediaProcess.RetirementDataKey], upstream))
            {
                AudioProcessRetirement.RetainPrerequisite(sourceFailure, upstream);
            }
        }

        var preparation = GetPreparedRetirement(operationFailure);
        if (preparation is not null)
        {
            var previousPreparation = AssetInputRetirement.GetRetirement(sourceFailure,
                "AudioSourceInput.SourcePreparedRetirement", PreparedOwnerStages, PreparationKeys);
            sourceFailure.Data[PreparedMediaFile.RetirementDataKey] = previousPreparation is null
                || ReferenceEquals(previousPreparation, preparation) ? preparation
                : new MediaInputOwner(previousPreparation, preparation);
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

    /// <summary>Projects only completed prepared-storage markers, including declared preparation links and aggregates.</summary>
    /// <param name="failure">The completed producer failure; input/snapshot markers may still be published later.</param>
    /// <returns>The cached preparation subset, never the still-growing outer input graph.</returns>
    internal static IAsyncDisposable? GetPreparedRetirement(Exception failure) =>
        AssetInputRetirement.GetRetirement(failure, "AudioSourceInput.PreparedRetirement",
            PreparedOwnerStages, PreparationKeys);

    /// <summary>Defers one owned input behind already-failed prepared storage without starting another cleanup attempt.</summary>
    /// <param name="failure">The original error carrying completed prepared-storage markers.</param>
    /// <param name="prerequisite">The existing cursor or snapshot owner, already ordered internally.</param>
    /// <returns>Whether prepared storage requires this prerequisite to remain retained.</returns>
    private static bool RetainPreparedPrerequisite(Exception failure, IAsyncDisposable prerequisite)
    {
        if (GetPreparedRetirement(failure) is null)
        {
            return false;
        }

        var previous = failure.Data[DeferredInputRetirementDataKey] as IAsyncDisposable;
        failure.Data[DeferredInputRetirementDataKey] = previous is null ? prerequisite
            : new MediaInputOwner(previous, prerequisite);
        return true;
    }

    /// <summary>Attempts one owned-component retirement without replacing an existing failure or retrying disposal.</summary>
    /// <param name="component">The owned range, snapshot or original cursor, if preparation created it.</param>
    /// <param name="failure">The primary source, operation or earlier cleanup exception.</param>
    /// <param name="retirementKey">The existing marker for the exact failed cursor or snapshot.</param>
    /// <returns>The existing exception with secondary cleanup attached, or a first retirement exception.</returns>
    /// <remarks>Only failed components remain owned. Marker publication finishes before callers project a cached
    /// retirement owner; a completed result and earlier marked prerequisites are preserved.</remarks>
    private static Exception? RetireComponent(IDisposable? component, Exception? failure, string retirementKey)
    {
        try
        {
            component?.Dispose();
        }
        catch (Exception cleanupFailure)
        {
            failure ??= cleanupFailure;
            if (!ReferenceEquals(failure, cleanupFailure))
            {
                const string cleanupKey = "AudioSourceInput.InputCleanupFailure";
                failure.Data[cleanupKey] = failure.Data[cleanupKey] is Exception previous
                    ? new AggregateException(previous, cleanupFailure)
                    : cleanupFailure;
            }
            if (component is not null)
            {
                RetainFailedComponent(failure, retirementKey, component);
            }
        }

        return failure;
    }

    /// <summary>Appends an exact failed component without discarding previously retained owners or their order.</summary>
    /// <param name="failure">The unchanged primary exception receiving completed retirement markers.</param>
    /// <param name="key">The existing input or snapshot retirement marker.</param>
    /// <param name="component">The original component whose disposal failed and must be explicitly retried.</param>
    /// <remarks>Single synchronous owners retain their original representation. Lists are copied before appending;
    /// dual-interface components remain raw so projection deduplicates their references and keeps synchronous
    /// disposal preference. Only synchronous-only components need the existing asynchronous adapter.</remarks>
    private static void RetainFailedComponent(Exception failure, string key, IDisposable component)
    {
        var previous = failure.Data[key];
        if (previous is IDisposable synchronous)
        {
            if (!ReferenceEquals(synchronous, component))
            {
                failure.Data[key] = new IDisposable[] { synchronous, component };
            }
        }
        else if (previous is IReadOnlyList<IDisposable> synchronousList)
        {
            if (!synchronousList.Any(owner => ReferenceEquals(owner, component)))
            {
                failure.Data[key] = (IDisposable[])[.. synchronousList, component];
            }
        }
        else if (previous is IAsyncDisposable asynchronous)
        {
            IAsyncDisposable retained = component as IAsyncDisposable ?? new ExploreArchiveOwner(component);
            failure.Data[key] = new IAsyncDisposable[] { asynchronous, retained };
        }
        else if (previous is IReadOnlyList<IAsyncDisposable> asynchronousList)
        {
            if (!asynchronousList.Any(owner => ReferenceEquals(owner, component)))
            {
#pragma warning disable CA2000 // The adapter is stored in the exception owner array below and retired through the cached GetRetirement projection.
                IAsyncDisposable retained = component as IAsyncDisposable ?? new ExploreArchiveOwner(component);
#pragma warning restore CA2000
                failure.Data[key] = (IAsyncDisposable[])[.. asynchronousList, retained];
            }
        }
        else
        {
            if (previous is not null)
            {
                failure.Data[key + ".PreviousValue"] = previous;
            }
            failure.Data[key] = component;
        }
    }
}
