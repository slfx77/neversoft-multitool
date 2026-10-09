using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Archives;

namespace NeversoftMultitool.Tests.Core.Formats.Archives;

/// <summary>Checks owning PRE revision 2/3/4 jobs and complete bounded reads before staged publication.</summary>
public sealed class CompressedPreRetainedStreamingTests : IDisposable
{
    private readonly string _outputRoot;
    private readonly string _directory;
    private readonly string? _buildsRoot;

    /// <summary>Creates bounded test outputs and retains the existing sample root without recursively indexing it.</summary>
    /// <param name="paths">The shared test fixture supplying the optional original corpus directory.</param>
    public CompressedPreRetainedStreamingTests(TestPaths paths)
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
        _directory = Path.Combine(_outputRoot, "compressed-pre-retained-" + Guid.NewGuid().ToString("N"));
        _buildsRoot = paths.SampleBuildsDir;
        Directory.CreateDirectory(_directory);
    }

    /// <summary>Every supported revision retains exact raw and back-reference payloads after root closure without reopening naming paths.</summary>
    /// <param name="revision">The revision controlling checksum fields and the ignored extended header.</param>
    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public async Task SupportedRevisionRetainsOriginalInputAndLzssBackReferences(int revision)
    {
        var token = TestContext.Current.CancellationToken;
        byte[] raw = [11, 12, 13];
        byte[] encoded = [0x07, 0x41, 0x42, 0x43, 0xEE, 0xF3];
        var bytes = CompressedPreRetainedFixture.Build(revision,
            (@"\assets\raw.bin", raw, raw.Length, false, 0x12340001),
            ("assets/packed.bin", encoded, 9, true, 0x12340002));
        var source = new RetainedZipRetirementStream(bytes);
        var path = Missing("fixture.pre");
        await using var input = new RetainedArchiveInput(source, path, ArchiveExtractionFormat.CompressedPre);
        source.Position = source.Length;
        Assert.True(input.TryLoadListing(token));
        Assert.Equal(["assets/raw.bin", "assets/packed.bin"], input.Entries.Select(static entry => entry.FullName));
        Assert.False(input.Entries[0].IsCompressed);
        Assert.True(input.Entries[1].IsCompressed);
        Assert.Equal(6, input.Entries[1].CompressedSize);
        var rawChecksum = revision == 2 ? 0u : 0x12340001u;
        var packedChecksum = revision == 2 ? 0u : 0x12340002u;
        Assert.Equal(rawChecksum, input.Entries[0].Crc);
        Assert.Equal(packedChecksum, input.Entries[1].Crc);
        await using var plain = new RetainedArchiveInput(new RetainedZipRetirementStream(bytes), path,
            ArchiveExtractionFormat.Pre);
        Assert.False(plain.TryLoadListing(token));
        Assert.Throws<InvalidOperationException>(() => plain.AcquireExtractionLease());
        await using var lease = input.AcquireExtractionLease();
        await input.DisposeAsync();
        Assert.Throws<ObjectDisposedException>(() => input.AcquireExtractionLease());
        Assert.Equal(0, source.ReleaseAttempts);
        var progress = new List<(int Current, int Total)>();

        var result = ArchiveExtractionOperation.Execute(new ArchiveExtractionRequest(path, _directory,
            ArchiveExtractionFormat.CompressedPre, 2, (current, total) => progress.Add((current, total)), lease), token);

        Assert.Equal(2, result.ProcessedEntryCount);
        Assert.Equal(raw, await File.ReadAllBytesAsync(Output("fixture", "assets/raw.bin"), token));
        Assert.Equal("ABCABCABC"u8.ToArray(), await File.ReadAllBytesAsync(Output("fixture", "assets/packed.bin"), token));
        Assert.Collection(progress, entry => Assert.Equal((1, 2), entry), entry => Assert.Equal((2, 2), entry));
        Assert.False(File.Exists(path));
        Assert.Equal(bytes, source.ToArray());
        await lease.DisposeAsync();
        Assert.Equal(1, source.ReleaseAttempts);
    }

    /// <summary>Raw and literal-compressed large members tolerate short reads and bounded copy/decode requests.</summary>
    /// <param name="compressed">Whether the large member uses the independently authored LZSS literal stream.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LargeMembersUseBoundedBorrowedReads(bool compressed)
    {
        var token = TestContext.Current.CancellationToken;
        var payload = new byte[200_003];
        new Random(67).NextBytes(payload);
        var bytes = CompressedPreRetainedFixture.Simple(4, ("assets/large.bin", payload, compressed));
        using var source = new SingleInputArchiveReadProbe(bytes);
        source.Position = source.Length;
        var entry = Assert.Single(CompressedPreArchive.GetFileList(source));
        Assert.Equal(payload.Length, entry.Size);
        Assert.Equal(compressed, entry.IsCompressed);
        var callbacks = 0;

        CompressedPreArchive.ExtractFiles(source, Missing("fixture.prx"), _directory, (_, _) => callbacks++, token);

        Assert.Equal(payload, await File.ReadAllBytesAsync(Output("fixture", "assets/large.bin"), token));
        Assert.InRange(source.MaximumRead, 1, 64 * 1024);
        Assert.False(source.WasDisposed);
        Assert.Equal(1, callbacks);
        Assert.Equal(bytes, source.ToArray());
    }

    /// <summary>Tolerated encoded tails must be completely readable even when decoding stops at an empty or one-byte output.</summary>
    /// <param name="decodedSize">Zero or one, both leaving most declared encoded bytes outside the decoded prefix.</param>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task ShortIgnoredEncodedTailCannotReplacePreviousOutput(int decodedSize)
    {
        var token = TestContext.Current.CancellationToken;
        byte[] first = [1, 2, 3];
        byte[] tail = [0xFF, 0x21, 0x22, 0x23, 0x99, 0x98, 0x97];
        var bytes = CompressedPreRetainedFixture.Build(3,
            ("assets/first.bin", first, first.Length, false, 1),
            ("assets/tail.bin", tail, decodedSize, true, 2));
        using var source = new SingleInputArchiveReadProbe(bytes);
        var entry = CompressedPreArchive.GetFileList(source)[1];
        source.TruncatedRange = (entry.Offset, entry.Offset + entry.CompressedSize,
            entry.Offset + entry.CompressedSize - 1);
        byte[] previous = [91, 92, 93, 94];
        var destination = Output("fixture", "assets/tail.bin");
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        await File.WriteAllBytesAsync(destination, previous, token);
        var callbacks = 0;

        Assert.Throws<EndOfStreamException>(() => CompressedPreArchive.ExtractFiles(source, Missing("fixture.pre"),
            _directory, (_, _) => callbacks++, token));

        Assert.Equal(first, await File.ReadAllBytesAsync(Output("fixture", "assets/first.bin"), token));
        Assert.Equal(previous, await File.ReadAllBytesAsync(destination, token));
        Assert.Equal(1, callbacks);
        Assert.Equal(2, Directory.GetFiles(_directory, "*", SearchOption.AllDirectories).Length);
        Assert.False(source.WasDisposed);
    }

    /// <summary>Complete encoded tails remain tolerated while empty and prefix outputs retain successful callbacks.</summary>
    [Fact]
    public async Task CompleteIgnoredEncodedTailsKeepOriginalPrefixPolicy()
    {
        var token = TestContext.Current.CancellationToken;
        byte[] encoded = [0xFF, 0x41, 0x42, 0x43, 0x99, 0x98, 0x97];
        var bytes = CompressedPreRetainedFixture.Build(2,
            ("assets/empty.bin", encoded, 0, true, 0),
            ("assets/prefix.bin", encoded, 3, true, 0));
        using var source = new SingleInputArchiveReadProbe(bytes);
        var progress = new List<(int Current, int Total)>();

        CompressedPreArchive.ExtractFiles(source, Missing("fixture.pre"), _directory,
            (current, total) => progress.Add((current, total)), token);

        Assert.Empty(await File.ReadAllBytesAsync(Output("fixture", "assets/empty.bin"), token));
        Assert.Equal("ABC"u8.ToArray(), await File.ReadAllBytesAsync(Output("fixture", "assets/prefix.bin"), token));
        Assert.Collection(progress, entry => Assert.Equal((1, 2), entry), entry => Assert.Equal((2, 2), entry));
        Assert.False(source.WasDisposed);
    }

    /// <summary>A physically complete malformed LZSS member preserves its old destination and the earlier raw success.</summary>
    [Fact]
    public async Task ShortDecodedMemberCannotPublishPartialOutput()
    {
        var token = TestContext.Current.CancellationToken;
        var bytes = CompressedPreRetainedFixture.Build(3,
            ("assets/first.bin", new byte[] { 1, 2, 3 }, 3, false, 1),
            ("assets/second.bin", new byte[] { 0xFF, 0x41 }, 4, true, 2));
        using var source = new SingleInputArchiveReadProbe(bytes);
        var destination = Output("fixture", "assets/second.bin");
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        byte[] previous = [91, 92, 93, 94];
        await File.WriteAllBytesAsync(destination, previous, token);
        var callbacks = 0;

        Assert.Throws<InvalidDataException>(() => CompressedPreArchive.ExtractFiles(source, Missing("fixture.pre"),
            _directory, (_, _) => callbacks++, token));

        Assert.Equal(new byte[] { 1, 2, 3 }, await File.ReadAllBytesAsync(Output("fixture", "assets/first.bin"), token));
        Assert.Equal(previous, await File.ReadAllBytesAsync(destination, token));
        Assert.Equal(1, callbacks);
        Assert.Equal(2, Directory.GetFiles(_directory, "*", SearchOption.AllDirectories).Length);
    }

    /// <summary>Borrowed unsafe names and archive stems fail full preflight before a preceding safe member publishes.</summary>
    /// <param name="unsafeStem">Whether the traversal belongs to the archive stem rather than a later member.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnsafePathsFailBeforeOutputOrCallbacks(bool unsafeStem)
    {
        var token = TestContext.Current.CancellationToken;
        var secondName = unsafeStem ? "assets/second.bin" : "../../escaped.bin";
        var bytes = CompressedPreRetainedFixture.Simple(3,
            ("assets/first.bin", new byte[] { 1, 2, 3 }, false),
            (secondName, new byte[] { 4, 5, 6 }, true));
        using var source = new SingleInputArchiveReadProbe(bytes);
        var path = Missing(unsafeStem ? "...pre" : "fixture.pre");
        var output = Path.Combine(_directory, "output");
        var escaped = Path.Combine(_directory, "escaped.bin");
        byte[] previous = [91, 92, 93];
        await File.WriteAllBytesAsync(escaped, previous, token);
        var callbacks = 0;

        Assert.Throws<InvalidDataException>(() => CompressedPreArchive.ExtractFiles(source, path, output,
            (_, _) => callbacks++, token));

        Assert.False(Directory.Exists(output));
        Assert.Equal(0, callbacks);
        Assert.Equal(previous, await File.ReadAllBytesAsync(escaped, token));
        Assert.False(source.WasDisposed);
    }

    /// <summary>Duplicate member names retain source-order replacement and callbacks rather than deduplicating entries.</summary>
    [Fact]
    public async Task DuplicateNamesPreserveLastSuccessfulReplacementAndLocalizedStem()
    {
        var token = TestContext.Current.CancellationToken;
        var bytes = CompressedPreRetainedFixture.Simple(3,
            ("assets/same.bin", new byte[] { 1, 2, 3 }, false),
            ("assets/same.bin", new byte[] { 4, 5, 6 }, true));
        using var source = new SingleInputArchiveReadProbe(bytes);
        Assert.Equal(2, CompressedPreArchive.GetFileList(source).Count);
        var progress = new List<(int Current, int Total)>();
        var callbackPayloads = new List<byte[]>();

        CompressedPreArchive.ExtractFiles(source, Missing("fixture.prd"), _directory, (current, total) =>
        {
            progress.Add((current, total));
            using var completed = File.OpenRead(Output("fixture.prd", "assets/same.bin"));
            var payload = new byte[3];
            completed.ReadExactly(payload);
            callbackPayloads.Add(payload);
        }, token);

        Assert.Collection(callbackPayloads,
            payload => Assert.Equal(new byte[] { 1, 2, 3 }, payload),
            payload => Assert.Equal(new byte[] { 4, 5, 6 }, payload));
        Assert.Equal(new byte[] { 4, 5, 6 }, await File.ReadAllBytesAsync(Output("fixture.prd", "assets/same.bin"), token));
        Assert.Collection(progress, entry => Assert.Equal((1, 2), entry), entry => Assert.Equal((2, 2), entry));
        Assert.Single(Directory.GetFiles(_directory, "*", SearchOption.AllDirectories));
    }

    /// <summary>Cancellation preserves the original entry boundary and final-callback success after source-root closure.</summary>
    /// <param name="cancelAfter">Zero cancels before dispatch; one or two cancels from that completed member's callback.</param>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task CancellationKeepsCompletedMembersAndFinalCallbackSuccess(int cancelAfter)
    {
        var token = TestContext.Current.CancellationToken;
        var bytes = CompressedPreRetainedFixture.Simple(3,
            ("assets/first.bin", new byte[] { 1, 2, 3 }, false),
            ("assets/second.bin", new byte[] { 4, 5, 6 }, true));
        var source = new RetainedZipRetirementStream(bytes);
        var path = Missing("fixture.pre");
        await using var input = new RetainedArchiveInput(source, path, ArchiveExtractionFormat.CompressedPre);
        Assert.True(input.TryLoadListing(token));
        await using var lease = input.AcquireExtractionLease();
        await input.DisposeAsync();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        if (cancelAfter == 0)
        {
            await cancellation.CancelAsync();
        }
        var callbacks = 0;
        var request = new ArchiveExtractionRequest(path, _directory, ArchiveExtractionFormat.CompressedPre, 2,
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
            var error = Assert.ThrowsAny<OperationCanceledException>(() =>
                ArchiveExtractionOperation.Execute(request, cancellation.Token));
            Assert.Equal(cancellation.Token, error.CancellationToken);
        }
        else
        {
            Assert.Equal(2, ArchiveExtractionOperation.Execute(request, cancellation.Token).ProcessedEntryCount);
        }
        Assert.Equal(cancelAfter, callbacks);
        Assert.Equal(cancelAfter > 0, File.Exists(Output("fixture", "assets/first.bin")));
        Assert.Equal(cancelAfter == 2, File.Exists(Output("fixture", "assets/second.bin")));
        Assert.Equal(0, source.ReleaseAttempts);
        await lease.DisposeAsync();
        Assert.Equal(1, source.ReleaseAttempts);
    }

    /// <summary>Two queued PRE jobs serialize their decoder and callbacks, and retirement waits for active callback work.</summary>
    [Fact]
    public async Task OverlappingJobsAndRetirementDrainActiveCallback()
    {
        var token = TestContext.Current.CancellationToken;
        var source = new RetainedZipRetirementStream(CompressedPreRetainedFixture.Simple(3,
            ("assets/first.bin", new byte[] { 1, 2, 3 }, false),
            ("assets/second.bin", new byte[] { 4, 5, 6 }, true)));
        var path = Missing("fixture.pre");
        await using var input = new RetainedArchiveInput(source, path, ArchiveExtractionFormat.CompressedPre);
        Assert.True(input.TryLoadListing(token));
        await using var firstLease = input.AcquireExtractionLease();
        await using var secondLease = input.AcquireExtractionLease();
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondCallback = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstCallbacks = 0;
        var secondCallbacks = 0;
        var first = Task.Run(() => ArchiveExtractionOperation.Execute(new ArchiveExtractionRequest(path,
            Path.Combine(_directory, "first"), ArchiveExtractionFormat.CompressedPre, 2, (_, _) =>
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
                return ArchiveExtractionOperation.Execute(new ArchiveExtractionRequest(path,
                    Path.Combine(_directory, "second"), ArchiveExtractionFormat.CompressedPre, 2, (_, _) =>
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
            Assert.Equal(0, source.ReleaseAttempts);
        }
        finally
        {
            release.Set();
            await Task.WhenAll(first, second ?? Task.FromResult(new ArchiveExtractionResult(0)),
                retirement ?? Task.CompletedTask).WaitAsync(TimeSpan.FromSeconds(10), token);
        }
        Assert.Equal(2, secondCallbacks);
        Assert.Equal(new byte[] { 4, 5, 6 }, await File.ReadAllBytesAsync(
            Path.Combine(_directory, "second", "fixture", "assets", "second.bin"), token));
        await input.DisposeAsync();
        Assert.Equal(0, source.ReleaseAttempts);
        await secondLease.DisposeAsync();
        Assert.Equal(1, source.ReleaseAttempts);
    }

    /// <summary>Failed final source retirement stays retryable on the same closing child reference.</summary>
    [Fact]
    public async Task FailedFinalRetirementRetainsSameSourceForRetry()
    {
        var token = TestContext.Current.CancellationToken;
        var source = new RetainedZipRetirementStream(CompressedPreRetainedFixture.Simple(3,
            ("assets/first.bin", new byte[] { 1, 2, 3 }, true)), failures: 1);
        var path = Missing("fixture.pre");
        await using var input = new RetainedArchiveInput(source, path, ArchiveExtractionFormat.CompressedPre);
        Assert.True(input.TryLoadListing(token));
        await using var lease = input.AcquireExtractionLease();
        await input.DisposeAsync();

        var failure = await Assert.ThrowsAsync<IOException>(async () => await lease.DisposeAsync());

        Assert.Same(source.Failure, failure);
        Assert.True(source.CanRead);
        Assert.Equal(1, source.ReleaseAttempts);
        await input.DisposeAsync();
        Assert.Equal(1, source.ReleaseAttempts);
        Assert.Throws<ObjectDisposedException>(() => ArchiveExtractionOperation.Execute(new ArchiveExtractionRequest(
            path, _directory, ArchiveExtractionFormat.CompressedPre, 1, RetainedInput: lease), token));
        await lease.DisposeAsync();
        Assert.False(source.CanRead);
        Assert.Equal(2, source.ReleaseAttempts);
    }

    /// <summary>A malformed later member cannot publish a partial listing or lose its original input owner.</summary>
    [Fact]
    public async Task MalformedListingKeepsAdmissionClosedAndCleanupAvailable()
    {
        var token = TestContext.Current.CancellationToken;
        var bytes = CompressedPreRetainedFixture.Simple(4,
            ("assets/first.bin", new byte[] { 1, 2, 3 }, false),
            ("assets/second.bin", new byte[] { 4, 5, 6 }, true));
        var source = new RetainedZipRetirementStream(bytes[..^1]);
        await using var input = new RetainedArchiveInput(source, Missing("fixture.pre"), ArchiveExtractionFormat.CompressedPre);

        Assert.Throws<InvalidDataException>(() => input.TryLoadListing(token));

        Assert.Throws<InvalidOperationException>(() => { _ = input.Entries; });
        Assert.Throws<InvalidOperationException>(() => input.AcquireExtractionLease());
        Assert.Equal(0, source.ReleaseAttempts);
        Assert.Empty(Directory.GetFileSystemEntries(_directory));
        await input.DisposeAsync();
        Assert.Equal(1, source.ReleaseAttempts);
    }

    /// <summary>The original 33-member Ware PRE is extracted through retained ownership without indexing or copying the corpus.</summary>
    [CorpusFact]
    public async Task OriginalWareArchivePreservesRecordedHeaderAndAllMemberSizes()
    {
        var token = TestContext.Current.CancellationToken;
        var path = _buildsRoot is null ? null : Path.Combine(_buildsRoot,
            "Tony Hawk's Pro Skater 3 (2001-10-25, PS2 - Final)", "SKATE3", "pre", "Ware.pre");
        Assert.SkipWhen(path is null || !File.Exists(path), "The original 33-entry Ware PRE fixture is unavailable.");
        Assert.Equal(580_612, new FileInfo(path).Length);
        await using (var original = File.OpenRead(path))
        {
            var header = new byte[12];
            await original.ReadExactlyAsync(header, token);
            Assert.Equal(580_612, BinaryPrimitives.ReadInt32LittleEndian(header));
            Assert.Equal(0xABCD0002u, BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4)));
            Assert.Equal(33, BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(8)));
        }
        await using var input = RetainedArchiveInput.Open(path, ArchiveExtractionFormat.CompressedPre, token);
        Assert.True(input.TryLoadListing(token));
        var entries = input.Entries;
        Assert.Equal(33, entries.Count);
        Assert.All(entries, static entry => Assert.True(entry.Size > 0));
        await using var lease = input.AcquireExtractionLease();
        await input.DisposeAsync();

        var result = ArchiveExtractionOperation.Execute(new ArchiveExtractionRequest(path, _directory,
            ArchiveExtractionFormat.CompressedPre, 33, RetainedInput: lease), token);

        Assert.Equal(33, result.ProcessedEntryCount);
        Assert.Equal(33, Directory.GetFiles(_directory, "*", SearchOption.AllDirectories).Length);
        foreach (var entry in entries)
        {
            Assert.Equal(entry.Size, new FileInfo(Output("Ware", entry.FullName)).Length);
        }
        await lease.DisposeAsync();
        using var released = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None);
        Assert.Equal(580_612, released.Length);
    }

    /// <summary>Returns a nonexistent input path used only for interpretation and output naming.</summary>
    /// <param name="name">The original basename and extension.</param>
    /// <returns>A path below the test's never-created source directory.</returns>
    private string Missing(string name) => Path.Combine(_directory, "never-created", name);

    /// <summary>Combines the expected preserved archive stem with a normalized logical member path.</summary>
    /// <param name="stem">The expected ordinary or localized extraction directory name.</param>
    /// <param name="entry">The member's portable full name.</param>
    /// <returns>The exact expected output beneath the owned test directory.</returns>
    private string Output(string stem, string entry) =>
        Path.Combine(_directory, stem, entry.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>Deletes only this test's bounded outputs after source owners and leases retire.</summary>
    public void Dispose() => TestDirectoryCleanup.Delete(_directory, _outputRoot, "compressed-pre-retained-");
}
