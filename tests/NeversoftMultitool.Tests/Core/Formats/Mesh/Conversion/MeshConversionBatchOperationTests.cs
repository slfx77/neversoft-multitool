using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using Slfx77.Multitool.Core.Operations;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Verifies mesh result retention across Shared sequencing, cancellation and observer boundaries.</summary>
public sealed class MeshConversionBatchOperationTests
{
    private static readonly int[] FirstIndex = [0];
    private static readonly int[] TwoIndices = [0, 1];
    private static readonly int[] ThreeIndices = [0, 1, 2];

    private static readonly string[] OrderedTrace =
    [
        "start-0", "convert-0", "complete-0",
        "start-1", "convert-1", "complete-1",
        "start-2", "convert-2", "complete-2"
    ];

    /// <summary>Equal output names retain distinct ordered occurrences, and a converter failure permits later work.</summary>
    [Fact]
    public async Task MixedResultsPreserveOrderAndDistinctOccurrencesWithEqualOutputNames()
    {
        var token = TestContext.Current.CancellationToken;
        var failure = new IOException("Synthetic conversion failure.");
        var trace = new List<string>();
        var observed = new List<SequentialOperationItemResult<int, MeshConversionItemResult>>();
        var adapter = new MeshConversionBatchOperation(ThreeIndices.Length, (index, actualToken) =>
        {
            Assert.Equal(token, actualToken);
            trace.Add($"convert-{index}");
            if (index == 1)
            {
                throw failure;
            }

            return Export((index + 1) * 10);
        });
        var request = new SequentialOperationRequest<int, MeshConversionItemResult>(ThreeIndices,
            (index, input) =>
            {
                Assert.Equal(index, input);
                trace.Add($"start-{index}");
            },
            completed =>
            {
                observed.Add(completed);
                trace.Add($"complete-{completed.Index}");
            });

        var results = await new SequentialOperation<int, MeshConversionItemResult>(adapter)
            .ExecuteAsync(request, cancellationToken: token);

        Assert.Equal(OrderedTrace, trace);
        Assert.Equal(ThreeIndices, results.Select(item => item.Index));
        Assert.Equal(ThreeIndices, results.Select(item => item.Input));
        Assert.Equal(results, observed);
        AssertRetainedResult(adapter, 0, 10);
        AssertRetainedResult(adapter, 1, 0, failure);
        AssertRetainedResult(adapter, 2, 30);
        for (var index = 0; index < results.Count; index++)
        {
            Assert.Same(results[index].Result, adapter.Results[index]!.Result);
        }
    }

    /// <summary>A converter that produces no output becomes a failed item with no successful triangle accounting.</summary>
    [Fact]
    public async Task EmptyOutputBecomesItemFailureAndLaterConversionContinues()
    {
        var calls = new List<int>();
        var adapter = new MeshConversionBatchOperation(TwoIndices.Length, (index, _) =>
        {
            calls.Add(index);
            return index == 0 ? new MeshExportResult { OutputPaths = [], Triangles = 99 } : Export(14);
        });
        var request = new SequentialOperationRequest<int, MeshConversionItemResult>(TwoIndices);

        var results = await new SequentialOperation<int, MeshConversionItemResult>(adapter)
            .ExecuteAsync(request, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(TwoIndices, calls);
        Assert.Equal(2, results.Count);
        var failure = Assert.IsType<InvalidOperationException>(results[0].Result.Error);
        AssertRetainedResult(adapter, 0, 0, failure);
        AssertRetainedResult(adapter, 1, 14);
        Assert.Same(results[1].Result, adapter.Results[1]!.Result);
    }

    /// <summary>Cancellation from another token remains the exact per-item error while the active job continues.</summary>
    [Fact]
    public async Task ForeignCancellationBecomesOriginalItemFailure()
    {
        var token = TestContext.Current.CancellationToken;
        using var foreignCancellation = new CancellationTokenSource();
        await foreignCancellation.CancelAsync();
        var failure = new OperationCanceledException("Synthetic foreign cancellation.", foreignCancellation.Token);
        var calls = new List<int>();
        var adapter = new MeshConversionBatchOperation(TwoIndices.Length, (index, actualToken) =>
        {
            Assert.Equal(token, actualToken);
            calls.Add(index);
            if (index == 0)
            {
                throw failure;
            }

            return Export(23);
        });
        var request = new SequentialOperationRequest<int, MeshConversionItemResult>(TwoIndices);

        var results = await new SequentialOperation<int, MeshConversionItemResult>(adapter)
            .ExecuteAsync(request, cancellationToken: token);

        Assert.Equal(TwoIndices, calls);
        Assert.Equal(2, results.Count);
        Assert.Same(failure, results[0].Result.Error);
        AssertRetainedResult(adapter, 0, 0, failure);
        AssertRetainedResult(adapter, 1, 23);
    }

    /// <summary>Job cancellation preserves prior completion and leaves interrupted and unstarted occurrences empty.</summary>
    [Fact]
    public async Task ConverterJobCancellationLeavesInterruptedAndUnstartedResultsNull()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var failure = new OperationCanceledException("Synthetic job cancellation.", cancellation.Token);
        var calls = new List<int>();
        var observed = new List<SequentialOperationItemResult<int, MeshConversionItemResult>>();
        var adapter = new MeshConversionBatchOperation(ThreeIndices.Length, (index, actualToken) =>
        {
            Assert.Equal(cancellation.Token, actualToken);
            calls.Add(index);
            if (index == 1)
            {
                cancellation.Cancel();
                throw failure;
            }

            return Export(7);
        });
        var request = new SequentialOperationRequest<int, MeshConversionItemResult>(ThreeIndices,
            completed: observed.Add);

        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new SequentialOperation<int, MeshConversionItemResult>(adapter)
                .ExecuteAsync(request, cancellationToken: cancellation.Token));

        Assert.Same(failure, error);
        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.Equal(TwoIndices, calls);
        Assert.Equal(0, Assert.Single(observed).Index);
        AssertRetainedResult(adapter, 0, 7);
        Assert.Null(adapter.Results[1]);
        Assert.Null(adapter.Results[2]);
    }

    /// <summary>A successful return after cancellation remains recorded even when Shared suppresses its completion.</summary>
    [Fact]
    public async Task LateCancellationRetainsReturnedSuccessBeforeSharedCompletionCheck()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var calls = new List<int>();
        var observed = new List<SequentialOperationItemResult<int, MeshConversionItemResult>>();
        var adapter = new MeshConversionBatchOperation(ThreeIndices.Length, (index, _) =>
        {
            calls.Add(index);
            if (index == 1)
            {
                cancellation.Cancel();
            }

            return Export((index + 1) * 17);
        });
        var request = new SequentialOperationRequest<int, MeshConversionItemResult>(ThreeIndices,
            completed: observed.Add);

        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new SequentialOperation<int, MeshConversionItemResult>(adapter)
                .ExecuteAsync(request, cancellationToken: cancellation.Token));

        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.Equal(TwoIndices, calls);
        Assert.Equal(0, Assert.Single(observed).Index);
        AssertRetainedResult(adapter, 0, 17);
        AssertRetainedResult(adapter, 1, 34);
        Assert.Null(adapter.Results[2]);
    }

    /// <summary>A failing completion observer propagates its original exception without discarding returned results.</summary>
    [Fact]
    public async Task CompletionObserverFailureRetainsResultsAndPropagatesOriginalError()
    {
        var failure = new InvalidDataException("Synthetic completion observer failure.");
        var calls = new List<int>();
        var observed = new List<SequentialOperationItemResult<int, MeshConversionItemResult>>();
        var adapter = new MeshConversionBatchOperation(ThreeIndices.Length, (index, _) =>
        {
            calls.Add(index);
            return Export((index + 1) * 5);
        });
        var request = new SequentialOperationRequest<int, MeshConversionItemResult>(ThreeIndices,
            completed: completed =>
            {
                observed.Add(completed);
                if (completed.Index == 1)
                {
                    throw failure;
                }
            });

        var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
            new SequentialOperation<int, MeshConversionItemResult>(adapter)
                .ExecuteAsync(request, cancellationToken: TestContext.Current.CancellationToken));

        Assert.Same(failure, error);
        Assert.Equal(TwoIndices, calls);
        Assert.Equal(TwoIndices, observed.Select(item => item.Index));
        AssertRetainedResult(adapter, 0, 5);
        AssertRetainedResult(adapter, 1, 10);
        Assert.Same(observed[1].Result, adapter.Results[1]!.Result);
        Assert.Null(adapter.Results[2]);
    }

    /// <summary>A job canceled before execution invokes no converter or observers and records no result.</summary>
    [Fact]
    public async Task PreCanceledJobDoesNotStartFirstConversion()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        await cancellation.CancelAsync();
        var calls = 0;
        var starts = 0;
        var completions = 0;
        var adapter = new MeshConversionBatchOperation(FirstIndex.Length, (_, _) =>
        {
            calls++;
            return Export(1);
        });
        var request = new SequentialOperationRequest<int, MeshConversionItemResult>(FirstIndex,
            (_, _) =>
            {
                starts++;
            },
            _ =>
            {
                completions++;
            });

        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new SequentialOperation<int, MeshConversionItemResult>(adapter)
                .ExecuteAsync(request, cancellationToken: cancellation.Token));

        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.Equal(0, calls);
        Assert.Equal(0, starts);
        Assert.Equal(0, completions);
        Assert.Null(Assert.Single(adapter.Results));
    }

    /// <summary>A later writer failure keeps the first confirmed path and original error while subsequent items still run.</summary>
    /// <returns>Completion after shared sequencing drains and the mutable writer result has been changed.</returns>
    [Fact]
    public async Task PartialWriterFailureRetainsIndependentPathsAndContinues()
    {
        var failure = new IOException("The second writer failed after GLB publication.");
        var paths = new List<string> { "first.glb" };
        var calls = new List<int>();
        var captured = new List<Exception>();
        var adapter = new MeshConversionBatchOperation(TwoIndices.Length, (index, token, published) =>
        {
            Assert.Equal(TestContext.Current.CancellationToken, token);
            calls.Add(index);
            if (index == 0)
            {
                published(new MeshExportResult { OutputPaths = paths, Triangles = 42 });
                paths[0] = "never-published.blend";
                throw failure;
            }
            return Export(9);
        }, captured.Add);

        var results = await new SequentialOperation<int, MeshConversionItemResult>(adapter).ExecuteAsync(
            new SequentialOperationRequest<int, MeshConversionItemResult>(TwoIndices),
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(TwoIndices, calls);
        Assert.Same(failure, Assert.Single(captured));
        AssertRetainedResult(adapter, 0, 0, failure);
        Assert.Equal("first.glb", Assert.Single(results[0].Result.OutputPaths));
        AssertRetainedResult(adapter, 1, 9);
        Assert.Equal("mesh.glb", Assert.Single(results[1].Result.OutputPaths));
        Assert.Same(results[0].Result, adapter.Results[0]!.Result);
        var snapshot = Assert.IsAssignableFrom<IList<string>>(results[0].Result.OutputPaths);
        Assert.True(snapshot.IsReadOnly);
        Assert.Throws<NotSupportedException>(() => snapshot[0] = "caller-mutation.glb");
    }

    /// <summary>Active cancellation preserves only confirmed current-item paths and leaves later occurrences unstarted.</summary>
    /// <returns>Completion after the original cancellation propagates through shared sequencing.</returns>
    [Fact]
    public async Task PartialWriterCancellationRetainsCurrentSlotAndOriginalException()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var failure = new OperationCanceledException("Canceled after first writer publication.", cancellation.Token);
        var calls = new List<int>();
        var captured = new List<Exception>();
        var completed = new List<SequentialOperationItemResult<int, MeshConversionItemResult>>();
        var adapter = new MeshConversionBatchOperation(ThreeIndices.Length, (index, token, published) =>
        {
            Assert.Equal(cancellation.Token, token);
            calls.Add(index);
            if (index == 1)
            {
                published(new MeshExportResult { OutputPaths = ["partial.glb"], Triangles = 70 });
                cancellation.Cancel(); // The exporter boundary is synchronous and cancels on this same stack.
                throw failure;
            }
            return Export(3);
        }, captured.Add);

        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new SequentialOperation<int, MeshConversionItemResult>(adapter).ExecuteAsync(
                new SequentialOperationRequest<int, MeshConversionItemResult>(ThreeIndices, completed: completed.Add),
                cancellationToken: cancellation.Token));

        Assert.Same(failure, error);
        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.Equal(TwoIndices, calls);
        Assert.Same(failure, Assert.Single(captured));
        Assert.Equal(0, Assert.Single(completed).Index);
        AssertRetainedResult(adapter, 0, 3);
        AssertRetainedResult(adapter, 1, 0, failure);
        Assert.Equal("partial.glb", Assert.Single(adapter.Results[1]!.Result.OutputPaths));
        Assert.Null(adapter.Results[2]);
    }

    /// <summary>A failed input-retirement observer cannot discard an already published path or replace its retained writer error.</summary>
    /// <returns>Completion after the original capture error propagates while the current receipt remains available.</returns>
    [Fact]
    public async Task InputFailureObserverErrorPreservesPartialReceiptBeforePropagation()
    {
        var writerFailure = new IOException("Second writer failed after publication.");
        var captureFailure = new InvalidOperationException("Input-retirement capture failed.");
        var calls = new List<int>();
        var adapter = new MeshConversionBatchOperation(TwoIndices.Length, (index, _, published) =>
        {
            calls.Add(index);
            published(new MeshExportResult { OutputPaths = ["confirmed.glb"], Triangles = 19 });
            throw writerFailure;
        }, error =>
        {
            Assert.Same(writerFailure, error);
            throw captureFailure;
        });

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new SequentialOperation<int, MeshConversionItemResult>(adapter).ExecuteAsync(
                new SequentialOperationRequest<int, MeshConversionItemResult>(TwoIndices),
                cancellationToken: TestContext.Current.CancellationToken));

        Assert.Same(captureFailure, error);
        Assert.Equal(0, Assert.Single(calls));
        AssertRetainedResult(adapter, 0, 0, writerFailure);
        Assert.Equal("confirmed.glb", Assert.Single(adapter.Results[0]!.Result.OutputPaths));
        Assert.Null(adapter.Results[1]);
    }

    /// <summary>Normal writer returns retain immutable paths, including a return immediately after the job is canceled.</summary>
    /// <param name="cancelAfterWrite">Cancels the job before returning the already confirmed combined writer result.</param>
    /// <returns>Completion after normal execution or shared post-handler cancellation, with independent result snapshots.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReturnedPublicationsRemainIndependentAfterWriterMutation(bool cancelAfterWrite)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var observedPaths = new List<string> { "first.glb" };
        var returnedPaths = new List<string> { "first.glb", "second.blend" };
        var calls = new List<int>();
        var adapter = new MeshConversionBatchOperation(TwoIndices.Length, (index, _, published) =>
        {
            calls.Add(index);
            if (index != 0)
            {
                return Export(4);
            }
            published(new MeshExportResult { OutputPaths = observedPaths, Triangles = 11 });
            observedPaths[0] = "changed-observer.glb";
            if (cancelAfterWrite)
            {
                cancellation.Cancel(); // The synchronous writer has already confirmed its outputs.
            }
            return new MeshExportResult { OutputPaths = returnedPaths, Triangles = 12 };
        });
        var action = new SequentialOperation<int, MeshConversionItemResult>(adapter).ExecuteAsync(
            new SequentialOperationRequest<int, MeshConversionItemResult>(TwoIndices),
            cancellationToken: cancellation.Token);
        if (cancelAfterWrite)
        {
            var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => action);
            Assert.Equal(cancellation.Token, error.CancellationToken);
            Assert.Equal(0, Assert.Single(calls));
            Assert.Null(adapter.Results[1]);
        }
        else
        {
            Assert.Equal(2, (await action).Count);
            Assert.Equal(TwoIndices, calls);
        }
        returnedPaths.Clear();
        observedPaths.Clear();

        AssertRetainedResult(adapter, 0, 12);
        var retained = adapter.Results[0]!.Result.OutputPaths;
        Assert.Equal(2, retained.Count);
        Assert.Equal("first.glb", retained[0]);
        Assert.Equal("second.blend", retained[1]);
        var snapshot = Assert.IsAssignableFrom<IList<string>>(retained);
        Assert.True(snapshot.IsReadOnly);
        Assert.Throws<NotSupportedException>(() => snapshot.Add("caller-mutation.glb"));
    }

    /// <summary>Confirmed writer diagnostics remain independent when a later writer fails or cancels the active job.</summary>
    /// <param name="cancelAfterPublication">Whether the later writer cancels the original job before throwing.</param>
    /// <returns>Completion after sequencing records the prior publication and original failure.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConfirmedWarningsSurviveLaterWriterFailureAndCancellation(bool cancelAfterPublication)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        Exception failure = cancelAfterPublication
            ? new OperationCanceledException("Second writer canceled.", cancellation.Token)
            : new IOException("Second writer failed.");
        var warnings = new List<string> { "normal-rounding | observed 0.025 | maximum 0.1 degrees" };
        var paths = new List<string> { "confirmed.glb" };
        var captured = new List<Exception>();
        var adapter = new MeshConversionBatchOperation(1, (_, actualToken, published) =>
        {
            Assert.Equal(cancellation.Token, actualToken);
            published(new MeshExportResult { OutputPaths = paths, Triangles = 42, Warnings = warnings });
            warnings.Clear();
            paths.Clear();
            if (cancelAfterPublication)
            {
                cancellation.Cancel(); // The synchronous publication callback has already copied the receipt.
            }
            throw failure;
        }, captured.Add);
        var execution = new SequentialOperation<int, MeshConversionItemResult>(adapter).ExecuteAsync(
            new SequentialOperationRequest<int, MeshConversionItemResult>(FirstIndex), cancellationToken: cancellation.Token);
        if (cancelAfterPublication)
        {
            var observed = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => execution);
            Assert.Same(failure, observed);
            Assert.Equal(cancellation.Token, observed.CancellationToken);
        }
        else
        {
            Assert.Same(failure, Assert.Single(await execution).Result.Error);
        }

        Assert.Same(failure, Assert.Single(captured));
        AssertRetainedResult(adapter, 0, 0, failure);
        var retained = adapter.Results[0]!.Result;
        Assert.Equal("confirmed.glb", Assert.Single(retained.OutputPaths));
        Assert.Equal("normal-rounding | observed 0.025 | maximum 0.1 degrees", Assert.Single(retained.Warnings));
        var snapshot = Assert.IsAssignableFrom<IList<string>>(retained.Warnings);
        Assert.True(snapshot.IsReadOnly);
        Assert.Throws<NotSupportedException>(() => snapshot.Add("caller mutation"));
    }

    /// <summary>Successful Both exports use their combined diagnostics once and retain an independent immutable snapshot.</summary>
    /// <returns>Completion after mutable publication and returned collections have been changed.</returns>
    [Fact]
    public async Task CombinedWarningsAreNotRepeatedFromPublicationCallbacks()
    {
        var firstWarnings = new List<string> { "GLB conversion bound" };
        var secondWarnings = new List<string> { "Blender conversion bound" };
        var combinedWarnings = new List<string> { "GLB conversion bound", "Blender conversion bound" };
        var adapter = new MeshConversionBatchOperation(1, (_, token, published) =>
        {
            Assert.Equal(TestContext.Current.CancellationToken, token);
            published(new MeshExportResult { OutputPaths = ["first.glb"], Warnings = firstWarnings });
            published(new MeshExportResult { OutputPaths = ["second.blend"], Warnings = secondWarnings });
            return new MeshExportResult
            {
                OutputPaths = ["first.glb", "second.blend"], Triangles = 12, Warnings = combinedWarnings
            };
        });

        var result = await adapter.ExecuteAsync(0, TestContext.Current.CancellationToken);
        firstWarnings.Clear();
        secondWarnings.Clear();
        combinedWarnings.Clear();

        AssertRetainedResult(adapter, 0, 12);
        Assert.Equal(2, result.Warnings.Count);
        Assert.Equal("GLB conversion bound", result.Warnings[0]);
        Assert.Equal("Blender conversion bound", result.Warnings[1]);
        var snapshot = Assert.IsAssignableFrom<IList<string>>(result.Warnings);
        Assert.True(snapshot.IsReadOnly);
        Assert.Throws<NotSupportedException>(() => snapshot[0] = "caller mutation");
    }

    /// <summary>An input-failure observer cannot discard diagnostics already recorded with a confirmed output.</summary>
    /// <returns>Completion after the original capture failure propagates with the writer receipt retained.</returns>
    [Fact]
    public async Task InputFailureObserverCannotDiscardConfirmedWarnings()
    {
        var writerFailure = new IOException("Second writer failed.");
        var observerFailure = new InvalidOperationException("Retirement capture failed.");
        var adapter = new MeshConversionBatchOperation(1, (_, token, published) =>
        {
            Assert.Equal(TestContext.Current.CancellationToken, token);
            published(new MeshExportResult
            {
                OutputPaths = ["confirmed.glb"], Warnings = ["material approximation | maximum 0.001 alpha"]
            });
            throw writerFailure;
        }, failure =>
        {
            Assert.Same(writerFailure, failure);
            throw observerFailure;
        });

        var propagated = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            adapter.ExecuteAsync(0, TestContext.Current.CancellationToken));

        Assert.Same(observerFailure, propagated);
        AssertRetainedResult(adapter, 0, 0, writerFailure);
        var retained = adapter.Results[0]!.Result;
        Assert.Equal("confirmed.glb", Assert.Single(retained.OutputPaths));
        Assert.Equal("material approximation | maximum 0.001 alpha", Assert.Single(retained.Warnings));
    }

    /// <summary>Creates synthetic successful output with the same name for every input occurrence.</summary>
    private static MeshExportResult Export(int triangles)
    {
        return new MeshExportResult { OutputPaths = ["mesh.glb"], Triangles = triangles };
    }

    /// <summary>Checks retained occurrence identity and success or failure accounting after sequencing drains.</summary>
    private static void AssertRetainedResult(MeshConversionBatchOperation adapter, int index, int triangles,
        Exception? failure = null)
    {
        var completed = Assert.IsType<SequentialOperationItemResult<int, MeshConversionItemResult>>(adapter.Results[index]);
        Assert.Equal(index, completed.Index);
        Assert.Equal(index, completed.Input);
        Assert.Equal(triangles, completed.Result.Triangles);
        Assert.Same(failure, completed.Result.Error);
    }
}
