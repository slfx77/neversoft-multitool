using System.Reflection;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Core.Operations;
using Slfx77.Multitool.Core.Workflows;
using Slfx77.Multitool.WinUI.Operations;

namespace NeversoftMultitool.Validation.VideoBrowserRetirement;

/// <summary>Exercises actual audio-controller retirement without substituting its presenter or Shared ownership logic.</summary>
internal sealed partial class VideoBrowserRetirementProbe
{
    /// <summary>Reaches the internal audio input type through the already configured production presenter.</summary>
    /// <returns>Completion after failure, retained-source retry and reentrant task-identity observations.</returns>
    private Task CheckAudioConversionRetirementAsync()
    {
        var controller = GetField<IAsyncDisposable>(_audioTab!, "_conversionController");
        var presenter = GetField<object>(controller, "_presenter");
        var check = typeof(VideoBrowserRetirementProbe).GetMethod(nameof(CheckAudioConversionRetirementCoreAsync),
            BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new MissingMethodException(nameof(CheckAudioConversionRetirementCoreAsync));
        return (Task)check.MakeGenericMethod(presenter.GetType().GenericTypeArguments)
            .Invoke(this, [controller, presenter])!;
    }

    /// <summary>Holds a real predecessor's cleanup so a second actual presenter job can fail cancellation dispatch.</summary>
    /// <typeparam name="TInput">The production audio presenter's unchanged input type.</typeparam>
    /// <typeparam name="TResult">The production audio presenter's unchanged result type.</typeparam>
    /// <param name="controller">The actual audio-tab conversion controller.</param>
    /// <param name="presenter">Its already initialized native typed presenter.</param>
    /// <returns>Completion after all managed callbacks and source-last ownership have retired.</returns>
    private async Task CheckAudioConversionRetirementCoreAsync<TInput, TResult>(IAsyncDisposable controller,
        ExportJobPresenter<TInput, TResult> presenter)
    {
        var sourceDirectory = Path.Combine(_fixtureDirectory, "audio-source");
        var input = Path.Combine(sourceDirectory, "held.input");
        await File.WriteAllBytesAsync(input, new byte[] { 0x56, 0x49, 0x44, 0x31 });
        var source = new FolderAssetSource(sourceDirectory);
        var reference = new AssetReference(source.Id, "held.input");
        var workflow = GetField<RetainedWorkflowOperation>(controller, "_workflow");
        var predecessorGate = new AudioConversionReleaseGate();
        var reentrantCancellation = new TaskCompletionSource<Task>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reentrantCleanup = new TaskCompletionSource<Task>(TaskCreationOptions.RunContinuationsAsynchronously);
        var sourceGate = new AudioConversionReleaseGate(
            () => reentrantCleanup.TrySetResult(controller.DisposeAsync().AsTask()));
        var firstOwner = new ProbeOwner(failOnce: true);
        var secondOwner = new ProbeOwner(failOnce: true);
        var inputOwner = new MediaInputOwner(firstOwner, secondOwner, sourceGate, source);
        var transferred = false;
        CancellationTokenRegistration cancellationRegistration = default;
        try
        {
            var request = new SequentialOperationRequest<TInput, TResult>(Array.Empty<TInput>());
            // No format handler runs. Both jobs still use the actual presenter, scheduler and cancellation state.
            var predecessor = presenter.RunAsync(request, inputOwner: predecessorGate);
            await predecessorGate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var execution = presenter.RunAsync(request);
            var job = GetField<object>(GetField<object>(presenter, "_job"), "_current");
            var token = (CancellationToken)(job.GetType().GetProperty("Token",
                BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(job)
                ?? throw new MissingMemberException(job.GetType().FullName, "Token"));
            var cancellationFailure = new IOException("Controlled audio presenter cancellation callback failure.");
            cancellationRegistration = token.Register(() =>
            {
                // This is a managed callback, never an exception crossing a native dependency-property callback.
                reentrantCancellation.TrySetResult(controller.DisposeAsync().AsTask());
                throw cancellationFailure;
            });
            var action = workflow.RunTrackedAsync(() =>
            {
                transferred = true;
                return MediaInputLease.Own(inputOwner);
            }, async () =>
            {
                var result = await execution;
                if (result.Operation.CancellationFailure is { } failure)
                {
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failure);
                }
            });

            var first = controller.DisposeAsync().AsTask();
            var concurrent = controller.DisposeAsync().AsTask();
            var callbackAttempt = await reentrantCancellation.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Check("audio-conversion-concurrent-and-cancel-reentry-share-retirement",
                ReferenceEquals(first, concurrent) && ReferenceEquals(first, callbackAttempt));
            Check("audio-conversion-shutdown-waits-for-actual-presenter-predecessor",
                !first.IsCompleted && !action.IsCompleted && firstOwner.Attempts == 0
                && await CanOpenAsync(source, reference));

            predecessorGate.Release.TrySetResult();
            await predecessor.WaitAsync(TimeSpan.FromSeconds(10));
            await ExpectFailureAsync(action, cancellationFailure);
            await ExpectFailureAsync(first, cancellationFailure);
            await ExpectFailureAsync(first, secondOwner.Failure);
            var historicalPresenterFailure = presenter.DisposeAsync().AsTask();
            await ExpectFailureAsync(historicalPresenterFailure, cancellationFailure);
            Check("audio-conversion-first-failure-keeps-original-source-and-unfinished-owner",
                firstOwner.Attempts == 2 && firstOwner.Successes == 1
                && secondOwner.Attempts == 1 && secondOwner.Successes == 0
                && sourceGate.Attempts == 0 && await CanOpenAsync(source, reference));

            var retry = controller.DisposeAsync().AsTask();
            var concurrentRetry = controller.DisposeAsync().AsTask();
            await sourceGate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var cleanupAttempt = await reentrantCleanup.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Check("audio-conversion-explicit-retry-joins-reentrant-source-cleanup",
                !ReferenceEquals(first, retry) && ReferenceEquals(retry, concurrentRetry)
                && ReferenceEquals(retry, cleanupAttempt) && !retry.IsCompleted
                && await CanOpenAsync(source, reference));
            sourceGate.Release.TrySetResult();
            await retry.WaitAsync(TimeSpan.FromSeconds(10));
            Check("audio-conversion-retry-succeeds-without-replaying-historical-presenter-fault",
                historicalPresenterFailure.IsFaulted && first.IsFaulted && retry.IsCompletedSuccessfully
                && !await CanOpenAsync(source, reference));
            Check("audio-conversion-successful-retirement-is-stable-and-owners-release-once",
                ReferenceEquals(retry, controller.DisposeAsync().AsTask())
                && firstOwner.Attempts == 2 && firstOwner.Successes == 1
                && secondOwner.Attempts == 2 && secondOwner.Successes == 1
                && predecessorGate.Attempts == 1 && sourceGate.Attempts == 1);
            File.Delete(input);
        }
        finally
        {
            // The existing audio finalizer owns controller retries if any scenario fails. Always unblock its work.
            predecessorGate.Release.TrySetResult();
            sourceGate.Release.TrySetResult();
            await cancellationRegistration.DisposeAsync();
            if (!transferred)
            {
                await source.DisposeAsync();
            }
        }
    }

    /// <summary>Holds only a controlled resource release; actual Shared owners retain all ordering and retry policy.</summary>
    private sealed class AudioConversionReleaseGate(Action? entered = null) : IAsyncDisposable
    {
        private int _attempts;
        /// <summary>Signals that the real owner has reached this prerequisite.</summary>
        internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        /// <summary>Allows the retained prerequisite to finish without blocking a native thread.</summary>
        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        /// <summary>Counts actual release attempts, including accidental repeated successful release.</summary>
        internal int Attempts => Volatile.Read(ref _attempts);

        /// <summary>Records actual release admission and returns its asynchronously controlled completion.</summary>
        /// <returns>The prerequisite's release task.</returns>
        public ValueTask DisposeAsync()
        {
            Interlocked.Increment(ref _attempts);
            Entered.TrySetResult();
            entered?.Invoke();
            return new ValueTask(Release.Task);
        }
    }
}
