using System.IO.Compression;
using NeversoftMultitool.Core.Formats.Archives;

namespace NeversoftMultitool.Tests.Core.Formats.Archives;

/// <summary>Checks borrowed Deflate preparation against independently authored packets and unchanged fallback behavior.</summary>
public sealed class PakDeflateRetainedStreamingTests : IDisposable
{
    private readonly string _outputRoot;
    private readonly string _directory;

    /// <summary>Creates a uniquely owned synthetic-output directory beneath the checkout's ignored TestOutput folder.</summary>
    public PakDeflateRetainedStreamingTests()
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
        _directory = Path.Combine(_outputRoot, "pak-deflate-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
    }

    /// <summary>Large decoded resident or companion payloads survive bounded short reads without closing original sources.</summary>
    /// <param name="separate">Whether payloads reside in the separately compressed PAB rather than the primary.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LargeDeflateCoordinatesPreservePayloadsAndBorrowedSources(bool separate)
    {
        var token = TestContext.Current.CancellationToken;
        var first = new byte[200_003];
        new Random(71).NextBytes(first);
        byte[] second = [21, 22, 23, 24];
        byte[] primaryBytes;
        byte[]? companionBytes;
        if (separate)
        {
            var pair = PakRetainedArchiveFixture.Pair(4, first, second);
            primaryBytes = pair.Primary;
            companionBytes = pair.Companion;
        }
        else
        {
            primaryBytes = Deflate(PakRetainedArchiveFixture.Stored(true, true,
                ("assets/first.bin", PakRetainedArchiveFixture.QbType, 1, first),
                ("assets/second.bin", PakRetainedArchiveFixture.QbType, 2, second)));
            companionBytes = null;
        }
        using var primary = new SingleInputArchiveReadProbe(primaryBytes);
        using var companion = companionBytes is null ? null : new SingleInputArchiveReadProbe(companionBytes);
        await using var prepared = new PakArchivePreparation(primary, MissingPath());
        primary.Position = primary.Length;
        prepared.Initialize(TestContext.Current.CancellationToken);
        Assert.True(PakArchive.IsPakArchive(prepared));
        Assert.Equal(["assets/first.bin", "assets/second.bin"],
            PakArchive.GetFileList(prepared, separate).Select(static entry => entry.FullName));

        PakArchive.ExtractFiles(prepared, companion, _directory, token: token);

        Assert.Equal(first, await File.ReadAllBytesAsync(Output("assets/first.bin"), token));
        Assert.Equal(second, await File.ReadAllBytesAsync(Output("assets/second.bin"), token));
        Assert.InRange(primary.MaximumRead, 1, 64 * 1024);
        Assert.Equal(primaryBytes, primary.ToArray());
        if (companion is not null)
        {
            Assert.InRange(companion.MaximumRead, 1, 64 * 1024);
            Assert.Equal(companionBytes, companion.ToArray());
        }
        await prepared.DisposeAsync();
        Assert.False(primary.WasDisposed);
        Assert.False(companion?.WasDisposed ?? false);
        string[] expected = [Output("assets/first.bin"), Output("assets/second.bin")];
        Assert.Equal(expected.Order(StringComparer.Ordinal),
            Directory.GetFiles(_directory, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal));
    }

    /// <summary>A child operation retains its original Deflate primary and companion after the source root retires.</summary>
    [Fact]
    public async Task ChildExtractionRetainsExactDeflateInputsAfterRootRelease()
    {
        var token = TestContext.Current.CancellationToken;
        byte[] first = [11, 12, 13];
        byte[] second = [21, 22, 23, 24];
        var pair = PakRetainedArchiveFixture.Pair(4, first, second);
        var primary = new RetainedZipRetirementStream(pair.Primary);
        var companion = new RetainedZipRetirementStream(pair.Companion!);
        var path = MissingPath();
        await using var input = new RetainedArchiveInput(primary, path, ArchiveExtractionFormat.Pak,
            companions: [new RetainedArchiveCompanion(PakArchive.GetPabPath(path), companion)]);
        Assert.True(input.TryLoadListing(token));
        await using var lease = input.AcquireExtractionLease();
        await input.DisposeAsync();
        Assert.Equal(0, primary.ReleaseAttempts);
        Assert.Equal(0, companion.ReleaseAttempts);

        var result = ArchiveExtractionOperation.Execute(new ArchiveExtractionRequest(path, _directory,
            ArchiveExtractionFormat.Pak, 2, RetainedInput: lease), token);

        Assert.Equal(2, result.ProcessedEntryCount);
        Assert.Equal(first, await File.ReadAllBytesAsync(Output("assets/first.bin"), token));
        Assert.Equal(second, await File.ReadAllBytesAsync(Output("assets/second.bin"), token));
        Assert.Equal(pair.Primary, primary.ToArray());
        Assert.Equal(pair.Companion, companion.ToArray());
        Assert.False(File.Exists(path));
        Assert.False(File.Exists(PakArchive.GetPabPath(path)));
        await lease.DisposeAsync();
        Assert.Equal(1, primary.ReleaseAttempts);
        Assert.Equal(1, companion.ReleaseAttempts);
    }

    /// <summary>Malformed Deflate and a valid non-table Deflate payload cannot become an archive merely by decoding.</summary>
    [Fact]
    public async Task MalformedAndNonTableDeflateRemainRejectedWithoutClosingInputs()
    {
        byte[][] inputs = [[0x07], Deflate("not a PAK table"u8.ToArray())];
        foreach (var bytes in inputs)
        {
            using var source = new SingleInputArchiveReadProbe(bytes);
            await using var prepared = new PakArchivePreparation(source, MissingPath());
            prepared.Initialize(TestContext.Current.CancellationToken);

            Assert.False(PakArchive.IsPakArchive(prepared));
            Assert.Empty(PakArchive.GetFileList(prepared));
            Assert.Equal(bytes, source.ToArray());
            await prepared.DisposeAsync();
            Assert.False(source.WasDisposed);
        }
        Assert.Empty(Directory.GetFileSystemEntries(_directory));
    }

    /// <summary>A failed Deflate probe rewinds before the existing headerless literal-LZSS primary and PAB fallback.</summary>
    [Fact]
    public async Task DeflateProbePreservesExistingLzssFallback()
    {
        var token = TestContext.Current.CancellationToken;
        byte[] first = [51, 52, 53];
        byte[] second = [61, 62, 63, 64];
        var pair = PakRetainedArchiveFixture.Pair(5, first, second);
        using var primary = new SingleInputArchiveReadProbe(pair.Primary);
        using var companion = new SingleInputArchiveReadProbe(pair.Companion!);
        await using var prepared = new PakArchivePreparation(primary, MissingPath());
        prepared.Initialize(TestContext.Current.CancellationToken);
        Assert.True(PakArchive.IsPakArchive(prepared));

        PakArchive.ExtractFiles(prepared, companion, _directory, token: token);

        Assert.Equal(first, await File.ReadAllBytesAsync(Output("assets/first.bin"), token));
        Assert.Equal(second, await File.ReadAllBytesAsync(Output("assets/second.bin"), token));
        Assert.Equal(pair.Primary, primary.ToArray());
        Assert.Equal(pair.Companion, companion.ToArray());
        await prepared.DisposeAsync();
        Assert.False(primary.WasDisposed);
        Assert.False(companion.WasDisposed);
    }

    /// <summary>Valid and malformed Deflate companions retain exact I/O failures in unused tails before any output publication.</summary>
    /// <param name="malformed">Whether the companion begins with a rejected Deflate block rather than valid compressed payloads.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CompanionTailReadFailurePreventsPublication(bool malformed)
    {
        var token = TestContext.Current.CancellationToken;
        var pair = PakRetainedArchiveFixture.Pair(4, [11, 12, 13], [21, 22, 23, 24]);
        byte[] compressed = malformed ? [0x07] : pair.Companion!;
        var encoded = new byte[compressed.Length + 100_000];
        compressed.CopyTo(encoded, 0);
        using var primary = new SingleInputArchiveReadProbe(pair.Primary);
        using var companion = new QZipExtractionReadProbe(encoded) { FailureOffset = 50_000 };
        await using var prepared = new PakArchivePreparation(primary, MissingPath());
        prepared.Initialize(TestContext.Current.CancellationToken);
        var existing = Output("assets/first.bin");
        Directory.CreateDirectory(Path.GetDirectoryName(existing)!);
        byte[] previous = [91, 92, 93];
        await File.WriteAllBytesAsync(existing, previous, token);
        var callbacks = 0;

        var failure = Assert.Throws<IOException>(() => PakArchive.ExtractFiles(prepared, companion, _directory,
            (_, _) => callbacks++, token));

        Assert.Same(companion.Failure, failure);
        Assert.Equal(0, callbacks);
        Assert.Equal(previous, await File.ReadAllBytesAsync(existing, token));
        Assert.Equal(existing, Assert.Single(Directory.GetFiles(_directory, "*", SearchOption.AllDirectories)));
        Assert.Equal(encoded, companion.ToArray());
        Assert.InRange(companion.MaximumRead, 1, 64 * 1024);
        await prepared.DisposeAsync();
        Assert.False(primary.WasDisposed);
        Assert.False(companion.WasDisposed);
    }

    /// <summary>Extraction cancellation stops compressed companion admission before consuming the remaining source.</summary>
    /// <param name="layout">Four selects Deflate; five selects the existing literal-LZSS wrapper.</param>
    [Theory]
    [InlineData(4)]
    [InlineData(5)]
    public async Task CompanionCancellationStopsTheReadBeforeEntryPreflight(int layout)
    {
        var token = TestContext.Current.CancellationToken;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        var first = new byte[220_003];
        new Random(71).NextBytes(first);
        var pair = PakRetainedArchiveFixture.Pair(layout, first, [21, 22, 23, 24]);
        var encoded = Assert.IsType<byte[]>(pair.Companion);
        Assert.True(encoded.Length > 200_000);
        using var primary = new SingleInputArchiveReadProbe(pair.Primary);
        long readExtent = 0;
        using var companion = new QZipExtractionReadProbe(encoded)
        {
            AfterRead = (position, count) =>
            {
                if (count > 0)
                {
                    readExtent = Math.Max(readExtent, position + count);
                    if (!cancellation.IsCancellationRequested)
                    {
                        cancellation.Cancel();
                    }
                }
            }
        };
        await using var prepared = new PakArchivePreparation(primary, MissingPath());
        prepared.Initialize(token);
        var existing = Output("assets/first.bin");
        Directory.CreateDirectory(Path.GetDirectoryName(existing)!);
        byte[] previous = [91, 92, 93];
        await File.WriteAllBytesAsync(existing, previous, token);
        var callbacks = 0;

        var failure = Assert.ThrowsAny<OperationCanceledException>(() => PakArchive.ExtractFiles(
            prepared, companion, _directory, (_, _) => callbacks++, cancellation.Token));

        Assert.Equal(cancellation.Token, failure.CancellationToken);
        // The old route also canceled at entry preflight, but only after reading the entire companion.
        // Range cursors restore Position, so record actual read extents instead of the final cursor position.
        Assert.InRange(readExtent, 1L, encoded.LongLength - 1);
        Assert.Equal(0, callbacks);
        Assert.Equal(previous, await File.ReadAllBytesAsync(existing, token));
        Assert.Equal(existing, Assert.Single(Directory.GetFiles(_directory, "*", SearchOption.AllDirectories)));
        Assert.Equal(encoded, companion.ToArray());
        await prepared.DisposeAsync();
        Assert.False(primary.WasDisposed);
        Assert.False(companion.WasDisposed);
    }

    /// <summary>Authors a headerless Deflate wrapper independently of the production decoder.</summary>
    /// <param name="decoded">The exact synthetic decoded coordinate bytes.</param>
    /// <returns>An independently owned complete wrapper.</returns>
    private static byte[] Deflate(byte[] decoded)
    {
        using var output = new MemoryStream();
        using (var compressor = new DeflateStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            compressor.Write(decoded);
        }
        return output.ToArray();
    }

    /// <summary>Supplies only original naming semantics; this synthetic source path must never be reopened.</summary>
    /// <returns>A nonexistent primary filename within the owned test directory.</returns>
    private string MissingPath() => Path.Combine(_directory, "missing", "fixture.pak.xen");

    /// <summary>Resolves the existing archive-stem and embedded-name output convention.</summary>
    /// <param name="entry">The original embedded logical filename.</param>
    /// <returns>The exact expected extraction destination.</returns>
    private string Output(string entry) => Path.Combine(_directory, "fixture.pak",
        entry.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>Removes only the test's path-checked synthetic fixture subtree.</summary>
    public void Dispose() => TestDirectoryCleanup.Delete(_directory, _outputRoot, "pak-deflate-");
}
