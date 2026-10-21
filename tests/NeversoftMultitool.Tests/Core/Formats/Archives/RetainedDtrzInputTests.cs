using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Tests.Core.BinaryIO;
using NeversoftMultitool.Tests.Core.Formats.Audio;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Tests.Core.Formats.Archives;

/// <summary>Checks DTRZ source identity and Shared lease/failed-prerequisite ownership at the retained adapter.</summary>
public sealed class RetainedDtrzInputTests
{
    private static readonly byte[] FirstPayload = [1, 2, 3];
    private static readonly byte[] SecondPayload = [4, 8, 15, 16];

    /// <summary>The admitted cursor supplies listing and export even when its naming path is absent or later replaced.</summary>
    /// <param name="replaceNamingPath">Whether an unrelated valid archive appears at the naming path after listing.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OriginalCursorSurvivesAbsentOrReplacedNamingPath(bool replaceNamingPath)
    {
        using var directory = new AudioConversionTestDirectory();
        var fixture = DtrzStreamExtractionTests.Build(
            ("First.BMP", (uint)FirstPayload.Length, stream => stream.Write(FirstPayload)),
            ("second.bin", (uint)SecondPayload.Length, stream => stream.Write(SecondPayload)));
        var source = new DtrzExtractionTestStream(fixture.Data) { Position = 3 };
        var namingPath = Path.Combine(directory.Path, "game_data.dz");
        await using var input = new RetainedArchiveInput(source, namingPath, ArchiveExtractionFormat.Dtrz);
        Assert.Throws<InvalidOperationException>(() => input.AcquireExtractionLease());
        Assert.True(input.TryLoadListing(TestContext.Current.CancellationToken));
        Assert.Equal(3, source.Position);
        Assert.Equal("DTRZ", input.FormatLabel);
        Assert.Empty(input.CompanionPaths);
        Assert.Collection(input.Entries,
            first =>
            {
                Assert.Equal("First.BMP", first.Name);
                Assert.Equal("boards", first.Directory);
            },
            second => Assert.Equal("second.bin", second.Name));
        var listed = input.Entries;
        var reads = source.BytesRead;
        Assert.True(input.TryLoadListing(TestContext.Current.CancellationToken));
        Assert.Same(listed, input.Entries);
        Assert.Equal(reads, source.BytesRead);
        if (replaceNamingPath)
        {
            var replacement = DtrzStreamExtractionTests.Build(
                ("replacement.bin", 1, stream => stream.WriteByte(99)));
            await File.WriteAllBytesAsync(namingPath, replacement.Data, TestContext.Current.CancellationToken);
        }
        await using var lease = input.AcquireExtractionLease();
        var output = Path.Combine(directory.Path, "output");
        var progress = new List<(int Current, int Total)>();
        var request = new ArchiveExtractionRequest(namingPath, output, ArchiveExtractionFormat.Dtrz, 2,
            (current, total) =>
            {
                Assert.False(source.Closed);
                Assert.True(File.Exists(MemberPath(output, current == 1 ? "First.BMP" : "second.bin")));
                progress.Add((current, total));
            }, lease);

        var result = ArchiveExtractionOperation.Execute(request, TestContext.Current.CancellationToken);

        Assert.Equal(2, result.ProcessedEntryCount);
        Assert.Equal(replaceNamingPath, File.Exists(namingPath));
        Assert.Equal(FirstPayload, await File.ReadAllBytesAsync(MemberPath(output, "First.BMP"),
            TestContext.Current.CancellationToken));
        Assert.Equal(SecondPayload, await File.ReadAllBytesAsync(MemberPath(output, "second.bin"),
            TestContext.Current.CancellationToken));
        Assert.False(File.Exists(MemberPath(output, "replacement.bin")));
        Assert.Collection(progress,
            first => Assert.Equal((1, 2), first),
            second => Assert.Equal((2, 2), second));
        Assert.Equal(0, source.DisposeAttempts);
    }

    /// <summary>A previously admitted job survives root retirement and holds the original cursor through its last callback.</summary>
    [Fact]
    public async Task AdmittedLeaseSurvivesRootRetirementAndRejectsNewJobs()
    {
        using var directory = new AudioConversionTestDirectory();
        var fixture = DtrzStreamExtractionTests.Build(
            ("one.bin", (uint)FirstPayload.Length, stream => stream.Write(FirstPayload)));
        var source = new DtrzExtractionTestStream(fixture.Data);
        await using var input = new RetainedArchiveInput(source,
            Path.Combine(directory.Path, "game_data.dz"), ArchiveExtractionFormat.Dtrz);
        Assert.True(input.TryLoadListing(TestContext.Current.CancellationToken));
        await using var lease = input.AcquireExtractionLease();

        await input.DisposeAsync();

        Assert.Throws<ObjectDisposedException>(() => input.AcquireExtractionLease());
        Assert.Throws<ObjectDisposedException>(() => input.TryLoadListing(TestContext.Current.CancellationToken));
        Assert.False(source.Closed);
        var callbacks = 0;
        var output = Path.Combine(directory.Path, "output");
        var result = ArchiveExtractionOperation.Execute(new ArchiveExtractionRequest(input.InputPath, output,
            ArchiveExtractionFormat.Dtrz, 1, (_, _) =>
            {
                callbacks++;
                Assert.False(source.Closed);
                Assert.Equal(0, source.DisposeAttempts);
            }, lease), TestContext.Current.CancellationToken);
        Assert.Equal(1, result.ProcessedEntryCount);
        Assert.Equal(1, callbacks);
        Assert.Equal(FirstPayload, await File.ReadAllBytesAsync(MemberPath(output, "one.bin"),
            TestContext.Current.CancellationToken));

        await lease.DisposeAsync();

        Assert.True(source.Closed);
        Assert.Equal(1, source.DisposeAttempts);
        Assert.Throws<ObjectDisposedException>(() => ArchiveExtractionOperation.Execute(
            new ArchiveExtractionRequest(input.InputPath, output, ArchiveExtractionFormat.Dtrz, 1,
                RetainedInput: lease), TestContext.Current.CancellationToken));
    }

    /// <summary>Cancellation inside a member's real source read publishes nothing and leaves the admitted lease usable.</summary>
    [Fact]
    public async Task CancellationDuringMemberCaptureDoesNotPublishAndLeaseCanRetry()
    {
        using var directory = new AudioConversionTestDirectory();
        var expected = new byte[128 * 1024];
        new Random(1901).NextBytes(expected);
        var fixture = DtrzStreamExtractionTests.Build(
            ("one.bin", (uint)expected.Length, stream => stream.Write(expected)));
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var armed = false;
        DtrzExtractionTestStream? observed = null;
        var source = new DtrzExtractionTestStream(fixture.Data)
        {
            AfterRead = () =>
            {
                if (armed && observed!.Position > fixture.PayloadOffsets[0])
                {
                    cancellation.Cancel();
                }
            }
        };
        observed = source;
        await using var input = new RetainedArchiveInput(source,
            Path.Combine(directory.Path, "game_data.dz"), ArchiveExtractionFormat.Dtrz);
        Assert.True(input.TryLoadListing(TestContext.Current.CancellationToken));
        await using var lease = input.AcquireExtractionLease();
        var output = Path.Combine(directory.Path, "canceled");
        var callbacks = 0;
        armed = true;

        var failure = Assert.Throws<OperationCanceledException>(() => ArchiveExtractionOperation.Execute(
            new ArchiveExtractionRequest(input.InputPath, output, ArchiveExtractionFormat.Dtrz, 1,
                (_, _) => callbacks++, lease), cancellation.Token));

        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.True(cancellation.IsCancellationRequested);
        Assert.Equal(0, callbacks);
        Assert.False(Directory.Exists(output));
        Assert.False(source.Closed);
        Assert.Equal(0, source.DisposeAttempts);
        armed = false;
        var retryOutput = Path.Combine(directory.Path, "retry");
        var retry = ArchiveExtractionOperation.Execute(new ArchiveExtractionRequest(input.InputPath, retryOutput,
            ArchiveExtractionFormat.Dtrz, 1, RetainedInput: lease), TestContext.Current.CancellationToken);
        Assert.Equal(1, retry.ProcessedEntryCount);
        Assert.Equal(expected, await File.ReadAllBytesAsync(MemberPath(retryOutput, "one.bin"),
            TestContext.Current.CancellationToken));
        Assert.InRange(source.MaximumRequestedBytes, 1, 64 * 1024);
    }

    /// <summary>The retained adapter keeps marked failed prerequisites ahead of both root and child source release.</summary>
    /// <param name="duringExtraction">Whether the marked original read fails in a member rather than during listing.</param>
    /// <remarks>
    ///     This injects the existing Shared retirement marker into an original source failure to test the consumer's
    ///     retention seam. DtrzStreamExtractionTests independently checks actual generated-snapshot marker promotion.
    /// </remarks>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedPrerequisiteKeepsPrimaryExceptionAndRetriesBeforeSourceRelease(bool duringExtraction)
    {
        using var directory = new AudioConversionTestDirectory();
        var fixture = DtrzStreamExtractionTests.Build(
            ("one.bin", (uint)FirstPayload.Length, stream => stream.Write(FirstPayload)));
        var primary = new IOException("original DTRZ read failure");
        var cleanupFailure = new IOException("DTRZ prerequisite cleanup failed once");
        var order = new List<string>();
        DtrzExtractionTestStream? observed = null;
        var attempts = 0;
        var prerequisite = new TransactionalOutputRetirementTestOwner(() =>
        {
            Assert.False(observed!.Closed);
            order.Add("prerequisite");
            attempts++;
            if (attempts == 1)
            {
                throw cleanupFailure;
            }
            return ValueTask.CompletedTask;
        });
        primary.Data[StreamingMediaProcess.RetirementDataKey] = prerequisite;
        var source = new DtrzExtractionTestStream(fixture.Data)
        {
            ReadFailure = primary,
            FailureOffset = duringExtraction ? fixture.PayloadOffsets[0] : 0,
            BeforeDispose = () =>
            {
                Assert.Equal(1, prerequisite.CompletedRetirements);
                order.Add("source");
            }
        };
        observed = source;
        await using var input = new RetainedArchiveInput(source,
            Path.Combine(directory.Path, "game_data.dz"), ArchiveExtractionFormat.Dtrz);
        if (duringExtraction)
        {
            Assert.True(input.TryLoadListing(TestContext.Current.CancellationToken));
        }
        await using var lease = duringExtraction ? input.AcquireExtractionLease() : null;
        var output = Path.Combine(directory.Path, "output");
        IOException actual;
        if (lease is { } job)
        {
            actual = Assert.Throws<IOException>(() => ArchiveExtractionOperation.Execute(
                new ArchiveExtractionRequest(input.InputPath, output, ArchiveExtractionFormat.Dtrz, 1,
                    RetainedInput: job), TestContext.Current.CancellationToken));
        }
        else
        {
            actual = Assert.Throws<IOException>(() => input.TryLoadListing(TestContext.Current.CancellationToken));
            Assert.Throws<InvalidOperationException>(() => input.AcquireExtractionLease());
        }
        Assert.Same(primary, actual);
        Assert.IsAssignableFrom<IAsyncDisposable>(actual.Data["RetainedArchiveInput.DtrzRetirement"]);
        Assert.Empty(order);
        Assert.False(Directory.Exists(output));
        IOException retirementFailure;
        if (lease is { } admitted)
        {
            retirementFailure = await Assert.ThrowsAsync<IOException>(async () => await admitted.DisposeAsync());
        }
        else
        {
            retirementFailure = await Assert.ThrowsAsync<IOException>(async () => await input.DisposeAsync());
        }
        Assert.Same(cleanupFailure, retirementFailure);
        Assert.Equal(1, prerequisite.Attempts);
        Assert.Equal(0, prerequisite.CompletedRetirements);
        Assert.Equal("prerequisite", Assert.Single(order));
        Assert.False(source.Closed);
        Assert.Equal(0, source.DisposeAttempts);

        await input.DisposeAsync();

        Assert.Equal(2, prerequisite.Attempts);
        Assert.Equal(1, prerequisite.CompletedRetirements);
        Assert.Equal(lease is null, source.Closed);
        if (lease is { } remaining)
        {
            await remaining.DisposeAsync();
        }
        Assert.True(source.Closed);
        Assert.Equal(1, source.DisposeAttempts);
        Assert.Collection(order,
            first => Assert.Equal("prerequisite", first),
            second => Assert.Equal("prerequisite", second),
            third => Assert.Equal("source", third));
    }

    /// <summary>States the existing archive-stem, folder and original-case output convention independently.</summary>
    private static string MemberPath(string output, string name) => Path.Combine(output, "game_data", "boards", name);
}
