using System.IO.Compression;
using System.Text;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Tests.Core.BinaryIO;
using NeversoftMultitool.Tests.Core.Formats.Audio;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Tests.Core.Formats.Archives;

/// <summary>Checks bounded DTRZ member capture, exact publication and original-source retirement.</summary>
public sealed class DtrzStreamExtractionTests
{
    /// <summary>Extracts incompressible members through short reads without an eager encoded payload request.</summary>
    [Fact]
    public void ExtractFiles_BoundedShortReadsPublishExactMembersBeforeCallbacks()
    {
        using var directory = new AudioConversionTestDirectory();
        var expected = new byte[128 * 1024];
        new Random(1977).NextBytes(expected);
        byte[] second = [4, 8, 15];
        var fixture = Build(("first.bin", (uint)expected.Length, stream => stream.Write(expected)),
            ("second.bin", (uint)second.Length, stream => stream.Write(second)));
        var original = fixture.Data.ToArray();
        using var source = new DtrzExtractionTestStream(fixture.Data);
        var output = Path.Combine(directory.Path, "output");
        var progress = new List<(int, int)>();

        DtrzArchive.ExtractFiles(source, Path.Combine(directory.Path, "game_data.dz"), output,
            (current, total) =>
            {
                var name = current == 1 ? "first.bin" : "second.bin";
                Assert.True(File.Exists(MemberPath(output, name)));
                progress.Add((current, total));
            }, TestContext.Current.CancellationToken);

        Assert.Equal(expected, File.ReadAllBytes(MemberPath(output, "first.bin")));
        Assert.Equal(second, File.ReadAllBytes(MemberPath(output, "second.bin")));
        Assert.Equal(new[] { (1, 2), (2, 2) }, progress);
        Assert.InRange(source.MaximumRequestedBytes, 1, 64 * 1024);
        Assert.False(source.Closed);
        Assert.Equal(0, source.DisposeAttempts);
        Assert.Equal(original, fixture.Data);
    }

    /// <summary>Spills one moderately expanded member through fixed workspace instead of allocating its decoded extent.</summary>
    [Fact]
    public void ExtractFiles_ExpandedMemberUsesBoundedManagedWorkspace()
    {
        using var directory = new AudioConversionTestDirectory();
        const int expandedBytes = 4 * 1024 * 1024;
        var pattern = new byte[64 * 1024];
        Array.Fill(pattern, (byte)0x5A);
        var fixture = Build(("expanded.bin", expandedBytes, stream =>
        {
            for (var offset = 0; offset < expandedBytes; offset += pattern.Length)
            {
                stream.Write(pattern);
            }
        }));
        using var source = new DtrzExtractionTestStream(fixture.Data);
        var output = Path.Combine(directory.Path, "output");
        var before = GC.GetAllocatedBytesForCurrentThread();

        DtrzArchive.ExtractFiles(source, Path.Combine(directory.Path, "game_data.dz"), output,
            token: TestContext.Current.CancellationToken);

        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(allocated < 2 * 1024 * 1024,
            $"A 4 MiB expanded member allocated {allocated} managed bytes instead of bounded workspace.");
        using var input = File.OpenRead(MemberPath(output, "expanded.bin"));
        Assert.Equal(expandedBytes, input.Length);
        var buffer = new byte[32 * 1024];
        long inspected = 0;
        int count;
        while ((count = input.Read(buffer)) > 0)
        {
            Assert.Equal(-1, buffer.AsSpan(0, count).IndexOfAnyExcept((byte)0x5A));
            inspected += count;
        }
        Assert.Equal(expandedBytes, inspected);
        Assert.False(source.Closed);
    }

    /// <summary>Preserves the exact original read failure before any destination directory or completion callback exists.</summary>
    [Fact]
    public void ExtractFiles_SourceFailureDoesNotCreateOutputOrCloseBorrowedInput()
    {
        using var directory = new AudioConversionTestDirectory();
        var fixture = Build(("one.bin", 3, stream => stream.Write([1, 2, 3])));
        var failure = new IOException("original archive read failed");
        using var source = new DtrzExtractionTestStream(fixture.Data)
        {
            ReadFailure = failure,
            FailureOffset = fixture.PayloadOffsets[0]
        };
        var output = Path.Combine(directory.Path, "output");
        var callbacks = 0;

        var actual = Assert.Throws<IOException>(() => DtrzArchive.ExtractFiles(source,
            Path.Combine(directory.Path, "game_data.dz"), output, (_, _) => callbacks++,
            TestContext.Current.CancellationToken));

        Assert.Same(failure, actual);
        Assert.False(Directory.Exists(output));
        Assert.Equal(0, callbacks);
        Assert.False(source.Closed);
    }

    /// <summary>Observes cancellation during actual decoding and leaves the original cursor available to its caller.</summary>
    [Fact]
    public void ExtractFiles_CancellationDuringMemberCaptureDoesNotPublish()
    {
        using var directory = new AudioConversionTestDirectory();
        var expected = new byte[8192];
        new Random(1999).NextBytes(expected);
        var fixture = Build(("one.bin", (uint)expected.Length, stream => stream.Write(expected)));
        using var cancellation = new CancellationTokenSource();
        DtrzExtractionTestStream? observed = null;
        var bodyPass = 1;
        var lastBodyPosition = fixture.PayloadOffsets[0];
        using var source = new DtrzExtractionTestStream(fixture.Data)
        {
            AfterRead = () =>
            {
                var position = observed!.Position;
                if (position > fixture.PayloadOffsets[0])
                {
                    if (position < lastBodyPosition)
                    {
                        bodyPass++;
                    }
                    lastBodyPosition = position;
                }
                if (bodyPass == 2 && position > fixture.PayloadOffsets[0] + 256)
                {
                    cancellation.Cancel();
                }
            }
        };
        observed = source;
        var output = Path.Combine(directory.Path, "output");
        var callbacks = 0;

        var actual = Assert.Throws<OperationCanceledException>(() => DtrzArchive.ExtractFiles(source,
            Path.Combine(directory.Path, "game_data.dz"), output, (_, _) => callbacks++, cancellation.Token));

        Assert.Equal(cancellation.Token, actual.CancellationToken);
        Assert.False(Directory.Exists(output));
        Assert.Equal(0, callbacks);
        Assert.False(source.Closed);
    }

    /// <summary>Keeps successful earlier members and an existing later destination when exact-size validation fails.</summary>
    /// <param name="declaredSize">A shorter or longer declaration for the three-byte second member.</param>
    /// <param name="reason">The unchanged length-mismatch diagnostic.</param>
    [Theory]
    [InlineData(2u, "longer")]
    [InlineData(4u, "shorter")]
    public void ExtractFiles_InvalidLaterMemberPreservesEarlierAndExistingOutput(uint declaredSize, string reason)
    {
        using var directory = new AudioConversionTestDirectory();
        var fixture = Build(("first.bin", 3, stream => stream.Write([1, 2, 3])),
            ("second.bin", declaredSize, stream => stream.Write([4, 5, 6])));
        using var source = new DtrzExtractionTestStream(fixture.Data);
        var output = Path.Combine(directory.Path, "output");
        var secondPath = MemberPath(output, "second.bin");
        Directory.CreateDirectory(Path.GetDirectoryName(secondPath)!);
        byte[] previous = [0xAB, 0xCD];
        File.WriteAllBytes(secondPath, previous);
        var progress = new List<(int, int)>();

        var actual = Assert.Throws<InvalidDataException>(() => DtrzArchive.ExtractFiles(source,
            Path.Combine(directory.Path, "game_data.dz"), output,
            (current, total) => progress.Add((current, total)), TestContext.Current.CancellationToken));

        Assert.Equal($"Invalid DTRZ archive: entry 'second.bin' decoded {reason} than declared", actual.Message);
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(MemberPath(output, "first.bin")));
        Assert.Equal(previous, File.ReadAllBytes(secondPath));
        Assert.Equal(new[] { (1, 2) }, progress);
        Assert.Equal(2, Directory.GetFiles(Path.GetDirectoryName(secondPath)!).Length);
        Assert.False(source.Closed);
    }

    /// <summary>Retains failed decoder prerequisites behind a marked original failure and closes the caller source only after retry.</summary>
    [Fact]
    public async Task ExtractFiles_MarkedSourceFailureRetiresPrerequisiteBeforeCallerSource()
    {
        using var directory = new AudioConversionTestDirectory();
        var fixture = Build(("one.bin", 3, stream => stream.Write([1, 2, 3])));
        var failure = new IOException("original retained archive read failed");
        var cleanupFailure = new IOException("prerequisite retirement failed once");
        DtrzExtractionTestStream? observed = null;
        var attempts = 0;
        var prerequisite = new TransactionalOutputRetirementTestOwner(() =>
        {
            Assert.False(observed!.Closed);
            attempts++;
            if (attempts == 1)
            {
                throw cleanupFailure;
            }
            return ValueTask.CompletedTask;
        });
        failure.Data[StreamingMediaProcess.RetirementDataKey] = prerequisite;
        var source = new DtrzExtractionTestStream(fixture.Data)
        {
            ReadFailure = failure,
            FailureOffset = fixture.PayloadOffsets[0],
            BeforeDispose = () => Assert.Equal(1, prerequisite.CompletedRetirements)
        };
        observed = source;
        var output = Path.Combine(directory.Path, "output");

        var actual = Assert.Throws<IOException>(() => DtrzArchive.ExtractFiles(source,
            Path.Combine(directory.Path, "game_data.dz"), output, token: TestContext.Current.CancellationToken));

        Assert.Same(failure, actual);
        Assert.False(Directory.Exists(output));
        Assert.Equal(0, prerequisite.Attempts);
        Assert.False(source.Closed);
        var retained = Assert.IsAssignableFrom<IAsyncDisposable>(actual.Data[StreamingMediaProcess.RetirementDataKey]);
        Assert.NotSame(prerequisite, retained);
        await using var callerOwner = new MediaInputOwner(retained, source);
        var retryFailure = await Assert.ThrowsAsync<IOException>(() => RetireAsync(callerOwner));
        Assert.Same(cleanupFailure, retryFailure);
        Assert.Equal(1, prerequisite.Attempts);
        Assert.Equal(0, prerequisite.CompletedRetirements);
        Assert.Equal(0, source.DisposeAttempts);

        await RetireAsync(callerOwner);

        Assert.Equal(2, prerequisite.Attempts);
        Assert.Equal(1, prerequisite.CompletedRetirements);
        Assert.Equal(1, source.DisposeAttempts);
        Assert.True(source.Closed);
    }

    /// <summary>Validates the complete encoded range even when valid DEFLATE stops before an ignored tail.</summary>
    [Fact]
    public void ExtractFiles_OriginalFaultInIgnoredEncodedTailPreventsPublication()
    {
        using var directory = new AudioConversionTestDirectory();
        var fixture = Build(("one.bin", 3, stream => stream.Write([1, 2, 3])));
        var original = new byte[fixture.Data.Length + 64 * 1024 + 31];
        fixture.Data.CopyTo(original, 0);
        var failure = new IOException("original ignored encoded tail failed");
        using var source = new DtrzExtractionTestStream(original)
        {
            ReadFailure = failure,
            FailureOffset = original.Length - 1
        };
        var output = Path.Combine(directory.Path, "output");
        var callbacks = 0;

        var actual = Assert.Throws<IOException>(() => DtrzArchive.ExtractFiles(source,
            Path.Combine(directory.Path, "game_data.dz"), output, (_, _) => callbacks++,
            TestContext.Current.CancellationToken));

        Assert.Same(failure, actual);
        Assert.Equal<long?>(original.Length - 1, source.FailureReadPosition);
        Assert.Equal(fixture.PayloadOffsets[0], source.Position);
        Assert.InRange(source.MaximumRequestedBytes, 1, 64 * 1024);
        Assert.False(Directory.Exists(output));
        Assert.Equal(0, callbacks);
        Assert.False(source.Closed);
    }

    /// <summary>Promotes a failed generated snapshot's exact IDisposable owner behind upstream work and before the caller source.</summary>
    [Fact]
    public async Task ExtractFiles_FailedSnapshotOwnerRetiresAfterUpstreamAndBeforeCallerSource()
    {
        using var directory = new AudioConversionTestDirectory();
        var fixture = Build(("one.bin", 3, stream => stream.Write([1, 2, 3])));
        var failure = new IOException("generated member preparation failed");
        var cleanupFailure = new IOException("snapshot retirement failed once");
        DtrzExtractionTestStream? observed = null;
        var prerequisite = new TransactionalOutputRetirementTestOwner(() =>
        {
            Assert.False(observed!.Closed);
            return ValueTask.CompletedTask;
        });
        var snapshotCloseAttempts = 0;
        var snapshot = new DtrzExtractionTestStream([])
        {
            BeforeDispose = () =>
            {
                Assert.Equal(1, prerequisite.CompletedRetirements);
                Assert.False(observed!.Closed);
                snapshotCloseAttempts++;
                if (snapshotCloseAttempts == 1)
                {
                    throw cleanupFailure;
                }
            }
        };
        failure.Data[StreamingMediaProcess.RetirementDataKey] = prerequisite;
        failure.Data["SeekableInputSnapshot.InputRetirement"] = snapshot;
        var source = new DtrzExtractionTestStream(fixture.Data)
        {
            ReadFailure = failure,
            FailureOffset = fixture.PayloadOffsets[0],
            BeforeDispose = () => Assert.True(snapshot.Closed)
        };
        observed = source;
        var output = Path.Combine(directory.Path, "output");

        var actual = Assert.Throws<IOException>(() => DtrzArchive.ExtractFiles(source,
            Path.Combine(directory.Path, "game_data.dz"), output, token: TestContext.Current.CancellationToken));

        Assert.Same(failure, actual);
        Assert.Same(snapshot, actual.Data["SeekableInputSnapshot.InputRetirement"]);
        Assert.False(Directory.Exists(output));
        Assert.Equal(0, prerequisite.Attempts);
        Assert.Equal(0, snapshotCloseAttempts);
        Assert.False(source.Closed);
        var retained = Assert.IsAssignableFrom<IAsyncDisposable>(actual.Data[StreamingMediaProcess.RetirementDataKey]);
        await using var callerOwner = new MediaInputOwner(retained, source);

        var retryFailure = await Assert.ThrowsAsync<IOException>(() => RetireAsync(callerOwner));

        Assert.Same(cleanupFailure, retryFailure);
        Assert.Equal(1, prerequisite.Attempts);
        Assert.Equal(1, prerequisite.CompletedRetirements);
        Assert.Equal(1, snapshotCloseAttempts);
        Assert.False(snapshot.Closed);
        Assert.Equal(0, source.DisposeAttempts);

        await RetireAsync(callerOwner);

        Assert.Equal(1, prerequisite.Attempts);
        Assert.Equal(1, prerequisite.CompletedRetirements);
        Assert.Equal(2, snapshotCloseAttempts);
        Assert.True(snapshot.Closed);
        Assert.Equal(1, source.DisposeAttempts);
        Assert.True(source.Closed);
    }

    /// <summary>Awaits exactly one fresh ordered-retirement attempt for failure and retry assertions.</summary>
    /// <param name="owner">The caller-owned source and its pending extraction prerequisites.</param>
    /// <returns>Completion of that attempt or its unchanged retirement failure.</returns>
    private static async Task RetireAsync(MediaInputOwner owner) => await owner.DisposeAsync().ConfigureAwait(false);

    /// <summary>Resolves the existing archive-stem and folder convention used by independently authored fixtures.</summary>
    /// <param name="output">The caller's extraction destination.</param>
    /// <param name="name">The original member name.</param>
    /// <returns>The expected published member path.</returns>
    private static string MemberPath(string output, string name) => Path.Combine(output, "game_data", "boards", name);

    /// <summary>Builds tiny trailerless DTRZ members from independent decoded producers and explicit declarations.</summary>
    /// <param name="entries">Member names, declared decoded lengths and bounded payload producers.</param>
    /// <returns>Encoded original bytes and each raw DEFLATE range's absolute start.</returns>
    internal static (byte[] Data, long[] PayloadOffsets) Build(
        params (string Name, uint Size, Action<Stream> Produce)[] entries)
    {
        var compressed = new byte[entries.Length][];
        for (var index = 0; index < entries.Length; index++)
        {
            using var member = new MemoryStream();
            member.Write([0x1F, 0x8B, 8, 0, 0, 0, 0, 0, 0, 0x0B]);
            using (var encoder = new DeflateStream(member, CompressionLevel.SmallestSize, true))
            {
                entries[index].Produce(encoder);
            }
            compressed[index] = member.ToArray();
        }

        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output, Encoding.ASCII, true);
        writer.Write("DTRZ"u8);
        writer.Write(checked((ushort)entries.Length));
        writer.Write((ushort)2);
        writer.Write((byte)0);
        foreach (var entry in entries)
        {
            writer.Write(Encoding.ASCII.GetBytes(entry.Name));
            writer.Write((byte)0);
        }
        writer.Write("boards\0"u8);
        for (var index = 0; index < entries.Length; index++)
        {
            writer.Write((ushort)1);
            writer.Write(checked((ushort)index));
            writer.Write(ushort.MaxValue);
        }
        writer.Write((ushort)1);
        writer.Write(checked((ushort)entries.Length));
        var offset = output.Position + entries.Length * 16L;
        var payloadOffsets = new long[entries.Length];
        for (var index = 0; index < entries.Length; index++)
        {
            payloadOffsets[index] = offset + 10;
            writer.Write(checked((uint)offset));
            writer.Write(entries[index].Size);
            writer.Write(entries[index].Size);
            writer.Write(8u);
            offset += compressed[index].Length;
        }
        foreach (var member in compressed)
        {
            writer.Write(member);
        }
        return (output.ToArray(), payloadOffsets);
    }
}
