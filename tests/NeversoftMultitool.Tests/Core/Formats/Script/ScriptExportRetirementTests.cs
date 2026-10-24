using System.CommandLine;
using System.Globalization;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Script;
using NeversoftMultitool.Core.Formats.Trg;
using NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Core.Operations;
using Slfx77.Multitool.Core.Workflows;

namespace NeversoftMultitool.Tests.Core.Formats.Script;

/// <summary>Checks real script publication boundaries and existing host ownership with declared failed-cleanup fixtures.</summary>
public sealed class ScriptExportRetirementTests
{
    private static readonly byte[] Previous = "keep the failed destination"u8.ToArray();
    private static readonly byte[] LaterPrevious = "keep the unadmitted destination"u8.ToArray();
    private static readonly RetainedWorkflowOperationMessages Messages = new(
        "No action.", "Drained.", "Preparation.", "Action and cleanup.", "Reporting.", "Retry.", "Retirement.");

    /// <summary>A real earlier publication survives a marked later failure; no completion or source admission is invented afterward.</summary>
    /// <param name="cancel">Whether the marked I/O failure also triggers the legacy requested-token cancellation check.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MarkedPublicationStopsBatchAndPreservesEarlierOutput(bool cancel)
    {
        using var fixture = new ScriptSourceScannerFixture();
        var token = TestContext.Current.CancellationToken;
        var sourcePath = await fixture.WriteFileAsync("source.trg", ScriptSourceScannerFixture.BuildTerminatorTrg(), token);
        var failedPath = await fixture.WriteFileAsync("failed.json", Previous, token);
        var laterPath = await fixture.WriteFileAsync("later.json", LaterPrevious, token);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        var output = new BlendModelExporterRetirementTestOwner(() => ValueTask.CompletedTask);
        var primary = new IOException("The current script publication failed.");
        primary.Data[StagedStreamExport.OutputRetirementDataKey] = output;
        var calls = 0;
        var exporter = new ScriptExportOperation(async (path, write, operationToken) =>
        {
            calls++;
            if (calls == 2)
            {
                if (cancel)
                {
                    await cancellation.CancelAsync();
                }
                throw primary;
            }
            return await StagedStreamExport.WriteGeneratedAsync(path, write, overwrite: true,
                cancellationToken: operationToken);
        });
        var first = new ScriptExportRequest(new FileSystemAssetSource(sourcePath), ScriptAssetKind.Trg,
            Path.Combine(fixture.DirectoryPath, "first.json"));
        var failed = first with { OutputPath = failedPath };
        var later = first with { OutputPath = laterPath };
        var completed = new List<SequentialOperationItemResult<ScriptExportRequest, ScriptExportOutcome>>();
        var plan = new SequentialOperationRequest<ScriptExportRequest, ScriptExportOutcome>([first, failed, later],
            completed: completed.Add);
        try
        {
            Exception actual;
            if (cancel)
            {
                var canceled = await Assert.ThrowsAsync<OperationCanceledException>(() =>
                    new SequentialOperation<ScriptExportRequest, ScriptExportOutcome>(exporter)
                        .ExecuteAsync(plan, cancellation.Token));
                Assert.Equal(cancellation.Token, canceled.CancellationToken);
                Assert.Same(primary, canceled.Data[ScriptExportOperation.ProcessingFailureDataKey]);
                actual = canceled;
            }
            else
            {
                actual = await Assert.ThrowsAsync<IOException>(() =>
                    new SequentialOperation<ScriptExportRequest, ScriptExportOutcome>(exporter)
                        .ExecuteAsync(plan, cancellation.Token));
                Assert.Same(primary, actual);
            }
            Assert.Same(ScriptExportOperation.GetRetirement(primary), ScriptExportOperation.GetRetirement(actual));
            Assert.NotNull(ScriptExportOperation.GetRetirement(actual));
            Assert.Equal(2, calls);
            var published = Assert.Single(completed);
            Assert.Same(first, published.Input);
            Assert.True(published.Result.Success);
            Assert.Equal(TrgFile.Parse(sourcePath).ToJson(), await File.ReadAllTextAsync(first.OutputPath, token));
            Assert.Equal(Previous, await File.ReadAllBytesAsync(failedPath, token));
            Assert.Equal(LaterPrevious, await File.ReadAllBytesAsync(laterPath, token));
            Assert.False(actual.Data.Contains(ScriptExportOperation.PublishedResultDataKey));
            Assert.Equal(0, output.Attempts);
        }
        finally
        {
            if (ScriptExportOperation.GetRetirement(primary) is { } pending)
            {
                await pending.DisposeAsync();
            }
        }
        Assert.Equal((1, 1), (output.Attempts, output.Completed));
    }

    /// <summary>The same unmarked I/O failure still reports one recoverable result and admits the next real publication.</summary>
    [Fact]
    public async Task OrdinaryPublicationFailureKeepsRecoverableItemReporting()
    {
        using var fixture = new ScriptSourceScannerFixture();
        var token = TestContext.Current.CancellationToken;
        var sourcePath = await fixture.WriteFileAsync("source.trg", ScriptSourceScannerFixture.BuildTerminatorTrg(), token);
        var firstPath = await fixture.WriteFileAsync("first.json", Previous, token);
        var primary = new IOException("Ordinary recoverable publication failure.");
        var calls = 0;
        var exporter = new ScriptExportOperation((path, write, operationToken) =>
        {
            calls++;
            return calls == 1 ? Task.FromException<StagedStreamExportResult>(primary)
                : StagedStreamExport.WriteGeneratedAsync(path, write, overwrite: true, cancellationToken: operationToken);
        });
        var first = new ScriptExportRequest(new FileSystemAssetSource(sourcePath), ScriptAssetKind.Trg, firstPath);
        var later = first with { OutputPath = Path.Combine(fixture.DirectoryPath, "later.json") };
        var results = await new SequentialOperation<ScriptExportRequest, ScriptExportOutcome>(exporter).ExecuteAsync(
            new SequentialOperationRequest<ScriptExportRequest, ScriptExportOutcome>([first, later]), token);

        Assert.Equal(2, calls);
        Assert.Equal(new ScriptExportOutcome(false, primary.Message), results[0].Result);
        Assert.True(results[1].Result.Success);
        Assert.Null(ScriptExportOperation.GetRetirement(primary));
        Assert.Equal(Previous, await File.ReadAllBytesAsync(firstPath, token));
        Assert.Equal(TrgFile.Parse(sourcePath).ToJson(), await File.ReadAllTextAsync(later.OutputPath, token));
    }

    /// <summary>An independently thrown marked OCE remains the exact original exception and token, with no catch-created replacement.</summary>
    [Fact]
    public async Task MarkedPublisherCancellationKeepsOriginalIdentityAndToken()
    {
        using var fixture = new ScriptSourceScannerFixture();
        var token = TestContext.Current.CancellationToken;
        var sourcePath = await fixture.WriteFileAsync("source.trg", ScriptSourceScannerFixture.BuildTerminatorTrg(), token);
        using var independent = new CancellationTokenSource();
        await independent.CancelAsync();
        var owner = new BlendModelExporterRetirementTestOwner(() => ValueTask.CompletedTask);
        var primary = new OperationCanceledException("Original independent publisher cancellation.", independent.Token);
        primary.Data[StagedStreamExport.InputRetirementDataKey] = owner;
        var exporter = new ScriptExportOperation((_, _, _) => Task.FromException<StagedStreamExportResult>(primary));
        var request = new ScriptExportRequest(new FileSystemAssetSource(sourcePath), ScriptAssetKind.Trg,
            Path.Combine(fixture.DirectoryPath, "not-published.json"));
        try
        {
            var actual = await Assert.ThrowsAsync<OperationCanceledException>(() => exporter.ExecuteAsync(request, token));
            Assert.Same(primary, actual);
            Assert.Equal(independent.Token, actual.CancellationToken);
            Assert.False(actual.Data.Contains(ScriptExportOperation.ProcessingFailureDataKey));
            Assert.False(File.Exists(request.OutputPath));
            Assert.Equal(0, owner.Attempts);
        }
        finally
        {
            if (ScriptExportOperation.GetRetirement(primary) is { } pending)
            {
                await pending.DisposeAsync();
            }
        }
        Assert.Equal((1, 1), (owner.Attempts, owner.Completed));
    }

    /// <summary>The GUI's existing handled-capture pattern keeps one cached output/input owner ahead of the source through an explicit failed retry.</summary>
    /// <param name="cancel">Whether the handled exception links the original marked failure through requested cancellation.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HandledFailureRetiresOutputAndInputBeforeOriginalSource(bool cancel)
    {
        using var fixture = new ScriptSourceScannerFixture();
        var token = TestContext.Current.CancellationToken;
        var sourcePath = await fixture.WriteFileAsync("source.trg", ScriptSourceScannerFixture.BuildTerminatorTrg(), token);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        var events = new List<string>();
        var permitRetirement = false;
        var cleanup = new IOException("The same output still cannot retire.");
        var output = new BlendModelExporterRetirementTestOwner(() =>
        {
            events.Add("output");
            if (!permitRetirement)
            {
                throw cleanup;
            }
            return ValueTask.CompletedTask;
        });
        var input = new BlendModelExporterRetirementTestOwner(() =>
        {
            events.Add("input");
            return ValueTask.CompletedTask;
        });
        var source = new BlendModelExporterRetirementTestOwner(() =>
        {
            events.Add("source");
            return ValueTask.CompletedTask;
        });
        var primary = new IOException("Original script failure.");
        primary.Data[StagedStreamExport.OutputRetirementDataKey] = output;
        primary.Data[StagedStreamExport.InputRetirementDataKey] = input;
        var exporter = new ScriptExportOperation(async (_, _, _) =>
        {
            if (cancel)
            {
                await cancellation.CancelAsync();
            }
            throw primary;
        });
        var request = new ScriptExportRequest(new FileSystemAssetSource(sourcePath), ScriptAssetKind.Trg,
            Path.Combine(fixture.DirectoryPath, "not-published.json"));
        var reports = new List<Exception>();
        var workflow = RetainedWorkflowOperation.CreateBatchProjected(ScriptExportOperation.GetRetirement,
            static () => { }, reports.Add, static () => { }, Messages);
        Exception? handled = null;
        try
        {
            await workflow.RunAsync(() => MediaInputLease.Own(source), async () =>
            {
                var capture = workflow.CaptureInputFailure();
                try
                {
                    await exporter.ExecuteAsync(request, cancellation.Token);
                }
                catch (Exception failure)
                {
                    handled = failure;
                    capture(failure);
                    // Known aggregate capture may contain both identities; the completed owner must not be expanded twice.
                    capture(primary);
                }
            });
            Assert.NotNull(handled);
            Assert.Same(ScriptExportOperation.GetRetirement(primary), ScriptExportOperation.GetRetirement(handled));
            Assert.Empty(reports);
            Assert.Empty(events);
            await Assert.ThrowsAsync<AggregateException>(() => workflow.RetryRetainedInputsAsync());
            Assert.Equal((1, 0, 0, 0), (output.Attempts, output.Completed, input.Attempts, source.Attempts));

            permitRetirement = true;
            await workflow.RetryRetainedInputsAsync();
            Assert.Equal((2, 1, 1, 1), (output.Attempts, output.Completed, input.Completed, source.Completed));
            Assert.Collection(events, value => Assert.Equal("output", value), value => Assert.Equal("output", value),
                value => Assert.Equal("input", value), value => Assert.Equal("source", value));
        }
        finally
        {
            permitRetirement = true;
            await workflow.DisposeAsync();
        }
        Assert.Equal((2, 1, 1), (output.Attempts, input.Attempts, source.Attempts));
    }

    /// <summary>The actual default command pipeline normalizes the error while the existing holder retains and retries before another action reads a source.</summary>
    /// <param name="cancel">Whether the original marked failure is carried by the legacy requested-token OCE.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DefaultInvocationRetainsScriptOwnerBeforeLaterSourceAdmission(bool cancel)
    {
        using var fixture = new ScriptSourceScannerFixture();
        var token = TestContext.Current.CancellationToken;
        var sourcePath = await fixture.WriteFileAsync("source.trg", ScriptSourceScannerFixture.BuildTerminatorTrg(), token);
        var laterPath = await fixture.WriteFileAsync("later.trg", ScriptSourceScannerFixture.BuildTerminatorTrg(), token);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        var permitRetirement = false;
        var output = new BlendModelExporterRetirementTestOwner(() =>
        {
            if (!permitRetirement)
            {
                throw new IOException("Pending output cannot retire yet.");
            }
            return ValueTask.CompletedTask;
        });
        var primary = new IOException("Original marked script publication failure.");
        primary.Data[StagedStreamExport.OutputRetirementDataKey] = output;
        var exporter = new ScriptExportOperation(async (_, _, _) =>
        {
            if (cancel)
            {
                await cancellation.CancelAsync();
            }
            throw primary;
        });
        var request = new ScriptExportRequest(new FileSystemAssetSource(sourcePath), ScriptAssetKind.Trg,
            Path.Combine(fixture.DirectoryPath, "not-published.json"));
        var actions = 0;
        var laterReads = 0;
        Exception? observed = null;
        CancellationToken deliveredToken = default;
        var command = new Command("script-retirement");
        command.SetAction(async (_, operationToken) =>
        {
            actions++;
            if (actions == 1)
            {
                deliveredToken = operationToken;
                try
                {
                    await exporter.ExecuteAsync(request, operationToken);
                }
                catch (Exception failure)
                {
                    observed = failure;
                    throw;
                }
            }
            Assert.Equal(1, output.Completed);
            Assert.Equal(ScriptSourceScannerFixture.BuildTerminatorTrg(), await File.ReadAllBytesAsync(laterPath, operationToken));
            laterReads++;
            return 17;
        });
        MeshExportCliOptions.RetainPendingRetirements(command);
        using var errorText = new StringWriter(CultureInfo.InvariantCulture);
        var configuration = new InvocationConfiguration { Error = errorText, Output = TextWriter.Null };
        try
        {
            Assert.Equal(1, await command.Parse([]).InvokeAsync(configuration, cancellation.Token));
            Assert.NotNull(observed);
            if (cancel)
            {
                var canceled = Assert.IsType<OperationCanceledException>(observed);
                Assert.Equal(deliveredToken, canceled.CancellationToken);
                Assert.Same(primary, canceled.Data[ScriptExportOperation.ProcessingFailureDataKey]);
            }
            else
            {
                Assert.Same(primary, observed);
                Assert.Contains(primary.Message, errorText.ToString(), StringComparison.Ordinal);
            }
            Assert.Equal((0, 1, 0), (output.Attempts, actions, laterReads));
            Assert.Equal(1, await command.Parse([]).InvokeAsync(configuration, token));
            Assert.Equal((1, 1, 0), (output.Attempts, actions, laterReads));

            permitRetirement = true;
            Assert.Equal(17, await command.Parse([]).InvokeAsync(configuration, token));
            Assert.Equal((2, 1, 2, 1), (output.Attempts, output.Completed, actions, laterReads));
            Assert.Equal(17, await command.Parse([]).InvokeAsync(configuration, token));
            Assert.Equal((2, 3, 2), (output.Attempts, actions, laterReads));
        }
        finally
        {
            permitRetirement = true;
            if (ScriptExportOperation.GetRetirement(primary) is { } pending)
            {
                await pending.DisposeAsync();
            }
        }
    }

    /// <summary>Raw staging markers from unrelated command actions do not enter the script operation's completed-owner projection.</summary>
    [Fact]
    public async Task UnrelatedRawStageDoesNotAcquireAnotherScriptOwner()
    {
        var output = new BlendModelExporterRetirementTestOwner(() => ValueTask.CompletedTask);
        var primary = new IOException("An unrelated command owns this stage.");
        primary.Data[StagedStreamExport.OutputRetirementDataKey] = output;
        var actions = 0;
        var command = new Command("unrelated-stage");
        command.SetAction((_, _) =>
        {
            actions++;
            return actions == 1 ? Task.FromException<int>(primary) : Task.FromResult(17);
        });
        MeshExportCliOptions.RetainPendingRetirements(command);
        using var errorText = new StringWriter(CultureInfo.InvariantCulture);
        var configuration = new InvocationConfiguration { Error = errorText, Output = TextWriter.Null };
        try
        {
            Assert.Equal(1, await command.Parse([]).InvokeAsync(configuration, TestContext.Current.CancellationToken));
            Assert.Null(ScriptExportOperation.GetRetirement(primary));
            Assert.Equal(17, await command.Parse([]).InvokeAsync(configuration, TestContext.Current.CancellationToken));
            Assert.Equal((0, 2), (output.Attempts, actions));
        }
        finally
        {
            await output.DisposeAsync();
        }
    }
}
