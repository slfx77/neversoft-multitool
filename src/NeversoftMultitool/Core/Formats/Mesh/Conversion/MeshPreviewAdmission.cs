namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Keeps a published preview choice separate from its latest preparation attempt.</summary>
/// <typeparam name="T">A reference-identified application choice, borrowed without taking source ownership.</typeparam>
/// <remarks>Use on the owning presentation context. The caller supplies preparation and the existing input retirement owner.
/// A failed attempt may retain the accepted choice only before the existing viewer handoff has withdrawn it.</remarks>
internal sealed class MeshPreviewAdmission<T> where T : class
{
    private Attempt? _latest;

    /// <summary>Gets the choice whose viewer publication succeeded, independently of any pending choice.</summary>
    internal T? Accepted { get; private set; }

    /// <summary>Captures a new attempt without changing the previously published choice.</summary>
    /// <param name="choice">The exact selected row; equal values do not merge attempts.</param>
    /// <returns>A unique authority checked after asynchronous preparation and source cleanup.</returns>
    /// <exception cref="ArgumentNullException">The choice is null.</exception>
    internal Attempt Begin(T choice)
    {
        ArgumentNullException.ThrowIfNull(choice);
        return _latest = new Attempt(choice);
    }

    /// <summary>Checks that no newer choice or source reset has superseded an attempt.</summary>
    /// <param name="attempt">The original attempt, including one whose publication already completed.</param>
    /// <returns>Whether it still owns the latest choice.</returns>
    internal bool IsCurrent(Attempt attempt) => ReferenceEquals(_latest, attempt);

    /// <summary>Withdraws choice authority when the existing handoff starts or its current publication subsequently fails.</summary>
    /// <param name="attempt">The exact latest candidate or publication.</param>
    /// <returns>False for a stale attempt, which cannot withdraw another choice.</returns>
    internal bool TryBeginHandoff(Attempt attempt)
    {
        if (!IsCurrent(attempt))
        {
            return false;
        }
        Accepted = null;
        return true;
    }

    /// <summary>Prepares one candidate and retires its input before returning any handoff authority.</summary>
    /// <typeparam name="TPrepared">Managed prepared content, independent of the retired input.</typeparam>
    /// <param name="attempt">The exact pending choice.</param>
    /// <param name="inputOwner">Ownership transfers on entry; its existing source controller retains failed retirement.</param>
    /// <param name="prepare">The existing bounded preparation operation.</param>
    /// <param name="sourceIsCurrent">Checks original character, source and options after every await.</param>
    /// <param name="cancellationToken">Cancels admission and preparation without interrupting input retirement.</param>
    /// <returns>Prepared content only after successful cleanup and current-source checks; null after supersession.</returns>
    /// <exception cref="Exception">Preparation and cleanup failures propagate, aggregated if both fail.</exception>
    internal async Task<TPrepared?> PrepareAsync<TPrepared>(Attempt attempt, IAsyncDisposable inputOwner,
        Func<CancellationToken, Task<TPrepared?>> prepare, Func<bool> sourceIsCurrent,
        CancellationToken cancellationToken) where TPrepared : class
    {
        ArgumentNullException.ThrowIfNull(inputOwner);
        TPrepared? prepared = null;
        Exception? failure = null;
        try
        {
            ArgumentNullException.ThrowIfNull(attempt);
            ArgumentNullException.ThrowIfNull(prepare);
            ArgumentNullException.ThrowIfNull(sourceIsCurrent);
            cancellationToken.ThrowIfCancellationRequested();
            if (IsPending(attempt) && sourceIsCurrent())
            {
                prepared = await prepare(cancellationToken).ConfigureAwait(true);
            }
        }
        catch (Exception error) { failure = error; }
        try { await inputOwner.DisposeAsync().ConfigureAwait(true); }
        catch (Exception cleanup) { failure = failure is null ? cleanup : new AggregateException(failure, cleanup); }
        if (failure is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        }
        cancellationToken.ThrowIfCancellationRequested();
        return IsPending(attempt) && sourceIsCurrent() ? prepared : null;
    }

    /// <summary>Publishes a choice only after the caller confirms successful viewer publication.</summary>
    /// <param name="attempt">The exact still-pending attempt.</param>
    /// <returns>False after supersession, reset or an earlier terminal outcome.</returns>
    internal bool TryAccept(Attempt attempt)
    {
        if (!IsPending(attempt))
        {
            return false;
        }
        attempt.Completed = true;
        Accepted = attempt.Choice;
        return true;
    }

    /// <summary>Discards only the current candidate, retaining the prior choice when its viewer remains authoritative.</summary>
    /// <param name="attempt">The exact failed or canceled attempt.</param>
    /// <param name="retainAccepted">True only when no handoff or source change withdrew the accepted viewer.</param>
    /// <returns>False for a stale or already completed attempt; it cannot clear a newer publication.</returns>
    internal bool TryReject(Attempt attempt, bool retainAccepted)
    {
        if (!IsPending(attempt))
        {
            return false;
        }
        attempt.Completed = true;
        if (!retainAccepted)
        {
            Accepted = null;
        }
        return true;
    }

    /// <summary>Revokes pending and accepted choices when the owning source or character is reset.</summary>
    internal void Clear()
    {
        _latest = null;
        Accepted = null;
    }

    /// <summary>Checks latest identity and the single terminal-publication rule.</summary>
    /// <param name="attempt">The exact original attempt.</param>
    /// <returns>Whether it can still publish a new choice.</returns>
    private bool IsPending(Attempt attempt) => IsCurrent(attempt) && !attempt.Completed;

    /// <summary>One immutable choice identity with presentation-context-only completion state.</summary>
    internal sealed class Attempt(T choice)
    {
        /// <summary>Gets the borrowed exact selected row.</summary>
        internal T Choice { get; } = choice;

        /// <summary>Gets or sets whether the owning admission recorded a terminal outcome.</summary>
        internal bool Completed { get; set; }
    }
}

/// <summary>Withdraws failed current publication before a worker can suppress its cancellation exception.</summary>
internal static class MeshPreviewPublication
{
    /// <summary>Observes the entire publication operation, including its final UI cleanup.</summary>
    /// <typeparam name="TResult">The existing viewer operation's result.</typeparam>
    /// <param name="publish">The complete handoff operation, invoked only after earlier authority was withdrawn.</param>
    /// <param name="isCurrent">Checks the exact viewer request before revoking publication.</param>
    /// <param name="revoke">Withdraws that request's published flag and accepted choice.</param>
    /// <returns>The successful operation's result, without promoting any additional authority.</returns>
    /// <exception cref="Exception">The original publication failure, aggregated with revocation failure when necessary.</exception>
    internal static async Task<TResult> CompleteAsync<TResult>(Func<Task<TResult>> publish,
        Func<bool> isCurrent, Action revoke)
    {
        ArgumentNullException.ThrowIfNull(publish);
        ArgumentNullException.ThrowIfNull(isCurrent);
        ArgumentNullException.ThrowIfNull(revoke);
        try
        {
            return await publish().ConfigureAwait(true);
        }
        catch (Exception publicationFailure)
        {
            if (isCurrent())
            {
                try { revoke(); }
                catch (Exception revocationFailure)
                {
                    throw new AggregateException(publicationFailure, revocationFailure);
                }
            }
            throw;
        }
    }
}
