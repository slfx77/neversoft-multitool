using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Core.Operations;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Verifies input-owner transfer before mesh batch failures become results or cancellation.</summary>
public sealed class MeshConversionRetirementTests
{
    private static readonly int[] ThreeInputs = [0, 1, 2];
    private static readonly string[] ExpectedRetirement = ["prepared", "source"];

    /// <summary>A recoverable middle-item failure transfers its input while earlier and later outputs retain their exact results.</summary>
    [Fact]
    public async Task NormalizedFailureRetainsInputWithOriginalSourceAndPreservesOtherResults()
    {
        var order = new List<string>();
        var prepared = new MeshRetirementTestOwner("prepared", order);
        var source = new MeshRetirementTestOwner("source", order);
        await using var sourceOwner = new MediaInputOwner(source);
        var failure = WithRetirement(new IOException("DDX preparation failed."), prepared);
        var reports = new List<Exception>();
        await using var workflow = new MeshExportWorkflow(sourceOwner.AcquireLease,
            static () => { }, reports.Add, static () => { });
        MeshConversionBatchOperation? operation = null;
        await workflow.RunAsync(async () =>
        {
            var capture = workflow.CaptureInputFailure();
            operation = new MeshConversionBatchOperation(3, (index, _) =>
            {
                if (index == 1)
                {
                    throw failure;
                }
                return Export(index + 10);
            }, capture);
            await sourceOwner.DisposeAsync();
            var results = await new SequentialOperation<int, MeshConversionItemResult>(operation)
                .ExecuteAsync(new(ThreeInputs), cancellationToken: TestContext.Current.CancellationToken);
            Assert.Equal(3, results.Count);
            Assert.Equal(10, results[0].Result.Triangles);
            Assert.Same(failure, results[1].Result.Error);
            Assert.Equal(12, results[2].Result.Triangles);
        });

        Assert.NotNull(operation);
        Assert.Null(operation.Results[0]!.Result.Error);
        Assert.Same(failure, operation.Results[1]!.Result.Error);
        Assert.Null(operation.Results[2]!.Result.Error);
        Assert.Empty(order);
        Assert.Empty(reports);
        await workflow.DisposeAsync();
        Assert.Equal(ExpectedRetirement, order);
    }

    /// <summary>Caller cancellation transfers the prerequisite before rethrowing the same exception and preserving earlier success.</summary>
    [Fact]
    public async Task OwnCancellationTransfersBeforeThrowWithoutInventingInterruptedResult()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var order = new List<string>();
        var prepared = new MeshRetirementTestOwner("prepared", order);
        var failure = WithRetirement(new OperationCanceledException("DDX capture canceled.", cancellation.Token), prepared);
        var failures = new List<Exception>();
        IAsyncDisposable? retained = null;
        var operation = new MeshConversionBatchOperation(3, (index, _) =>
        {
            if (index == 1)
            {
                cancellation.Cancel(); // The converter cancels and throws on the same worker stack.
                throw failure;
            }
            return Export(9);
        }, error =>
        {
            failures.Add(error);
            retained = DdxCompanionTextureCache.GetRetirement(error);
        });

        var actual = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new SequentialOperation<int, MeshConversionItemResult>(operation)
                .ExecuteAsync(new(ThreeInputs), cancellationToken: cancellation.Token));

        Assert.Same(failure, actual);
        Assert.Equal(cancellation.Token, actual.CancellationToken);
        Assert.Same(failure, Assert.Single(failures));
        Assert.Equal(9, operation.Results[0]!.Result.Triangles);
        Assert.Null(operation.Results[1]);
        Assert.Null(operation.Results[2]);
        Assert.Empty(order);
        Assert.NotNull(retained);
        await retained.DisposeAsync();
        Assert.Equal("prepared", Assert.Single(order));
    }

    /// <summary>Foreign cancellation remains a recoverable item error, but its cleanup prerequisite is not discarded.</summary>
    [Fact]
    public async Task ForeignCancellationTransfersAndAllowsLaterConversion()
    {
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();
        var order = new List<string>();
        var prepared = new MeshRetirementTestOwner("prepared", order);
        var failure = WithRetirement(new OperationCanceledException("Foreign input cancellation.", cancellation.Token), prepared);
        var captured = new List<IAsyncDisposable>();
        var operation = new MeshConversionBatchOperation(3, (index, _) =>
        {
            if (index == 1)
            {
                throw failure;
            }
            return Export(4);
        }, error =>
        {
            var owner = DdxCompanionTextureCache.GetRetirement(error);
            Assert.NotNull(owner);
            captured.Add(owner);
        });

        var results = await new SequentialOperation<int, MeshConversionItemResult>(operation)
            .ExecuteAsync(new(ThreeInputs), cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(3, results.Count);
        Assert.Same(failure, results[1].Result.Error);
        Assert.Equal(4, results[2].Result.Triangles);
        Assert.Empty(order);
        await Assert.Single(captured).DisposeAsync();
        Assert.Equal("prepared", Assert.Single(order));
    }

    /// <summary>Attaches the actual preparation failure channel without replacing the original exception.</summary>
    /// <typeparam name="TException">The exact exception type expected at the caller boundary.</typeparam>
    /// <param name="failure">The original conversion or cancellation exception.</param>
    /// <param name="owner">Its retained failed prerequisite.</param>
    /// <returns>The same exception object.</returns>
    private static TException WithRetirement<TException>(TException failure, IDisposable owner)
        where TException : Exception
    {
        failure.Data["DdxCompanionTextureCache.InputRetirement"] = new List<IDisposable> { owner };
        return failure;
    }

    /// <summary>Creates confirmed output accounting without invoking an unrelated codec or filesystem writer.</summary>
    /// <param name="triangles">The successful occurrence's independently chosen triangle count.</param>
    /// <returns>A successful result with one output path.</returns>
    private static MeshExportResult Export(int triangles) => new() { OutputPaths = ["output.glb"], Triangles = triangles };
}
