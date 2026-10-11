// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Tests.Core.Formats.Archives;
using NeversoftMultitool.Tests.Core.Formats.Video;

namespace NeversoftMultitool.Tests.Core.Formats.ArchiveFs;

/// <summary>Checks bounded PRE browsing against independently authored bytes and preserved array-reader contracts.</summary>
public sealed class PreEntrySnapshotTests
{
    /// <summary>Fragmented forward input is captured completely, including uninterpreted tails, before a seekable cursor is admitted.</summary>
    [Fact]
    public void ForwardPreparationCapturesFullStoredExtentAndBorrowsSource()
    {
        var expected = new byte[64 * 1024 + 31];
        new Random(1842).NextBytes(expected);
        var encoded = CompressedPreRetainedFixture.Literals(expected);
        byte[] stored = [.. encoded, .. new byte[70_001]];
        using var source = new PkrSnapshotTestStream(stored, 113);
        using (var cursor = PreEntrySnapshot.Open(source, stored.Length, expected.Length,
                   TestContext.Current.CancellationToken))
        {
            Assert.IsType<SnapshotArchiveEntryStream>(cursor);
            Assert.True(cursor.CanSeek);
            Assert.False(cursor.CanWrite);
            Assert.Equal((long)expected.Length, cursor.Length);
            Assert.Equal(0, cursor.Position);
            var actual = new byte[expected.Length];
            cursor.ReadExactly(actual);
            Assert.Equal(expected, actual);
            Assert.Equal(-1, cursor.ReadByte());
            Assert.Equal(65_531, cursor.Seek(65_531, SeekOrigin.Begin));
            var crossing = new byte[19];
            cursor.ReadExactly(crossing);
            Assert.Equal(expected.AsSpan(65_531, crossing.Length).ToArray(), crossing);
            Assert.Equal(expected.Length + 7, cursor.Seek(7, SeekOrigin.End));
            Assert.Equal(-1, cursor.ReadByte());
            Assert.Equal(stored.Length, source.BytesRead);
            Assert.True(source.EofReads > 0);
            Assert.InRange(source.MaximumRequested, 1, 64 * 1024);
            Assert.Equal(0, source.DisposeCalls);
        }
        Assert.True(source.CanRead);
        Assert.Equal(0, source.DisposeCalls);
    }

    /// <summary>Mutation of borrowed input after complete capture cannot change the subsequent decoded result.</summary>
    [Fact]
    public void DecoderUsesStableEncodedSnapshotAfterSourceEof()
    {
        byte[] expected = [11, 12, 13, 14, 15];
        var stored = CompressedPreRetainedFixture.Literals(expected);
        var mutated = false;
        using var source = new PkrSnapshotTestStream(stored, 2)
        {
            AfterRead = count =>
            {
                if (count == 0)
                {
                    stored.AsSpan().Clear();
                    mutated = true;
                }
            }
        };
        using var cursor = PreEntrySnapshot.Open(source, stored.Length, expected.Length,
            TestContext.Current.CancellationToken);
        var actual = new byte[expected.Length];
        cursor.ReadExactly(actual);
        Assert.True(mutated);
        Assert.Equal(expected, actual);
        Assert.True(source.CanRead);
        Assert.Equal(0, source.DisposeCalls);
    }

    /// <summary>Malformed literals, references and short output preserve the original LZSS exception and message.</summary>
    /// <param name="kind">The independently constructed malformed encoded condition.</param>
    [Theory]
    [InlineData("literal")]
    [InlineData("reference")]
    [InlineData("short")]
    public void MalformedPreparationMatchesOriginalDecoder(string kind)
    {
        byte[] stored = kind switch
        {
            "literal" => [1],
            "reference" => [0, 0],
            _ => [255, 65, 66]
        };
        var declared = kind == "literal" ? 1 : 3;
        var original = Assert.Throws<InvalidDataException>(() =>
            ArchiveEntryDecoder.Decode(ArchiveAssetType.CompressedPre,
                Entry(0, stored.Length, declared), stored));
        using var source = new PkrSnapshotTestStream(stored, 1);
        var actual = Assert.Throws<InvalidDataException>(() =>
        {
            using var unexpected = PreEntrySnapshot.Open(source, stored.Length, declared,
                TestContext.Current.CancellationToken);
        });
        Assert.Equal(original.Message, actual.Message);
        Assert.Equal(original.InnerException?.GetType(), actual.InnerException?.GetType());
        Assert.Equal(stored.Length, source.BytesRead);
        Assert.True(source.CanRead);
        Assert.Equal(0, source.DisposeCalls);
    }

    /// <summary>Zero-length decoded output still captures all encoded bytes without interpreting their malformed contents.</summary>
    [Fact]
    public void EmptyOutputStillCapturesUninterpretedStoredTail()
    {
        byte[] stored = [1, 2, 3, 4, 5];
        using var source = new PkrSnapshotTestStream(stored, 2);
        using var cursor = PreEntrySnapshot.Open(source, stored.Length, 0,
            TestContext.Current.CancellationToken);
        Assert.Equal(0, cursor.Length);
        Assert.Equal(-1, cursor.ReadByte());
        Assert.Equal(stored.Length, source.BytesRead);
        Assert.True(source.EofReads > 0);
        Assert.Equal(0, source.DisposeCalls);
    }

    /// <summary>An encoded-tail read failure wins over malformed LZSS and retains the original source exception identity.</summary>
    [Fact]
    public void EncodedTailIoFailurePrecedesMalformedCodec()
    {
        byte[] stored = [255, 65, 66, 0, 0, 0, 0, 0, 0];
        Assert.Throws<InvalidDataException>(() => ArchiveEntryDecoder.Decode(
            ArchiveAssetType.CompressedPre, Entry(0, stored.Length, 1_000), stored));
        var original = new IOException("Original PRE encoded-tail read failure.");
        using var source = new PkrSnapshotTestStream(stored, 2)
        {
            Failure = original,
            FailureOffset = 4
        };
        var actual = Assert.Throws<IOException>(() =>
        {
            using var unexpected = PreEntrySnapshot.Open(source, stored.Length, 1_000,
                TestContext.Current.CancellationToken);
        });
        Assert.Same(original, actual);
        Assert.InRange(source.BytesRead, 4, stored.Length - 1);
        Assert.True(source.CanRead);
        Assert.Equal(0, source.DisposeCalls);
    }

    /// <summary>A missing encoded suffix is rejected before interpreting the already captured malformed codec prefix.</summary>
    [Fact]
    public void MissingEncodedTailPrecedesMalformedCodec()
    {
        byte[] stored = [1];
        Assert.Throws<InvalidDataException>(() => ArchiveEntryDecoder.Decode(
            ArchiveAssetType.CompressedPre, Entry(0, stored.Length, 1), stored));
        using var source = new PkrSnapshotTestStream(stored, 1);
        Assert.Throws<EndOfStreamException>(() =>
        {
            using var unexpected = PreEntrySnapshot.Open(source, stored.Length + 7, 1,
                TestContext.Current.CancellationToken);
        });
        Assert.Equal(stored.Length, source.BytesRead);
        Assert.True(source.EofReads > 0);
        Assert.True(source.CanRead);
        Assert.Equal(0, source.DisposeCalls);
    }

    /// <summary>Cancellation before reads, during capture and at final input EOF never admits a cursor or closes borrowed input.</summary>
    /// <param name="phase">The actual source read boundary requesting cancellation.</param>
    [Theory]
    [InlineData("before")]
    [InlineData("capture")]
    [InlineData("eof")]
    public async Task CancellationDuringCaptureRetainsTokenAndBorrowedOwnership(string phase)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var stored = CompressedPreRetainedFixture.Literals(new byte[257]);
        using var source = new PkrSnapshotTestStream(stored, 17)
        {
            AfterRead = count =>
            {
                if ((phase == "capture" && count > 0) || (phase == "eof" && count == 0))
                {
#pragma warning disable S6966 // Cancellation must occur on the observed synchronous read stack.
                    cancellation.Cancel();
#pragma warning restore S6966
                }
            }
        };
        if (phase == "before")
        {
            await cancellation.CancelAsync();
        }
        var failure = Assert.ThrowsAny<OperationCanceledException>(() =>
        {
            using var unexpected = PreEntrySnapshot.Open(source, stored.Length, 257, cancellation.Token);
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

    /// <summary>Real revision 2/3/4 file and buffer routes retain duplicate occurrences, independent cursors and array/raw behavior.</summary>
    /// <param name="revision">The encoded PRE revision.</param>
    /// <param name="buffered">Whether to use the existing nested-memory opening route.</param>
    [Theory]
    [InlineData(2, false)]
    [InlineData(3, false)]
    [InlineData(4, false)]
    [InlineData(2, true)]
    [InlineData(3, true)]
    [InlineData(4, true)]
    public async Task RealRoutesPreserveDuplicateOccurrencesAndRawArrayContracts(int revision, bool buffered)
    {
        using var directory = new VideoConversionTestDirectory();
        var token = TestContext.Current.CancellationToken;
        var first = "ABCABCABC"u8.ToArray();
        byte[] second = [91, 92, 93, 94, 95];
        byte[] raw = [21, 22, 23];
        byte[] firstEncoded = [0x07, 0x41, 0x42, 0x43, 0xEE, 0xF3];
        var secondEncoded = CompressedPreRetainedFixture.Literals(second);
        var data = CompressedPreRetainedFixture.Build(revision,
            ("assets/shared.bin", firstEncoded, first.Length, true, 0x12340001),
            ("assets/shared.bin", secondEncoded, second.Length, true, 0x12340002),
            ("assets/raw.bin", raw, raw.Length, false, 0x12340003));
        using var archive = await OpenFixtureAsync(directory, data, buffered);
        Assert.Equal(ArchiveAssetType.CompressedPre, archive.Type);
        var one = archive.Entries[0];
        var two = archive.Entries[1];
        var plain = archive.Entries[2];
        Assert.Equal(one.FullName, two.FullName);
        Assert.Same(one, archive.FindByPath(one.FullName));
        Assert.Equal(2, archive.FindAllByName(one.Name).Count);
        var backend = ArchiveAssetBackend.TryBorrowLegacy(archive);
        Assert.NotNull(backend);
        var selected = new ArchiveAssetSource(backend, two);
        Assert.Same(two, selected.Entry);
        var independent = archive.ReadEntry(one);
        Assert.Equal(first, independent);
        independent[0] = 0;
        Assert.Equal(first, archive.ReadEntry(one));
        await using (var firstCursor = archive.OpenRead(one, token))
        {
            await using var secondCursor = selected.OpenRead(token);
            Assert.IsType<SnapshotArchiveEntryStream>(firstCursor);
            Assert.IsType<SnapshotArchiveEntryStream>(secondCursor);
            var actual = new byte[second.Length];
            await secondCursor.ReadExactlyAsync(actual, token);
            Assert.Equal(second, actual);
            Assert.Equal(0, firstCursor.Position);
            Assert.Equal(65, firstCursor.ReadByte());
            await firstCursor.DisposeAsync();
            secondCursor.Position = 1;
            Assert.Equal(92, secondCursor.ReadByte());
        }
        Assert.Equal(first, archive.ReadEntry(one));
        Assert.Equal(second, selected.ReadBytes());
        await using var rawCursor = archive.OpenRead(plain, token);
        Assert.Equal(buffered, rawCursor is SnapshotArchiveEntryStream);
        Assert.False(rawCursor.CanWrite);
        if (buffered)
        {
            Assert.IsType<SnapshotArchiveEntryStream>(rawCursor);
            data.AsSpan((int)plain.Offset, raw.Length).Clear();
        }
        var actualRaw = new byte[raw.Length];
        await rawCursor.ReadExactlyAsync(actualRaw, token);
        Assert.Equal(raw, actualRaw);
        Assert.Equal(-1, rawCursor.ReadByte());
    }

    /// <summary>A completed decoded cursor remains usable after its archive and original borrowed bytes have retired.</summary>
    /// <param name="buffered">Whether the original archive uses the memory route.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CompletedCursorRetainsOnlyItsDecodedSnapshot(bool buffered)
    {
        using var directory = new VideoConversionTestDirectory();
        byte[] expected = [31, 32, 33, 34];
        var data = CompressedPreRetainedFixture.Simple(4, ("asset.bin", expected, true));
        using var archive = await OpenFixtureAsync(directory, data, buffered);
        await using var cursor = archive.OpenRead(Assert.Single(archive.Entries), TestContext.Current.CancellationToken);
        archive.Dispose();
        data.AsSpan().Clear();
        var actual = new byte[expected.Length];
        await cursor.ReadExactlyAsync(actual, TestContext.Current.CancellationToken);
        Assert.Equal(expected, actual);
        Assert.Equal(-1, cursor.ReadByte());
        cursor.Position = 1;
        Assert.Equal(32, cursor.ReadByte());
    }

    /// <summary>Invalid lengths and ranges preserve original eager error precedence and leave another occurrence readable.</summary>
    /// <param name="buffered">Whether to compare the memory backend against its own original array API.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RealRouteAdmissionPreservesOriginalFailures(bool buffered)
    {
        using var directory = new VideoConversionTestDirectory();
        var token = TestContext.Current.CancellationToken;
        var carrier = CompressedPreRetainedFixture.Literals("AB"u8.ToArray());
        var good = Entry(0, carrier.Length, 2);
        ArchiveEntry[] rejected =
        [
            Entry(0, carrier.Length, 3), Entry(0, carrier.Length, -1),
            Entry(0, carrier.Length, (long)int.MaxValue + 1),
            Entry(0, (long)int.MaxValue + 1, 2), Entry(carrier.Length, carrier.Length, 2),
            Entry(-1, carrier.Length, 2), Entry(0, -1, 2)
        ];
        IArchiveFileSystem archive;
        if (buffered)
        {
            archive = new BufferArchiveFileSystem(carrier, "root.wad::nested.pre", "root.wad",
                ArchiveAssetType.CompressedPre, 1, [good, .. rejected], null, () => carrier, null, null);
        }
        else
        {
            var path = Path.Combine(directory.Path, "limits.pre");
            await File.WriteAllBytesAsync(path, carrier, token);
            archive = new FileArchiveFileSystem(path, ArchiveAssetType.CompressedPre, [good, .. rejected], null);
        }
        using (archive)
        {
            foreach (var entry in rejected)
            {
                var expected = Record.Exception(() => archive.ReadEntry(entry));
                var actual = Record.Exception(() =>
                {
                    using var unexpected = archive.OpenRead(entry, token);
                });
                Assert.NotNull(expected);
                Assert.NotNull(actual);
                Assert.IsType(expected.GetType(), actual);
                Assert.Equal(expected.Message, actual.Message);
                Assert.Equal(expected.InnerException?.GetType(), actual.InnerException?.GetType());
                Assert.Equal("AB"u8.ToArray(), archive.ReadEntry(good));
                await using var recovered = archive.OpenRead(good, token);
                Assert.Equal(65, recovered.ReadByte());
            }
        }
    }

    /// <summary>Opens a complete independently authored fixture through the actual file or in-memory archive factory.</summary>
    /// <param name="directory">The small test-owned location for a physical fixture when needed.</param>
    /// <param name="data">The complete independent encoded fixture.</param>
    /// <param name="buffered">Whether to invoke the existing in-memory factory.</param>
    /// <returns>The caller-owned original archive and its original occurrence table.</returns>
    private static async Task<IArchiveFileSystem> OpenFixtureAsync(VideoConversionTestDirectory directory,
        byte[] data, bool buffered)
    {
        if (buffered)
        {
            var result = ArchiveFileSystem.TryOpen(data, "occurrences.pre", "root.wad::occurrences.pre");
            Assert.NotNull(result);
            return result;
        }
        var path = Path.Combine(directory.Path, "occurrences.pre");
        await File.WriteAllBytesAsync(path, data, TestContext.Current.CancellationToken);
        var fileResult = ArchiveFileSystem.TryOpen(path);
        Assert.NotNull(fileResult);
        return fileResult;
    }

    /// <summary>Creates synthetic captured metadata without invoking a production archive writer.</summary>
    /// <param name="offset">The stored carrier-relative position.</param>
    /// <param name="storedLength">The declared encoded range length.</param>
    /// <param name="decodedLength">The declared decoded extent.</param>
    /// <returns>One original compressed PRE occurrence with a reusable label.</returns>
    private static ArchiveEntry Entry(long offset, long storedLength, long decodedLength) => new()
    {
        Name = "shared.bin", Directory = "assets", Offset = offset, CompressedSize = storedLength,
        Size = decodedLength, IsCompressed = true
    };
}
