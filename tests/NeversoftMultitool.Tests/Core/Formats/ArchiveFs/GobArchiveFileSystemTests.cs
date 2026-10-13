using System.Buffers.Binary;
using System.Text;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Gob;

namespace NeversoftMultitool.Tests.Core.Formats.ArchiveFs;

/// <summary>
///     Pins the GOB container's wiring: detection gates on the companion index,
///     the disk-backed filesystem reads chunk chains, and a cart's <c>main.gob</c>
///     opens in place through <see cref="IArchiveFileSystem.TryOpenNested(ArchiveEntry)" /> with
///     the sibling <c>main.gfc</c> resolved as its companion.
/// </summary>
public sealed class GobArchiveFileSystemTests(TestPaths paths)
{
    private static readonly byte[] Payload =
        Encoding.ASCII.GetBytes("gob entry payload " + new string('x', 200));

    [Fact]
    public void DetectAndOpen_RequiresTheCompanionIndex()
    {
        var (gfc, gob) = BuildPair();
        var dir = Directory.CreateTempSubdirectory("nmt-gob-").FullName;
        try
        {
            var gobPath = Path.Combine(dir, "main.gob");
            var gfcPath = Path.Combine(dir, "main.gfc");
            File.WriteAllBytes(gobPath, gob);

            // No index yet: the blob alone is not an archive.
            Assert.False(GobArchive.IsGobArchive(gobPath));
            Assert.Null(ArchiveTypeDetector.DetectAssetType(gobPath));
            Assert.Equal("GOB (raw)", ArchiveTypeDetector.Classify(gobPath));
            Assert.Null(ArchiveFileSystem.TryOpen(gobPath));

            File.WriteAllBytes(gfcPath, gfc);
            Assert.True(GobArchive.IsGobArchive(gobPath));
            Assert.Equal(ArchiveAssetType.Gob, ArchiveTypeDetector.DetectAssetType(gobPath));
            Assert.Equal("GOB", ArchiveTypeDetector.Classify(gobPath));

            using var fs = ArchiveFileSystem.TryOpen(gobPath);
            Assert.NotNull(fs);
            Assert.Equal(ArchiveAssetType.Gob, fs.Type);
            var entry = Assert.Single(fs.Entries);
            Assert.Equal(Payload.Length, entry.Size);
            Assert.Equal(Payload, fs.ReadEntry(entry));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void Detection_RejectsAnIndexDescribingADifferentBlob()
    {
        var (gfc, gob) = BuildPair();
        var dir = Directory.CreateTempSubdirectory("nmt-gob-").FullName;
        try
        {
            var gobPath = Path.Combine(dir, "main.gob");
            File.WriteAllBytes(gobPath, gob.Append((byte)0).ToArray()); // one byte too long
            File.WriteAllBytes(Path.Combine(dir, "main.gfc"), gfc);

            Assert.False(GobArchive.IsGobArchive(gobPath));
            Assert.Null(ArchiveFileSystem.TryOpen(gobPath));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void GetIndexPath_SwapsTheExtension()
    {
        Assert.Equal(
            Path.Combine("a", "b", "main.gfc"),
            GobArchive.GetIndexPath(Path.Combine("a", "b", "main.gob")));
        Assert.Equal("mainUS.gfc", GobArchive.GetIndexPath("mainUS.gob"));
    }

    /// <summary>Captured entry bytes and the compatibility seek policy survive original-container mutation.</summary>
    [Fact]
    public void OpenRead_CapturesIndependentBytesAndRetainsSeekPolicy()
    {
        var (gfc, bytes) = BuildPair();
        using var gob = GobArchiveFileSystem.Open(bytes, gfc, "main.gob", "test.nds", 1, null);
        var entry = Assert.Single(gob.Entries);
        using var stream = gob.OpenRead(entry, TestContext.Current.CancellationToken);
        Assert.IsNotType<MemoryStream>(stream);
        Assert.False(stream.CanWrite);
        Assert.Equal(Payload.Length, stream.Length);
        Array.Clear(bytes);

        var actual = new byte[Payload.Length];
        stream.ReadExactly(actual);
        Assert.Equal(Payload, actual);
        Assert.Equal(Payload.Length + 3, stream.Seek(3, SeekOrigin.End));
        Assert.Equal(-1, stream.ReadByte());
        Assert.Equal(0, stream.Seek(0, SeekOrigin.Begin));
        Assert.Equal(Payload[0], stream.ReadByte());
    }

    /// <summary>The caller's snapshot remains readable after the disk archive and companion are retired.</summary>
    [Fact]
    public void OpenRead_DoesNotOwnOrRequireTheRetiredArchiveHandle()
    {
        var (gfc, bytes) = BuildPair();
        var directory = Directory.CreateTempSubdirectory("nmt-gob-cursor-").FullName;
        try
        {
            var path = Path.Combine(directory, "main.gob");
            File.WriteAllBytes(path, bytes);
            File.WriteAllBytes(GobArchive.GetIndexPath(path), gfc);
            using var gob = GobArchiveFileSystem.Open(path);
            using var stream = gob.OpenRead(Assert.Single(gob.Entries), TestContext.Current.CancellationToken);
            gob.Dispose();
            File.Delete(path);
            File.Delete(GobArchive.GetIndexPath(path));
            var actual = new byte[Payload.Length];
            stream.ReadExactly(actual);
            Assert.Equal(Payload, actual);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    /// <summary>Canceled preparation preserves the caller token and leaves the borrowed archive usable.</summary>
    [Fact]
    public void OpenRead_RejectsCanceledPreparationWithoutRetiringTheSource()
    {
        var (gfc, bytes) = BuildPair();
        using var gob = GobArchiveFileSystem.Open(bytes, gfc, "main.gob", "test.nds", 1, null);
        var entry = Assert.Single(gob.Entries);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var failure = Assert.Throws<OperationCanceledException>(() => gob.OpenRead(entry, cancellation.Token));
        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.Equal(Payload, gob.ReadEntry(entry));
    }

    /// <summary>Snapshot preparation reports the same original chunk-integrity failure as the array API.</summary>
    [Fact]
    public void OpenRead_PreservesChunkValidationFailure()
    {
        var (gfc, bytes) = BuildPair();
        using var gob = GobArchiveFileSystem.Open(bytes, gfc, "main.gob", "test.nds", 1, null);
        var entry = Assert.Single(gob.Entries);
        bytes[0] ^= 1;
        var original = Assert.Throws<InvalidDataException>(() => gob.ReadEntry(entry));
        var current = Assert.Throws<InvalidDataException>(() => gob.OpenRead(entry, TestContext.Current.CancellationToken));
        Assert.Equal(original.Message, current.Message);
    }

    /// <summary>Both entry APIs retain the original file-table index validation.</summary>
    /// <param name="offset">An index outside the single-file fixture.</param>
    [Theory]
    [InlineData(-1)]
    [InlineData(1)]
    public void OpenRead_PreservesOccurrenceIndexValidation(long offset)
    {
        var (gfc, bytes) = BuildPair();
        using var gob = GobArchiveFileSystem.Open(bytes, gfc, "main.gob", "test.nds", 1, null);
        var invalid = new ArchiveEntry { Name = "invalid.bin", Offset = offset, Size = Payload.Length };
        var original = Assert.Throws<InvalidDataException>(() => gob.ReadEntry(invalid));
        var current = Assert.Throws<InvalidDataException>(() => gob.OpenRead(invalid, TestContext.Current.CancellationToken));
        Assert.Equal(original.Message, current.Message);
    }

    /// <summary>Checks real cart enumeration and the streamed bytes of its independently named configuration entry.</summary>
    /// <param name="build">The identified game build under the external fixture root.</param>
    /// <param name="rom">The existing ROM filename.</param>
    /// <param name="gobPath">The original nested GOB path whose sibling index is resolved by the adapter.</param>
    /// <param name="fileCount">The previously established table count.</param>
    [CorpusTheory]
    [InlineData("Tony Hawk's American Sk8land (2005-11-15, DS - Final)",
        "Tony Hawk's American Sk8land (USA).nds", "vvobj/generated/gob/main.gob", 14606)]
    [InlineData("Tony Hawk's Downhill Jam (2006-10-24, DS - Final)",
        "Tony Hawk's Downhill Jam (USA).nds", "vvobj/generated/gob/main.gob", 4657)]
    [InlineData("Tony Hawk's Proving Ground (2007-10-15, DS - Final)",
        "Tony Hawk's Proving Ground (USA).nds", "gob/mainUS.gob", 5665)]
    public void RealCart_OpensItsGobInPlace(string build, string rom, string gobPath, int fileCount)
    {
        var romPath = paths.FindSampleFile(build, rom);
        Assert.SkipWhen(romPath == null, $"{build} ROM sample not available");

        using var cart = ArchiveFileSystem.TryOpen(romPath);
        Assert.NotNull(cart);

        var entry = cart.FindByPath(gobPath);
        Assert.NotNull(entry);

        using var gob = cart.TryOpenNested(entry);
        Assert.NotNull(gob);
        Assert.Equal(ArchiveAssetType.Gob, gob.Type);
        Assert.Equal(fileCount, gob.Entries.Count);
        Assert.Equal(1, gob.NestingDepth);

        // Reading through the nested filesystem must produce the declared size.
        var sample = gob.Entries.First(e => e.Size is > 0 and < 64 * 1024);
        Assert.Equal(sample.Size, gob.ReadEntry(sample).Length);

        // The container's own names come through where they are proven.
        var named = gob.FindByPath("DefaultConfig.xml");
        Assert.NotNull(named);
        Assert.Equal(named.Size, gob.ReadEntry(named).Length);
        using var cursor = gob.OpenRead(named, TestContext.Current.CancellationToken);
        var streamed = new byte[checked((int)named.Size)];
        cursor.ReadExactly(streamed);
        Assert.Equal(gob.ReadEntry(named), streamed);
        Assert.Equal(-1, cursor.ReadByte());
    }

    /// <summary>One stored chunk, one file — the smallest legal pair.</summary>
    private static (byte[] Gfc, byte[] Gob) BuildPair()
    {
        var gob = new byte[Payload.Length];
        Payload.CopyTo(gob, 0);

        var gfc = new byte[16 + 20 + 12];
        BinaryPrimitives.WriteUInt32BigEndian(gfc, GobIndex.Magic);
        BinaryPrimitives.WriteUInt32BigEndian(gfc.AsSpan(4), (uint)gob.Length);
        BinaryPrimitives.WriteUInt32BigEndian(gfc.AsSpan(8), 1);
        BinaryPrimitives.WriteUInt32BigEndian(gfc.AsSpan(12), 1);

        BinaryPrimitives.WriteUInt32BigEndian(gfc.AsSpan(16), (uint)gob.Length);
        BinaryPrimitives.WriteUInt32BigEndian(gfc.AsSpan(20), 0);
        BinaryPrimitives.WriteUInt16BigEndian(gfc.AsSpan(26), GobIndex.ChainEnd);
        gfc[28] = GobCodec.Stored;
        BinaryPrimitives.WriteUInt32BigEndian(gfc.AsSpan(32), GobCodec.Adler0(gob));

        BinaryPrimitives.WriteUInt32BigEndian(gfc.AsSpan(36), 0xDEADBEEF);
        BinaryPrimitives.WriteUInt32BigEndian(gfc.AsSpan(40), (uint)Payload.Length);
        BinaryPrimitives.WriteUInt32BigEndian(gfc.AsSpan(44), 0);
        return (gfc, gob);
    }
}
