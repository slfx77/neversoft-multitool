using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using NeversoftMultitool.Core;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;

namespace NeversoftMultitool.Tests.Core.Formats.Archives;

public sealed class JarArchiveTests
{
    [Fact]
    public void DataDescriptorJar_ListsReadsAndExtractsExactContents()
    {
        using var fixture = new Fixture();
        var bytes = Package(("folder/data.bin", "payload"u8.ToArray()));
        var path = fixture.Write("mobile.jar", bytes);
        Assert.True(JarArchive.IsJar(path));
        Assert.Equal("JAR", ArchiveTypeDetector.Classify(path));
        Assert.Equal(ArchiveAssetType.Jar, ArchiveTypeDetector.DetectAssetType(path));
        Assert.Contains(".jar", ArchiveExtractorRoute.PickerExtensions);
        using var fs = ArchiveFileSystem.TryOpen(path);
        Assert.NotNull(fs);
        var entry = fs.FindByPath("FOLDER/data.bin");
        Assert.NotNull(entry);
        Assert.Equal("payload"u8.ToArray(), fs.ReadEntry(entry));
        var backend = ArchiveAssetBackend.TryOpen(path);
        Assert.NotNull(backend);
        using var backendFileSystem = backend.FileSystem;
        JarArchive.ExtractFiles(path, fixture.Root, token: TestContext.Current.CancellationToken);
        Assert.Equal("payload", File.ReadAllText(Path.Combine(fixture.Root, "mobile", "folder", "data.bin")));
    }

    [Fact]
    public void NestedResourceBundle_ReadsThroughJarAndRecursiveUnpacker()
    {
        using var fixture = new Fixture();
        var raw = new byte[19];
        BinaryPrimitives.WriteUInt32BigEndian(raw, 15);
        raw[4] = 1;
        raw[5] = 7;
        BinaryPrimitives.WriteUInt32BigEndian(raw.AsSpan(11), 4);
        "data"u8.CopyTo(raw.AsSpan(15));
        var path = fixture.Write("mobile.jar", Package(("res.raw", raw)));
        using var fs = ArchiveFileSystem.TryOpen(path);
        Assert.NotNull(fs);
        using var nested = fs.TryOpenNested(Assert.Single(fs.Entries, entry => entry.Name == "res.raw"), TestContext.Current.CancellationToken);
        Assert.NotNull(nested);
        Assert.Equal(ArchiveAssetType.J2meResource, nested.Type);
        Assert.Equal("data"u8.ToArray(), nested.ReadEntry(Assert.Single(nested.Entries)));
        var result = RecursiveUnpacker.ExtractAll(fixture.Root, ct: TestContext.Current.CancellationToken);
        Assert.Equal(2, result.Count);
        Assert.All(result, archive => Assert.True(archive.Extracted, archive.Error));
        Assert.Equal("data", File.ReadAllText(Path.Combine(fixture.Root, "mobile", "res", "resource_007_type_00.bin")));
    }

    [Theory]
    [InlineData("../escape.bin")]
    [InlineData("/absolute.bin")]
    [InlineData("folder\\..\\escape.bin")]
    [InlineData("file.bin:stream")]
    public void UnsafePath_IsRejectedBeforeAnyExtraction(string name)
    {
        using var fixture = new Fixture();
        var path = fixture.Write("bad.jar", Package(("safe.bin", [1]), (name, [2])));
        Assert.False(JarArchive.IsJar(path));
        Assert.Throws<InvalidDataException>(() => JarArchive.ExtractFiles(path, fixture.Root, token: TestContext.Current.CancellationToken));
        Assert.False(Directory.Exists(Path.Combine(fixture.Root, "bad")));
    }

    [Theory]
    [InlineData("file.bin", "FILE.BIN")]
    [InlineData("file.bin", "file.bin/child")]
    public void CollidingNames_AreRejected(string first, string second)
    {
        Assert.False(JarArchive.IsJar(Package((first, [1]), (second, [2]))));
    }

    [Fact]
    public void BadCrc_ReadAndExtractionFailWithoutPartialTree()
    {
        using var fixture = new Fixture();
        var bytes = Package(("game.bin", "payload"u8.ToArray()));
        for (var offset = 0; offset < bytes.Length - 46; offset++)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset)) != 0x02014B50)
            {
                continue;
            }

            var length = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(offset + 28));
            if (Encoding.UTF8.GetString(bytes, offset + 46, length) == "game.bin")
            {
                bytes[offset + 16] ^= 1;
                break;
            }
        }

        var path = fixture.Write("bad.jar", bytes);
        using var fs = ArchiveFileSystem.TryOpen(path);
        Assert.NotNull(fs);
        Assert.Throws<InvalidDataException>(() => fs.ReadEntry(fs.FindByPath("game.bin")!));
        Assert.Throws<InvalidDataException>(() => JarArchive.ExtractFiles(path, fixture.Root, token: TestContext.Current.CancellationToken));
        Assert.False(Directory.Exists(Path.Combine(fixture.Root, "bad")));
    }

    [Fact]
    public void MissingManifestOrTruncatedZip_IsNotAJar()
    {
        Assert.False(JarArchive.IsJar([0x50, 0x4B, 3, 4]));
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
        {
            zip.CreateEntry("plain.txt");
        }

        Assert.False(JarArchive.IsJar(stream.ToArray()));
    }

    [Fact]
    public void ConcurrentReadsAndDisposedBackend_FollowFilesystemContract()
    {
        var bytes = Package(("game.bin", "payload"u8.ToArray()));
        var fs = ArchiveFileSystem.TryOpen(bytes, "mobile.jar", "memory.jar");
        Assert.NotNull(fs);
        var entry = fs.FindByPath("game.bin")!;
        Parallel.For(0, 20, _ => Assert.Equal("payload"u8.ToArray(), fs.ReadEntry(entry)));
        fs.Dispose();
        Assert.Throws<ObjectDisposedException>(() => fs.ReadEntry(entry));
    }

    internal static byte[] Package(params (string Name, byte[] Data)[] files)
    {
        using var memory = new MemoryStream();
        // Nonseekable output forces standard ZIP data descriptors, unsupported by QTex's reader.
        using (var nonseekable = new NonseekableWriter(memory))
        using (var archive = new ZipArchive(nonseekable, ZipArchiveMode.Create, true))
        {
            using (var manifest = archive.CreateEntry("META-INF/MANIFEST.MF").Open())
            {
                manifest.Write("Manifest-Version: 1.0\r\nMIDlet-Name: Synthetic\r\n"u8);
            }

            foreach (var file in files)
            {
                using var output = archive.CreateEntry(file.Name).Open();
                output.Write(file.Data);
            }
        }

        return memory.ToArray();
    }

    private sealed class NonseekableWriter(Stream stream) : Stream
    {
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
            stream.Flush();
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            stream.Write(buffer, offset, count);
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            throw new NotSupportedException();
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            throw new NotSupportedException();
        }

        public override void SetLength(long value)
        {
            throw new NotSupportedException();
        }
    }

    private sealed class Fixture : IDisposable
    {
        public string Root { get; } = Directory.CreateTempSubdirectory("nmt-jar-tests-").FullName;

        public void Dispose()
        {
            Directory.Delete(Root, true);
        }

        public string Write(string name, byte[] data)
        {
            var path = Path.Combine(Root, name);
            File.WriteAllBytes(path, data);
            return path;
        }
    }
}
