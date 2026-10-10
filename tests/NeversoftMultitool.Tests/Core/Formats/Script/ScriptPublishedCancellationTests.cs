using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Script;
using NeversoftMultitool.Core.Formats.Trg;
using Slfx77.Multitool.Core.Operations;

namespace NeversoftMultitool.Tests.Core.Formats.Script;

/// <summary>Exercises real parsing and staged publication at deterministic cancellation boundaries without a substitute writer.</summary>
public sealed class ScriptPublishedCancellationTests
{
    /// <summary>The actual publisher's return proves output replacement even when the unchanged post-write check cancels its ordinary result.</summary>
    [Fact]
    public async Task PostPublicationCancellationCarriesActualWriterReceiptAndExactOccurrence()
    {
        using var fixture = new ScriptSourceScannerFixture();
        var testToken = TestContext.Current.CancellationToken;
        var sourcePath = await fixture.WriteFileAsync("source.trg", ScriptSourceScannerFixture.BuildTerminatorTrg(), testToken);
        var outputPath = await fixture.WriteFileAsync("output.json", "previous output"u8.ToArray(), testToken);
        var request = new ScriptExportRequest(new FileSystemAssetSource(sourcePath), ScriptAssetKind.Trg, outputPath);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(testToken);
        StagedStreamExportResult? publication = null;
        var operation = new ScriptExportOperation(async (path, write, token) =>
        {
            Assert.Equal(cancellation.Token, token);
            publication = await StagedStreamExport.WriteGeneratedAsync(path, write, overwrite: true, cancellationToken: token);
            await cancellation.CancelAsync();
            return publication;
        });

        var error = await Assert.ThrowsAsync<OperationCanceledException>(() => operation.ExecuteAsync(request, cancellation.Token));

        Assert.Equal(cancellation.Token, error.CancellationToken);
        var receipt = Assert.IsType<ScriptExportPublishedResult>(error.Data[ScriptExportOperation.PublishedResultDataKey]);
        Assert.Same(request, receipt.Request);
        Assert.True(receipt.Outcome.Success);
        Assert.Same(publication, receipt.Publication);
        var actual = await File.ReadAllBytesAsync(outputPath, testToken);
        Assert.Equal(actual.LongLength, receipt.Publication.BytesWritten);
        Assert.Equal(TrgFile.Parse(sourcePath).ToJson(), await File.ReadAllTextAsync(outputPath, testToken));
        var equalOccurrence = request with { };
        var confirmed = ScriptExportPublishedResult.TryGetConfirmedItem(error, [equalOccurrence, request]);
        Assert.NotNull(confirmed);
        Assert.Equal(1, confirmed.Index);
        Assert.Same(request, confirmed.Input);
        Assert.Same(receipt.Outcome, confirmed.Result);
        Assert.Null(ScriptExportPublishedResult.TryGetConfirmedItem(error, [equalOccurrence]));
        Assert.Empty(Directory.EnumerateFiles(fixture.DirectoryPath, ".multitool-export-*.tmp"));
        Assert.Contains(nameof(ScriptExportOperation.ExecuteAsync), error.StackTrace!);
    }

    /// <summary>A canceled real prepublication boundary keeps a pre-existing destination and carries no publication confirmation.</summary>
    [Fact]
    public async Task PrePublicationCancellationPreservesExistingOutputWithoutReceipt()
    {
        using var fixture = new ScriptSourceScannerFixture();
        var testToken = TestContext.Current.CancellationToken;
        var sourcePath = await fixture.WriteFileAsync("source.trg", ScriptSourceScannerFixture.BuildTerminatorTrg(), testToken);
        var original = "keep pre-existing bytes"u8.ToArray();
        var outputPath = await fixture.WriteFileAsync("output.json", original, testToken);
        var request = new ScriptExportRequest(new FileSystemAssetSource(sourcePath), ScriptAssetKind.Trg, outputPath);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(testToken);
        var operation = new ScriptExportOperation((path, write, token) =>
            StagedStreamExport.WriteGeneratedAsync(path, write, overwrite: true,
                validateBeforePublish: cancellation.Cancel, cancellationToken: token));

        var error = await Assert.ThrowsAsync<OperationCanceledException>(() => operation.ExecuteAsync(request, cancellation.Token));

        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.False(error.Data.Contains(ScriptExportOperation.PublishedResultDataKey));
        Assert.Null(ScriptExportPublishedResult.TryGetConfirmedItem(error, [request]));
        Assert.Equal(original, await File.ReadAllBytesAsync(outputPath, testToken));
        Assert.Empty(Directory.EnumerateFiles(fixture.DirectoryPath, ".multitool-export-*.tmp"));
    }

    /// <summary>The actual runner retains zero completion callbacks while its canceled exporter provides one separately confirmed row.</summary>
    [Fact]
    public async Task ActualBatchKeepsLegacyCanceledCountsAndSkipsLaterExport()
    {
        using var fixture = new ScriptSourceScannerFixture();
        var testToken = TestContext.Current.CancellationToken;
        var sourcePath = await fixture.WriteFileAsync("source.trg", ScriptSourceScannerFixture.BuildTerminatorTrg(), testToken);
        var first = new ScriptExportRequest(new FileSystemAssetSource(sourcePath), ScriptAssetKind.Trg,
            Path.Combine(fixture.DirectoryPath, "first.json"));
        var later = first with { OutputPath = Path.Combine(fixture.DirectoryPath, "later.json") };
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(testToken);
        var publisherCalls = 0;
        var observed = new List<SequentialOperationItemResult<ScriptExportRequest, ScriptExportOutcome>>();
        var exporter = new ScriptExportOperation(async (path, write, token) =>
        {
            publisherCalls++;
            var result = await StagedStreamExport.WriteGeneratedAsync(path, write, overwrite: true, cancellationToken: token);
            await cancellation.CancelAsync();
            return result;
        });
        var plan = new SequentialOperationRequest<ScriptExportRequest, ScriptExportOutcome>([first, later], completed: observed.Add);

        var error = await Assert.ThrowsAsync<OperationCanceledException>(() =>
            new SequentialOperation<ScriptExportRequest, ScriptExportOutcome>(exporter).ExecuteAsync(plan, cancellation.Token));

        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.Equal(1, publisherCalls);
        Assert.Empty(observed);
        Assert.False(error.Data.Contains(SequentialOperation<ScriptExportRequest, ScriptExportOutcome>.ReturnedResultDataKey));
        var confirmed = ScriptExportPublishedResult.TryGetConfirmedItem(error, plan.Items);
        Assert.NotNull(confirmed);
        Assert.Equal(0, confirmed.Index);
        Assert.True(confirmed.Result.Success);
        Assert.False(File.Exists(later.OutputPath));
        Assert.Equal(TrgFile.Parse(sourcePath).ToJson(), await File.ReadAllTextAsync(first.OutputPath, testToken));
    }
}
