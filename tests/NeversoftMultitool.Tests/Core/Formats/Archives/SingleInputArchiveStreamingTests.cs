using NeversoftMultitool.Core.Formats.Archives;
using Slfx77.Multitool.Core.Operations;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Tests.Core.Formats.Archives;

/// <summary>Checks original-input ownership, bounded extraction and per-entry publication for PRE, PKR, BON and Zodiac.</summary>
public sealed class SingleInputArchiveStreamingTests : IDisposable
{
    private const int Pre = (int)ArchiveExtractionFormat.Pre;
    private const int Pkr = (int)ArchiveExtractionFormat.Pkr;
    private const int Bon = (int)ArchiveExtractionFormat.Bon;
    private readonly string _outputRoot;
    private readonly string _directory;

    /// <summary>Creates this test's bounded synthetic destination beneath the repository's TestOutput root.</summary>
    public SingleInputArchiveStreamingTests()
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
        _directory = Path.Combine(_outputRoot, "single-input-archive-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
    }

    /// <summary>An admitted extraction retains the listed source after root release and never reopens its missing path.</summary>
    /// <param name="formatValue">The PRE, PKR or BON route whose existing directory convention must survive.</param>
    [Theory]
    [InlineData(Pre)]
    [InlineData(Pkr)]
    [InlineData(Bon)]
    public async Task AdmittedJobKeepsOriginalInputAfterRootRelease(int formatValue)
    {
        var token = TestContext.Current.CancellationToken;
        var format = (ArchiveExtractionFormat)formatValue;
        byte[] first = [10, 20, 30];
        byte[] second = [40, 50, 60, 70];
        var bytes = SingleInputArchiveFixture.Build(format, first, second);
        var stream = new SingleInputArchiveReadProbe(bytes);
        var namingPath = Path.Combine(_directory, "never-created", "fixture." + Extension(format));
        await using var input = new RetainedArchiveInput(stream, namingPath, format);
        stream.Position = stream.Length;
        Assert.True(input.TryLoadListing(token));
        Assert.Equal(2, input.Entries.Count);
        await using var lease = input.AcquireExtractionLease();
        Assert.Equal(format, lease.Format);
        Assert.Equal(namingPath, lease.InputPath);
        await input.DisposeAsync();
        Assert.Throws<ObjectDisposedException>(() => input.AcquireExtractionLease());
        Assert.False(stream.WasDisposed);
        var progress = new List<(int Current, int Total)>();

        var result = ArchiveExtractionOperation.Execute(new ArchiveExtractionRequest(namingPath, _directory,
            format, 2, (current, total) => progress.Add((current, total)), RetainedInput: lease), token);

        Assert.Equal(2, result.ProcessedEntryCount);
        Assert.Equal(first, await File.ReadAllBytesAsync(Output(format, "first"), token));
        Assert.Equal(second, await File.ReadAllBytesAsync(Output(format, "second"), token));
        Assert.Collection(progress,
            entry => Assert.Equal((1, 2), entry),
            entry => Assert.Equal((2, 2), entry));
        Assert.Equal(bytes, stream.ToArray());
        Assert.False(File.Exists(namingPath));
        Assert.False(stream.WasDisposed);
        await lease.DisposeAsync();
        Assert.True(stream.WasDisposed);
    }

    /// <summary>Stored payloads larger than the copy buffer tolerate short reads without whole-payload requests.</summary>
    /// <param name="formatValue">The archive's stored-payload route.</param>
    [Theory]
    [InlineData(Pre)]
    [InlineData(Pkr)]
    [InlineData(Bon)]
    public async Task LargeStoredPayloadUsesBoundedShortReads(int formatValue)
    {
        var token = TestContext.Current.CancellationToken;
        var format = (ArchiveExtractionFormat)formatValue;
        var payload = new byte[200_003];
        new Random(17).NextBytes(payload);
        byte[] neighbor = [0x42, 0x31, 0x19];
        var bytes = SingleInputArchiveFixture.Build(format, payload, neighbor);
        using var source = new SingleInputArchiveReadProbe(bytes);
        source.Position = source.Length;
        var progress = new List<(int Current, int Total)>();

        ExtractBorrowed(format, source, (current, total) => progress.Add((current, total)));

        Assert.Equal(payload, await File.ReadAllBytesAsync(Output(format, "first"), token));
        Assert.Equal(neighbor, await File.ReadAllBytesAsync(Output(format, "second"), token));
        Assert.InRange(source.MaximumRead, 1, 64 * 1024);
        Assert.False(source.WasDisposed);
        Assert.Equal(bytes, source.ToArray());
        Assert.Collection(progress,
            entry => Assert.Equal((1, 2), entry),
            entry => Assert.Equal((2, 2), entry));
    }

    /// <summary>Xbox BON v3 retains its narrower count field and streams the same raw DDS payloads as v4.</summary>
    [Fact]
    public async Task BonVersionThreeUsesBoundedDdsCopy()
    {
        var token = TestContext.Current.CancellationToken;
        var payload = new byte[100_007];
        new Random(29).NextBytes(payload);
        using var source = new SingleInputArchiveReadProbe(SingleInputArchiveFixture.Bon(3, ("first", payload)));

        ExtractBorrowed(ArchiveExtractionFormat.Bon, source);

        Assert.Equal(payload, await File.ReadAllBytesAsync(Output(ArchiveExtractionFormat.Bon, "first"), token));
        Assert.InRange(source.MaximumRead, 1, 64 * 1024);
        Assert.False(source.WasDisposed);
    }

    /// <summary>PKR zlib decoding uses a bounded encoded cursor and validates the independent full-output CRC.</summary>
    [Fact]
    public async Task LargePkrZlibPayloadUsesBoundedShortReads()
    {
        var token = TestContext.Current.CancellationToken;
        var payload = new byte[200_003];
        new Random(31).NextBytes(payload);
        var encoded = SingleInputArchiveFixture.Zlib(payload);
        byte[] neighbor = [1, 3, 5];
        using var source = new SingleInputArchiveReadProbe(SingleInputArchiveFixture.Pkr(
            ("first.bin", encoded, payload.Length, SingleInputArchiveFixture.Crc(payload), true),
            ("second.bin", neighbor, neighbor.Length, SingleInputArchiveFixture.Crc(neighbor), false)));

        ExtractBorrowed(ArchiveExtractionFormat.Pkr, source);

        Assert.Equal(payload, await File.ReadAllBytesAsync(Output(ArchiveExtractionFormat.Pkr, "first"), token));
        Assert.Equal(neighbor, await File.ReadAllBytesAsync(Output(ArchiveExtractionFormat.Pkr, "second"), token));
        Assert.InRange(source.MaximumRead, 1, 64 * 1024);
        Assert.False(source.WasDisposed);
    }

    /// <summary>PKR accepts a declared decoded prefix and checks only its CRC without forcing decoded EOF.</summary>
    [Fact]
    public async Task PkrDeclaredDecodedPrefixUsesPrefixCrc()
    {
        var token = TestContext.Current.CancellationToken;
        byte[] decoded = [10, 20, 30, 40, 50];
        byte[] prefix = [10, 20];
        var encoded = SingleInputArchiveFixture.Zlib(decoded);
        using var source = new SingleInputArchiveReadProbe(SingleInputArchiveFixture.Pkr(
            ("first.bin", encoded, prefix.Length, SingleInputArchiveFixture.Crc(prefix), true)));

        ExtractBorrowed(ArchiveExtractionFormat.Pkr, source);

        Assert.Equal(prefix, await File.ReadAllBytesAsync(Output(ArchiveExtractionFormat.Pkr, "first"), token));
        Assert.False(source.WasDisposed);
    }

    /// <summary>A zero-length PKR output retains the old policy of accepting undecoded invalid encoded bytes.</summary>
    [Fact]
    public async Task PkrZeroLengthPrefixDoesNotRequireZlibDecode()
    {
        using var source = new SingleInputArchiveReadProbe(SingleInputArchiveFixture.Pkr(
            ("first.bin", [255, 255, 255], 0, 0, true)));
        var callbacks = 0;

        ExtractBorrowed(ArchiveExtractionFormat.Pkr, source, (_, _) => callbacks++);

        Assert.Empty(await File.ReadAllBytesAsync(Output(ArchiveExtractionFormat.Pkr, "first"),
            TestContext.Current.CancellationToken));
        Assert.Equal(1, callbacks);
        Assert.False(source.WasDisposed);
    }

    /// <summary>Even an empty decoded prefix requires the full declared PKR encoded extent before publication.</summary>
    [Fact]
    public async Task PkrZeroLengthPrefixStillRequiresEncodedTail()
    {
        var token = TestContext.Current.CancellationToken;
        byte[] sentinel = [91, 92, 93, 94];
        using var source = new SingleInputArchiveReadProbe(SingleInputArchiveFixture.Pkr(
            ("first.bin", [255, 255, 255], 0, 0, true)));
        var entry = Assert.Single(PkrArchive.GetFileList(source));
        source.TruncatedRange = (entry.Offset, entry.Offset + entry.CompressedSize, entry.Offset + 1);
        var destination = Output(ArchiveExtractionFormat.Pkr, "first");
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        await File.WriteAllBytesAsync(destination, sentinel, token);
        var callbacks = 0;

        Assert.Throws<EndOfStreamException>(() =>
            ExtractBorrowed(ArchiveExtractionFormat.Pkr, source, (_, _) => callbacks++));

        Assert.Equal(sentinel, await File.ReadAllBytesAsync(destination, token));
        Assert.Equal(0, callbacks);
        Assert.Single(Directory.GetFiles(_directory, "*", SearchOption.AllDirectories));
        Assert.False(source.WasDisposed);
    }

    /// <summary>A payload becoming short preserves the old destination and a previous successful output.</summary>
    /// <param name="formatValue">The route whose partial entry must not replace its existing destination.</param>
    [Theory]
    [InlineData(Pre)]
    [InlineData(Pkr)]
    [InlineData(Bon)]
    public async Task ShortPayloadKeepsEarlierOutputAndExistingDestination(int formatValue)
    {
        var token = TestContext.Current.CancellationToken;
        var format = (ArchiveExtractionFormat)formatValue;
        byte[] first = [11, 12, 13];
        byte[] second = [21, 22, 23, 24];
        byte[] sentinel = [91, 92, 93, 94, 95];
        using var source = new SingleInputArchiveReadProbe(SingleInputArchiveFixture.Build(format, first, second));
        var entry = ListBorrowed(format, source)[1];
        source.TruncatedRange = (entry.Offset, entry.Offset + entry.Size, entry.Offset + 2);
        var destination = Output(format, "second");
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        await File.WriteAllBytesAsync(destination, sentinel, token);
        var callbacks = 0;

        Assert.Throws<EndOfStreamException>(() => ExtractBorrowed(format, source, (_, _) => callbacks++));

        Assert.Equal(first, await File.ReadAllBytesAsync(Output(format, "first"), token));
        Assert.Equal(sentinel, await File.ReadAllBytesAsync(destination, token));
        Assert.Equal(1, callbacks);
        Assert.Equal(2, Directory.GetFiles(_directory, "*", SearchOption.AllDirectories).Length);
        Assert.False(source.WasDisposed);
    }

    /// <summary>PKR CRC failure cannot publish decoded bytes over an existing destination.</summary>
    [Fact]
    public async Task PkrCrcFailureKeepsEarlierOutputAndExistingDestination()
    {
        var token = TestContext.Current.CancellationToken;
        byte[] first = [11, 12, 13];
        byte[] second = [21, 22, 23, 24];
        byte[] sentinel = [91, 92, 93, 94, 95];
        using var source = new SingleInputArchiveReadProbe(SingleInputArchiveFixture.Pkr(
            ("first.bin", first, first.Length, SingleInputArchiveFixture.Crc(first), false),
            ("second.bin", SingleInputArchiveFixture.Zlib(second), second.Length,
                SingleInputArchiveFixture.Crc(second) ^ 1u, true)));
        var destination = Output(ArchiveExtractionFormat.Pkr, "second");
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        await File.WriteAllBytesAsync(destination, sentinel, token);
        var callbacks = 0;

        var failure = Assert.Throws<InvalidDataException>(() =>
            ExtractBorrowed(ArchiveExtractionFormat.Pkr, source, (_, _) => callbacks++));

        Assert.Contains("CRC mismatch", failure.Message, StringComparison.Ordinal);
        Assert.Equal(first, await File.ReadAllBytesAsync(Output(ArchiveExtractionFormat.Pkr, "first"), token));
        Assert.Equal(sentinel, await File.ReadAllBytesAsync(destination, token));
        Assert.Equal(1, callbacks);
        Assert.Equal(2, Directory.GetFiles(_directory, "*", SearchOption.AllDirectories).Length);
        Assert.False(source.WasDisposed);
    }

    /// <summary>A decoded PKR stream shorter than the declared prefix fails before replacing an existing file.</summary>
    [Fact]
    public async Task PkrShortDecodedPrefixKeepsExistingDestination()
    {
        var token = TestContext.Current.CancellationToken;
        byte[] decoded = [11, 12, 13];
        byte[] sentinel = [91, 92, 93, 94];
        using var source = new SingleInputArchiveReadProbe(SingleInputArchiveFixture.Pkr(
            ("first.bin", SingleInputArchiveFixture.Zlib(decoded), decoded.Length + 1,
                SingleInputArchiveFixture.Crc(decoded), true)));
        var destination = Output(ArchiveExtractionFormat.Pkr, "first");
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        await File.WriteAllBytesAsync(destination, sentinel, token);
        var callbacks = 0;

        Assert.Throws<EndOfStreamException>(() =>
            ExtractBorrowed(ArchiveExtractionFormat.Pkr, source, (_, _) => callbacks++));

        Assert.Equal(sentinel, await File.ReadAllBytesAsync(destination, token));
        Assert.Equal(0, callbacks);
        Assert.Single(Directory.GetFiles(_directory, "*", SearchOption.AllDirectories));
        Assert.False(source.WasDisposed);
    }

    /// <summary>PKR validates payload CRC before a missing filename parent and never creates undeclared parents.</summary>
    /// <param name="corruptCrc">Whether CRC failure must take precedence over the missing embedded parent.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PkrMissingEmbeddedParentPreservesCrcFailurePrecedence(bool corruptCrc)
    {
        byte[] payload = [11, 12, 13, 14];
        var crc = SingleInputArchiveFixture.Crc(payload);
        using var source = new SingleInputArchiveReadProbe(SingleInputArchiveFixture.Pkr(
            ("missing/first.bin", payload, payload.Length, corruptCrc ? crc ^ 1u : crc, false)));
        var callbacks = 0;

        if (corruptCrc)
        {
            var failure = Assert.Throws<InvalidDataException>(() =>
                ExtractBorrowed(ArchiveExtractionFormat.Pkr, source, (_, _) => callbacks++));
            Assert.Contains("CRC mismatch", failure.Message, StringComparison.Ordinal);
        }
        else
        {
            Assert.Throws<DirectoryNotFoundException>(() =>
                ExtractBorrowed(ArchiveExtractionFormat.Pkr, source, (_, _) => callbacks++));
        }

        Assert.Equal(0, callbacks);
        Assert.True(Directory.Exists(Path.Combine(_directory, "content")));
        Assert.False(Directory.Exists(Path.Combine(_directory, "content", "missing")));
        Assert.Empty(Directory.GetFiles(_directory, "*", SearchOption.AllDirectories));
        Assert.False(source.WasDisposed);
    }

    /// <summary>Zodiac's listed cursor survives root release and a missing or replaced physical naming path.</summary>
    /// <param name="replacePath">Whether a different valid archive replaces the naming path after the original listing.</param>
    /// <returns>Completion after the admitted extraction and its final source lease have retired.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RetainedZodiacKeepsOriginalInputAfterRootRelease(bool replacePath)
    {
        var token = TestContext.Current.CancellationToken;
        var namingPath = Path.Combine(_directory, "THSL.dat");
        byte[] first = [10, 20, 30];
        byte[] second = [40, 50];
        using var source = new ZodiacReadProbe(ZodiacArchiveTests.Build(("first.bin", first), ("second.bin", second)));
        source.Position = 11;
        await using var input = new RetainedArchiveInput(source, namingPath, ArchiveExtractionFormat.Zodiac);
        Assert.True(input.TryLoadListing(token));
        Assert.Equal(11, source.Position);
        if (replacePath)
        {
            await File.WriteAllBytesAsync(namingPath, ZodiacArchiveTests.Build(("replacement.bin", [99])), token);
        }
        await using var lease = input.AcquireExtractionLease();
        await input.DisposeAsync();
        var progress = new List<(int, int)>();

        var result = ArchiveExtractionOperation.Execute(new ArchiveExtractionRequest(namingPath, _directory,
            ArchiveExtractionFormat.Zodiac, 2, (current, total) =>
            {
                Assert.True(File.Exists(ZodiacOutput(current == 1 ? "first.bin" : "second.bin")));
                progress.Add((current, total));
            }, RetainedInput: lease), token);

        Assert.Equal(2, result.ProcessedEntryCount);
        Assert.Equal(first, await File.ReadAllBytesAsync(ZodiacOutput("first.bin"), token));
        Assert.Equal(second, await File.ReadAllBytesAsync(ZodiacOutput("second.bin"), token));
        Assert.Equal(new[] { (1, 2), (2, 2) }, progress);
        Assert.Equal(11, source.Position);
        Assert.False(source.WasDisposed);
        if (replacePath)
        {
            Assert.Single(ZodiacArchive.GetFileList(namingPath));
        }
        else
        {
            Assert.False(File.Exists(namingPath));
        }
        await lease.DisposeAsync();
        Assert.True(source.WasDisposed);
    }

    /// <summary>Borrowed Zodiac extraction uses the original fixed copy bound and tolerates repeated short reads.</summary>
    /// <returns>Completion after exact opaque payloads and caller cursor ownership have been observed.</returns>
    [Fact]
    public async Task ZodiacBorrowedCopyUsesBoundedShortReadsAndPreservesCursor()
    {
        var token = TestContext.Current.CancellationToken;
        var payload = new byte[200_003];
        new Random(71).NextBytes(payload);
        using var source = new ZodiacReadProbe(ZodiacArchiveTests.Build(("first.bin", payload), ("second.bin", [42])));
        source.Position = 17;

        ZodiacArchive.ExtractFiles(source, "THSL.dat", _directory, token: token);

        Assert.Equal(payload, await File.ReadAllBytesAsync(ZodiacOutput("first.bin"), token));
        Assert.Equal(new byte[] { 42 }, await File.ReadAllBytesAsync(ZodiacOutput("second.bin"), token));
        Assert.InRange(source.MaximumRead, 65_537, 81_920);
        Assert.Equal(17, source.Position);
        Assert.False(source.WasDisposed);
    }

    /// <summary>A failed or canceled later copy keeps the prior member, destination sentinel and unrelated partial file.</summary>
    /// <param name="cancel">Whether the later source read throws the original token's cancellation instead of I/O failure.</param>
    /// <returns>Completion after exact primary failure, publication counts and destination preservation are checked.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ZodiacLaterEntryFailurePreservesPublishedAndExistingOutputs(bool cancel)
    {
        var token = TestContext.Current.CancellationToken;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var source = new ZodiacReadProbe(ZodiacArchiveTests.Build(("first.bin", [1, 2]),
            ("second.bin", new byte[200_003])));
        var second = ZodiacArchive.GetFileList(source)[1];
        var failure = cancel ? (Exception)new OperationCanceledException(cancellation.Token) : new IOException("later source failure");
        source.FailAt = second.Offset + 4093;
        source.Failure = failure;
        source.CancelBeforeFailure = cancel ? cancellation : null;
        source.Position = 13;
        Directory.CreateDirectory(Path.GetDirectoryName(ZodiacOutput("second.bin"))!);
        byte[] sentinel = [71, 72, 73];
        byte[] partial = [91, 92];
        await File.WriteAllBytesAsync(ZodiacOutput("second.bin"), sentinel, token);
        await File.WriteAllBytesAsync(ZodiacOutput("second.bin") + ".partial", partial, token);
        var progress = new List<(int, int)>();

        var observed = Record.Exception(() => ZodiacArchive.ExtractFiles(source, "THSL.dat", _directory,
            (current, total) => progress.Add((current, total)), cancellation.Token));

        Assert.Same(failure, observed);
        Assert.Equal(new byte[] { 1, 2 }, await File.ReadAllBytesAsync(ZodiacOutput("first.bin"), token));
        Assert.Equal(sentinel, await File.ReadAllBytesAsync(ZodiacOutput("second.bin"), token));
        Assert.Equal(partial, await File.ReadAllBytesAsync(ZodiacOutput("second.bin") + ".partial", token));
        Assert.Equal(new[] { (1, 2) }, progress);
        Assert.Equal(3, Directory.GetFiles(Path.GetDirectoryName(ZodiacOutput("second.bin"))!).Length);
        Assert.Equal(13, source.Position);
        Assert.False(source.WasDisposed);
    }

    /// <summary>The final zero-length member publishes before its callback, whose cancellation does not undo success.</summary>
    /// <returns>Completion after the unchanged final-callback boundary and empty output are checked.</returns>
    [Fact]
    public async Task ZodiacFinalZeroLengthCallbackCancellationKeepsSuccess()
    {
        var token = TestContext.Current.CancellationToken;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var source = new ZodiacReadProbe(ZodiacArchiveTests.Build(("first.bin", [1]), ("second.bin", [])));
        var progress = new List<(int, int)>();

        ZodiacArchive.ExtractFiles(source, "THSL.dat", _directory, (current, total) =>
        {
            Assert.True(File.Exists(ZodiacOutput(current == 1 ? "first.bin" : "second.bin")));
            progress.Add((current, total));
            if (current == total)
            {
                cancellation.Cancel();
            }
        }, cancellation.Token);

        Assert.True(cancellation.IsCancellationRequested);
        Assert.Empty(await File.ReadAllBytesAsync(ZodiacOutput("second.bin"), token));
        Assert.Equal(new[] { (1, 2), (2, 2) }, progress);
        Assert.False(source.WasDisposed);
    }

    /// <summary>Cancellation delivered by an accepted final read does not add a new post-read publication gate.</summary>
    /// <param name="finalEntry">Whether that read belongs to the final archive member.</param>
    /// <returns>Completion after the accepted entry publishes and the next legacy boundary, if any, observes cancellation.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ZodiacLastReadCancellationKeepsOriginalEntryBoundary(bool finalEntry)
    {
        var token = TestContext.Current.CancellationToken;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        var data = finalEntry ? ZodiacArchiveTests.Build(("first.bin", [1])) :
            ZodiacArchiveTests.Build(("first.bin", [1]), ("second.bin", [2]));
        using var source = new ZodiacReadProbe(data);
        source.CancelAfterReadAt = ZodiacArchive.GetFileList(source)[0].Offset;
        source.CancelAfterRead = cancellation;
        var progress = new List<(int, int)>();

        var failure = Record.Exception(() => ZodiacArchive.ExtractFiles(source, "THSL.dat", _directory,
            (current, total) => progress.Add((current, total)), cancellation.Token));

        if (finalEntry)
        {
            Assert.Null(failure);
        }
        else
        {
            Assert.Equal(cancellation.Token, Assert.IsType<OperationCanceledException>(failure).CancellationToken);
        }
        Assert.Equal(new byte[] { 1 }, await File.ReadAllBytesAsync(ZodiacOutput("first.bin"), token));
        Assert.Single(progress);
        Assert.Equal((1, finalEntry ? 1 : 2), progress[0]);
        Assert.False(File.Exists(ZodiacOutput("second.bin")));
    }

    /// <summary>A declared unfinished stage/input owner is retained before the source and is never retried during capture.</summary>
    /// <param name="marker">One actual Shared output/input or existing reader-retirement marker.</param>
    /// <returns>Completion after a failed explicit cleanup and a later successful last-lease retry.</returns>
    [Theory]
    [InlineData(StagedStreamExport.OutputRetirementDataKey)]
    [InlineData(StagedStreamExport.InputRetirementDataKey)]
    [InlineData(StreamingMediaProcess.RetirementDataKey)]
    [InlineData("SeekableInputSnapshot.InputRetirement")]
    public async Task ZodiacPendingRetirementPrecedesOriginalSource(string marker)
    {
        var token = TestContext.Current.CancellationToken;
        using var source = new ZodiacReadProbe(ZodiacArchiveTests.Build(("first.bin", [7, 8])));
        await using var input = new RetainedArchiveInput(source, "THSL.dat", ArchiveExtractionFormat.Zodiac);
        Assert.True(input.TryLoadListing(token));
        await using var lease = input.AcquireExtractionLease();
        await input.DisposeAsync();
        var pending = new ZodiacRetryableOwner();
        var failure = new IOException("marked source failure");
        failure.Data[marker] = pending;
        source.FailAt = input.Entries[0].Offset;
        source.Failure = failure;
        var callbacks = 0;

        Assert.Same(failure, Assert.Throws<IOException>(() => ArchiveExtractionOperation.Execute(
            new ArchiveExtractionRequest("THSL.dat", _directory, ArchiveExtractionFormat.Zodiac, 1,
                (_, _) => callbacks++, RetainedInput: lease), token)));
        Assert.Equal(0, pending.Attempts);
        Assert.Equal(0, callbacks);
        Assert.False(source.WasDisposed);
        Assert.Same(pending.Failure, await Assert.ThrowsAsync<IOException>(() => lease.DisposeAsync().AsTask()));
        Assert.False(source.WasDisposed);
        Assert.Equal(1, pending.Attempts);
        var reads = source.ReadCount;

        await lease.DisposeAsync();

        Assert.True(source.WasDisposed);
        Assert.Equal(2, pending.Attempts);
        Assert.Equal(reads, source.ReadCount);
    }

    /// <summary>Ordinary probe I/O remains not-archive; marked I/O preserves its exact failure and owning retry.</summary>
    /// <param name="marked">Whether that I/O failure declares a retained Shared output prerequisite.</param>
    /// <returns>Completion after the root's ordered explicit retirement.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ZodiacRetainedProbePreservesMarkedIo(bool marked)
    {
        using var source = new ZodiacReadProbe(ZodiacArchiveTests.Build(("first.bin", [1])));
        var failure = new IOException("probe source failure");
        var pending = new ZodiacRetryableOwner();
        if (marked)
        {
            failure.Data[StagedStreamExport.OutputRetirementDataKey] = pending;
        }
        source.FailAt = 0;
        source.Failure = failure;
        await using var input = new RetainedArchiveInput(source, "THSL.dat", ArchiveExtractionFormat.Zodiac);

        if (marked)
        {
            Assert.Same(failure, Assert.Throws<IOException>(() => input.TryLoadListing(TestContext.Current.CancellationToken)));
            Assert.Equal(0, pending.Attempts);
            Assert.Same(pending.Failure, await Assert.ThrowsAsync<IOException>(() => input.DisposeAsync().AsTask()));
            Assert.False(source.WasDisposed);
        }
        else
        {
            Assert.False(input.TryLoadListing(TestContext.Current.CancellationToken));
        }
        await input.DisposeAsync();
        Assert.True(source.WasDisposed);
        Assert.Equal(marked ? 2 : 0, pending.Attempts);
    }

    /// <summary>An output that names the original carrier is rejected before any entry publishes or source byte changes.</summary>
    /// <returns>Completion after the real path extractor leaves its original bytes and callback count intact.</returns>
    [Fact]
    public async Task ZodiacSourceAliasIsRefusedBeforePublication()
    {
        var token = TestContext.Current.CancellationToken;
        var path = ZodiacOutput("THSL.dat");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var data = ZodiacArchiveTests.Build(("THSL.dat", [1, 2]));
        await File.WriteAllBytesAsync(path, data, token);
        var callbacks = 0;

        Assert.Throws<InvalidDataException>(() => ZodiacArchive.ExtractFiles(path, _directory,
            (_, _) => callbacks++, token));

        Assert.Equal(data, await File.ReadAllBytesAsync(path, token));
        Assert.Equal(0, callbacks);
        Assert.Single(Directory.GetFiles(_directory, "*", SearchOption.AllDirectories));
    }

    /// <summary>Returns the unchanged Zodiac archive-stem output convention within this test's private directory.</summary>
    /// <param name="entry">The independently authored relative entry path.</param>
    /// <returns>The expected final path.</returns>
    private string ZodiacOutput(string entry) => Path.Combine(_directory, "THSL", entry);

    /// <summary>Observes original source reads and supplies deterministic short-read, I/O and cancellation boundaries.</summary>
    /// <param name="bytes">The complete independent synthetic container.</param>
    private sealed class ZodiacReadProbe(byte[] bytes) : Stream
    {
        private readonly MemoryStream _source = new(bytes, writable: false);
        internal bool WasDisposed { get; private set; }
        internal int MaximumRead { get; private set; }
        internal int ReadCount { get; private set; }
        internal long FailAt { get; set; } = long.MaxValue;
        internal Exception? Failure { get; set; }
        internal CancellationTokenSource? CancelBeforeFailure { get; set; }
        internal long CancelAfterReadAt { get; set; } = long.MaxValue;
        internal CancellationTokenSource? CancelAfterRead { get; set; }

        /// <inheritdoc />
        public override bool CanRead => _source.CanRead;

        /// <inheritdoc />
        public override bool CanSeek => _source.CanSeek;

        /// <inheritdoc />
        public override bool CanWrite => _source.CanWrite;

        /// <inheritdoc />
        public override long Length => _source.Length;

        /// <inheritdoc />
        public override long Position
        {
            get => _source.Position;
            set => _source.Position = value;
        }

        /// <summary>Returns at most4093bytes and observes only the original fixed81920-byte copy bound.</summary>
        /// <param name="buffer">The borrowed read destination.</param>
        /// <returns>The short read, or the exact injected source failure.</returns>
        public override int Read(Span<byte> buffer)
        {
            ReadCount++;
            MaximumRead = Math.Max(MaximumRead, buffer.Length);
            Assert.InRange(buffer.Length, 1, 81_920);
            if (Position >= FailAt)
            {
                CancelBeforeFailure?.Cancel();
                throw Failure ?? new IOException("Unconfigured synthetic Zodiac failure.");
            }
            var start = Position;
            var read = _source.Read(buffer[..Math.Min(buffer.Length, 4093)]);
            if (start >= CancelAfterReadAt)
            {
                CancelAfterRead?.Cancel();
            }
            return read;
        }

        /// <summary>Routes array reads through the same observation and fault boundary.</summary>
        /// <param name="buffer">The destination array.</param>
        /// <param name="offset">Its writable start.</param>
        /// <param name="count">The requested upper bound.</param>
        /// <returns>The same bounded read result.</returns>
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        /// <inheritdoc />
        public override long Seek(long offset, SeekOrigin origin) => _source.Seek(offset, origin);

        /// <inheritdoc />
        public override void Flush() => _source.Flush();

        /// <inheritdoc />
        public override void SetLength(long value) => _source.SetLength(value);

        /// <inheritdoc />
        public override void Write(byte[] buffer, int offset, int count) => _source.Write(buffer, offset, count);

        /// <summary>Records the final actual source close and disposes its private exact MemoryStream.</summary>
        /// <param name="disposing">Whether managed resources are being released.</param>
        protected override void Dispose(bool disposing)
        {
            WasDisposed = true;
            if (disposing)
            {
                _source.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    /// <summary>A declared cleanup prerequisite that fails once without pretending to be a physical disk-close fault.</summary>
    private sealed class ZodiacRetryableOwner : IAsyncDisposable
    {
        internal int Attempts { get; private set; }
        internal IOException Failure { get; } = new("expected cleanup failure");

        /// <summary>Fails the first explicit attempt, then completes the exact retained prerequisite.</summary>
        /// <returns>The original cleanup failure or successful completion.</returns>
        public ValueTask DisposeAsync()
        {
            Attempts++;
            return Attempts == 1 ? ValueTask.FromException(Failure) : ValueTask.CompletedTask;
        }
    }

    /// <summary>Dispatches only the existing borrowed format APIs without involving a physical naming path.</summary>
    /// <param name="format">The PRE, PKR or BON extraction route.</param>
    /// <param name="source">The caller-owned synthetic cursor.</param>
    /// <param name="progress">Optional existing per-entry progress callback.</param>
    private void ExtractBorrowed(ArchiveExtractionFormat format, Stream source, Action<int, int>? progress = null)
    {
        var namingPath = "fixture." + Extension(format);
        var token = TestContext.Current.CancellationToken;
        switch (format)
        {
            case ArchiveExtractionFormat.Pre:
                PreArchive.ExtractFiles(source, namingPath, _directory, progress, token);
                break;
            case ArchiveExtractionFormat.Pkr:
                PkrArchive.ExtractFiles(source, namingPath, _directory, progress, token);
                break;
            case ArchiveExtractionFormat.Bon:
                BonArchive.ExtractFiles(source, namingPath, _directory, progress, token);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(format));
        }
    }

    /// <summary>Enumerates independent fixture metadata through the borrowed APIs before enabling a payload fault.</summary>
    /// <param name="format">The fixture's original archive grammar.</param>
    /// <param name="source">The exclusively borrowed source whose original offset is irrelevant.</param>
    /// <returns>Source-order entries with payload extents available for fault injection.</returns>
    private static List<ArchiveEntry> ListBorrowed(ArchiveExtractionFormat format, Stream source) => format switch
    {
        ArchiveExtractionFormat.Pre => PreArchive.GetFileList(source),
        ArchiveExtractionFormat.Pkr => PkrArchive.GetFileList(source),
        ArchiveExtractionFormat.Bon => BonArchive.GetFileList(source),
        _ => throw new ArgumentOutOfRangeException(nameof(format))
    };

    /// <summary>Returns the route's original output directory and extension convention.</summary>
    /// <param name="format">The source grammar whose output policy is being preserved.</param>
    /// <param name="stem">The independently authored entry's base name.</param>
    /// <returns>The complete output filename inside this test's bounded directory.</returns>
    private string Output(ArchiveExtractionFormat format, string stem) => format switch
    {
        ArchiveExtractionFormat.Pre => Path.Combine(_directory, "fixture", stem + ".bin"),
        ArchiveExtractionFormat.Pkr => Path.Combine(_directory, "content", stem + ".bin"),
        ArchiveExtractionFormat.Bon => Path.Combine(_directory, "fixture", stem + ".DDS"),
        _ => throw new ArgumentOutOfRangeException(nameof(format))
    };

    /// <summary>Returns only the naming suffix required by the existing archive-stem policies.</summary>
    /// <param name="format">The selected supported archive grammar.</param>
    /// <returns>The conventional extension without its leading period.</returns>
    private static string Extension(ArchiveExtractionFormat format) => format switch
    {
        ArchiveExtractionFormat.Pre => "pre",
        ArchiveExtractionFormat.Pkr => "pkr",
        ArchiveExtractionFormat.Bon => "bon",
        _ => throw new ArgumentOutOfRangeException(nameof(format))
    };

    /// <summary>Deletes only this test's bounded synthetic directory after its retained inputs have retired.</summary>
    public void Dispose() => TestDirectoryCleanup.Delete(_directory, _outputRoot, "single-input-archive-");
}
