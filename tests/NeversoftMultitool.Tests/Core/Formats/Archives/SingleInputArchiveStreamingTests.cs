using NeversoftMultitool.Core.Formats.Archives;

namespace NeversoftMultitool.Tests.Core.Formats.Archives;

/// <summary>Checks original-input ownership, bounded extraction and per-entry publication for PRE, PKR and BON.</summary>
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
