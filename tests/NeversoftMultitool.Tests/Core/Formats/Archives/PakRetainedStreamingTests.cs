using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Archives;

namespace NeversoftMultitool.Tests.Core.Formats.Archives;

/// <summary>Checks retained PAK/companion ownership and bounded extraction against independently authored inputs.</summary>
public sealed class PakRetainedStreamingTests : IDisposable
{
    private static readonly uint[] ExpectedAssetKeys = [0xBADC0001, 0xBADC0002];
    private readonly string _outputRoot;
    private readonly string _directory;
    private readonly string? _buildsRoot;

    /// <summary>Creates a bounded output directory and retains the already located corpus root without indexing it.</summary>
    /// <param name="paths">The assembly fixture supplying the optional existing sample directory.</param>
    public PakRetainedStreamingTests(TestPaths paths)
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
        _directory = Path.Combine(_outputRoot, "pak-retained-" + Guid.NewGuid().ToString("N"));
        _buildsRoot = paths.SampleBuildsDir;
        Directory.CreateDirectory(_directory);
    }

    /// <summary>LE, GC and raw/wrapped Xen jobs keep exact original inputs after their root closes without reopening paths.</summary>
    /// <param name="layout">The independent resident, companion, GC, raw Xen, Deflate or LZSS layout.</param>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public async Task ChildJobRetainsOriginalPreparedInputsAfterRootRelease(int layout)
    {
        var token = TestContext.Current.CancellationToken;
        byte[] first = [11, 12, 13];
        byte[] second = [21, 22, 23, 24];
        var fixture = PakRetainedArchiveFixture.Pair(layout, first, second);
        var primary = new RetainedZipRetirementStream(fixture.Primary);
        var companion = fixture.Companion is null ? null : new RetainedZipRetirementStream(fixture.Companion);
        var path = Missing(fixture.Name);
        var companionPath = PakArchive.GetPabPath(path);
        await using var input = new RetainedArchiveInput(primary, path, ArchiveExtractionFormat.Pak,
            companions: companion is null ? null : [new RetainedArchiveCompanion(companionPath, companion)]);
        primary.Position = primary.Length;
        if (companion is not null)
        {
            companion.Position = companion.Length;
        }
        Assert.True(input.TryIsPakArchive(token));
        Assert.True(input.TryLoadListing(token));
        Assert.Equal(["assets/first.bin", "assets/second.bin"],
            input.Entries.Select(static entry => entry.FullName));
        Assert.Equal(new long[] { fixture.FirstOffset, fixture.SecondOffset },
            input.Entries.Select(static entry => entry.Offset));
        Assert.All(input.Entries, static entry => Assert.Equal(PakRetainedArchiveFixture.QbType, entry.PakTypeHash));
        Assert.Equal(ExpectedAssetKeys,
            input.Entries.Select(static entry => entry.PakAssetChecksum));
        Assert.False(input.Entries[0].InCompanion);
        Assert.Equal(layout == 2, input.Entries[1].InCompanion);
        Assert.All(input.Entries, entry => Assert.Equal(companion is not null, entry.IsCompressed));
        await using var lease = input.AcquireExtractionLease();
        await input.DisposeAsync();
        Assert.Throws<ObjectDisposedException>(() => input.AcquireExtractionLease());
        Assert.Equal(0, primary.ReleaseAttempts);
        Assert.Equal(0, companion?.ReleaseAttempts ?? 0);
        var progress = new List<(int Current, int Total)>();

        var result = ArchiveExtractionOperation.Execute(new ArchiveExtractionRequest(path, _directory,
            ArchiveExtractionFormat.Pak, 2, (current, total) => progress.Add((current, total)), lease), token);

        Assert.Equal(2, result.ProcessedEntryCount);
        var stem = Path.GetFileNameWithoutExtension(fixture.Name);
        Assert.Equal(first, await File.ReadAllBytesAsync(Output(stem, "assets/first.bin"), token));
        Assert.Equal(second, await File.ReadAllBytesAsync(Output(stem, "assets/second.bin"), token));
        Assert.Collection(progress, entry => Assert.Equal((1, 2), entry), entry => Assert.Equal((2, 2), entry));
        Assert.False(File.Exists(path));
        Assert.False(File.Exists(companionPath));
        Assert.Equal(fixture.Primary, primary.ToArray());
        if (companion is not null)
        {
            Assert.Equal(fixture.Companion, companion.ToArray());
        }
        await lease.DisposeAsync();
        Assert.Equal(1, primary.ReleaseAttempts);
        Assert.Equal(companion is null ? 0 : 1, companion?.ReleaseAttempts ?? 0);
    }

    /// <summary>Large raw primary and companion payloads tolerate short reads without whole-payload read requests.</summary>
    /// <param name="layout">Zero for resident LE payloads or one for the raw PAB fallback.</param>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task LargeRawPayloadUsesBoundedBorrowedReads(int layout)
    {
        var token = TestContext.Current.CancellationToken;
        var first = new byte[200_003];
        new Random(59).NextBytes(first);
        byte[] second = [41, 42, 43, 44];
        var fixture = PakRetainedArchiveFixture.Pair(layout, first, second);
        using var primary = new SingleInputArchiveReadProbe(fixture.Primary);
        using var companion = fixture.Companion is null ? null : new SingleInputArchiveReadProbe(fixture.Companion);
        await using var prepared = new PakArchivePreparation(primary, Missing(fixture.Name));
        Assert.False(prepared.IsInitialized);
        Assert.Equal(0, primary.MaximumRead);
        prepared.Initialize(TestContext.Current.CancellationToken);
        Assert.True(PakArchive.IsPakArchive(prepared));
        Assert.Equal(2, PakArchive.GetFileList(prepared, companion is not null).Count);

        PakArchive.ExtractFiles(prepared, companion, _directory, token: token);

        Assert.Equal(first, await File.ReadAllBytesAsync(Output("fixture.pak", "assets/first.bin"), token));
        Assert.Equal(second, await File.ReadAllBytesAsync(Output("fixture.pak", "assets/second.bin"), token));
        Assert.InRange(primary.MaximumRead, 1, 64 * 1024);
        Assert.False(primary.WasDisposed);
        if (companion is not null)
        {
            Assert.InRange(companion.MaximumRead, 1, 64 * 1024);
            Assert.False(companion.WasDisposed);
        }
        await prepared.DisposeAsync();
        Assert.False(primary.WasDisposed);
        Assert.False(companion?.WasDisposed ?? false);
    }

    /// <summary>A positive GC companion range fails complete preflight for absent and historical 32-byte stub companions.</summary>
    [Fact]
    public void MissingOrStubCompanionCannotPublishEarlierResidentEntry()
    {
        var token = TestContext.Current.CancellationToken;
        var fixture = PakRetainedArchiveFixture.Pair(2, [1, 2, 3], [4, 5, 6]);
        using var primary = new SingleInputArchiveReadProbe(fixture.Primary);
        using var stub = new SingleInputArchiveReadProbe(new byte[32]);
        Stream?[] unavailable = [null, stub];
        foreach (var companion in unavailable)
        {
            using var prepared = new PakArchivePreparation(primary, Missing(fixture.Name));
            prepared.Initialize(TestContext.Current.CancellationToken);
            Assert.True(PakArchive.IsPakArchive(prepared));
            Assert.Equal(2, PakArchive.GetFileList(prepared).Count);
            var callbacks = 0;
            Assert.Throws<InvalidDataException>(() => PakArchive.ExtractFiles(prepared, companion, _directory,
                (_, _) => callbacks++, token));
            Assert.Equal(0, callbacks);
            Assert.Empty(Directory.GetFileSystemEntries(_directory));
        }
        Assert.False(primary.WasDisposed);
        Assert.False(stub.WasDisposed);
    }

    /// <summary>A payload that becomes short after an earlier publication preserves its old destination and earlier success.</summary>
    [Fact]
    public async Task LateShortReadPreservesPreviousDestinationAndCompletedEntry()
    {
        var token = TestContext.Current.CancellationToken;
        byte[] first = [1, 2, 3];
        byte[] second = [4, 5, 6, 7];
        byte[] oldSecond = [91, 92, 93, 94, 95];
        var fixture = PakRetainedArchiveFixture.Pair(0, first, second, secondPhysicalOffset: 131_072);
        using var primary = new SingleInputArchiveReadProbe(fixture.Primary);
        await using var prepared = new PakArchivePreparation(primary, Missing(fixture.Name));
        prepared.Initialize(TestContext.Current.CancellationToken);
        var destination = Output("fixture.pak", "assets/second.bin");
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        await File.WriteAllBytesAsync(destination, oldSecond, token);
        var callbacks = 0;

        Assert.Throws<EndOfStreamException>(() => PakArchive.ExtractFiles(prepared, null, _directory, (_, _) =>
        {
            callbacks++;
            primary.TruncatedRange = (fixture.SecondOffset, fixture.SecondOffset + second.Length,
                fixture.SecondOffset + 2);
        }, token));

        Assert.Equal(first, await File.ReadAllBytesAsync(Output("fixture.pak", "assets/first.bin"), token));
        Assert.Equal(oldSecond, await File.ReadAllBytesAsync(destination, token));
        Assert.Equal(1, callbacks);
        Assert.Equal(2, Directory.GetFiles(_directory, "*", SearchOption.AllDirectories).Length);
        Assert.False(primary.WasDisposed);
    }

    /// <summary>Probe-only four-byte terminators and sentinel-only packets retain empty listing and no-output behavior.</summary>
    [Fact]
    public void IncompleteAndSentinelOnlyListingsDoNotOpenCompanionOrCreateOutputs()
    {
        var token = TestContext.Current.CancellationToken;
        var compact = PakRetainedArchiveFixture.Stored(false, false, ("", PakRetainedArchiveFixture.QbType, 1, new byte[] { 1 }));
        byte[][] cases = [compact[..36], new byte[32]];
        BinaryPrimitives.WriteUInt32LittleEndian(cases[1], PakRetainedArchiveFixture.Last);
        for (var index = 0; index < cases.Length; index++)
        {
            using var primary = new SingleInputArchiveReadProbe(cases[index]);
            using var companion = new SingleInputArchiveReadProbe(new byte[96]);
            using var prepared = new PakArchivePreparation(primary, Missing("fixture.pak.ps2"));
            prepared.Initialize(TestContext.Current.CancellationToken);
            Assert.Equal(index == 0, PakArchive.IsPakArchive(prepared));
            Assert.Empty(PakArchive.GetFileList(prepared));
            var callbacks = 0;
            PakArchive.ExtractFiles(prepared, companion, _directory, (_, _) => callbacks++, token);
            Assert.Equal(0, callbacks);
            Assert.Equal(0, companion.MaximumRead);
            Assert.Empty(Directory.GetFileSystemEntries(_directory));
        }
    }

    /// <summary>Zero-size placeholders have no callback and the exact unknown suffix alone receives RIFF/WAVE renaming.</summary>
    [Fact]
    public async Task ZeroSlotsAndExactUnknownRiffNamingPreserveEntryCounts()
    {
        var token = TestContext.Current.CancellationToken;
        byte[] wave = [82, 73, 70, 70, 8, 0, 0, 0, 87, 65, 86, 69, 1, 2, 3, 4];
        var bytes = PakRetainedArchiveFixture.Stored(false, true,
            ("assets/empty.bin", PakRetainedArchiveFixture.QbType, 1, []),
            ("assets/sound.unknown", 0x52D95838, 2, wave),
            ("assets/near.unknown.more", 0x52D95838, 3, wave));
        using var primary = new SingleInputArchiveReadProbe(bytes);
        await using var prepared = new PakArchivePreparation(primary, Missing("fixture.pak.ps2"));
        prepared.Initialize(TestContext.Current.CancellationToken);
        Assert.Equal(["assets/sound.unknown", "assets/near.unknown.more"],
            PakArchive.GetFileList(prepared).Select(static entry => entry.FullName));
        var progress = new List<(int Current, int Total)>();

        PakArchive.ExtractFiles(prepared, null, _directory,
            (current, total) => progress.Add((current, total)), token);

        Assert.Equal(wave, await File.ReadAllBytesAsync(Output("fixture.pak", "assets/sound.wav"), token));
        Assert.Equal(wave, await File.ReadAllBytesAsync(Output("fixture.pak", "assets/near.unknown.more"), token));
        Assert.False(File.Exists(Output("fixture.pak", "assets/sound.unknown")));
        Assert.False(File.Exists(Output("fixture.pak", "assets/empty.bin")));
        Assert.Collection(progress, entry => Assert.Equal((1, 2), entry), entry => Assert.Equal((2, 2), entry));
    }

    /// <summary>Entry-boundary cancellation keeps completed PAB outputs, including success when the final callback cancels.</summary>
    /// <param name="cancelAfter">The completed callback that cancels admission of any remaining entry.</param>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task CallbackCancellationPreservesOriginalCompletionBoundary(int cancelAfter)
    {
        var token = TestContext.Current.CancellationToken;
        var fixture = PakRetainedArchiveFixture.Pair(1, [11, 12, 13], [21, 22, 23]);
        var primary = new RetainedZipRetirementStream(fixture.Primary);
        var companion = new RetainedZipRetirementStream(fixture.Companion!);
        var path = Missing(fixture.Name);
        await using var input = new RetainedArchiveInput(primary, path, ArchiveExtractionFormat.Pak,
            companions: [new RetainedArchiveCompanion(PakArchive.GetPabPath(path), companion)]);
        Assert.True(input.TryLoadListing(token));
        await using var lease = input.AcquireExtractionLease();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        var callbacks = 0;
        var request = new ArchiveExtractionRequest(path, _directory, ArchiveExtractionFormat.Pak, 2, (current, _) =>
        {
            callbacks++;
            if (current == cancelAfter)
            {
                cancellation.Cancel();
            }
        }, lease);

        if (cancelAfter == 1)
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
        Assert.Equal(new byte[] { 11, 12, 13 },
            await File.ReadAllBytesAsync(Output("fixture.pak", "assets/first.bin"), token));
        Assert.Equal(cancelAfter == 2, File.Exists(Output("fixture.pak", "assets/second.bin")));
        Assert.Equal(0, primary.ReleaseAttempts);
        Assert.Equal(0, companion.ReleaseAttempts);
    }

    /// <summary>Overlapping jobs serialize prepared companion use and retiring a lease waits for its active callback.</summary>
    [Fact]
    public async Task OverlappingJobsAndRetirementDrainActiveCallback()
    {
        var token = TestContext.Current.CancellationToken;
        var fixture = PakRetainedArchiveFixture.Pair(1, [1, 2, 3], [4, 5, 6]);
        var primary = new RetainedZipRetirementStream(fixture.Primary);
        var companion = new RetainedZipRetirementStream(fixture.Companion!);
        var path = Missing(fixture.Name);
        await using var input = new RetainedArchiveInput(primary, path, ArchiveExtractionFormat.Pak,
            companions: [new RetainedArchiveCompanion(PakArchive.GetPabPath(path), companion)]);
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
            Path.Combine(_directory, "first"), ArchiveExtractionFormat.Pak, 2, (_, _) =>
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
                    Path.Combine(_directory, "second"), ArchiveExtractionFormat.Pak, 2, (_, _) =>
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
            Assert.Equal(0, primary.ReleaseAttempts);
            Assert.Equal(0, companion.ReleaseAttempts);
        }
        finally
        {
            release.Set();
            await Task.WhenAll(first, second ?? Task.FromResult(new ArchiveExtractionResult(0)),
                retirement ?? Task.CompletedTask).WaitAsync(TimeSpan.FromSeconds(10), token);
        }
        Assert.Equal(2, secondCallbacks);
        Assert.Equal(new byte[] { 4, 5, 6 }, await File.ReadAllBytesAsync(
            Path.Combine(_directory, "second", "fixture.pak", "assets", "second.bin"), token));
        await input.DisposeAsync();
        Assert.Equal(0, primary.ReleaseAttempts);
        Assert.Equal(0, companion.ReleaseAttempts);
        await secondLease.DisposeAsync();
        Assert.Equal(1, primary.ReleaseAttempts);
        Assert.Equal(1, companion.ReleaseAttempts);
    }

    /// <summary>A failed PAB retirement blocks primary disposal, and retries preserve the same failed handles.</summary>
    [Fact]
    public async Task FailedRetirementRetriesCompanionBeforePrimary()
    {
        var token = TestContext.Current.CancellationToken;
        var fixture = PakRetainedArchiveFixture.Pair(1, [1, 2, 3], [4, 5, 6]);
        var primary = new RetainedZipRetirementStream(fixture.Primary, failures: 1);
        var companion = new RetainedZipRetirementStream(fixture.Companion!, failures: 1);
        var path = Missing(fixture.Name);
        await using var input = new RetainedArchiveInput(primary, path, ArchiveExtractionFormat.Pak,
            companions: [new RetainedArchiveCompanion(PakArchive.GetPabPath(path), companion)]);
        Assert.True(input.TryLoadListing(token));
        await using var lease = input.AcquireExtractionLease();
        ArchiveExtractionOperation.Execute(new ArchiveExtractionRequest(path, _directory,
            ArchiveExtractionFormat.Pak, 2, RetainedInput: lease), token);
        await input.DisposeAsync();

        var firstFailure = await Assert.ThrowsAsync<IOException>(async () => await lease.DisposeAsync());

        Assert.Same(companion.Failure, firstFailure);
        Assert.Equal(1, companion.ReleaseAttempts);
        Assert.Equal(0, primary.ReleaseAttempts);
        Assert.True(companion.CanRead);
        await input.DisposeAsync();
        Assert.Equal(1, companion.ReleaseAttempts);
        var secondFailure = await Assert.ThrowsAsync<IOException>(async () => await lease.DisposeAsync());
        Assert.Same(primary.Failure, secondFailure);
        Assert.Equal(2, companion.ReleaseAttempts);
        Assert.Equal(1, primary.ReleaseAttempts);
        Assert.False(companion.CanRead);
        Assert.True(primary.CanRead);
        await lease.DisposeAsync();
        Assert.Equal(2, companion.ReleaseAttempts);
        Assert.Equal(2, primary.ReleaseAttempts);
    }

    /// <summary>The factory lists a locked companion without opening it and captures it only for actual extraction.</summary>
    [Fact]
    public async Task FactoryDefersCompanionOpeningUntilNonemptyExtraction()
    {
        var token = TestContext.Current.CancellationToken;
        var fixture = PakRetainedArchiveFixture.Pair(1, [1, 2, 3], [4, 5, 6]);
        var path = Path.Combine(_directory, fixture.Name);
        var companionPath = PakArchive.GetPabPath(path);
        await File.WriteAllBytesAsync(path, fixture.Primary, token);
        await File.WriteAllBytesAsync(companionPath, fixture.Companion!, token);
        await using var input = RetainedArchiveInput.Open(path, ArchiveExtractionFormat.Pak, token);
        Assert.Empty(input.CompanionPaths);
        using var blocked = File.Open(companionPath, FileMode.Open, FileAccess.Read, FileShare.None);
        Assert.True(input.TryIsPakArchive(token));
        Assert.Empty(input.CompanionPaths);
        Assert.True(input.TryLoadListing(token));
        Assert.Equal([companionPath], input.CompanionPaths);
        Assert.All(input.Entries, static entry => Assert.True(entry.IsCompressed));
        await using var lease = input.AcquireExtractionLease();
        var output = Path.Combine(_directory, "output");
        var callbacks = 0;
        var request = new ArchiveExtractionRequest(path, output, ArchiveExtractionFormat.Pak, 2,
            (_, _) => callbacks++, lease);
        Assert.ThrowsAny<IOException>(() => ArchiveExtractionOperation.Execute(request, token));
        Assert.False(Directory.Exists(output));
        Assert.Equal(0, callbacks);
        await blocked.DisposeAsync();

        Assert.Equal(2, ArchiveExtractionOperation.Execute(request, token).ProcessedEntryCount);

        Assert.Equal(2, callbacks);
        Assert.Equal(new byte[] { 4, 5, 6 }, await File.ReadAllBytesAsync(
            Path.Combine(output, "fixture.pak", "assets", "second.bin"), token));
        await input.DisposeAsync();
        Assert.ThrowsAny<IOException>(() =>
        {
            using var unexpected = File.Open(companionPath, FileMode.Open, FileAccess.Write, FileShare.None);
        });
        await lease.DisposeAsync();
        using var released = File.Open(companionPath, FileMode.Open, FileAccess.Write, FileShare.None);
        Assert.Equal(fixture.Companion!.Length, released.Length);
    }

    /// <summary>Compact original PS2, GC, Deflate Xen and LZSS Xen pairs preserve independently measured entries and payload headers.</summary>
    /// <param name="layout">The original PS2, GC, Project 8 Xen or THAW Xen fixture.</param>
    [CorpusTheory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task OriginalCompactPairsPreserveLayoutAndPayloads(int layout)
    {
        var token = TestContext.Current.CancellationToken;
        string[] relativePaths =
        [
            "Tony Hawk's American Wasteland (2005-8-22, PS2 - Final)/DATAP/pak/dbgq.pak.ps2",
            "Tony Hawk's American Wasteland (2005-8-22, GC - Final)/worlds/worldzones/z_world/z_world.apk.ngc",
            "Tony Hawk's Project 8 (2006-11-7, X360 - Final)/DATA/COMPRESSED/PAK/dbgq.pak.xen",
            "Tony Hawk's American Wasteland (2005-10-29, X360 - Final)/Compressed/Pak/dbgq.pak.xen"
        ];
        var path = _buildsRoot is null ? null : Path.Combine(_buildsRoot,
            relativePaths[layout].Replace('/', Path.DirectorySeparatorChar));
        Assert.SkipWhen(path is null || !File.Exists(path), "The original compact PAK fixture is unavailable.");
        var companionPath = PakArchive.GetPabPath(path);
        Assert.SkipWhen(!File.Exists(companionPath), "The original compact companion fixture is unavailable.");
        await using var input = RetainedArchiveInput.Open(path, ArchiveExtractionFormat.Pak, token);
        Assert.True(input.TryIsPakArchive(token));
        Assert.Empty(input.CompanionPaths);
        Assert.True(input.TryLoadListing(token));
        Assert.Equal([companionPath], input.CompanionPaths);
        var count = layout switch
        {
            1 => 10,
            2 => 2,
            _ => 5
        };
        Assert.Equal(count, input.Entries.Count);
        Assert.All(input.Entries, static entry => Assert.True(entry.IsCompressed));
        Assert.Equal(layout == 1 ? 2 : 0, input.Entries.Count(static entry => entry.InCompanion));
        if (layout == 2)
        {
            Assert.Equal(["911201C0.qb.xen", "944E720D.qb.xen"],
                input.Entries.Select(static entry => entry.FullName));
            Assert.Equal(new long[] { 0x468, 0x2A7BC }, input.Entries.Select(static entry => entry.Size));
        }
        else if (layout != 1)
        {
            var suffix = layout == 0 ? "ps2" : "xen";
            Assert.Equal("scripts/game/sounds/zone_sounds.qb." + suffix, input.Entries[0].FullName);
            Assert.Equal(16524, input.Entries[0].Size);
            Assert.Equal(new long[] { 16524, 9476, 73404, 1500, layout == 0 ? 165152 : 165932 },
                input.Entries.Select(static entry => entry.Size));
        }
        else
        {
            Assert.Equal(1312, input.Entries[0].Offset);
            Assert.Equal(28, input.Entries[0].Size);
            Assert.Equal(new long[] { 0, 32 }, input.Entries.Where(static entry => entry.InCompanion)
                .Select(static entry => entry.Offset));
            Assert.Equal(new long[] { 32, 292 }, input.Entries.Where(static entry => entry.InCompanion)
                .Select(static entry => entry.Size));
        }
        var entries = input.Entries;
        await using var lease = input.AcquireExtractionLease();
        await input.DisposeAsync();

        var result = ArchiveExtractionOperation.Execute(new ArchiveExtractionRequest(path, _directory,
            ArchiveExtractionFormat.Pak, count, RetainedInput: lease), token);

        Assert.Equal(count, result.ProcessedEntryCount);
        var stem = Path.GetFileNameWithoutExtension(path);
        Assert.Equal(count, Directory.GetFiles(Path.Combine(_directory, stem), "*", SearchOption.AllDirectories).Length);
        foreach (var entry in entries)
        {
            Assert.Equal(entry.Size, new FileInfo(Output(stem, entry.FullName)).Length);
        }
        var first = await File.ReadAllBytesAsync(Output(stem, entries[0].FullName), token);
        if (layout is 0 or 1)
        {
            var originalPath = layout == 0 ? companionPath : path;
            await using var original = File.OpenRead(originalPath);
            original.Position = layout == 0 ? 0 : 1312;
            var expected = new byte[first.Length];
            await original.ReadExactlyAsync(expected, token);
            Assert.Equal(expected, first);
            if (layout == 1)
            {
                await using var originalCompanion = File.OpenRead(companionPath);
                foreach (var entry in entries.Where(static entry => entry.InCompanion))
                {
                    originalCompanion.Position = entry.Offset;
                    var expectedCompanion = new byte[checked((int)entry.Size)];
                    await originalCompanion.ReadExactlyAsync(expectedCompanion, token);
                    Assert.Equal(expectedCompanion, await File.ReadAllBytesAsync(Output(stem, entry.FullName), token));
                }
            }
        }
        else
        {
            var headerEntry = layout == 2 ? entries[1] : entries[0];
            var output = await File.ReadAllBytesAsync(Output(stem, headerEntry.FullName), token);
            Assert.Equal(0u, BinaryPrimitives.ReadUInt32BigEndian(output));
            Assert.Equal((uint)headerEntry.Size, BinaryPrimitives.ReadUInt32BigEndian(output.AsSpan(4)));
        }
        await lease.DisposeAsync();
        using var releasedPrimary = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None);
        using var releasedCompanion = File.Open(companionPath, FileMode.Open, FileAccess.Read, FileShare.None);
        Assert.True(releasedPrimary.Length < 4 * 1024);
        Assert.True(releasedCompanion.Length < 300 * 1024);
    }

    /// <summary>Returns a naming-only nonexistent primary path below this test's owned directory.</summary>
    /// <param name="name">The original filename supplying the platform and output stem.</param>
    /// <returns>A nonexistent path that readers must not reopen.</returns>
    private string Missing(string name) => Path.Combine(_directory, "never-created", name);

    /// <summary>Combines the original output-stem convention with a normalized logical path.</summary>
    /// <param name="archiveStem">The original filename with only its final extension removed.</param>
    /// <param name="entry">The portable logical entry name.</param>
    /// <returns>The exact expected output beneath the test's owned directory.</returns>
    private string Output(string archiveStem, string entry) =>
        Path.Combine(_directory, archiveStem, entry.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>Removes only this test's bounded outputs after retained inputs and borrowed cursors retire.</summary>
    public void Dispose() => TestDirectoryCleanup.Delete(_directory, _outputRoot, "pak-retained-");
}
