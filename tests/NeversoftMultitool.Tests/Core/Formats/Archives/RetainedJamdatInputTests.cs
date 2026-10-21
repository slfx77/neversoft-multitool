using System.Runtime.CompilerServices;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Tests.Core.BinaryIO;
using NeversoftMultitool.Tests.Core.Formats.Audio;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Tests.Core.Formats.Archives;

/// <summary>Checks original JAMDAT chunks, retained jobs and ordered failed-prerequisite cleanup.</summary>
public sealed class RetainedJamdatInputTests
{
    private const int ChunkSize = 4096;
    private const int MemberSize = 6000;
    private static readonly string[] ChunkNames = ["game.1", "game.2"];
    private static readonly string[] MemberNames = ["member_000.bin", "member_001.bin"];
    private static readonly string[] RetirementOrder = ["game.1", "game.2", "primary"];
    private static readonly string[] ListingFailureOrder = ["prerequisite", "prerequisite", "game.1", "primary"];
    private static readonly string[] ExtractionFailureOrder = ["prerequisite", "prerequisite", "game.1", "game.2", "primary"];
    private static readonly byte[] FirstPayload = ExpectedPayload(1);
    private static readonly byte[] SecondPayload = ExpectedPayload(2);

    /// <summary>A closed root's admitted job uses the original primary and each companion after all names change.</summary>
    /// <param name="replaceNames">Whether unrelated bytes replace each old name instead of removing it.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OriginalChunksSurviveNameChangesAndRootRetirement(bool replaceNames)
    {
        using var directory = new AudioConversionTestDirectory();
        var fixture = await JamdatArchiveFixture.WriteAsync(directory.Path, ChunkSize, MemberSize,
            TestContext.Current.CancellationToken);
        var source = Primary(fixture.Data);
        var chunks = new List<ObservedInput>();
        var openedNames = new List<string>();
        var order = new List<string>();
        source.BeforeDispose = () => order.Add("primary");
        if (replaceNames)
        {
            await File.WriteAllBytesAsync(fixture.Path, JamdatArchiveFixture.Build(16384, 100),
                TestContext.Current.CancellationToken);
        }
        else
        {
            File.Delete(fixture.Path);
        }
        await using var input = new RetainedArchiveInput(source, fixture.Path, ArchiveExtractionFormat.Jamdat,
            openJamdatCompanion: path =>
            {
                var name = Path.GetFileName(path);
                openedNames.Add(name);
                var original = File.ReadAllBytes(path);
                var chunk = new ObservedInput(original) { BeforeDispose = () => order.Add(name) };
                chunks.Add(chunk);
                if (replaceNames)
                {
                    File.WriteAllBytes(path, new byte[original.Length]);
                }
                else
                {
                    File.Delete(path);
                }
                return chunk;
            });
        Assert.True(input.TryLoadListing(TestContext.Current.CancellationToken));
        Assert.Equal("JAMDAT", input.FormatLabel);
        Assert.Equal(ChunkNames, openedNames);
        Assert.Equal(ChunkNames, input.CompanionPaths.Select(Path.GetFileName));
        Assert.Equal(MemberNames, input.Entries.Select(static entry => entry.Name));
        Assert.Collection(input.Entries,
            first =>
            {
                Assert.Equal(JamdatArchiveFixture.HeaderLength, first.Offset);
                Assert.Equal(MemberSize, first.Size);
                Assert.False(first.IsCompressed);
            },
            second =>
            {
                Assert.Equal(JamdatArchiveFixture.HeaderLength + MemberSize, second.Offset);
                Assert.Equal(MemberSize, second.Size);
            });
        var listing = input.Entries;
        Assert.True(input.TryLoadListing(TestContext.Current.CancellationToken));
        Assert.Same(listing, input.Entries);
        await using var lease = input.AcquireExtractionLease();

        await input.DisposeAsync();

        Assert.Throws<ObjectDisposedException>(() => input.AcquireExtractionLease());
        Assert.Throws<ObjectDisposedException>(() => input.TryLoadListing(TestContext.Current.CancellationToken));
        Assert.Empty(order);
        Assert.False(source.Closed);
        Assert.All(chunks, static chunk => Assert.False(chunk.Closed));
        var output = Path.Combine(directory.Path, "output");
        var progress = new List<(int Current, int Total)>();
        var result = ArchiveExtractionOperation.Execute(new ArchiveExtractionRequest(input.InputPath, output,
            ArchiveExtractionFormat.Jamdat, 2, (current, total) =>
            {
                Assert.False(source.Closed);
                Assert.All(chunks, static chunk => Assert.False(chunk.Closed));
                Assert.True(File.Exists(MemberPath(output, current == 1 ? "member_000.bin" : "member_001.bin")));
                progress.Add((current, total));
            }, lease), TestContext.Current.CancellationToken);
        Assert.Equal(2, result.ProcessedEntryCount);
        Assert.Equal(FirstPayload, await File.ReadAllBytesAsync(MemberPath(output, "member_000.bin"),
            TestContext.Current.CancellationToken));
        Assert.Equal(SecondPayload, await File.ReadAllBytesAsync(MemberPath(output, "member_001.bin"),
            TestContext.Current.CancellationToken));
        Assert.Equal(ChunkNames, openedNames);
        Assert.Equal(replaceNames, File.Exists(fixture.Path));
        Assert.Collection(progress,
            first => Assert.Equal((1, 2), first),
            second => Assert.Equal((2, 2), second));

        await lease.DisposeAsync();

        Assert.True(source.Closed);
        Assert.Equal(1, source.DisposeAttempts);
        Assert.All(chunks, static chunk => Assert.Equal(1, chunk.DisposeAttempts));
        Assert.Equal(RetirementOrder, order);
    }

    /// <summary>Only the existing first-chunk filename can admit a joined bundle.</summary>
    /// <param name="name">A name outside the existing game.0 rule.</param>
    [Theory]
    [InlineData("data.0")]
    [InlineData("game.1")]
    public async Task WrongPrimaryNamesAreRejectedBeforeSourceReads(string name)
    {
        var source = Primary(JamdatArchiveFixture.Build(ChunkSize, MemberSize));
        source.Position = 3;
        await using var input = new RetainedArchiveInput(source, name, ArchiveExtractionFormat.Jamdat);

        Assert.False(input.TryLoadListing(TestContext.Current.CancellationToken));

        Assert.Equal(0, source.ReadCalls);
        Assert.Equal(3, source.Position);
        Assert.Throws<InvalidOperationException>(() => input.AcquireExtractionLease());
    }

    /// <summary>Missing or noncanonical numeric companions retain the original validation boundary before opening.</summary>
    /// <param name="alias">Whether game.1 is renamed to an invalid leading-zero alias rather than removed.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MissingOrAliasedCompanionRejectsBeforeOpening(bool alias)
    {
        using var directory = new AudioConversionTestDirectory();
        var fixture = await JamdatArchiveFixture.WriteAsync(directory.Path, ChunkSize, MemberSize,
            TestContext.Current.CancellationToken);
        var path = Path.Combine(directory.Path, "game.1");
        if (alias)
        {
            File.Move(path, Path.Combine(directory.Path, "game.01"));
        }
        else
        {
            File.Delete(path);
        }
        var source = Primary(fixture.Data);
        var opens = 0;
        await using var input = new RetainedArchiveInput(source, fixture.Path, ArchiveExtractionFormat.Jamdat,
            openJamdatCompanion: candidate =>
            {
                opens++;
                return File.OpenRead(candidate);
            });

        Assert.Throws<InvalidDataException>(() => input.TryLoadListing(TestContext.Current.CancellationToken));

        Assert.Equal(0, opens);
        Assert.False(source.Closed);
        Assert.Equal(0, source.DisposeAttempts);
        Assert.Throws<InvalidOperationException>(() => input.AcquireExtractionLease());
    }

    /// <summary>A collected joined array reloads through the same captured streams after every chunk name disappears.</summary>
    [Fact]
    public async Task WeakJoinedReloadDoesNotRediscoverOrReopenChunkPaths()
    {
        using var directory = new AudioConversionTestDirectory();
        var fixture = await JamdatArchiveFixture.WriteAsync(directory.Path, ChunkSize, MemberSize,
            TestContext.Current.CancellationToken);
        using var source = Primary(fixture.Data);
        var openedNames = new List<string>();
        var chunks = new List<ObservedInput>();
        await using var preparation = new JamdatArchivePreparation(source, fixture.Path, path =>
        {
            openedNames.Add(Path.GetFileName(path));
            var chunk = new ObservedInput(File.ReadAllBytes(path));
            chunks.Add(chunk);
            return chunk;
        });
        var weak = CaptureWeakJoinedReference(preparation, TestContext.Current.CancellationToken);
        File.Delete(fixture.Path);
        foreach (var name in ChunkNames)
        {
            File.Delete(Path.Combine(directory.Path, name));
        }
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
        Assert.False(weak.TryGetTarget(out _));

        var reloaded = preparation.GetData(TestContext.Current.CancellationToken);

        Assert.Equal(fixture.Data, reloaded);
        Assert.Equal(ChunkNames, openedNames);
        Assert.False(source.Closed);
        Assert.All(chunks, static chunk => Assert.False(chunk.Closed));

        await preparation.DisposeAsync();

        Assert.False(source.Closed);
        Assert.All(chunks, static chunk => Assert.Equal(1, chunk.DisposeAttempts));
    }

    /// <summary>Cancellation after one real companion is captured keeps it owned and retry never reopens that stream.</summary>
    [Fact]
    public async Task CanceledCompanionCaptureRetainsOriginalAndCanRetry()
    {
        using var directory = new AudioConversionTestDirectory();
        var fixture = await JamdatArchiveFixture.WriteAsync(directory.Path, ChunkSize, MemberSize,
            TestContext.Current.CancellationToken);
        var source = Primary(fixture.Data);
        var chunks = new List<ObservedInput>();
        var openedNames = new List<string>();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        await using var input = new RetainedArchiveInput(source, fixture.Path, ArchiveExtractionFormat.Jamdat,
            openJamdatCompanion: path =>
            {
                openedNames.Add(Path.GetFileName(path));
                var chunk = new ObservedInput(File.ReadAllBytes(path));
                chunks.Add(chunk);
                if (openedNames.Count == 1)
                {
                    cancellation.Cancel();
                }
                return chunk;
            });

        var failure = Assert.Throws<OperationCanceledException>(() => input.TryLoadListing(cancellation.Token));

        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.Equal("game.1", Assert.Single(openedNames));
        Assert.False(Assert.Single(chunks).Closed);
        Assert.False(source.Closed);
        Assert.Throws<InvalidOperationException>(() => input.AcquireExtractionLease());

        Assert.True(input.TryLoadListing(TestContext.Current.CancellationToken));

        Assert.Equal(ChunkNames, openedNames);
        Assert.Equal(MemberNames, input.Entries.Select(static entry => entry.Name));
        await input.DisposeAsync();
        Assert.True(source.Closed);
        Assert.All(chunks, static chunk => Assert.Equal(1, chunk.DisposeAttempts));
    }

    /// <summary>Existing member-boundary cancellation preserves the completed output and retries through the same lease.</summary>
    [Fact]
    public async Task CancellationAfterFirstMemberPreservesOutputAndLeaseCanRetry()
    {
        using var directory = new AudioConversionTestDirectory();
        var fixture = await JamdatArchiveFixture.WriteAsync(directory.Path, ChunkSize, MemberSize,
            TestContext.Current.CancellationToken);
        await using var input = RetainedArchiveInput.Open(fixture.Path, ArchiveExtractionFormat.Jamdat,
            TestContext.Current.CancellationToken);
        Assert.True(input.TryLoadListing(TestContext.Current.CancellationToken));
        await using var lease = input.AcquireExtractionLease();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var output = Path.Combine(directory.Path, "output");
        var callbacks = 0;

        var failure = Assert.Throws<OperationCanceledException>(() => ArchiveExtractionOperation.Execute(
            new ArchiveExtractionRequest(input.InputPath, output, ArchiveExtractionFormat.Jamdat, 2, (_, _) =>
            {
                callbacks++;
                cancellation.Cancel();
            }, lease), cancellation.Token));

        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.Equal(1, callbacks);
        Assert.Equal(FirstPayload, await File.ReadAllBytesAsync(MemberPath(output, "member_000.bin"),
            TestContext.Current.CancellationToken));
        Assert.False(File.Exists(MemberPath(output, "member_001.bin")));
        var retry = ArchiveExtractionOperation.Execute(new ArchiveExtractionRequest(input.InputPath, output,
            ArchiveExtractionFormat.Jamdat, 2, RetainedInput: lease), TestContext.Current.CancellationToken);
        Assert.Equal(2, retry.ProcessedEntryCount);
        Assert.Equal(SecondPayload, await File.ReadAllBytesAsync(MemberPath(output, "member_001.bin"),
            TestContext.Current.CancellationToken));
    }

    /// <summary>Original opener or callback markers retire before captured companions and the original primary.</summary>
    /// <param name="duringExtraction">Whether the marker originates from the first completed-member callback.</param>
    /// <remarks>This checks consumer retention using an injected existing marker, not a new producer marker.</remarks>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedPrerequisiteRetiresBeforeChunksAndPrimary(bool duringExtraction)
    {
        using var directory = new AudioConversionTestDirectory();
        var fixture = await JamdatArchiveFixture.WriteAsync(directory.Path, ChunkSize, MemberSize,
            TestContext.Current.CancellationToken);
        var primary = new IOException("original JAMDAT operation failure");
        var cleanupFailure = new IOException("JAMDAT prerequisite failed once");
        var source = Primary(fixture.Data);
        var chunks = new List<ObservedInput>();
        var order = new List<string>();
        var attempts = 0;
        var prerequisite = new TransactionalOutputRetirementTestOwner(() =>
        {
            Assert.False(source.Closed);
            Assert.All(chunks, static chunk => Assert.False(chunk.Closed));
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
            order.Add("primary");
        };
        await using var input = new RetainedArchiveInput(source, fixture.Path, ArchiveExtractionFormat.Jamdat,
            openJamdatCompanion: path =>
            {
                var name = Path.GetFileName(path);
                if (!duringExtraction && name == "game.2")
                {
                    throw primary;
                }
                var chunk = new ObservedInput(File.ReadAllBytes(path))
                {
                    BeforeDispose = () =>
                    {
                        Assert.Equal(1, prerequisite.CompletedRetirements);
                        order.Add(name);
                    }
                };
                chunks.Add(chunk);
                return chunk;
            });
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
                new ArchiveExtractionRequest(input.InputPath, output, ArchiveExtractionFormat.Jamdat, 2,
                    (_, _) => throw primary, job), TestContext.Current.CancellationToken));
        }
        else
        {
            actual = Assert.Throws<IOException>(() => input.TryLoadListing(TestContext.Current.CancellationToken));
            Assert.Throws<InvalidOperationException>(() => input.AcquireExtractionLease());
        }
        Assert.Same(primary, actual);
        Assert.IsAssignableFrom<IAsyncDisposable>(actual.Data["RetainedArchiveInput.JamdatRetirement"]);
        Assert.Equal(duringExtraction, File.Exists(MemberPath(output, "member_000.bin")));
        Assert.False(File.Exists(MemberPath(output, "member_001.bin")));
        Assert.Empty(order);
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
        Assert.False(source.Closed);
        Assert.All(chunks, static chunk => Assert.Equal(0, chunk.DisposeAttempts));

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
        Assert.All(chunks, static chunk => Assert.Equal(1, chunk.DisposeAttempts));
        Assert.Equal(duringExtraction ? ExtractionFailureOrder : ListingFailureOrder, order);
    }

    /// <summary>Removes the joined array's strong stack reference before the explicit collection observation.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference<byte[]> CaptureWeakJoinedReference(JamdatArchivePreparation preparation,
        CancellationToken token) => new(preparation.GetData(token));

    /// <summary>Captures the independently authored first physical chunk as an observable original cursor.</summary>
    private static ObservedInput Primary(byte[] bytes) => new(bytes.AsSpan(0, ChunkSize).ToArray());

    /// <summary>States exact expected member bytes without using the production member reader.</summary>
    private static byte[] ExpectedPayload(byte value)
    {
        var bytes = new byte[MemberSize];
        Array.Fill(bytes, value);
        return bytes;
    }

    /// <summary>States the existing game output directory and original numeric member name.</summary>
    private static string MemberPath(string output, string name) => Path.Combine(output, "game", name);

    /// <summary>Provides short original reads and records each final source retirement.</summary>
    private sealed class ObservedInput(byte[] bytes) : MemoryStream(bytes, writable: false)
    {
        private readonly byte[] _readBuffer = new byte[997];
        internal int ReadCalls { get; private set; }
        internal int DisposeAttempts { get; private set; }
        internal bool Closed => !CanRead;
        internal Action? BeforeDispose { get; set; }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            var read = base.Read(_readBuffer, 0, Math.Min(buffer.Length, _readBuffer.Length));
            _readBuffer.AsSpan(0, read).CopyTo(buffer);
            ReadCalls++;
            return read;
        }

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
