using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using Slfx77.Multitool.Media.Models;
using Slfx77.Multitool.Core.Operations;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Checks ordered GBA clip publication, explicit skips and interruption through the real Shared batch adapter.</summary>
public sealed class GbaClipExportBatchOperationTests
{
    /// <summary>The registered batch retains explicit skips, confirmed publication and the original later interruption without owning sources.</summary>
    /// <param name="cancelLaterClip">Whether the interrupted handler cancels the original caller token.</param>
    /// <returns>Completion after the admitted handler drains and all remaining clips stay unstarted.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RegisteredBatchRetainsPublicationAndOriginalInterruption(bool cancelLaterClip)
    {
        using var source = new GbaClipExportTestSource([], []);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        GbaClipExportRequest[] plan =
        [
            Request(0) with { Source = source },
            Request(1) with { Source = source },
            Request(2) with { Source = source },
            Request(3) with { Source = source }
        ];
        var skipped = new GbaClipExportResult(MeshExportResult.Empty, "Original static Viewer skip.");
        var publication = Published("retained.glb", 21);
        Exception expected = cancelLaterClip
            ? new OperationCanceledException("Registered clip interrupted after publication.", cancellation.Token)
            : new IOException("Registered clip failed after publication.");
        var calls = new List<GbaClipExportRequest>();
        var handler = new GbaClipExportTestOperation(async (request, token) =>
        {
            Assert.Equal(cancellation.Token, token);
            Assert.False(source.Disposed);
            calls.Add(request);
            if (ReferenceEquals(request, plan[2]))
            {
                if (cancelLaterClip)
                {
                    await cancellation.CancelAsync();
                }
                throw expected;
            }
            return ReferenceEquals(request, plan[0]) ? skipped : publication;
        });
        var registry = new CapabilityRegistry();
        GbaClipExportOperations.RegisterBatch(registry, MeshOutputFormat.Glb, handler);

        var result = await registry.ExecuteAsync<IReadOnlyList<GbaClipExportRequest>, GbaClipExportBatchResult>(
            "model.export.gba-clips.glb", plan, cancellation.Token);

        Assert.Same(expected, result.Failure);
        if (cancelLaterClip)
        {
            Assert.Equal(cancellation.Token, Assert.IsAssignableFrom<OperationCanceledException>(result.Failure).CancellationToken);
        }
        Assert.Equal(2, result.InterruptedIndex);
        Assert.Collection(calls,
            request => Assert.Same(plan[0], request),
            request => Assert.Same(plan[1], request),
            request => Assert.Same(plan[2], request));
        Assert.Collection(result.Results,
            item =>
            {
                Assert.Equal(0, item.Index);
                Assert.Same(plan[0], item.Input);
                Assert.Same(skipped, item.Result);
                Assert.Equal("Original static Viewer skip.", item.Result.SkipReason);
            },
            item =>
            {
                Assert.Equal(1, item.Index);
                Assert.Same(plan[1], item.Input);
                Assert.Same(publication, item.Result);
                Assert.Equal("retained.glb", Assert.Single(item.Result.Export.OutputPaths));
            });
        Assert.Equal(plan, result.Items);
        Assert.False(source.Disposed);
        Assert.Equal(0, source.PrimaryReads);
        Assert.Equal(0, source.CompanionReads);
    }

    /// <summary>Registered batch pre-cancellation returns the original failure receipt before format admission or source access.</summary>
    /// <returns>Completion with the unchanged selected plan, canceled token and no entered clip handler.</returns>
    [Fact]
    public async Task RegisteredBatchPreCancellationRetainsReceiptWithoutSourceAccess()
    {
        using var source = new GbaClipExportTestSource([], []);
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();
        GbaClipExportRequest[] plan =
        [
            Request(0) with { Source = source, Format = MeshOutputFormat.Blend },
            Request(1) with { Source = source }
        ];
        var calls = 0;
        var handler = new GbaClipExportTestOperation((_, _) =>
        {
            calls++;
            return Task.FromResult(Published("unreachable.glb", 1));
        });
        var registry = new CapabilityRegistry();
        GbaClipExportOperations.RegisterBatch(registry, MeshOutputFormat.Glb, handler);

        var result = await registry.ExecuteAsync<IReadOnlyList<GbaClipExportRequest>, GbaClipExportBatchResult>(
            "model.export.gba-clips.glb", plan, cancellation.Token);

        var failure = Assert.IsAssignableFrom<OperationCanceledException>(result.Failure);
        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.Empty(result.Results);
        Assert.Null(result.InterruptedIndex);
        Assert.Equal(plan, result.Items);
        Assert.Equal(0, calls);
        Assert.Equal(0, source.PrimaryReads);
        Assert.Equal(0, source.CompanionReads);
        Assert.False(source.Disposed);
    }

    /// <summary>Equal filenames and repeated request references retain every ordered occurrence and its borrowed source.</summary>
    /// <returns>Completion after all selected occurrences have returned.</returns>
    [Fact]
    public async Task EqualNamesAndRepeatedRequestsRetainDistinctOrderedOccurrences()
    {
        var first = Request(9, "first-source");
        var second = Request(3, "second-source");
        GbaClipExportRequest[] plan = [first, second, first];
        var calls = new List<GbaClipExportRequest>();
        var handler = new GbaClipExportTestOperation((request, token) =>
        {
            Assert.Equal(TestContext.Current.CancellationToken, token);
            calls.Add(request);
            return Task.FromResult(Published("same-name.glb", calls.Count * 10));
        });

        var result = await new GbaClipExportBatchOperation(handler)
            .ExecuteAsync(plan, TestContext.Current.CancellationToken);

        Assert.Null(result.Failure);
        Assert.Null(result.InterruptedIndex);
        Assert.Equal([0, 1, 2], result.Results.Select(item => item.Index));
        Assert.Equal([9, 3, 9], calls.Select(item => item.ClipIndex));
        Assert.Equal([10, 20, 30], result.Results.Select(item => item.Result.Export.Triangles));
        for (var index = 0; index < plan.Length; index++)
        {
            Assert.Same(plan[index], calls[index]);
            Assert.Same(plan[index], result.Items[index]);
            Assert.Same(plan[index], result.Results[index].Input);
            Assert.Same(plan[index].Source, result.Results[index].Input.Source);
            Assert.Equal("same-name.glb", Assert.Single(result.Results[index].Result.Export.OutputPaths));
        }
        Assert.NotSame(first.Source, second.Source);
        Assert.Equal(first.FileName, second.FileName);
    }

    /// <summary>An explicit skipped clip remains a confirmed result and does not prevent a later successful publication.</summary>
    /// <returns>Completion after the skipped and written clips have both been visited.</returns>
    [Fact]
    public async Task ExplicitSkipRetainsItsDiagnosticAndContinuesToLaterPublication()
    {
        var skipped = Request(4);
        var written = Request(5);
        var skip = new GbaClipExportResult(MeshExportResult.Empty, "Original undecoded clip diagnostic.");
        var publication = Published("later.glb", 17);
        var calls = new List<int>();
        var handler = new GbaClipExportTestOperation((request, _) =>
        {
            calls.Add(request.ClipIndex);
            return Task.FromResult(ReferenceEquals(request, skipped) ? skip : publication);
        });

        var result = await new GbaClipExportBatchOperation(handler)
            .ExecuteAsync([skipped, written], TestContext.Current.CancellationToken);

        Assert.Null(result.Failure);
        Assert.Null(result.InterruptedIndex);
        Assert.Equal([4, 5], calls);
        Assert.Equal(2, result.Results.Count);
        Assert.Same(skip, result.Results[0].Result);
        Assert.Equal("Original undecoded clip diagnostic.", result.Results[0].Result.SkipReason);
        Assert.Empty(result.Results[0].Result.Export.OutputPaths);
        Assert.Same(publication, result.Results[1].Result);
        Assert.Equal("later.glb", Assert.Single(result.Results[1].Result.Export.OutputPaths));
    }

    /// <summary>A later original handler failure stops the batch without losing earlier returned outputs or starting another clip.</summary>
    /// <returns>Completion with the exact original failure and retained earlier publication.</returns>
    [Fact]
    public async Task LaterFailurePreservesEarlierPublicationAndStopsRemainingClips()
    {
        GbaClipExportRequest[] plan = [Request(0), Request(1), Request(2)];
        var original = new IOException("Original clip write failure.");
        var publication = Published("already-written.glb", 21);
        var calls = new List<int>();
        var published = new List<string>();
        var handler = new GbaClipExportTestOperation((request, _) =>
        {
            calls.Add(request.ClipIndex);
            if (request.ClipIndex == 1)
            {
                throw original;
            }
            published.Add("already-written.glb");
            return Task.FromResult(publication);
        });

        var result = await new GbaClipExportBatchOperation(handler)
            .ExecuteAsync(plan, TestContext.Current.CancellationToken);

        Assert.Same(original, result.Failure);
        Assert.Equal(1, result.InterruptedIndex);
        Assert.Equal([0, 1], calls);
        Assert.Equal("already-written.glb", Assert.Single(published));
        var retained = Assert.Single(result.Results);
        Assert.Equal(0, retained.Index);
        Assert.Same(plan[0], retained.Input);
        Assert.Same(publication, retained.Result);
        Assert.Equal(3, result.Items.Count);
    }

    /// <summary>Cancellation before execution admits no handler while retaining the selected plan and original token.</summary>
    /// <returns>Completion with a canceled empty batch.</returns>
    [Fact]
    public async Task CancellationBeforeAdmissionExecutesNoClip()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        await cancellation.CancelAsync();
        var calls = 0;
        var handler = new GbaClipExportTestOperation((_, _) =>
        {
            calls++;
            return Task.FromResult(Published("unreachable.glb", 1));
        });

        var result = await new GbaClipExportBatchOperation(handler)
            .ExecuteAsync([Request(0), Request(1)], cancellation.Token);

        var failure = Assert.IsAssignableFrom<OperationCanceledException>(result.Failure);
        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.Equal(0, calls);
        Assert.Empty(result.Results);
        Assert.Null(result.InterruptedIndex);
        Assert.Equal(2, result.Items.Count);
    }

    /// <summary>Cancellation during an asynchronously paused handler preserves earlier output and the exact handler exception.</summary>
    /// <returns>Completion after the paused handler drains and later clips remain unstarted.</returns>
    [Fact]
    public async Task CancellationDuringHandlerRetainsEarlierPublicationAndInterruptedIdentity()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var original = new OperationCanceledException("Original interrupted clip.", cancellation.Token);
        GbaClipExportRequest[] plan = [Request(0), Request(1), Request(2)];
        var publication = Published("first.glb", 13);
        var calls = new List<int>();
        var handler = new GbaClipExportTestOperation(async (request, token) =>
        {
            Assert.Equal(cancellation.Token, token);
            calls.Add(request.ClipIndex);
            if (request.ClipIndex == 1)
            {
                entered.SetResult();
                await release.Task.WaitAsync(TestContext.Current.CancellationToken);
                throw original;
            }
            return publication;
        });
        var executing = new GbaClipExportBatchOperation(handler).ExecuteAsync(plan, cancellation.Token);
        await entered.Task.WaitAsync(TestContext.Current.CancellationToken);
        await cancellation.CancelAsync();
        Assert.False(executing.IsCompleted);
        release.SetResult();

        var result = await executing.WaitAsync(TestContext.Current.CancellationToken);

        Assert.Same(original, result.Failure);
        Assert.Equal(1, result.InterruptedIndex);
        Assert.Equal([0, 1], calls);
        var retained = Assert.Single(result.Results);
        Assert.Same(plan[0], retained.Input);
        Assert.Same(publication, retained.Result);
        Assert.Equal("first.glb", Assert.Single(retained.Result.Export.OutputPaths));
    }

    /// <summary>A publication returned after cancellation remains retained even though Shared suppresses its completion callback.</summary>
    /// <returns>Completion with both returned outputs and the original post-return cancellation receipt.</returns>
    [Fact]
    public async Task CancellationAfterHandlerReturnRetainsItsPublishedResult()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        GbaClipExportRequest[] plan = [Request(0), Request(1), Request(2)];
        var calls = new List<int>();
        var published = new List<string>();
        var handler = new GbaClipExportTestOperation(async (request, _) =>
        {
            calls.Add(request.ClipIndex);
            var path = $"clip-{request.ClipIndex}.glb";
            published.Add(path);
            if (request.ClipIndex == 1)
            {
                await cancellation.CancelAsync();
            }
            return Published(path, request.ClipIndex + 1);
        });

        var result = await new GbaClipExportBatchOperation(handler).ExecuteAsync(plan, cancellation.Token);

        var failure = Assert.IsAssignableFrom<OperationCanceledException>(result.Failure);
        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.Equal([0, 1], calls);
        Assert.Equal(["clip-0.glb", "clip-1.glb"], published);
        Assert.Equal([0, 1], result.Results.Select(item => item.Index));
        Assert.Null(result.InterruptedIndex);
        var returned = Assert.IsType<SequentialOperationItemResult<GbaClipExportRequest, GbaClipExportResult>>(
            failure.Data[SequentialOperation<GbaClipExportRequest, GbaClipExportResult>.ReturnedResultDataKey]);
        Assert.Same(returned, result.Results[1]);
        Assert.Same(plan[1], returned.Input);
        Assert.Equal("clip-1.glb", Assert.Single(returned.Result.Export.OutputPaths));
    }

    /// <summary>A foreign cancellation remains an original fail-stop handler error without canceling the batch's own token.</summary>
    /// <returns>Completion retaining the prior output and exact foreign exception.</returns>
    [Fact]
    public async Task ForeignCancellationStopsWithItsOriginalFailureAndToken()
    {
        using var foreign = new CancellationTokenSource();
        await foreign.CancelAsync();
        var original = new OperationCanceledException("Foreign clip cancellation.", foreign.Token);
        var token = TestContext.Current.CancellationToken;
        var calls = new List<int>();
        var publication = Published("first.glb", 8);
        var handler = new GbaClipExportTestOperation((request, actualToken) =>
        {
            Assert.Equal(token, actualToken);
            calls.Add(request.ClipIndex);
            if (request.ClipIndex == 1)
            {
                throw original;
            }
            return Task.FromResult(publication);
        });

        var result = await new GbaClipExportBatchOperation(handler)
            .ExecuteAsync([Request(0), Request(1), Request(2)], token);

        Assert.Same(original, result.Failure);
        Assert.Equal(foreign.Token, original.CancellationToken);
        Assert.False(token.IsCancellationRequested);
        Assert.Equal(1, result.InterruptedIndex);
        Assert.Equal([0, 1], calls);
        Assert.Same(publication, Assert.Single(result.Results).Result);
        Assert.False(original.Data.Contains(
            SequentialOperation<GbaClipExportRequest, GbaClipExportResult>.ReturnedResultDataKey));
    }

    /// <summary>Execution snapshots the plan before awaiting, and the final plan and receipt collections are independent and read-only.</summary>
    /// <returns>Completion after the caller mutates its original input collection during the first handler.</returns>
    [Fact]
    public async Task PlansAndResultsRetainIndependentReadOnlySnapshots()
    {
        var first = Request(0);
        var second = Request(1);
        var replacement = Request(99);
        var plan = new List<GbaClipExportRequest> { first, second };
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = new List<GbaClipExportRequest>();
        var handler = new GbaClipExportTestOperation(async (request, _) =>
        {
            calls.Add(request);
            if (ReferenceEquals(request, first))
            {
                entered.SetResult();
                await release.Task.WaitAsync(TestContext.Current.CancellationToken);
            }
            return Published("snapshot.glb", 1);
        });
        var executing = new GbaClipExportBatchOperation(handler)
            .ExecuteAsync(plan, TestContext.Current.CancellationToken);
        await entered.Task.WaitAsync(TestContext.Current.CancellationToken);
        plan[1] = replacement;
        plan.Add(replacement);
        release.SetResult();

        var result = await executing.WaitAsync(TestContext.Current.CancellationToken);

        Assert.Null(result.Failure);
        Assert.Equal(2, calls.Count);
        Assert.Same(second, calls[1]);
        Assert.Same(second, result.Items[1]);
        Assert.Same(second, result.Results[1].Input);
        Assert.Equal(2, result.Items.Count);
        Assert.Throws<NotSupportedException>(() => ((IList<GbaClipExportRequest>)result.Items)[0] = replacement);
        Assert.Throws<NotSupportedException>(() =>
            ((IList<SequentialOperationItemResult<GbaClipExportRequest, GbaClipExportResult>>)result.Results).Clear());

        var receipts = result.Results.ToList();
        var captured = new GbaClipExportBatchResult(plan, receipts, null, null);
        plan.Clear();
        receipts.Clear();
        Assert.Equal(3, captured.Items.Count);
        Assert.Equal(2, captured.Results.Count);
        Assert.Same(result.Results[0], captured.Results[0]);
        Assert.Same(first, captured.Items[0]);
    }

    /// <summary>Creates an unread filesystem source and original clip options without creating any source or output files.</summary>
    /// <param name="clipIndex">The selected native clip index.</param>
    /// <param name="sourceDirectory">A distinct synthetic source directory when source provenance must differ.</param>
    /// <returns>The borrowed request consumed only by the supplied test handler.</returns>
    private static GbaClipExportRequest Request(int clipIndex, string sourceDirectory = "unread-source") =>
        new(new FileSystemAssetSource(Path.Combine(sourceDirectory, "rider.gbamodel")), "rider.gbamodel", "rider",
            clipIndex, "synthetic-output", "rider", MeshOutputFormat.Glb, GltfExportIntent.Viewer);

    /// <summary>Creates a confirmed synthetic publication whose path and counts remain unchanged by the batch.</summary>
    /// <param name="path">The caller's unchanged output filename.</param>
    /// <param name="triangles">The handler's unchanged geometry accounting.</param>
    /// <returns>The clip result retained through success, later failure or post-return cancellation.</returns>
    private static GbaClipExportResult Published(string path, int triangles) =>
        new(new MeshExportResult { OutputPaths = [path], Triangles = triangles }, null);
}
