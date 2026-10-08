using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Core.Formats.Animation;

/// <summary>Retains deferred animation inputs and exposes completion of caller-side cleanup to pane shutdown.</summary>
internal sealed class AnimationSourceLeaseSet : IAsyncDisposable
{
    private readonly Lock _gate = new();
    private readonly MediaInputOwner _owner;
    private readonly Action<MediaInputOwner, Exception?> _onReleased;
    private readonly TaskCompletionSource _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Task? _retirement;

    /// <summary>Transfers ordered leases to Shared and retains the callback that records failed cleanup owners.</summary>
    /// <param name="owners">Prerequisites released in the supplied order.</param>
    /// <param name="onReleased">Called once per attempt before completion; receives a failure or null on success.</param>
    public AnimationSourceLeaseSet(IAsyncDisposable[] owners, Action<MediaInputOwner, Exception?> onReleased)
    {
        ArgumentNullException.ThrowIfNull(onReleased);
        _owner = new MediaInputOwner(owners);
        _onReleased = onReleased;
    }

    /// <summary>Completes after the first release attempt has recorded any retained failure.</summary>
    public Task Completion => _completion.Task;

    /// <summary>Shares active cleanup and permits retry without repeating successfully released prerequisites.</summary>
    /// <returns>The current release attempt, including cleanup failures.</returns>
    public ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            if (_retirement is null || _retirement.IsFaulted || _retirement.IsCanceled)
            {
                _retirement = ReleaseAsync();
            }
            return new ValueTask(_retirement);
        }
    }

    /// <summary>Publishes retirement before callbacks and signals drainage even when cleanup fails.</summary>
    /// <returns>Completion after Shared retirement and the caller's retention callback.</returns>
    private async Task ReleaseAsync()
    {
        await Task.Yield();
        Exception? failure = null;
        try { await _owner.DisposeAsync(); }
        catch (Exception error) { failure = error; }
        try { _onReleased(_owner, failure); }
        catch (Exception error) { failure = failure is null ? error : new AggregateException(failure, error); }
        finally { _completion.TrySetResult(); }
        if (failure is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }
}
