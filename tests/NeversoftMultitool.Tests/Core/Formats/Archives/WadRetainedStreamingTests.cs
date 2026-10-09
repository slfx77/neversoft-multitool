using NeversoftMultitool.Core.Formats.Archives;

namespace NeversoftMultitool.Tests.Core.Formats.Archives;

/// <summary>Checks exact WAD/HED ownership, localized provenance and bounded staged extraction.</summary>
public sealed class WadRetainedStreamingTests : IDisposable
{
    private readonly string _outputRoot;
    private readonly string _directory;

    /// <summary>Creates this test's bounded output directory without writing synthetic inputs or copying corpora.</summary>
    public WadRetainedStreamingTests()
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
        _directory = Path.Combine(_outputRoot, "wad-retained-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
    }

    /// <summary>A legacy job keeps both original streams after root release and never reopens nonexistent naming paths.</summary>
    /// <param name="dialect">The independently authored PS1, THUG or hashed companion grammar.</param>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task LegacyJobRetainsOriginalCarrierAndIndexAfterRootRelease(int dialect)
    {
        var token = TestContext.Current.CancellationToken;
        byte[] first = [10, 20, 30];
        byte[] second = [40, 50, 60, 70];
        var fixture = WadRetainedArchiveFixture.Legacy(dialect, first, second);
        var wad = new RetainedZipRetirementStream(fixture.Wad);
        var hed = new RetainedZipRetirementStream(fixture.Hed);
        var wadPath = Missing("fixture.wad");
        var hedPath = Missing("fixture.HED");
        await using var input = new RetainedArchiveInput(wad, wadPath, ArchiveExtractionFormat.Wad,
            companions: [new RetainedArchiveCompanion(hedPath, hed)]);
        wad.Position = wad.Length;
        hed.Position = hed.Length;
        Assert.True(input.TryLoadListing(token));
        Assert.Equal([hedPath], input.CompanionPaths);
        Assert.Equal(2, input.Entries.Count);
        Assert.Equal(0, input.Entries[0].Offset);
        Assert.Equal(first.Length, input.Entries[0].Size);
        Assert.Equal(first.Length, input.Entries[1].Offset);
        Assert.Equal(second.Length, input.Entries[1].Size);
        if (dialect == 0)
        {
            Assert.Equal(["a", "normal.bin"], input.Entries.Select(static entry => entry.FullName));
        }
        else if (dialect == 1)
        {
            Assert.Equal(["assets/first.bin", "assets/second.bin"],
                input.Entries.Select(static entry => entry.FullName));
        }
        else
        {
            Assert.Equal(new uint[] { 0x01020304, 0x01020305 },
                input.Entries.Select(static entry => entry.Crc));
        }
        var names = input.Entries.Select(static entry => entry.FullName).ToArray();
        await using var lease = input.AcquireExtractionLease();
        await input.DisposeAsync();
        Assert.Throws<ObjectDisposedException>(() => input.AcquireExtractionLease());
        Assert.Equal(0, wad.ReleaseAttempts);
        Assert.Equal(0, hed.ReleaseAttempts);
        var progress = new List<(int Current, int Total)>();

        var result = ArchiveExtractionOperation.Execute(new ArchiveExtractionRequest(wadPath, _directory,
            ArchiveExtractionFormat.Wad, 2, (current, total) => progress.Add((current, total)), lease), token);

        Assert.Equal(2, result.ProcessedEntryCount);
        Assert.Equal(first, await File.ReadAllBytesAsync(Output("fixture", names[0]), token));
        Assert.Equal(second, await File.ReadAllBytesAsync(Output("fixture", names[1]), token));
        Assert.Collection(progress,
            entry => Assert.Equal((1, 2), entry),
            entry => Assert.Equal((2, 2), entry));
        Assert.False(File.Exists(wadPath));
        Assert.False(File.Exists(hedPath));
        Assert.Equal(fixture.Wad, wad.ToArray());
        Assert.Equal(fixture.Hed, hed.ToArray());
        Assert.Equal(0, wad.ReleaseAttempts);
        Assert.Equal(0, hed.ReleaseAttempts);
        await lease.DisposeAsync();
        Assert.Equal(1, wad.ReleaseAttempts);
        Assert.Equal(1, hed.ReleaseAttempts);
    }

    /// <summary>Every proven localized selector uses explicit sectors and its actual basename even with one row.</summary>
    /// <param name="indexName">One of the accepted e/f/g/i/s selector filenames.</param>
    [Theory]
    [InlineData("Streamsne.Hed")]
    [InlineData("streamsnf.hed")]
    [InlineData("STREAMSNG.HED")]
    [InlineData("streamsni.hed")]
    [InlineData("StReAmSnS.HeD")]
    public async Task IndividualLocalizedIndexPreservesSectorAndProvenance(string indexName)
    {
        var token = TestContext.Current.CancellationToken;
        byte[] payload = [61, 62, 63];
        var carrier = WadRetainedArchiveFixture.SectorCarrier((3, payload));
        using var wad = new SingleInputArchiveReadProbe(carrier);
        using var hed = new SingleInputArchiveReadProbe(WadRetainedArchiveFixture.ThugIndex(
            (@"\streams\fx\sound", 3, (uint)payload.Length)));
        var wadPath = Missing("streamsn.wad");
        (string Path, Stream Source)[] indexes = [(Missing(indexName), hed)];
        wad.Position = wad.Length;
        hed.Position = hed.Length;

        var entry = Assert.Single(WadArchive.GetFileList(wad, wadPath, indexes, token));

        Assert.Equal(3 * 2048L, entry.Offset);
        Assert.Equal(payload.Length, entry.Size);
        Assert.Equal("streams/fx/sound", entry.FullName);
        Assert.Equal([indexName], entry.WadIndexNames);
        Assert.False(entry.IsCompressed);
        var callbacks = 0;
        WadArchive.ExtractFiles(wad, wadPath, indexes, _directory, (_, _) => callbacks++, token);
        Assert.Equal(payload, await File.ReadAllBytesAsync(Output("streamsn", entry.FullName), token));
        Assert.Equal(1, callbacks);
        Assert.False(wad.WasDisposed);
        Assert.False(hed.WasDisposed);
        Assert.Equal(carrier, wad.ToArray());
    }

    /// <summary>The complete selector set retains its deduplicated union and original provenance across job ownership.</summary>
    [Fact]
    public async Task CompleteLocalizedUnionRetainsAllOriginalInputsAndProvenance()
    {
        var token = TestContext.Current.CancellationToken;
        byte[] common = [1, 2, 3];
        byte[] english = [11, 12, 13, 14];
        byte[] french = [21, 22];
        byte[] german = [31, 32, 33];
        byte[] spanish = [41, 42, 43, 44, 45];
        var bytes = WadRetainedArchiveFixture.SectorCarrier(
            (0, common), (1, english), (2, french), (3, german), (4, spanish));
        var wad = new RetainedZipRetirementStream(bytes);
        string[] indexNames = ["Streamsne.Hed", "streamsnf.hed", "STREAMSNG.HED", "streamsni.hed", "StReAmSnS.HeD"];
        byte[][] indexBytes =
        [
            WadRetainedArchiveFixture.ThugIndex((@"\streams\fx\common", 0, 3), (@"\streams\vo\en\hello", 1, 4)),
            WadRetainedArchiveFixture.ThugIndex(("/streams/fx/common", 0, 3), ("/streams/vo/fr/hello", 2, 2)),
            WadRetainedArchiveFixture.ThugIndex(("/streams/fx/common", 0, 3), ("/streams/vo/de/hello", 3, 3)),
            WadRetainedArchiveFixture.ThugIndex(("/streams/fx/common", 0, 3), ("/streams/vo/en/hello", 1, 4)),
            WadRetainedArchiveFixture.ThugIndex(("/streams/fx/common", 0, 3), ("/streams/vo/es/hello", 4, 5))
        ];
        var sources = indexBytes.Select(static index => new RetainedZipRetirementStream(index)).ToArray();
        var companions = indexNames.Select((name, index) =>
            new RetainedArchiveCompanion(Missing(name), sources[index])).ToArray();
        var wadPath = Missing("streamsn.wad");
        await using var input = new RetainedArchiveInput(wad, wadPath, ArchiveExtractionFormat.Wad, companions);
        Assert.True(input.TryLoadListing(token));
        Assert.Equal(5, input.Entries.Count);
        Assert.Equal(10, input.Entries.Sum(static entry => entry.WadIndexNames.Count));
        var byName = input.Entries.ToDictionary(static entry => entry.FullName, StringComparer.Ordinal);
        Assert.Equal(indexNames, byName["streams/fx/common"].WadIndexNames);
        Assert.Equal([indexNames[0], indexNames[3]], byName["streams/vo/en/hello"].WadIndexNames);
        Assert.Equal([indexNames[1]], byName["streams/vo/fr/hello"].WadIndexNames);
        Assert.Equal([indexNames[2]], byName["streams/vo/de/hello"].WadIndexNames);
        Assert.Equal([indexNames[4]], byName["streams/vo/es/hello"].WadIndexNames);
        Assert.Equal(new long[] { 0, 2048, 4096, 6144, 8192 },
            input.Entries.Select(static entry => entry.Offset));
        await using var lease = input.AcquireExtractionLease();
        await input.DisposeAsync();
        Assert.Equal(0, wad.ReleaseAttempts);
        Assert.All(sources, static source => Assert.Equal(0, source.ReleaseAttempts));

        var result = ArchiveExtractionOperation.Execute(new ArchiveExtractionRequest(wadPath, _directory,
            ArchiveExtractionFormat.Wad, input.Entries.Count, RetainedInput: lease), token);

        Assert.Equal(5, result.ProcessedEntryCount);
        Assert.Equal(common, await File.ReadAllBytesAsync(Output("streamsn", "streams/fx/common"), token));
        Assert.Equal(english, await File.ReadAllBytesAsync(Output("streamsn", "streams/vo/en/hello"), token));
        Assert.Equal(french, await File.ReadAllBytesAsync(Output("streamsn", "streams/vo/fr/hello"), token));
        Assert.Equal(german, await File.ReadAllBytesAsync(Output("streamsn", "streams/vo/de/hello"), token));
        Assert.Equal(spanish, await File.ReadAllBytesAsync(Output("streamsn", "streams/vo/es/hello"), token));
        Assert.Equal(5, Directory.GetFiles(_directory, "*", SearchOption.AllDirectories).Length);
        await lease.DisposeAsync();
        Assert.Equal(1, wad.ReleaseAttempts);
        Assert.All(sources, static source => Assert.Equal(1, source.ReleaseAttempts));
    }

    /// <summary>Large original WAD payloads tolerate short reads and use at most the shared 64 KiB copy buffer.</summary>
    [Fact]
    public async Task LargeBorrowedPayloadUsesBoundedShortReads()
    {
        var token = TestContext.Current.CancellationToken;
        var first = new byte[200_003];
        new Random(43).NextBytes(first);
        byte[] second = [51, 52, 53];
        var fixture = WadRetainedArchiveFixture.Legacy(1, first, second);
        using var wad = new SingleInputArchiveReadProbe(fixture.Wad);
        using var hed = new SingleInputArchiveReadProbe(fixture.Hed);
        var wadPath = Missing("fixture.wad");
        (string Path, Stream Source)[] indexes = [(Missing("fixture.HED"), hed)];
        var progress = new List<(int Current, int Total)>();

        WadArchive.ExtractFiles(wad, wadPath, indexes, _directory,
            (current, total) => progress.Add((current, total)), token);

        Assert.Equal(first, await File.ReadAllBytesAsync(Output("fixture", "assets/first.bin"), token));
        Assert.Equal(second, await File.ReadAllBytesAsync(Output("fixture", "assets/second.bin"), token));
        Assert.InRange(wad.MaximumRead, 1, 64 * 1024);
        Assert.False(wad.WasDisposed);
        Assert.False(hed.WasDisposed);
        Assert.Collection(progress,
            entry => Assert.Equal((1, 2), entry),
            entry => Assert.Equal((2, 2), entry));
        Assert.Equal(fixture.Wad, wad.ToArray());
        Assert.Equal(fixture.Hed, hed.ToArray());
    }

    /// <summary>Skipped external and out-of-range entries retain callbacks and the historical entry cancellation boundary.</summary>
    /// <param name="cancelAfter">Zero for no cancellation, or the processed-entry callback that cancels the next entry.</param>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(4)]
    public async Task SkipsAndEntryCancellationPreserveCallbacksAndSuccessfulOutputs(int cancelAfter)
    {
        var token = TestContext.Current.CancellationToken;
        byte[] first = [1, 2, 3];
        byte[] second = [4, 5, 6];
        using var wad = new SingleInputArchiveReadProbe([1, 2, 3, 4, 5, 6]);
        using var hed = new SingleInputArchiveReadProbe(WadRetainedArchiveFixture.ThugIndex(
            ("first.bin", 0, 3), ("external/../escaped.bin", 0, 0x80000001),
            ("../../outside.bin", 90, 3), ("second.bin", 3, 3)));
        var wadPath = Missing("fixture.wad");
        (string Path, Stream Source)[] indexes = [(Missing("fixture.HED"), hed)];
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        var progress = new List<(int Current, int Total)>();
        Action<int, int> callback = (current, total) =>
        {
            progress.Add((current, total));
            if (current == cancelAfter)
            {
                cancellation.Cancel();
            }
        };

        if (cancelAfter is > 0 and < 4)
        {
            var error = Assert.ThrowsAny<OperationCanceledException>(() =>
                WadArchive.ExtractFiles(wad, wadPath, indexes, _directory, callback, cancellation.Token));
            Assert.Equal(cancellation.Token, error.CancellationToken);
        }
        else
        {
            WadArchive.ExtractFiles(wad, wadPath, indexes, _directory, callback, cancellation.Token);
        }

        var expectedCallbacks = cancelAfter is > 0 and < 4 ? cancelAfter : 4;
        Assert.Equal(Enumerable.Range(1, expectedCallbacks), progress.Select(static entry => entry.Current));
        Assert.All(progress, static entry => Assert.Equal(4, entry.Total));
        Assert.Equal(first, await File.ReadAllBytesAsync(Output("fixture", "first.bin"), token));
        if (cancelAfter is 0 or 4)
        {
            Assert.Equal(second, await File.ReadAllBytesAsync(Output("fixture", "second.bin"), token));
        }
        else
        {
            Assert.False(File.Exists(Output("fixture", "second.bin")));
        }
        Assert.Equal(cancelAfter is 0 or 4 ? 2 : 1,
            Directory.GetFiles(_directory, "*", SearchOption.AllDirectories).Length);
        Assert.False(wad.WasDisposed);
        Assert.False(hed.WasDisposed);
    }

    /// <summary>A payload that becomes short leaves its previous destination and an earlier completed entry intact.</summary>
    [Fact]
    public async Task ShortPayloadPreservesPreviousDestinationAndEarlierOutput()
    {
        var token = TestContext.Current.CancellationToken;
        byte[] first = [1, 2, 3];
        byte[] second = [4, 5, 6, 7];
        byte[] sentinel = [91, 92, 93, 94, 95];
        var fixture = WadRetainedArchiveFixture.Legacy(0, first, second);
        using var wad = new SingleInputArchiveReadProbe(fixture.Wad);
        using var hed = new SingleInputArchiveReadProbe(fixture.Hed);
        var wadPath = Missing("fixture.wad");
        (string Path, Stream Source)[] indexes = [(Missing("fixture.HED"), hed)];
        var entry = WadArchive.GetFileList(wad, wadPath, indexes, token)[1];
        wad.TruncatedRange = (entry.Offset, entry.Offset + entry.Size, entry.Offset + 2);
        var destination = Output("fixture", "normal.bin");
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        await File.WriteAllBytesAsync(destination, sentinel, token);
        var callbacks = 0;

        Assert.Throws<EndOfStreamException>(() =>
            WadArchive.ExtractFiles(wad, wadPath, indexes, _directory, (_, _) => callbacks++, token));

        Assert.Equal(first, await File.ReadAllBytesAsync(Output("fixture", "a"), token));
        Assert.Equal(sentinel, await File.ReadAllBytesAsync(destination, token));
        Assert.Equal(1, callbacks);
        Assert.Equal(2, Directory.GetFiles(_directory, "*", SearchOption.AllDirectories).Length);
        Assert.False(wad.WasDisposed);
        Assert.False(hed.WasDisposed);
    }

    /// <summary>Unsafe entry names or archive stems fail preflight before publishing any otherwise safe entry.</summary>
    /// <param name="unsafeStem">Whether the unsafe component belongs to the original archive naming stem.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnsafePathsFailBeforeOutputOrCallbacks(bool unsafeStem)
    {
        var token = TestContext.Current.CancellationToken;
        using var wad = new SingleInputArchiveReadProbe([1, 2, 3, 4, 5, 6]);
        var table = unsafeStem
            ? WadRetainedArchiveFixture.Ps1Index(("safe.bin", 0, 3))
            : WadRetainedArchiveFixture.Ps1Index(("safe.bin", 0, 3), ("../../escaped.bin", 3, 3));
        using var hed = new SingleInputArchiveReadProbe(table);
        var stem = unsafeStem ? ".." : "fixture";
        var wadPath = Missing(stem + ".wad");
        (string Path, Stream Source)[] indexes = [(Missing(stem + ".HED"), hed)];
        var output = Path.Combine(_directory, "output");
        var sentinel = Path.Combine(_directory, "escaped.bin");
        byte[] original = [91, 92, 93];
        await File.WriteAllBytesAsync(sentinel, original, token);
        var callbacks = 0;

        Assert.Throws<InvalidDataException>(() =>
            WadArchive.ExtractFiles(wad, wadPath, indexes, output, (_, _) => callbacks++, token));

        Assert.Equal(0, callbacks);
        Assert.False(Directory.Exists(output));
        Assert.Equal(original, await File.ReadAllBytesAsync(sentinel, token));
        Assert.False(wad.WasDisposed);
        Assert.False(hed.WasDisposed);
    }

    /// <summary>Ordered final retirement retries the same failed HED and carrier without repeating successful releases.</summary>
    [Fact]
    public async Task FailedFinalRetirementRetriesSameSourcesInDependencyOrder()
    {
        var token = TestContext.Current.CancellationToken;
        byte[] carrier = [1, 2, 3];
        var index = WadRetainedArchiveFixture.ThugIndex(("/streams/fx/common", 0, 3));
        var firstHed = new RetainedZipRetirementStream(index, failures: 1);
        var secondHed = new RetainedZipRetirementStream(index);
        var wad = new RetainedZipRetirementStream(carrier, failures: 1);
        var wadPath = Missing("streamsn.wad");
        await using var input = new RetainedArchiveInput(wad, wadPath, ArchiveExtractionFormat.Wad,
            companions: [new RetainedArchiveCompanion(Missing("streamsne.hed"), firstHed),
                new RetainedArchiveCompanion(Missing("streamsnf.hed"), secondHed)]);
        Assert.True(input.TryLoadListing(token));
        await using var lease = input.AcquireExtractionLease();
        await input.DisposeAsync();

        var firstFailure = await Assert.ThrowsAsync<IOException>(async () => await lease.DisposeAsync());

        Assert.Same(firstHed.Failure, firstFailure);
        Assert.Equal(1, firstHed.ReleaseAttempts);
        Assert.Equal(0, secondHed.ReleaseAttempts);
        Assert.Equal(0, wad.ReleaseAttempts);
        Assert.True(firstHed.CanRead);
        await input.DisposeAsync();
        Assert.Equal(1, firstHed.ReleaseAttempts);
        var secondFailure = await Assert.ThrowsAsync<IOException>(async () => await lease.DisposeAsync());
        Assert.Same(wad.Failure, secondFailure);
        Assert.Equal(2, firstHed.ReleaseAttempts);
        Assert.Equal(1, secondHed.ReleaseAttempts);
        Assert.Equal(1, wad.ReleaseAttempts);
        Assert.False(firstHed.CanRead);
        Assert.False(secondHed.CanRead);
        Assert.True(wad.CanRead);
        Assert.Throws<ObjectDisposedException>(() => ArchiveExtractionOperation.Execute(
            new ArchiveExtractionRequest(wadPath, _directory, ArchiveExtractionFormat.Wad, 1,
                RetainedInput: lease), token));
        await lease.DisposeAsync();
        Assert.Equal(2, firstHed.ReleaseAttempts);
        Assert.Equal(1, secondHed.ReleaseAttempts);
        Assert.Equal(2, wad.ReleaseAttempts);
        Assert.False(wad.CanRead);
    }

    /// <summary>A malformed later selector cannot publish a partial listing or lose ownership of original inputs.</summary>
    [Fact]
    public async Task MalformedLaterIndexRetainsAllSourcesWithoutPublishingPartialListing()
    {
        var token = TestContext.Current.CancellationToken;
        var wad = new RetainedZipRetirementStream(new byte[2051]);
        var firstHed = new RetainedZipRetirementStream(
            WadRetainedArchiveFixture.ThugIndex(("/streams/one", 0, 3)));
        var secondHed = new RetainedZipRetirementStream(
            WadRetainedArchiveFixture.ThugIndex(("/streams/two", 1, 3))[..^1]);
        await using var input = new RetainedArchiveInput(wad, Missing("streamsn.wad"), ArchiveExtractionFormat.Wad,
            companions: [new RetainedArchiveCompanion(Missing("streamsne.hed"), firstHed),
                new RetainedArchiveCompanion(Missing("streamsnf.hed"), secondHed)]);

        Assert.Throws<InvalidDataException>(() => input.TryLoadListing(token));

        Assert.Throws<InvalidOperationException>(() => { _ = input.Entries; });
        Assert.Throws<InvalidOperationException>(() => input.AcquireExtractionLease());
        Assert.Equal(0, wad.ReleaseAttempts);
        Assert.Equal(0, firstHed.ReleaseAttempts);
        Assert.Equal(0, secondHed.ReleaseAttempts);
        Assert.Empty(Directory.GetFileSystemEntries(_directory));
        await input.DisposeAsync();
        Assert.Equal(1, wad.ReleaseAttempts);
        Assert.Equal(1, firstHed.ReleaseAttempts);
        Assert.Equal(1, secondHed.ReleaseAttempts);
    }

    /// <summary>An unsupported retained reader is rejected before the factory attempts to open a missing source.</summary>
    [Fact]
    public void FactoryRejectsUnsupportedReaderBeforeInputIo()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => RetainedArchiveInput.Open(Missing("missing.wad"),
            (ArchiveExtractionFormat)int.MaxValue, TestContext.Current.CancellationToken));
        Assert.Empty(Directory.GetFileSystemEntries(_directory));
    }

    /// <summary>Returns a nonexistent original input or index name without creating its parent directory.</summary>
    /// <param name="name">The existing WAD or HED basename used by interpretation and diagnostics.</param>
    /// <returns>A naming-only path below this test's owned directory.</returns>
    private string Missing(string name) => Path.Combine(_directory, "never-created", name);

    /// <summary>Combines the existing archive-stem output convention with a normalized logical entry path.</summary>
    /// <param name="archiveStem">The original WAD basename without its extension.</param>
    /// <param name="entry">The portable slash-separated logical asset name.</param>
    /// <returns>The exact expected output path beneath this test's bounded directory.</returns>
    private string Output(string archiveStem, string entry) =>
        Path.Combine(_directory, archiveStem, entry.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>Deletes only this test's bounded outputs after all owned carrier and companion cursors retire.</summary>
    public void Dispose() => TestDirectoryCleanup.Delete(_directory, _outputRoot, "wad-retained-");
}
