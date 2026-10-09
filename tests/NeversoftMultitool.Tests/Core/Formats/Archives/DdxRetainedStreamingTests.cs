using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Archives;

namespace NeversoftMultitool.Tests.Core.Formats.Archives;

/// <summary>Checks original DDX ownership, bounded staged reads and historical callback/publication boundaries.</summary>
public sealed class DdxRetainedStreamingTests : IDisposable
{
    private static readonly byte[] First = [11, 12, 13];
    private static readonly byte[] Second = [21, 22, 23, 24];
    private readonly string _outputRoot;
    private readonly string _directory;

    /// <summary>Creates bounded output storage under the actual checkout without writing or copying archive inputs.</summary>
    public DdxRetainedStreamingTests()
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
        _directory = Path.Combine(_outputRoot, "ddx-retained-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
    }

    /// <summary>A child retains the original DDX after root closure and preserves metadata and ignored words without reopening paths.</summary>
    [Fact]
    public async Task ChildRetainsOriginalSourceAfterRootClosure()
    {
        var token = TestContext.Current.CancellationToken;
        var bytes = DdxRetainedFixture.Build(("assets/first.dds", First), ("assets/second.dds", Second));
        var source = new RetainedZipRetirementStream(bytes);
        var path = Missing("fixture.ddx");
        await using var input = new RetainedArchiveInput(source, path, ArchiveExtractionFormat.Ddx);
        source.Position = source.Length;
        Assert.True(input.TryLoadListing(token));
        Assert.Equal(2, input.Entries.Count);
        Assert.Equal("assets/first.dds", input.Entries[0].Name);
        Assert.Equal("assets/second.dds", input.Entries[1].FullName);
        Assert.Equal(544, input.Entries[0].Offset);
        Assert.Equal(547, input.Entries[1].Offset);
        Assert.Equal(First.Length, input.Entries[0].Size);
        Assert.Equal(Second.Length, input.Entries[1].Size);
        Assert.All(input.Entries, static entry =>
        {
            Assert.Empty(entry.Directory);
            Assert.False(entry.IsCompressed);
            Assert.Equal(0u, entry.Crc);
            Assert.Equal(0, entry.CompressedSize);
        });
        Assert.Equal(0xC0FFEE42u, BinaryPrimitives.ReadUInt32LittleEndian(bytes));
        Assert.Equal(uint.MaxValue, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(4)));
        await using var lease = input.AcquireExtractionLease();
        await input.DisposeAsync();
        Assert.Throws<ObjectDisposedException>(() => input.AcquireExtractionLease());
        Assert.Equal(0, source.ReleaseAttempts);
        var progress = new List<(int Current, int Total)>();

        var result = ArchiveExtractionOperation.Execute(new ArchiveExtractionRequest(path, _directory,
            ArchiveExtractionFormat.Ddx, 2, (current, total) => progress.Add((current, total)), lease), token);

        Assert.Equal(2, result.ProcessedEntryCount);
        Assert.Equal(First, await File.ReadAllBytesAsync(Output("assets/first.dds"), token));
        Assert.Equal(Second, await File.ReadAllBytesAsync(Output("assets/second.dds"), token));
        Assert.Collection(progress, entry => Assert.Equal((1, 2), entry), entry => Assert.Equal((2, 2), entry));
        Assert.False(File.Exists(path));
        Assert.Equal(bytes, source.ToArray());
        await lease.DisposeAsync();
        Assert.Equal(1, source.ReleaseAttempts);
        Assert.False(source.CanRead);
    }

    /// <summary>A large raw DDX entry tolerates short reads and requests no copy/read buffer above 64 KiB.</summary>
    [Fact]
    public async Task LargeEntryUsesBoundedBorrowedReads()
    {
        var token = TestContext.Current.CancellationToken;
        var payload = new byte[200_003];
        new Random(71).NextBytes(payload);
        var bytes = DdxRetainedFixture.Build(("assets/first.dds", payload), ("assets/second.dds", Second));
        using var source = new SingleInputArchiveReadProbe(bytes);
        source.Position = source.Length;
        Assert.Equal(2, DdxArchive.GetFileList(source).Count);
        var callbacks = 0;

        DdxArchive.ExtractFiles(source, Missing("fixture.ddx"), _directory, (_, _) => callbacks++, token);

        Assert.Equal(payload, await File.ReadAllBytesAsync(Output("assets/first.dds"), token));
        Assert.Equal(Second, await File.ReadAllBytesAsync(Output("assets/second.dds"), token));
        Assert.InRange(source.MaximumRead, 1, 64 * 1024);
        Assert.Equal(2, callbacks);
        Assert.False(source.WasDisposed);
        Assert.Equal(bytes, source.ToArray());
    }

    /// <summary>Zero-length payloads and duplicate names retain separate callbacks and replace their destination in source order.</summary>
    [Fact]
    public async Task ZeroAndDuplicateEntriesKeepOriginalPublicationOrder()
    {
        var token = TestContext.Current.CancellationToken;
        using var source = new SingleInputArchiveReadProbe(DdxRetainedFixture.Build(
            ("assets/same.dds", []), ("assets/same.dds", First), ("assets/same.dds", Second)));
        var entries = DdxArchive.GetFileList(source);
        Assert.Equal(3, entries.Count);
        Assert.Equal(0, entries[0].Size);
        var callbacks = new List<(int Current, int Total)>();
        var lengths = new List<long>();

        DdxArchive.ExtractFiles(source, Missing("fixture.ddx"), _directory, (current, total) =>
        {
            callbacks.Add((current, total));
            lengths.Add(new FileInfo(Output("assets/same.dds")).Length);
        }, token);

        Assert.Collection(lengths, length => Assert.Equal(0, length), length => Assert.Equal(3, length),
            length => Assert.Equal(4, length));
        Assert.Collection(callbacks, entry => Assert.Equal((1, 3), entry), entry => Assert.Equal((2, 3), entry),
            entry => Assert.Equal((3, 3), entry));
        Assert.Equal(Second, await File.ReadAllBytesAsync(Output("assets/same.dds"), token));
        Assert.Single(Directory.GetFiles(_directory, "*", SearchOption.AllDirectories));
        Assert.False(source.WasDisposed);
    }

    /// <summary>A throwing completed-entry observer preserves its exact failure and the already published first texture.</summary>
    [Fact]
    public async Task CallbackFailurePreservesPublishedEntryAndStopsLaterCopy()
    {
        var token = TestContext.Current.CancellationToken;
        using var source = new SingleInputArchiveReadProbe(DdxRetainedFixture.Build(
            ("assets/first.dds", First), ("assets/second.dds", Second)));
        var failure = new IOException("The completed texture observer failed.");
        var callbacks = 0;

        var observed = Assert.Throws<IOException>(() => DdxArchive.ExtractFiles(source, Missing("fixture.ddx"),
            _directory, (_, _) =>
            {
                callbacks++;
                throw failure;
            }, token));

        Assert.Same(failure, observed);
        Assert.Equal(1, callbacks);
        Assert.Equal(First, await File.ReadAllBytesAsync(Output("assets/first.dds"), token));
        Assert.False(File.Exists(Output("assets/second.dds")));
        Assert.False(source.WasDisposed);
    }

    /// <summary>Canceling from completed-entry callbacks retains original entry admission and final-callback success.</summary>
    /// <param name="cancelAfter">The completed one-based entry that requests cancellation.</param>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task CallbackCancellationPreservesOriginalCompletionBoundary(int cancelAfter)
    {
        var token = TestContext.Current.CancellationToken;
        using var source = new SingleInputArchiveReadProbe(DdxRetainedFixture.Build(
            ("assets/first.dds", First), ("assets/second.dds", Second)));
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        var callbacks = 0;
        Action<int, int> progress = (current, _) =>
        {
            callbacks++;
            if (current == cancelAfter)
            {
                cancellation.Cancel();
            }
        };

        if (cancelAfter == 1)
        {
            var observed = Assert.ThrowsAny<OperationCanceledException>(() => DdxArchive.ExtractFiles(source,
                Missing("fixture.ddx"), _directory, progress, cancellation.Token));
            Assert.Equal(cancellation.Token, observed.CancellationToken);
        }
        else
        {
            DdxArchive.ExtractFiles(source, Missing("fixture.ddx"), _directory, progress, cancellation.Token);
        }
        Assert.Equal(cancelAfter, callbacks);
        Assert.Equal(First, await File.ReadAllBytesAsync(Output("assets/first.dds"), token));
        Assert.Equal(cancelAfter == 2, File.Exists(Output("assets/second.dds")));
        Assert.False(source.WasDisposed);
    }

    /// <summary>Cancellation arriving inside an admitted short-read copy finishes that texture and callback before stopping the next entry.</summary>
    [Fact]
    public async Task CancellationDuringAdmittedCopyFinishesEntryBeforeNextAdmission()
    {
        var token = TestContext.Current.CancellationToken;
        var payload = new byte[200_003];
        new Random(73).NextBytes(payload);
        using var original = new SingleInputArchiveReadProbe(DdxRetainedFixture.Build(
            ("assets/first.dds", payload), ("assets/second.dds", Second)));
        var entry = DdxArchive.GetFileList(original)[0];
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var source = new DdxReadCancellationStream(original, entry.Offset, cancellation.Cancel);
        var callbacks = 0;

        var observed = Assert.ThrowsAny<OperationCanceledException>(() => DdxArchive.ExtractFiles(source,
            Missing("fixture.ddx"), _directory, (current, total) =>
            {
                Assert.True(source.Triggered);
                Assert.True(cancellation.IsCancellationRequested);
                Assert.Equal(1, current);
                Assert.Equal(2, total);
                callbacks++;
            }, cancellation.Token));

        Assert.Equal(cancellation.Token, observed.CancellationToken);
        Assert.True(source.Triggered);
        Assert.Equal(1, callbacks);
        Assert.Equal(payload, await File.ReadAllBytesAsync(Output("assets/first.dds"), token));
        Assert.False(File.Exists(Output("assets/second.dds")));
        Assert.InRange(original.MaximumRead, 1, 64 * 1024);
        Assert.False(original.WasDisposed);
    }

    /// <summary>A later short payload cannot replace its existing destination or erase an earlier complete texture.</summary>
    [Fact]
    public async Task ShortPayloadPreservesPreviousDestinationAndEarlierSuccess()
    {
        var token = TestContext.Current.CancellationToken;
        using var source = new SingleInputArchiveReadProbe(DdxRetainedFixture.Build(
            ("assets/first.dds", First), ("assets/second.dds", Second)));
        var entry = DdxArchive.GetFileList(source)[1];
        source.TruncatedRange = (entry.Offset, entry.Offset + entry.Size, entry.Offset + 2);
        var destination = Output("assets/second.dds");
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        byte[] previous = [91, 92, 93, 94, 95];
        await File.WriteAllBytesAsync(destination, previous, token);
        var callbacks = 0;

        Assert.Throws<EndOfStreamException>(() => DdxArchive.ExtractFiles(source, Missing("fixture.ddx"),
            _directory, (_, _) => callbacks++, token));

        Assert.Equal(First, await File.ReadAllBytesAsync(Output("assets/first.dds"), token));
        Assert.Equal(previous, await File.ReadAllBytesAsync(destination, token));
        Assert.Equal(1, callbacks);
        Assert.Equal(2, Directory.GetFiles(_directory, "*", SearchOption.AllDirectories).Length);
        Assert.False(source.WasDisposed);
    }

    /// <summary>An unsafe later name or original archive stem fails full preflight before any safe texture publishes.</summary>
    /// <param name="unsafeStem">Whether traversal is in the naming-only archive path rather than its second member.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnsafePathsFailBeforeAnyOutputOrCallback(bool unsafeStem)
    {
        var token = TestContext.Current.CancellationToken;
        using var source = new SingleInputArchiveReadProbe(DdxRetainedFixture.Build(
            ("assets/first.dds", First), (unsafeStem ? "assets/second.dds" : "../../escaped.dds", Second)));
        var path = Missing(unsafeStem ? "...ddx" : "fixture.ddx");
        var output = Path.Combine(_directory, "output");
        var escaped = Path.Combine(_directory, "escaped.dds");
        byte[] previous = [91, 92, 93];
        await File.WriteAllBytesAsync(escaped, previous, token);
        var callbacks = 0;

        Assert.Throws<InvalidDataException>(() => DdxArchive.ExtractFiles(source, path, output,
            (_, _) => callbacks++, token));

        Assert.Equal(0, callbacks);
        Assert.False(Directory.Exists(output));
        Assert.Equal(previous, await File.ReadAllBytesAsync(escaped, token));
        Assert.False(source.WasDisposed);
    }

    /// <summary>A malformed later range cannot publish a partial listing or orphan its retained original input.</summary>
    [Fact]
    public async Task MalformedListingKeepsAdmissionClosedAndRetirementAvailable()
    {
        var token = TestContext.Current.CancellationToken;
        var bytes = DdxRetainedFixture.Build(("assets/first.dds", First), ("assets/second.dds", Second));
        var source = new RetainedZipRetirementStream(bytes[..^1]);
        await using var input = new RetainedArchiveInput(source, Missing("fixture.ddx"), ArchiveExtractionFormat.Ddx);

        Assert.Throws<InvalidDataException>(() => input.TryLoadListing(token));

        Assert.Throws<InvalidOperationException>(() => { _ = input.Entries; });
        Assert.Throws<InvalidOperationException>(() => input.AcquireExtractionLease());
        Assert.Equal(0, source.ReleaseAttempts);
        Assert.Empty(Directory.GetFileSystemEntries(_directory));
        await input.DisposeAsync();
        Assert.Equal(1, source.ReleaseAttempts);
        Assert.False(source.CanRead);
    }

    /// <summary>Returns a nonexistent DDX path supplying only the original output stem and diagnostics.</summary>
    /// <param name="name">The original basename.</param><returns>The naming-only path below this owned directory.</returns>
    private string Missing(string name) => Path.Combine(_directory, "never-created", name);

    /// <summary>Combines the original extraction stem with a portable logical texture name.</summary>
    /// <param name="entry">The source's complete logical name.</param><returns>The exact expected output path.</returns>
    private string Output(string entry) => Path.Combine(_directory, "fixture", entry.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>Removes only this test's bounded output after its inputs and leased jobs retire.</summary>
    public void Dispose() => TestDirectoryCleanup.Delete(_directory, _outputRoot, "ddx-retained-");
}
