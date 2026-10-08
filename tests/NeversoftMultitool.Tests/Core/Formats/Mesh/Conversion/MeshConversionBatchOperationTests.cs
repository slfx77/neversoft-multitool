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
