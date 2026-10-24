using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Tests.Core.BinaryIO;
using NeversoftMultitool.Tests.Core.Formats.Audio;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Tests.Core.Formats.Archives;

/// <summary>Checks original J2ME resource identity, source leases and failed-prerequisite ordering.</summary>
public sealed class RetainedJ2meResourceInputTests
{
    private const int HeaderLength = 25;
    private const int CopyBufferLength = 81920;
    private static readonly byte[] FirstPayload = [1, 2, 3];
    private static readonly byte[] ReplacementPayload = [99];
    private static readonly byte[] SecondPayload = [.. "MThd"u8, 0, 0, 0, 6, 0, 0, 0, 1, 0, 96];
    private static readonly string[] ExpectedRetirementOrder = ["prerequisite", "prerequisite", "source"];

    /// <summary>The original cursor supplies exact ordered resources even if its old name is absent or replaced.</summary>
    /// <param name="replaceNamingPath">Whether unrelated valid resource bytes appear at the naming path after listing.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OriginalCursorSurvivesAbsentOrReplacedNamingPath(bool replaceNamingPath)
    {
        using var directory = new AudioConversionTestDirectory();
        var source = new ObservedInput(Build(FirstPayload)) { Position = 3 };
        var path = Path.Combine(directory.Path, "res2.raw");
        await using var input = new RetainedArchiveInput(source, path, ArchiveExtractionFormat.J2meResource);
        Assert.Throws<InvalidOperationException>(() => input.AcquireExtractionLease());
        Assert.True(input.TryLoadListing(TestContext.Current.CancellationToken));
        Assert.Equal(3, source.Position);
        Assert.Equal("J2ME Resources", input.FormatLabel);
        Assert.Empty(input.CompanionPaths);
        Assert.Collection(input.Entries,
            first =>
            {
                Assert.Equal("resource_017_type_00.bin", first.Name);
                Assert.Equal(HeaderLength, first.Offset);
                Assert.Equal(FirstPayload.Length, first.Size);
                Assert.False(first.IsCompressed);
            },
            second =>
            {
                Assert.Equal("resource_066_type_03.mid", second.Name);
                Assert.Equal(HeaderLength + FirstPayload.Length, second.Offset);
                Assert.Equal(SecondPayload.Length, second.Size);
            });
        var listing = input.Entries;
        var reads = source.ReadCalls;
        Assert.True(input.TryLoadListing(TestContext.Current.CancellationToken));
        Assert.Same(listing, input.Entries);
        Assert.Equal(reads, source.ReadCalls);
        if (replaceNamingPath)
        {
            await File.WriteAllBytesAsync(path, Build(ReplacementPayload), TestContext.Current.CancellationToken);
        }
        await using var lease = input.AcquireExtractionLease();
        var output = Path.Combine(directory.Path, "output");
        var callbacks = new List<(int Current, int Total)>();

        var result = ArchiveExtractionOperation.Execute(new ArchiveExtractionRequest(path, output,
            ArchiveExtractionFormat.J2meResource, 2, (current, total) =>
            {
                Assert.False(source.Closed);
                Assert.True(File.Exists(MemberPath(output, current == 1
                    ? "resource_017_type_00.bin" : "resource_066_type_03.mid")));
                callbacks.Add((current, total));
            }, lease), TestContext.Current.CancellationToken);

        Assert.Equal(2, result.ProcessedEntryCount);
        Assert.Equal(replaceNamingPath, File.Exists(path));
        Assert.Equal(FirstPayload, await File.ReadAllBytesAsync(MemberPath(output, "resource_017_type_00.bin"),
            TestContext.Current.CancellationToken));
        Assert.Equal(SecondPayload, await File.ReadAllBytesAsync(MemberPath(output, "resource_066_type_03.mid"),
            TestContext.Current.CancellationToken));
        Assert.Collection(callbacks,
            first => Assert.Equal((1, 2), first),
            second => Assert.Equal((2, 2), second));
        Assert.Equal(3, source.Position);
        Assert.Equal(0, source.DisposeAttempts);
    }

    /// <summary>An admitted extraction outlives root closure and releases its original source only after the child.</summary>
    [Fact]
    public async Task AdmittedLeaseSurvivesRootRetirementAndRejectsNewJobs()
    {
        using var directory = new AudioConversionTestDirectory();
        var source = new ObservedInput(Build(FirstPayload));
        await using var input = new RetainedArchiveInput(source, Path.Combine(directory.Path, "res2.raw"),
            ArchiveExtractionFormat.J2meResource);
        Assert.True(input.TryLoadListing(TestContext.Current.CancellationToken));
        await using var lease = input.AcquireExtractionLease();

        await input.DisposeAsync();

        Assert.Throws<ObjectDisposedException>(() => input.TryLoadListing(TestContext.Current.CancellationToken));
        Assert.Throws<ObjectDisposedException>(() => input.AcquireExtractionLease());
        Assert.False(source.Closed);
        var callbacks = 0;
        var output = Path.Combine(directory.Path, "output");
        var result = ArchiveExtractionOperation.Execute(new ArchiveExtractionRequest(input.InputPath, output,
            ArchiveExtractionFormat.J2meResource, 2, (_, _) =>
            {
                callbacks++;
                Assert.False(source.Closed);
                Assert.Equal(0, source.DisposeAttempts);
            }, lease), TestContext.Current.CancellationToken);
        Assert.Equal(2, result.ProcessedEntryCount);
        Assert.Equal(2, callbacks);
        Assert.Equal(FirstPayload, await File.ReadAllBytesAsync(MemberPath(output, "resource_017_type_00.bin"),
            TestContext.Current.CancellationToken));

        await lease.DisposeAsync();

        Assert.True(source.Closed);
        Assert.Equal(1, source.DisposeAttempts);
        Assert.Throws<ObjectDisposedException>(() => ArchiveExtractionOperation.Execute(
            new ArchiveExtractionRequest(input.InputPath, output, ArchiveExtractionFormat.J2meResource, 2,
                RetainedInput: lease), TestContext.Current.CancellationToken));
    }

    /// <summary>A generic raw name must not turn a valid byte pattern into an admitted resource archive.</summary>
    /// <param name="name">A name excluded by the existing resource-bundle naming rule.</param>
    [Theory]
    [InlineData("table.raw")]
    [InlineData("res1.raw")]
    [InlineData("res02.raw")]
    [InlineData("res256.raw")]
    [InlineData("other.raw")]
    public async Task RejectedNamingPathsDoNotReadTheOriginalCursor(string name)
    {
        var source = new ObservedInput(Build(FirstPayload)) { Position = 3 };
        await using var input = new RetainedArchiveInput(source, name, ArchiveExtractionFormat.J2meResource);

        Assert.False(input.TryLoadListing(TestContext.Current.CancellationToken));

        Assert.Equal(0, source.ReadCalls);
        Assert.Equal(3, source.Position);
        Assert.Throws<InvalidOperationException>(() => input.AcquireExtractionLease());
    }

    /// <summary>A malformed directory returns rejection rather than admitting a partial listing or job.</summary>
    [Fact]
    public async Task MalformedDirectoryIsRejectedWithoutPublishingAListing()
    {
        var bytes = Build(FirstPayload);
        bytes[3]++;
        var source = new ObservedInput(bytes) { Position = 3 };
        await using var input = new RetainedArchiveInput(source, "RES.RAW", ArchiveExtractionFormat.J2meResource);

        Assert.False(input.TryLoadListing(TestContext.Current.CancellationToken));

        Assert.Equal(3, source.Position);
        Assert.True(source.ReadCalls > 0);
        Assert.Throws<InvalidOperationException>(() => input.AcquireExtractionLease());
        Assert.Equal(0, source.DisposeAttempts);
    }

    /// <summary>A canceled admission never reads its original source or publishes a listing.</summary>
    [Fact]
    public async Task CancellationBeforeListingDoesNotReadTheSource()
    {
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();
        var source = new ObservedInput(Build(FirstPayload));
        await using var input = new RetainedArchiveInput(source, "res.raw", ArchiveExtractionFormat.J2meResource);

        var failure = Assert.Throws<OperationCanceledException>(() => input.TryLoadListing(cancellation.Token));

        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.Equal(0, source.ReadCalls);
        Assert.Throws<InvalidOperationException>(() => input.AcquireExtractionLease());
    }

    /// <summary>Existing block-boundary cancellation retains its partial file and permits retry on the same job lease.</summary>
    [Fact]
    public async Task CancellationDuringCopyPreservesPartialOutputAndLeaseCanRetry()
    {
        using var directory = new AudioConversionTestDirectory();
        var expected = new byte[2 * CopyBufferLength + 17];
        Array.Fill(expected, (byte)7);
        var source = new ObservedInput(Build(expected)) { Position = 3 };
        await using var input = new RetainedArchiveInput(source, Path.Combine(directory.Path, "res2.raw"),
            ArchiveExtractionFormat.J2meResource);
        Assert.True(input.TryLoadListing(TestContext.Current.CancellationToken));
        await using var lease = input.AcquireExtractionLease();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        source.AfterRead = () =>
        {
            if (source.MaximumRequestedBytes > 33)
            {
                cancellation.Cancel();
            }
        };
        var callbacks = 0;
        var output = Path.Combine(directory.Path, "output");

        var failure = Assert.Throws<OperationCanceledException>(() => ArchiveExtractionOperation.Execute(
            new ArchiveExtractionRequest(input.InputPath, output, ArchiveExtractionFormat.J2meResource, 2,
                (_, _) => callbacks++, lease), cancellation.Token));

        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.Equal(0, callbacks);
        Assert.Equal(CopyBufferLength, new FileInfo(MemberPath(output, "resource_017_type_00.bin")).Length);
        Assert.False(File.Exists(MemberPath(output, "resource_066_type_03.mid")));
        Assert.Equal(3, source.Position);
        Assert.False(source.Closed);
        Assert.Equal(0, source.DisposeAttempts);
        Assert.InRange(source.MaximumRequestedBytes, 1, CopyBufferLength);
        source.AfterRead = null;

        var retry = ArchiveExtractionOperation.Execute(new ArchiveExtractionRequest(input.InputPath, output,
            ArchiveExtractionFormat.J2meResource, 2, RetainedInput: lease), TestContext.Current.CancellationToken);

        Assert.Equal(2, retry.ProcessedEntryCount);
        Assert.Equal(expected, await File.ReadAllBytesAsync(MemberPath(output, "resource_017_type_00.bin"),
            TestContext.Current.CancellationToken));
        Assert.Equal(SecondPayload, await File.ReadAllBytesAsync(MemberPath(output, "resource_066_type_03.mid"),
            TestContext.Current.CancellationToken));
        Assert.Equal(3, source.Position);
    }

    /// <summary>Marked source failures retain their exact prerequisite before either root or extraction-child release.</summary>
    /// <param name="duringExtraction">Whether the original read fails after a job was admitted rather than at listing.</param>
    /// <remarks>This injects an existing marker to test consumer transfer and retry order, not a new marker producer.</remarks>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedPrerequisiteKeepsPrimaryExceptionAndRetriesBeforeSourceRelease(bool duringExtraction)
    {
        using var directory = new AudioConversionTestDirectory();
        var primary = new IOException("original J2ME resource read failure");
        var cleanupFailure = new IOException("J2ME prerequisite cleanup failed once");
        var order = new List<string>();
        var source = new ObservedInput(Build(FirstPayload));
        var attempts = 0;
        var prerequisite = new TransactionalOutputRetirementTestOwner(() =>
        {
            Assert.False(source.Closed);
            order.Add("prerequisite");
            attempts++;
            if (attempts == 1)
            {
                throw cleanupFailure;
            }
            return ValueTask.CompletedTask;
        });
        primary.Data[StreamingMediaProcess.RetirementDataKey] = prerequisite;
        source.BeforeDispose = () =>
        {
            Assert.Equal(1, prerequisite.CompletedRetirements);
            order.Add("source");
        };
        await using var input = new RetainedArchiveInput(source, Path.Combine(directory.Path, "res2.raw"),
            ArchiveExtractionFormat.J2meResource);
        if (duringExtraction)
        {
            Assert.True(input.TryLoadListing(TestContext.Current.CancellationToken));
        }
        await using var lease = duringExtraction ? input.AcquireExtractionLease() : null;
        source.ReadFailure = primary;
        var output = Path.Combine(directory.Path, "output");
        IOException actual;
        if (lease is { } job)
        {
            actual = Assert.Throws<IOException>(() => ArchiveExtractionOperation.Execute(
                new ArchiveExtractionRequest(input.InputPath, output, ArchiveExtractionFormat.J2meResource, 2,
                    RetainedInput: job), TestContext.Current.CancellationToken));
        }
        else
        {
            actual = Assert.Throws<IOException>(() => input.TryLoadListing(TestContext.Current.CancellationToken));
            Assert.Throws<InvalidOperationException>(() => input.AcquireExtractionLease());
        }
        Assert.Same(primary, actual);
        Assert.IsAssignableFrom<IAsyncDisposable>(actual.Data["RetainedArchiveInput.J2meResourceRetirement"]);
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
        Assert.Equal(ExpectedRetirementOrder, order);
    }

    /// <summary>Authors one fixed two-record table independently of production parsing, preserving literal IDs and types.</summary>
    /// <param name="first">The exact first uncompressed resource body.</param>
    /// <returns>One strict resource stream with IDs 17 and 66 in that table order.</returns>
    internal static byte[] Build(byte[] first)
    {
        var bytes = new byte[HeaderLength + first.Length + SecondPayload.Length];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, (uint)bytes.Length - 4);
        bytes[4] = 2;
        bytes[5] = 17;
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(11), (uint)first.Length);
        bytes[15] = 66;
        bytes[16] = 3;
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(17), (uint)first.Length);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(21), (uint)SecondPayload.Length);
        first.CopyTo(bytes, HeaderLength);
        SecondPayload.CopyTo(bytes, HeaderLength + first.Length);
        return bytes;
    }

    /// <summary>States the original resource stem and literal member naming independently of production helpers.</summary>
    private static string MemberPath(string output, string name) => Path.Combine(output, "res2", name);

    /// <summary>Offers short reads, one injected read failure and observable final source retirement.</summary>
    /// <param name="bytes">The bounded independent resource fixture.</param>
    private sealed class ObservedInput(byte[] bytes) : MemoryStream(bytes, writable: false)
    {
        private readonly byte[] _shortReadBuffer = new byte[997];

        internal int ReadCalls { get; private set; }
        internal int DisposeAttempts { get; private set; }
        internal int MaximumRequestedBytes { get; private set; }
        internal bool Closed => !CanRead;
        internal IOException? ReadFailure { get; set; }
        internal Action? AfterRead { get; set; }
        internal Action? BeforeDispose { get; set; }

        /// <summary>Applies the same observation to byte-array readers.</summary>
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        /// <summary>Returns at most 997 bytes so complete reads must handle short source reads.</summary>
        public override int Read(Span<byte> buffer)
        {
            if (ReadFailure is { } failure)
            {
                throw failure;
            }
            MaximumRequestedBytes = Math.Max(MaximumRequestedBytes, buffer.Length);
            var read = base.Read(_shortReadBuffer, 0, Math.Min(buffer.Length, _shortReadBuffer.Length));
            _shortReadBuffer.AsSpan(0, read).CopyTo(buffer);
            ReadCalls++;
            if (read > 0)
            {
                AfterRead?.Invoke();
            }
            return read;
        }

        /// <summary>Records actual close attempts after the existing prerequisite has had its chance to retire.</summary>
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                DisposeAttempts++;
                BeforeDispose?.Invoke();
            }
            base.Dispose(disposing);
        }
    }
}
