using System.IO.Compression;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Tests.Core.Formats.Video;

namespace NeversoftMultitool.Tests.Core.Formats.ArchiveFs;

/// <summary>Checks bounded PKR source preparation and original archive occurrence/decoder contracts.</summary>
public sealed class PkrEntrySnapshotTests
{
    private static readonly long[] ValidPositions = [0, 5, 14, int.MaxValue];
    private static readonly long[] InvalidPositions = [-1, (long)int.MaxValue + 1];
    private static readonly (long Offset, SeekOrigin Origin)[] InvalidSeeks =
    [
        (-6, SeekOrigin.Begin), (-6, SeekOrigin.End), ((long)int.MaxValue + 1, SeekOrigin.Begin),
        (int.MaxValue, SeekOrigin.End), (int.MaxValue, SeekOrigin.Current), (0, (SeekOrigin)99)
    ];

    /// <summary>Fragmented forward sources are bounded, fully drained including padding, and yield exact independently seekable bytes.</summary>
    [Fact]
    public void ForwardPreparationDrainsPaddingAndPreservesEveryDecodedByte()
    {
        var payload = Payload(2 * 64 * 1024 + 31);
        var encoded = Compress(payload);
        var stored = new byte[encoded.Length + 70_001];
        encoded.CopyTo(stored, 0);
        stored.AsSpan(encoded.Length).Fill(0xD3);
        using var source = new PkrSnapshotTestStream(stored, 113);
        using (var snapshot = PkrEntrySnapshot.Open(source, payload.Length, TestContext.Current.CancellationToken))
        {
            Assert.True(snapshot.CanSeek);
            Assert.False(snapshot.CanWrite);
            Assert.Equal((long)payload.Length, snapshot.Length);
            Assert.Equal(0, snapshot.Position);
            var actual = new byte[payload.Length];
            snapshot.ReadExactly(actual);
            Assert.Equal(payload, actual);
            Assert.Equal(-1, snapshot.ReadByte());
            Assert.Equal(65_531, snapshot.Seek(65_531, SeekOrigin.Begin));
            var crossing = new byte[19];
            snapshot.ReadExactly(crossing);
            Assert.Equal(payload.AsSpan(65_531, crossing.Length).ToArray(), crossing);
            Assert.Equal(stored.Length, source.BytesRead);
            Assert.True(source.EofReads > 0);
            Assert.InRange(source.MaximumRequested, 1, 64 * 1024);
            Assert.True(source.ReadCalls > 2);
            Assert.Equal(0, source.DisposeCalls);
        }
        Assert.True(source.CanRead);
        Assert.Equal(0, source.DisposeCalls);
    }

    /// <summary>Short, excess and malformed codec inputs fail eagerly with the old decoder's exception/message contract.</summary>
    /// <param name="kind">The independently authored malformed condition.</param>
    [Theory]
    [InlineData("short")]
    [InlineData("excess")]
    [InlineData("zlib")]
    public void MalformedPreparationMatchesOriginalDecoder(string kind)
    {
        var stored = kind == "zlib" ? new byte[] { 0, 0, 0, 0 } : Compress("AB"u8);
        var declared = kind == "short" ? 3 : 1;
        var entry = Entry(0, stored.Length, declared);
        var original = Assert.Throws<InvalidDataException>(() => ArchiveEntryDecoder.Decode(ArchiveAssetType.Pkr, entry, stored));
        using var source = new PkrSnapshotTestStream(stored, 1);
        var actual = Assert.Throws<InvalidDataException>(() =>
        {
            using var unexpected = PkrEntrySnapshot.Open(source, declared, TestContext.Current.CancellationToken);
        });
        Assert.Equal(original.Message, actual.Message);
        Assert.Equal(original.InnerException?.GetType(), actual.InnerException?.GetType());
        if (kind == "short")
        {
            Assert.IsType<EndOfStreamException>(actual.InnerException);
        }
        Assert.True(source.CanRead);
        Assert.Equal(0, source.DisposeCalls);
    }

    /// <summary>Cancellation before reads, during decode or at final stored EOF retains the actual API token and borrowed cursor.</summary>
    /// <param name="phase">The real read boundary at which cancellation is requested.</param>
    [Theory]
    [InlineData("before")]
    [InlineData("decode")]
    [InlineData("eof")]
    public async Task CancellationNeverPublishesOrClosesBorrowedSource(string phase)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var payload = Payload(8_193);
        var stored = Compress(payload);
        using var source = new PkrSnapshotTestStream(stored, 17)
        {
            AfterRead = count =>
            {
                if ((phase == "decode" && count > 0) || (phase == "eof" && count == 0))
                {
                    cancellation.Cancel(); // The injected read boundary is synchronous by design.
                }
            }
        };
        if (phase == "before")
        {
            await cancellation.CancelAsync();
        }
        var failure = Assert.ThrowsAny<OperationCanceledException>(() =>
        {
            using var unexpected = PkrEntrySnapshot.Open(source, payload.Length, cancellation.Token);
        });
        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.True(cancellation.IsCancellationRequested);
        Assert.True(source.CanRead);
        Assert.Equal(0, source.DisposeCalls);
        if (phase == "before")
        {
            Assert.Equal(0, source.ReadCalls);
        }
        else if (phase == "eof")
        {
            Assert.Equal(stored.Length, source.BytesRead);
            Assert.True(source.EofReads > 0);
        }
        else
        {
            Assert.InRange(source.BytesRead, 1, stored.Length - 1);
        }
    }

    /// <summary>Original stored-source failures survive both codec input and the later opaque-padding drain.</summary>
    /// <param name="duringPadding">Selects a failure after complete zlib decoding rather than the first encoded read.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SourceIoFailureRetainsIdentityAndBorrowedOwnership(bool duringPadding)
    {
        var payload = Payload(2_003);
        var encoded = Compress(payload);
        var stored = new byte[encoded.Length + 70_001];
        encoded.CopyTo(stored, 0);
        var original = new IOException("Original PKR source read failure.");
        using var source = new PkrSnapshotTestStream(stored, 13)
        {
            Failure = original,
            FailureOffset = duringPadding ? encoded.Length + 1_000 : 0
        };
        var actual = Assert.Throws<IOException>(() =>
        {
            using var unexpected = PkrEntrySnapshot.Open(source, payload.Length, TestContext.Current.CancellationToken);
        });
        Assert.Same(original, actual);
        Assert.True(source.CanRead);
        Assert.Equal(0, source.DisposeCalls);
        if (duringPadding)
        {
            Assert.InRange(source.BytesRead, encoded.Length, stored.Length - 1);
        }
    }

    /// <summary>Equal archive labels retain distinct compressed ranges and returned cursors do not retire the archive.</summary>
    [Fact]
    public async Task DuplicateArchiveOccurrencesKeepIndependentSnapshotsAndOriginalOwners()
    {
        using var directory = new VideoConversionTestDirectory();
        var token = TestContext.Current.CancellationToken;
        byte[] first = [10, 11, 12, 13, 14];
        byte[] second = [91, 92, 93, 94, 95, 96];
        var encodedFirst = Compress(first);
        var encodedSecond = Compress(second);
        byte[] carrier = [.. encodedFirst, .. encodedSecond];
        var path = Path.Combine(directory.Path, "occurrences.pkr");
        await File.WriteAllBytesAsync(path, carrier, token);
        var one = Entry(0, encodedFirst.Length, first.Length);
        var two = Entry(encodedFirst.Length, encodedSecond.Length, second.Length);
        using var archive = new FileArchiveFileSystem(path, ArchiveAssetType.Pkr, [one, two], null);
        Assert.Equal(one.FullName, two.FullName);
        var backend = ArchiveAssetBackend.TryBorrowLegacy(archive);
        Assert.NotNull(backend);
        Assert.Same(archive, backend.FileSystem);
        var selected = new ArchiveAssetSource(backend, two);
        Assert.Same(two, selected.Entry);
        await using var snapshotOne = archive.OpenRead(one, token);
        await using var snapshotTwo = selected.OpenRead(token);
        var actual = new byte[second.Length];
        await snapshotTwo.ReadExactlyAsync(actual, token);
        Assert.Equal(second, actual);
        Assert.Equal(0, snapshotOne.Position);
        Assert.Equal(10, snapshotOne.ReadByte());
        await snapshotOne.DisposeAsync();
        Assert.Equal(first, archive.ReadEntry(one));
        Assert.Equal(second, archive.ReadEntry(two));
        snapshotTwo.Position = 1;
        Assert.Equal(92, snapshotTwo.ReadByte());
        Assert.Equal(carrier, await File.ReadAllBytesAsync(path, token));
    }

    /// <summary>A rejected decoded size leaves the retained archive and another original entry readable.</summary>
    [Fact]
    public async Task EagerFailureLeavesArchiveAvailableForAnotherEntry()
    {
        using var directory = new VideoConversionTestDirectory();
        var token = TestContext.Current.CancellationToken;
        var encoded = Compress("AB"u8);
        var path = Path.Combine(directory.Path, "short.pkr");
        await File.WriteAllBytesAsync(path, encoded, token);
        var bad = Entry(0, encoded.Length, 3);
        var good = Entry(0, encoded.Length, 2);
        using var archive = new FileArchiveFileSystem(path, ArchiveAssetType.Pkr, [bad, good], null);
        var original = Assert.Throws<InvalidDataException>(() => archive.ReadEntry(bad));
        var actual = Assert.Throws<InvalidDataException>(() =>
        {
            using var unexpected = archive.OpenRead(bad, token);
        });
        Assert.Equal(original.Message, actual.Message);
        await using var recovered = archive.OpenRead(good, token);
        var bytes = new byte[2];
        await recovered.ReadExactlyAsync(bytes, token);
        Assert.Equal("AB"u8.ToArray(), bytes);
    }

    /// <summary>Declared decoded limits, encoded integer overflow and range rejection retain old eager error precedence.</summary>
    /// <param name="decodedLength">The original declared decoded extent.</param>
    /// <param name="storedLength">The original encoded extent.</param>
    /// <param name="offset">The captured source offset.</param>
    [Theory]
    [InlineData(2147483648L, 4L, 0L)]
    [InlineData(1L, 2147483648L, 0L)]
    [InlineData(1L, 4L, 1000L)]
    public async Task FileAdmissionRetainsOriginalLimits(long decodedLength, long storedLength, long offset)
    {
        using var directory = new VideoConversionTestDirectory();
        var token = TestContext.Current.CancellationToken;
        var path = Path.Combine(directory.Path, "limits.pkr");
        await File.WriteAllBytesAsync(path, Compress("AB"u8), token);
        var entry = Entry(offset, storedLength, decodedLength);
        using var archive = new FileArchiveFileSystem(path, ArchiveAssetType.Pkr, [entry], null);
        AssertExceptionParity(() => archive.ReadEntry(entry), () =>
        {
            using var unexpected = archive.OpenRead(entry, token);
        }, compareMessage: true);
    }

    /// <summary>The new owning stream retains read-only MemoryStream logical positions, including positions beyond EOF.</summary>
    [Fact]
    public void SnapshotRetainsNormalAndBeyondEofSeekBehavior()
    {
        byte[] payload = [7, 8, 9, 10, 11];
        using var stored = new PkrSnapshotTestStream(Compress(payload), 3);
        using var actual = PkrEntrySnapshot.Open(stored, payload.Length, TestContext.Current.CancellationToken);
        using var original = new MemoryStream(payload, writable: false);
        foreach (var position in ValidPositions)
        {
            original.Position = position;
            actual.Position = position;
            Assert.Equal(original.Position, actual.Position);
            Assert.Equal(original.ReadByte(), actual.ReadByte());
            Assert.Equal(original.Position, actual.Position);
        }
        Assert.Equal(original.Seek(-1, SeekOrigin.End), actual.Seek(-1, SeekOrigin.End));
        Assert.Equal(original.ReadByte(), actual.ReadByte());
        Assert.Equal(original.Seek(12, SeekOrigin.End), actual.Seek(12, SeekOrigin.End));
        Assert.Equal(original.Seek(-2, SeekOrigin.Current), actual.Seek(-2, SeekOrigin.Current));
        var buffer = new byte[3];
        Assert.Equal(0, original.Read(buffer));
        Assert.Equal(0, actual.Read(buffer));
        Assert.Equal(original.Position, actual.Position);
    }

    /// <summary>Invalid seeks and positions preserve the legacy exception types and parameter names.</summary>
    [Fact]
    public void SnapshotRetainsInvalidPositionAndSeekErrors()
    {
        byte[] payload = [7, 8, 9, 10, 11];
        using var stored = new PkrSnapshotTestStream(Compress(payload), 3);
        using var actual = PkrEntrySnapshot.Open(stored, payload.Length, TestContext.Current.CancellationToken);
        using var original = new MemoryStream(payload, writable: false);
        foreach (var position in InvalidPositions)
        {
            AssertExceptionParity(() => original.Position = position, () => actual.Position = position);
        }
        foreach (var (offset, origin) in InvalidSeeks)
        {
            original.Position = payload.Length;
            actual.Position = payload.Length;
            AssertExceptionParity(() => original.Seek(offset, origin), () => actual.Seek(offset, origin));
        }
    }

    /// <summary>Creates a captured PKR occurrence without routing through a production metadata writer.</summary>
    /// <param name="offset">Its independent stored offset.</param>
    /// <param name="storedLength">Its exact encoded extent.</param>
    /// <param name="decodedLength">Its declared decoded extent.</param>
    /// <returns>A compressed entry with a deliberately reusable label.</returns>
    private static ArchiveEntry Entry(long offset, long storedLength, long decodedLength) => new()
    {
        Name = "same.bin", Directory = "assets", Offset = offset, CompressedSize = storedLength,
        Size = decodedLength, IsCompressed = true
    };

    /// <summary>Builds deterministic incompressible-enough bytes spanning more than one bounded copy buffer.</summary>
    /// <param name="length">The small fixture extent.</param>
    /// <returns>Independent expected decoded bytes.</returns>
    private static byte[] Payload(int length)
    {
        var bytes = new byte[length];
        new Random(0x1842).NextBytes(bytes);
        return bytes;
    }

    /// <summary>Uses the framework encoder to construct a zlib fixture, without any production archive writer.</summary>
    /// <param name="payload">The independent decoded expectation.</param>
    /// <returns>Only the complete encoded fixture bytes.</returns>
    private static byte[] Compress(ReadOnlySpan<byte> payload)
    {
        using var output = new MemoryStream();
        using (var codec = new ZLibStream(output, CompressionLevel.Fastest, leaveOpen: true))
        {
            codec.Write(payload);
        }
        return output.ToArray();
    }

    /// <summary>Compares public failure shape without relying on codec-localized message wording.</summary>
    /// <param name="originalAction">The preserved original API operation.</param>
    /// <param name="candidateAction">The new streaming operation.</param>
    /// <param name="compareMessage">Whether the existing archive admission message must also remain exact.</param>
    private static void AssertExceptionParity(Action originalAction, Action candidateAction, bool compareMessage = false)
    {
        var expected = Record.Exception(originalAction);
        var actual = Record.Exception(candidateAction);
        Assert.NotNull(expected);
        Assert.NotNull(actual);
        Assert.IsType(expected.GetType(), actual);
        if (compareMessage)
        {
            Assert.Equal(expected.Message, actual.Message);
        }
        if (expected is ArgumentException expectedArgument)
        {
            Assert.Equal(expectedArgument.ParamName, Assert.IsAssignableFrom<ArgumentException>(actual).ParamName);
        }
    }
}
