using System.IO.Compression;
using NeversoftMultitool.Core.Formats.Archives;

namespace NeversoftMultitool.Tests.Core.Formats.Archives;

/// <summary>Checks exact ZIP cursor ownership across listing, queued extraction, cancellation and retirement.</summary>
public sealed class RetainedZipInputTests : IDisposable
{
    private static readonly byte[] FirstPayload = [10, 20, 30, 40];
    private static readonly byte[] SecondPayload = [50, 60, 70];
    private readonly string _outputRoot;
    private readonly string _directory;

    /// <summary>Creates only this test's synthetic output beneath the repository's TestOutput directory.</summary>
    public RetainedZipInputTests()
    {
        DirectoryInfo? repository = new(AppContext.BaseDirectory);
        while (repository != null && !File.Exists(Path.Combine(repository.FullName, "NeversoftMultitool.slnx")))
        {
            repository = repository.Parent;
        }
        if (repository == null)
        {
            throw new DirectoryNotFoundException("Cannot locate the NeversoftMultitool test checkout.");
        }
        _outputRoot = Path.Combine(repository.FullName, "TestOutput");
        _directory = Path.Combine(_outputRoot, "retained-zip-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
    }

    /// <summary>Listing and extraction use the owned cursor even when its naming path never existed.</summary>
    [Fact]
    public async Task OriginalCursorExtractsWithoutReopeningNamingPath()
    {
        var bytes = CreateArchive();
        var stream = new RetainedZipRetirementStream(bytes);
        var inputPath = Path.Combine(_directory, "missing.tex.zip.wpc");
        await using var input = new RetainedArchiveInput(stream, inputPath, ArchiveExtractionFormat.Zip);
        Assert.Throws<InvalidOperationException>(() => input.AcquireExtractionLease());
        Assert.True(input.TryLoadListing(TestContext.Current.CancellationToken));
        Assert.Equal(inputPath, input.InputPath);
        Assert.Collection(input.Entries,
            first => Assert.Equal("first.bin", first.Name),
            second => Assert.Equal("second.bin", second.Name));
        await using var lease = input.AcquireExtractionLease();
        var output = Path.Combine(_directory, "output");
        var result = ArchiveExtractionOperation.Execute(new ArchiveExtractionRequest(inputPath, output,
            ArchiveExtractionFormat.Zip, input.Entries.Count, RetainedInput: lease), TestContext.Current.CancellationToken);

        Assert.Equal(2, result.ProcessedEntryCount);
        Assert.False(File.Exists(inputPath));
        Assert.Equal(FirstPayload, await File.ReadAllBytesAsync(
            Path.Combine(output, "missing.tex.zip", "first.bin"), TestContext.Current.CancellationToken));
        Assert.Equal(SecondPayload, await File.ReadAllBytesAsync(
            Path.Combine(output, "missing.tex.zip", "second.bin"), TestContext.Current.CancellationToken));
        Assert.Equal(bytes, stream.ToArray());
        Assert.Equal(0, stream.ReleaseAttempts);
    }

    /// <summary>Root retirement rejects new jobs while an admitted job retains the original source through its callbacks.</summary>
    [Fact]
    public async Task ReleasedRootPreservesExistingJobAndRejectsNewAdmission()
    {
        var stream = new RetainedZipRetirementStream(CreateArchive());
        await using var input = new RetainedArchiveInput(stream, "fixture.zip", ArchiveExtractionFormat.Zip);
        Assert.True(input.TryLoadListing(TestContext.Current.CancellationToken));
        await using var lease = input.AcquireExtractionLease();
        await input.DisposeAsync();
        Assert.Throws<ObjectDisposedException>(() => input.AcquireExtractionLease());
        var callbacks = 0;
        var result = ArchiveExtractionOperation.Execute(new ArchiveExtractionRequest(input.InputPath, _directory,
            ArchiveExtractionFormat.Zip, 2, (_, _) =>
            {
                Assert.True(stream.CanRead);
                Assert.Equal(0, stream.ReleaseAttempts);
                callbacks++;
            }, lease), TestContext.Current.CancellationToken);

        Assert.Equal(2, result.ProcessedEntryCount);
        Assert.Equal(2, callbacks);
        await lease.DisposeAsync();
        Assert.False(stream.CanRead);
        Assert.Equal(1, stream.ReleaseAttempts);
    }

    /// <summary>Original entry-boundary cancellation survives ownership transfer, including final-callback success.</summary>
    /// <param name="cancelAfter">Zero cancels before dispatch; one or two cancels from that completed entry's callback.</param>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task CancellationPreservesConfirmedOutputsAndRetirement(int cancelAfter)
    {
        var stream = new RetainedZipRetirementStream(CreateArchive());
        await using var input = new RetainedArchiveInput(stream, "fixture.zip", ArchiveExtractionFormat.Zip);
        Assert.True(input.TryLoadListing(TestContext.Current.CancellationToken));
        await using var lease = input.AcquireExtractionLease();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        if (cancelAfter == 0)
        {
            await cancellation.CancelAsync();
        }
        var callbacks = 0;
        var request = new ArchiveExtractionRequest(input.InputPath, _directory, ArchiveExtractionFormat.Zip, 2,
            (current, _) =>
            {
                callbacks++;
                if (current == cancelAfter)
                {
                    cancellation.Cancel();
                }
            }, lease);
        if (cancelAfter < 2)
        {
            var failure = Assert.Throws<OperationCanceledException>(() =>
                ArchiveExtractionOperation.Execute(request, cancellation.Token));
            Assert.Equal(cancellation.Token, failure.CancellationToken);
        }
        else
        {
            Assert.Equal(2, ArchiveExtractionOperation.Execute(request, cancellation.Token).ProcessedEntryCount);
        }
        Assert.Equal(cancelAfter, callbacks);
        Assert.Equal(cancelAfter > 0, File.Exists(Path.Combine(_directory, "fixture", "first.bin")));
        Assert.Equal(cancelAfter == 2, File.Exists(Path.Combine(_directory, "fixture", "second.bin")));
        await input.DisposeAsync();
        await lease.DisposeAsync();
        Assert.False(stream.CanRead);
        Assert.Equal(1, stream.ReleaseAttempts);
    }

    /// <summary>Another format or naming path cannot silently use a retained cursor belonging to a different request.</summary>
    [Fact]
    public async Task MismatchedRequestsRejectBeforeOutputAndKeepLeaseUsable()
    {
        var stream = new RetainedZipRetirementStream(CreateArchive());
        await using var input = new RetainedArchiveInput(stream, "fixture.zip", ArchiveExtractionFormat.Zip);
        Assert.True(input.TryLoadListing(TestContext.Current.CancellationToken));
        await using var lease = input.AcquireExtractionLease();
        var output = Path.Combine(_directory, "output");
        var request = new ArchiveExtractionRequest(input.InputPath, output, ArchiveExtractionFormat.Zip, 2,
            RetainedInput: lease);
        Assert.Throws<ArgumentException>(() => ArchiveExtractionOperation.Execute(
            request with { InputPath = "different.zip" }, TestContext.Current.CancellationToken));
        Assert.Throws<ArgumentException>(() => ArchiveExtractionOperation.Execute(
            request with { Format = ArchiveExtractionFormat.Wad }, TestContext.Current.CancellationToken));
        Assert.False(Directory.Exists(output));
        Assert.Equal(2, ArchiveExtractionOperation.Execute(request, TestContext.Current.CancellationToken).ProcessedEntryCount);
        Assert.Equal(0, stream.ReleaseAttempts);
    }

    /// <summary>Rejected and malformed inputs never admit extraction and still retire their original owned stream.</summary>
    /// <param name="malformedZip">Whether the header identifies ZIP but declares an unsupported compression method.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnsuccessfulListingKeepsAdmissionClosedAndCleanupAvailable(bool malformedZip)
    {
        var bytes = new byte[30];
        if (malformedZip)
        {
            bytes[0] = 0x50;
            bytes[1] = 0x4B;
            bytes[2] = 0x03;
            bytes[3] = 0x04;
            bytes[8] = 99;
        }
        var stream = new RetainedZipRetirementStream(bytes);
        await using var input = new RetainedArchiveInput(stream, "failed.zip", ArchiveExtractionFormat.Zip);
        if (malformedZip)
        {
            Assert.Throws<InvalidDataException>(() => input.TryLoadListing(TestContext.Current.CancellationToken));
        }
        else
        {
            Assert.False(input.TryLoadListing(TestContext.Current.CancellationToken));
        }
        Assert.Throws<InvalidOperationException>(() => input.AcquireExtractionLease());
        Assert.Equal(0, stream.ReleaseAttempts);
        await input.DisposeAsync();
        Assert.False(stream.CanRead);
        Assert.Equal(1, stream.ReleaseAttempts);
    }

    /// <summary>Two admitted jobs serialize the cursor and callbacks, with lease retirement waiting for active work.</summary>
    [Fact]
    public async Task OverlappingJobsAndRetirementWaitForActiveCallback()
    {
        var token = TestContext.Current.CancellationToken;
        var stream = new RetainedZipRetirementStream(CreateArchive());
        await using var input = new RetainedArchiveInput(stream, "fixture.zip", ArchiveExtractionFormat.Zip);
        Assert.True(input.TryLoadListing(token));
        await using var firstLease = input.AcquireExtractionLease();
        await using var secondLease = input.AcquireExtractionLease();
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondCallback = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstCallbacks = 0;
        var secondCallbacks = 0;
        var first = Task.Run(() => ArchiveExtractionOperation.Execute(new ArchiveExtractionRequest(input.InputPath,
            Path.Combine(_directory, "first"), ArchiveExtractionFormat.Zip, 2, (_, _) =>
            {
                firstCallbacks++;
                if (firstCallbacks == 1)
                {
                    entered.TrySetResult();
                    Assert.True(release.Wait(TimeSpan.FromSeconds(10), token));
                }
            }, firstLease), token), token);
        Task<ArchiveExtractionResult>? second = null;
        Task? retirement = null;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
            second = Task.Run(() =>
            {
                secondStarted.TrySetResult();
                return ArchiveExtractionOperation.Execute(new ArchiveExtractionRequest(input.InputPath,
                    Path.Combine(_directory, "second"), ArchiveExtractionFormat.Zip, 2, (_, _) =>
                    {
                        Assert.Equal(2, firstCallbacks);
                        secondCallbacks++;
                        secondCallback.TrySetResult();
                    }, secondLease), token);
            }, token);
            await secondStarted.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
            retirement = firstLease.DisposeAsync().AsTask();
            Assert.False(retirement.IsCompleted);
            await Assert.ThrowsAsync<TimeoutException>(() =>
                secondCallback.Task.WaitAsync(TimeSpan.FromMilliseconds(100), token));
            Assert.Equal(0, stream.ReleaseAttempts);
        }
        finally
        {
            release.Set();
            await Task.WhenAll(first, second ?? Task.FromResult(new ArchiveExtractionResult(0)),
                retirement ?? Task.CompletedTask).WaitAsync(TimeSpan.FromSeconds(10), token);
        }
        Assert.Equal(2, (await first).ProcessedEntryCount);
        Assert.Equal(2, secondCallbacks);
        Assert.Equal(FirstPayload, await File.ReadAllBytesAsync(
            Path.Combine(_directory, "second", "fixture", "first.bin"), token));
        await input.DisposeAsync();
        Assert.Equal(0, stream.ReleaseAttempts);
        await secondLease.DisposeAsync();
        Assert.Equal(1, stream.ReleaseAttempts);
    }

    /// <summary>The final job retains failed stream retirement for retry without releasing it through the former root.</summary>
    [Fact]
    public async Task FailedFinalRetirementRemainsWithSameLeaseForRetry()
    {
        var stream = new RetainedZipRetirementStream(CreateArchive(), failures: 1);
        await using var input = new RetainedArchiveInput(stream, "fixture.zip", ArchiveExtractionFormat.Zip);
        Assert.True(input.TryLoadListing(TestContext.Current.CancellationToken));
        await using var lease = input.AcquireExtractionLease();
        await input.DisposeAsync();

        var failure = await Assert.ThrowsAsync<IOException>(async () => await lease.DisposeAsync());
        Assert.Same(stream.Failure, failure);
        Assert.True(stream.CanRead);
        Assert.Equal(1, stream.ReleaseAttempts);
        await input.DisposeAsync();
        Assert.Equal(1, stream.ReleaseAttempts);
        Assert.Throws<ObjectDisposedException>(() => ArchiveExtractionOperation.Execute(
            new ArchiveExtractionRequest(input.InputPath, _directory, ArchiveExtractionFormat.Zip, 2,
                RetainedInput: lease), TestContext.Current.CancellationToken));
        await lease.DisposeAsync();
        Assert.False(stream.CanRead);
        Assert.Equal(2, stream.ReleaseAttempts);
    }

    /// <summary>Builds independent stored and deflated records through the framework ZIP writer.</summary>
    /// <returns>Small complete ZIP bytes used only by this test class.</returns>
    private static byte[] CreateArchive()
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            using (var first = archive.CreateEntry("first.bin", CompressionLevel.NoCompression).Open())
            {
                first.Write(FirstPayload);
            }
            using (var second = archive.CreateEntry("second.bin", CompressionLevel.Optimal).Open())
            {
                second.Write(SecondPayload);
            }
        }
        return stream.ToArray();
    }

    /// <summary>Removes only this test's bounded directory after its owned inputs have retired.</summary>
    public void Dispose() => TestDirectoryCleanup.Delete(_directory, _outputRoot, "retained-zip-");

}
