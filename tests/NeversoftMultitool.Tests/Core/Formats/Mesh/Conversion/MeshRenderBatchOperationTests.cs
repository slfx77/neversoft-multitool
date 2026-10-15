using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using Slfx77.Multitool.Core.Operations;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Checks render receipts at actual Shared sequencing boundaries without running a rasterizer or copying source payloads.</summary>
public sealed class MeshRenderBatchOperationTests : IDisposable
{
    private static readonly int[] OneInput = [0];
    private static readonly int[] TwoInputs = [0, 1];
    private static readonly int[] ThreeInputs = [0, 1, 2];
    private static readonly int[] FourInputs = [0, 1, 2, 3];
    private static readonly string[] TwoViews = ["front.png", "back.png"];
    private static readonly byte[] ExistingOutput = [9, 8, 7, 6];
    private readonly string _outputRoot;
    private readonly string _directory;

    /// <summary>Creates an isolated directory beneath TestOutput for the pre-existing destination regression.</summary>
    public MeshRenderBatchOperationTests()
    {
        DirectoryInfo? repository = new(AppContext.BaseDirectory);
        while (repository is not null && !File.Exists(Path.Combine(repository.FullName, "NeversoftMultitool.slnx")))
        {
            repository = repository.Parent;
        }
        if (repository is null)
        {
            throw new DirectoryNotFoundException("Cannot locate the NeversoftMultitool test checkout.");
        }
        _outputRoot = Path.Combine(repository.FullName, "TestOutput");
        _directory = Path.Combine(_outputRoot, "nmt-render-results-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
    }

    /// <summary>Success, partial view failure and empty skip preserve occurrence order and distinct equal-name outputs.</summary>
    /// <returns>Completion after all four original inputs and their observers drain.</returns>
    [Fact]
    public async Task MixedResultsKeepPartialViewsAndContinueInOriginalOrder()
    {
        var token = TestContext.Current.CancellationToken;
        var failure = new IOException("The second view failed.");
        List<int> calls = [];
        List<Exception> failures = [];
        List<SequentialOperationItemResult<int, MeshRenderItemResult>> observed = [];
        var adapter = new MeshRenderBatchOperation(FourInputs.Length, (index, actualToken, published) =>
        {
            Assert.Equal(token, actualToken);
            calls.Add(index);
            if (index == 1)
            {
                published("partial_front.png");
                throw failure;
            }
            if (index != 2)
            {
                published("same-name.png");
            }
        }, failures.Add);

        var results = await new SequentialOperation<int, MeshRenderItemResult>(adapter).ExecuteAsync(
            new SequentialOperationRequest<int, MeshRenderItemResult>(FourInputs, completed: observed.Add), token);

        Assert.Equal(FourInputs, calls);
        Assert.Equal(FourInputs, results.Select(item => item.Input));
        Assert.Equal(results, observed);
        Assert.Equal(4, adapter.Results.Count(item => item is not null));
        Assert.Equal(2, results.Count(item => item.Result.Succeeded));
        Assert.Equal(3, results.Sum(item => item.Result.OutputPaths.Count));
        Assert.Same(failure, Assert.Single(failures));
        Assert.Same(failure, results[1].Result.Error);
        Assert.Equal("partial_front.png", Assert.Single(results[1].Result.OutputPaths));
        Assert.Empty(results[2].Result.OutputPaths);
        Assert.Null(results[2].Result.Error);
        Assert.False(results[2].Result.Succeeded);
        Assert.Equal("same-name.png", Assert.Single(results[0].Result.OutputPaths));
        Assert.Equal("same-name.png", Assert.Single(results[3].Result.OutputPaths));
        for (var index = 0; index < results.Count; index++)
        {
            Assert.Same(results[index].Result, adapter.Results[index]!.Result);
        }
    }

    /// <summary>A zero-output renderer remains skipped even if the planned destination already exists.</summary>
    /// <returns>Completion after the original pre-existing destination is read back unchanged.</returns>
    [Fact]
    public async Task NoPublicationNeverInfersSuccessFromExistingDestination()
    {
        var token = TestContext.Current.CancellationToken;
        var destination = Path.Combine(_directory, "old.gif");
        await File.WriteAllBytesAsync(destination, ExistingOutput, token);
        var adapter = new MeshRenderBatchOperation(1, (_, _, _) =>
        {
            Assert.True(File.Exists(destination));
            // The actual zero-frame GIF renderer returns without a publication callback.
        });

        var result = Assert.Single(await new SequentialOperation<int, MeshRenderItemResult>(adapter).ExecuteAsync(
            new SequentialOperationRequest<int, MeshRenderItemResult>(OneInput), token)).Result;

        Assert.Empty(result.OutputPaths);
        Assert.Null(result.Error);
        Assert.False(result.Succeeded);
        Assert.Equal(ExistingOutput, await File.ReadAllBytesAsync(destination, token));
    }

    /// <summary>A canceled job admits no renderer, starting observer or completed occurrence.</summary>
    /// <returns>Completion after the original cancellation is observed.</returns>
    [Fact]
    public async Task PreCancellationLeavesEveryOccurrenceUnstarted()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        await cancellation.CancelAsync();
        var calls = 0;
        var starts = 0;
        var adapter = new MeshRenderBatchOperation(2, (_, _, _) => calls++);
        var request = new SequentialOperationRequest<int, MeshRenderItemResult>(TwoInputs,
            starting: (_, _) => starts++);

        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new SequentialOperation<int, MeshRenderItemResult>(adapter).ExecuteAsync(request, cancellation.Token));

        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.Equal(0, calls);
        Assert.Equal(0, starts);
        Assert.All(adapter.Results, item => Assert.Null(item));
    }

    /// <summary>Renderer cancellation preserves earlier items and only actually published views of the interrupted item.</summary>
    /// <param name="publishPartial">Whether the interrupted render confirms its first view before cancellation.</param>
    /// <returns>Completion after original cancellation propagation, with all confirmed receipts retained.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InterruptedRenderRetainsOnlyConfirmedOutputs(bool publishPartial)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var original = new OperationCanceledException("Interrupted between renderer outputs.", cancellation.Token);
        List<int> calls = [];
        List<Exception> failures = [];
        List<SequentialOperationItemResult<int, MeshRenderItemResult>> observed = [];
        var adapter = new MeshRenderBatchOperation(3, (index, token, published) =>
        {
            Assert.Equal(cancellation.Token, token);
            calls.Add(index);
            if (index == 1)
            {
                if (publishPartial)
                {
                    published("partial.png");
                }
                cancellation.Cancel();
                throw original;
            }
            published("complete.png");
        }, failures.Add);

        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new SequentialOperation<int, MeshRenderItemResult>(adapter).ExecuteAsync(
                new SequentialOperationRequest<int, MeshRenderItemResult>(ThreeInputs, completed: observed.Add),
                cancellation.Token));

        Assert.Same(original, error);
        Assert.Same(original, Assert.Single(failures));
        Assert.Equal(TwoInputs, calls);
        Assert.Equal(0, Assert.Single(observed).Input);
        Assert.Equal("complete.png", Assert.Single(adapter.Results[0]!.Result.OutputPaths));
        Assert.Null(adapter.Results[2]);
        if (publishPartial)
        {
            var partial = Assert.IsType<MeshRenderItemResult>(adapter.Results[1]?.Result);
            Assert.Same(original, partial.Error);
            Assert.False(partial.Succeeded);
            Assert.Equal("partial.png", Assert.Single(partial.OutputPaths));
        }
        else
        {
            Assert.Null(adapter.Results[1]);
        }
    }

    /// <summary>Complete view sets remain immutable when cancellation suppresses Shared's ordinary completion callback.</summary>
    /// <param name="cancelAfterWrite">Whether to cancel after confirmed writes but before the renderer returns.</param>
    /// <returns>Completion after normal sequencing or its post-return cancellation check.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReturnedViewSetSurvivesLateCancellationAndMutableWriterState(bool cancelAfterWrite)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var views = TwoViews.ToList();
        List<SequentialOperationItemResult<int, MeshRenderItemResult>> observed = [];
        var adapter = new MeshRenderBatchOperation(1, (_, _, published) =>
        {
            foreach (var view in views)
            {
                published(view);
            }
            if (cancelAfterWrite)
            {
                cancellation.Cancel();
            }
        });
        var execution = new SequentialOperation<int, MeshRenderItemResult>(adapter).ExecuteAsync(
            new SequentialOperationRequest<int, MeshRenderItemResult>(OneInput, completed: observed.Add), cancellation.Token);
        if (cancelAfterWrite)
        {
            var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => execution);
            Assert.Equal(cancellation.Token, error.CancellationToken);
            Assert.Empty(observed);
        }
        else
        {
            Assert.Single(await execution);
            Assert.Single(observed);
        }
        views[0] = "never-published.png";

        var result = Assert.Single(adapter.Results)!.Result;
        Assert.True(result.Succeeded);
        Assert.Equal(TwoViews, result.OutputPaths);
        var paths = Assert.IsAssignableFrom<IList<string>>(result.OutputPaths);
        Assert.True(paths.IsReadOnly);
        Assert.Throws<NotSupportedException>(() => paths[0] = "caller-mutation.png");
    }

    /// <summary>A failing completion observer cannot erase the confirmed item or fabricate a renderer failure.</summary>
    /// <returns>Completion after the exact observer failure escapes Shared sequencing.</returns>
    [Fact]
    public async Task CompletionObserverFailureKeepsSuccessfulReceiptAndStopsLaterInputs()
    {
        var failure = new IOException("Completion observer failed.");
        var calls = 0;
        var observations = 0;
        var adapter = new MeshRenderBatchOperation(2, (_, _, published) =>
        {
            calls++;
            published("confirmed.png");
        });
        var request = new SequentialOperationRequest<int, MeshRenderItemResult>(TwoInputs, completed: _ =>
        {
            observations++;
            throw failure;
        });

        var error = await Assert.ThrowsAsync<IOException>(() =>
            new SequentialOperation<int, MeshRenderItemResult>(adapter).ExecuteAsync(request, TestContext.Current.CancellationToken));

        Assert.Same(failure, error);
        Assert.Equal(1, calls);
        Assert.Equal(1, observations);
        Assert.True(adapter.Results[0]!.Result.Succeeded);
        Assert.Equal("confirmed.png", Assert.Single(adapter.Results[0]!.Result.OutputPaths));
        Assert.Null(adapter.Results[1]);
    }

    /// <summary>A failed retirement observer leaves the original renderer error and its partial outputs available.</summary>
    /// <returns>Completion after the exact failure-observer error propagates without a completion callback.</returns>
    [Fact]
    public async Task FailureObserverErrorCannotDiscardPartialReceipt()
    {
        var renderFailure = new IOException("Later view failed.");
        var observerFailure = new InvalidOperationException("Retirement capture failed.");
        var observations = 0;
        var adapter = new MeshRenderBatchOperation(2, (_, _, published) =>
        {
            published("first-view.png");
            throw renderFailure;
        }, error =>
        {
            Assert.Same(renderFailure, error);
            throw observerFailure;
        });

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new SequentialOperation<int, MeshRenderItemResult>(adapter).ExecuteAsync(
                new SequentialOperationRequest<int, MeshRenderItemResult>(TwoInputs, completed: _ => observations++),
                TestContext.Current.CancellationToken));

        Assert.Same(observerFailure, error);
        Assert.Equal(0, observations);
        var result = adapter.Results[0]!.Result;
        Assert.Same(renderFailure, result.Error);
        Assert.Equal("first-view.png", Assert.Single(result.OutputPaths));
        Assert.False(result.Succeeded);
        Assert.Null(adapter.Results[1]);
    }

    /// <summary>Foreign cancellation remains an ordinary per-item error and does not cancel the current batch.</summary>
    /// <returns>Completion after the later input successfully publishes its original output.</returns>
    [Fact]
    public async Task ForeignCancellationRetainsOriginalErrorAndContinues()
    {
        using var foreign = new CancellationTokenSource();
        await foreign.CancelAsync();
        var failure = new OperationCanceledException("Foreign render cancellation.", foreign.Token);
        var adapter = new MeshRenderBatchOperation(2, (index, _, published) =>
        {
            if (index == 0)
            {
                throw failure;
            }
            published("later.gif");
        });

        var results = await new SequentialOperation<int, MeshRenderItemResult>(adapter).ExecuteAsync(
            new SequentialOperationRequest<int, MeshRenderItemResult>(TwoInputs), TestContext.Current.CancellationToken);

        Assert.Equal(2, results.Count);
        Assert.Same(failure, results[0].Result.Error);
        Assert.Empty(results[0].Result.OutputPaths);
        Assert.True(results[1].Result.Succeeded);
        Assert.Equal("later.gif", Assert.Single(results[1].Result.OutputPaths));
    }

    /// <summary>An asynchronous renderer retains its occurrence until the awaited writes finish, without publishing an early result.</summary>
    /// <returns>The complete immutable receipt after the explicitly held renderer continuation drains.</returns>
    [Fact]
    public async Task AsyncRendererMustFinishBeforeResultAndCompletionPublication()
    {
        var token = TestContext.Current.CancellationToken;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        List<SequentialOperationItemResult<int, MeshRenderItemResult>> observed = [];
        var adapter = MeshRenderBatchOperation.CreateAsync(1, async (index, actualToken, published) =>
        {
            Assert.Equal(0, index);
            Assert.Equal(token, actualToken);
            published("first.png");
            started.SetResult();
            await release.Task.WaitAsync(actualToken);
            published("second.png");
        });
        var execution = new SequentialOperation<int, MeshRenderItemResult>(adapter).ExecuteAsync(
            new SequentialOperationRequest<int, MeshRenderItemResult>(OneInput, completed: observed.Add), token);

        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
            Assert.False(execution.IsCompleted);
            Assert.Null(adapter.Results[0]);
            Assert.Empty(observed);
        }
        finally
        {
            release.TrySetResult();
        }

        var result = Assert.Single(await execution).Result;
        Assert.True(result.Succeeded);
        Assert.Null(result.Error);
        Assert.Equal(2, result.OutputPaths.Count);
        Assert.Equal("first.png", result.OutputPaths[0]);
        Assert.Equal("second.png", result.OutputPaths[1]);
        Assert.Same(result, Assert.Single(observed).Result);
        Assert.Same(result, adapter.Results[0]!.Result);
    }

    /// <summary>A failure after an actual asynchronous suspension keeps prior writes and reaches the original failure observer before later inputs run.</summary>
    /// <returns>The partial first receipt and successful later receipt from unchanged Shared sequencing.</returns>
    [Fact]
    public async Task AsyncFailureRetainsPartialWritesAndContinuesWithOriginalCause()
    {
        var token = TestContext.Current.CancellationToken;
        var original = new IOException("A later asynchronous capture failed.");
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        List<Exception> failures = [];
        List<SequentialOperationItemResult<int, MeshRenderItemResult>> observed = [];
        var adapter = MeshRenderBatchOperation.CreateAsync(2, async (index, actualToken, published) =>
        {
            Assert.Equal(token, actualToken);
            if (index == 0)
            {
                published("partial.png");
                started.SetResult();
                await release.Task.WaitAsync(actualToken);
                throw original;
            }
            Assert.Same(original, Assert.Single(failures));
            published("later.png");
        }, failures.Add);
        var execution = new SequentialOperation<int, MeshRenderItemResult>(adapter).ExecuteAsync(
            new SequentialOperationRequest<int, MeshRenderItemResult>(TwoInputs, completed: observed.Add), token);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
        }
        finally
        {
            release.TrySetResult();
        }

        var results = await execution;

        Assert.Equal(2, results.Count);
        Assert.Equal(results, observed);
        Assert.Same(original, results[0].Result.Error);
        Assert.Equal("partial.png", Assert.Single(results[0].Result.OutputPaths));
        Assert.False(results[0].Result.Succeeded);
        Assert.True(results[1].Result.Succeeded);
        Assert.Equal("later.png", Assert.Single(results[1].Result.OutputPaths));
        Assert.Same(results[0].Result, adapter.Results[0]!.Result);
        Assert.Same(original, Assert.Single(failures));
    }

    /// <summary>Cancellation after an awaited confirmed write preserves its exact error and receipt before suppressing completion and later inputs.</summary>
    /// <returns>The original cancellation after the failure observer has retained the interrupted item.</returns>
    [Fact]
    public async Task AsyncCancellationRetainsConfirmedReceiptBeforeFailureObserver()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var original = new OperationCanceledException("Asynchronous capture interrupted after a write.", cancellation.Token);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        List<int> calls = [];
        List<Exception> failures = [];
        List<SequentialOperationItemResult<int, MeshRenderItemResult>> observed = [];
        MeshRenderBatchOperation adapter = null!;
        adapter = MeshRenderBatchOperation.CreateAsync(2, async (index, token, published) =>
        {
            Assert.Equal(cancellation.Token, token);
            calls.Add(index);
            published("confirmed.png");
            started.SetResult();
            await release.Task.WaitAsync(TestContext.Current.CancellationToken);
            await cancellation.CancelAsync();
            throw original;
        }, error =>
        {
            Assert.Same(original, error);
            var partial = Assert.IsType<MeshRenderItemResult>(adapter.Results[0]?.Result);
            Assert.Same(original, partial.Error);
            Assert.Equal("confirmed.png", Assert.Single(partial.OutputPaths));
            failures.Add(error);
        });
        var execution = new SequentialOperation<int, MeshRenderItemResult>(adapter).ExecuteAsync(
            new SequentialOperationRequest<int, MeshRenderItemResult>(TwoInputs, completed: observed.Add), cancellation.Token);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        }
        finally
        {
            release.TrySetResult();
        }

        var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => execution);

        Assert.Same(original, failure);
        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.Same(original, Assert.Single(failures));
        Assert.Equal(0, Assert.Single(calls));
        Assert.Empty(observed);
        Assert.Null(adapter.Results[1]);
        Assert.False(adapter.Results[0]!.Result.Succeeded);
    }

    /// <summary>A status failure retains the exact worker cause even when terminal completion succeeds.</summary>
    [Fact]
    public void StatusFailureRetainsWorkerCauseWithoutCompletionFailure()
    {
        var workerFailure = new IOException("The original worker failed.");
        var statusFailure = new InvalidOperationException("The status reporter failed.");
        var failure = Assert.IsType<AggregateException>(MeshRenderBatchOperation.GetUnhandledFailure(
            workerFailure, statusFailure, null));

        Assert.Equal(2, failure.InnerExceptions.Count);
        Assert.Same(workerFailure, failure.InnerExceptions[0]);
        Assert.Same(statusFailure, failure.InnerExceptions[1]);
        Assert.Null(MeshRenderBatchOperation.GetUnhandledFailure(workerFailure, null, null));
        Assert.Same(workerFailure, MeshRenderBatchOperation.GetUnhandledFailure(workerFailure, workerFailure, null));
        var completionFailure = new IOException("Terminal completion failed too.");
        var combined = Assert.IsType<AggregateException>(MeshRenderBatchOperation.GetUnhandledFailure(
            workerFailure, statusFailure, completionFailure));
        Assert.Equal(3, combined.InnerExceptions.Count);
        Assert.Same(workerFailure, combined.InnerExceptions[0]);
        Assert.Same(statusFailure, combined.InnerExceptions[1]);
        Assert.Same(completionFailure, combined.InnerExceptions[2]);
    }

    /// <summary>Removes only this test instance's verified synthetic-output directory.</summary>
    public void Dispose() => TestDirectoryCleanup.Delete(_directory, _outputRoot, "nmt-render-results-");
}
