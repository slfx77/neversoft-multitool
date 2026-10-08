using System.Buffers.Binary;
using System.IO.Compression;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Browsing;

namespace NeversoftMultitool.Tests.Core.Formats;

/// <summary>Checks explicit ZIP browsing without changing the native backend's default archive domain.</summary>
public sealed class ArchiveAssetBackendZipTests
{
    /// <summary>Opted-in scans borrow the exact preopened root and retain it until the accepted job releases its lease.</summary>
    /// <param name="type">The independently authored archive family, including native families that remain excluded.</param>
    [Theory]
    [InlineData(ArchiveAssetType.Zip)]
    [InlineData(ArchiveAssetType.Cut)]
    [InlineData(ArchiveAssetType.Ddx)]
    [InlineData(ArchiveAssetType.Bon)]
    public async Task BorrowingOptInsPreserveOriginalRootAndIndependentJobOwnership(ArchiveAssetType type)
    {
        var directory = Directory.CreateTempSubdirectory("NmtBorrowOptIn-");
        try
        {
            var extension = type == ArchiveAssetType.Cut ? ".cut.psp" : "." + type.ToString().ToLowerInvariant();
            var path = Path.Combine(directory.FullName, "fixture" + extension);
            var bytes = type == ArchiveAssetType.Zip
                ? Zip(CompressionLevel.NoCompression, ("other/mesh.DDX", [9]),
                    ("models/mesh.DDM", [1, 2, 3]), ("models/mesh.DDX", [4, 5]))
                : NativeContainer(type);
            await File.WriteAllBytesAsync(path, bytes, TestContext.Current.CancellationToken);
            var original = ArchiveFileSystem.TryOpen(path);
            Assert.NotNull(original);
            Assert.Equal(type, original.Type);
            var originalEntry = original.Entries[0];
            var originalBytes = original.ReadEntry(originalEntry);
            // This source path deliberately cannot be reopened; all scans must use the supplied root.
            var identityPath = path + ".not-on-disk";
            Assert.False(File.Exists(identityPath));
            var source = new ExploreArchiveSource(identityPath, original);
            await using var session = new BrowserSession();
            await session.ReplaceAsync(source, TestContext.Current.CancellationToken);
            var nestedCalls = 0;
            await using var lifetime = new ExploreSourceLifetime(Assert.IsType<BrowserSnapshot>(session.Current),
                (parent, entry) =>
                {
                    Assert.Same(original, parent.FileSystem);
                    Assert.Same(originalEntry, entry);
                    nestedCalls++;
                    return null;
                });
            Assert.Null(source.BorrowLegacyBackend());
            Assert.Null(lifetime.BorrowArchive());
            Assert.Null(lifetime.BorrowArchive(includeCut: type != ArchiveAssetType.Cut,
                includeZip: type != ArchiveAssetType.Zip));
            Assert.Equal(originalBytes, original.ReadEntry(originalEntry));

            var borrowed = lifetime.BorrowArchive(includeCut: type == ArchiveAssetType.Cut,
                includeZip: type == ArchiveAssetType.Zip);
            if (type is ArchiveAssetType.Zip or ArchiveAssetType.Cut)
            {
                Assert.NotNull(borrowed);
                Assert.Same(original, borrowed.FileSystem);
                Assert.Same(original.Entries, borrowed.Entries);
                Assert.Same(originalEntry, borrowed.Entries[0]);
                Assert.True(source.Owns(new ArchiveAssetSource(borrowed, originalEntry)));
                Assert.Null(lifetime.OpenNested(borrowed, originalEntry, TestContext.Current.CancellationToken));
                Assert.Equal(1, nestedCalls);
                if (type == ArchiveAssetType.Zip)
                {
                    var mesh = borrowed.FindByPath("models/mesh.DDM");
                    Assert.NotNull(mesh);
                    var input = new ArchiveAssetSource(borrowed, mesh);
                    Assert.Equal(new byte[] { 1, 2, 3 }, input.ReadBytes());
                    Assert.Equal(new byte[] { 4, 5 }, input.TryReadCompanion("mesh.ddx"));
                }
            }
            else
            {
                Assert.Null(borrowed);
                Assert.Equal(0, nestedCalls);
            }
            var bothDomains = lifetime.BorrowArchive(includeCut: true, includeZip: true);
            if (borrowed is null)
            {
                Assert.Null(bothDomains);
            }
            else
            {
                Assert.NotNull(bothDomains);
                Assert.Same(original, bothDomains.FileSystem);
                Assert.Same(originalEntry, bothDomains.Entries[0]);
            }
            // Opting in elsewhere must never widen the parameterless path or close an excluded root.
            Assert.Null(lifetime.BorrowArchive());
            Assert.Equal(originalBytes, original.ReadEntry(originalEntry));
            lifetime.CompleteScan();
            await using var jobLease = lifetime.AcquireLease();
            await session.ReplaceAsync(new FolderAssetSource(directory.FullName), TestContext.Current.CancellationToken);
            Assert.True(lifetime.Snapshot.CancellationToken.IsCancellationRequested);
            await lifetime.DisposeAsync();
            Assert.Equal(originalBytes, original.ReadEntry(originalEntry));
            await jobLease.DisposeAsync();
            Assert.Throws<ObjectDisposedException>(() => source.BorrowBackend(includeCut: true, includeZip: true));
            Assert.Throws<ObjectDisposedException>(() => original.ReadEntry(originalEntry));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>Opens stored and deflated meshes with their local companions while legacy callers still decline ZIP.</summary>
    /// <param name="compression">The independently authored ZIP entry compression method.</param>
    [Theory]
    [InlineData(CompressionLevel.NoCompression)]
    [InlineData(CompressionLevel.Optimal)]
    public void ZipOptInPreservesEntryIdentityAndLocalCompanions(CompressionLevel compression)
    {
        var companion = Enumerable.Repeat((byte)0xA5, 257).ToArray();
        var bytes = Zip(compression, ("other/mesh.DDX", [9]),
            ("models/mesh.DDM", [1, 2, 3]), ("models/mesh.DDX", companion));
        WithFile(".zip", bytes, path =>
        {
            using var legacy = ArchiveAssetBackend.TryOpen(path)?.FileSystem;
            using var cutOptIn = ArchiveAssetBackend.TryOpenIncludingCut(path)?.FileSystem;
            Assert.Null(legacy);
            Assert.Null(cutOptIn);
            var backend = ArchiveAssetBackend.TryOpenIncludingZip(path);
            Assert.NotNull(backend);
            using var owner = backend.FileSystem;
            Assert.Equal(ArchiveAssetType.Zip, backend.Type);
            Assert.Equal(3, backend.Entries.Count);
            var mesh = backend.FindByPath("models/mesh.DDM");
            Assert.NotNull(mesh);
            var source = new ArchiveAssetSource(backend, mesh);
            Assert.Equal(new byte[] { 1, 2, 3 }, source.ReadBytes());
            Assert.True(source.CompanionExists("MESH.ddx"));
            Assert.Equal(companion, source.TryReadCompanion("MESH.ddx"));
            Assert.Equal(new byte[] { 9 }, backend.ReadEntryBytes(backend.FindByPath("other/mesh.DDX")!));
        });
    }

    /// <summary>Rejects malformed ranges and unsupported ZIP revisions instead of publishing a partial backend.</summary>
    /// <param name="damage">The local-header defect or unsupported ZIP feature.</param>
    [Theory]
    [InlineData("descriptor")]
    [InlineData("compression")]
    [InlineData("payload-range")]
    [InlineData("name-range")]
    [InlineData("truncated-header")]
    public void ZipOptInRejectsMalformedAndUnsupportedInputs(string damage)
    {
        var bytes = Zip(CompressionLevel.NoCompression, ("mesh.DDM", [1, 2, 3]));
        switch (damage)
        {
            case "descriptor":
                BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(6), 8);
                break;
            case "compression":
                BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(8), 99);
                break;
            case "payload-range":
                BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(18), uint.MaxValue);
                break;
            case "name-range":
                BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(26), ushort.MaxValue);
                break;
            case "truncated-header":
                bytes = bytes[..29];
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(damage));
        }
        WithFile(".zip", bytes, path =>
        {
            using var rejected = ArchiveAssetBackend.TryOpenIncludingZip(path)?.FileSystem;
            Assert.Null(rejected);
        });
    }

    /// <summary>Proves valid DDX, BON and either CUT platform remain outside the independent ZIP opt-in.</summary>
    /// <param name="extension">The physical native-container extension.</param>
    /// <param name="type">The container type the existing filesystem must recognize.</param>
    [Theory]
    [InlineData(".ddx", ArchiveAssetType.Ddx)]
    [InlineData(".bon", ArchiveAssetType.Bon)]
    [InlineData(".cut.psp", ArchiveAssetType.Cut)]
    [InlineData(".cut.ps2", ArchiveAssetType.Cut)]
    public void ZipOptInDoesNotBroadenOtherNativeDomains(string extension, ArchiveAssetType type)
    {
        WithFile(extension, NativeContainer(type), path =>
        {
            using var recognized = ArchiveFileSystem.TryOpen(path);
            Assert.NotNull(recognized);
            Assert.Equal(type, recognized.Type);
            Assert.Single(recognized.Entries);
            using var legacy = ArchiveAssetBackend.TryOpen(path)?.FileSystem;
            using var zipOptIn = ArchiveAssetBackend.TryOpenIncludingZip(path)?.FileSystem;
            Assert.Null(legacy);
            Assert.Null(zipOptIn);
            if (type == ArchiveAssetType.Cut)
            {
                using var cutOptIn = ArchiveAssetBackend.TryOpenIncludingCut(path)?.FileSystem;
                Assert.NotNull(cutOptIn);
                Assert.Equal(ArchiveAssetType.Cut, cutOptIn.Type);
            }
        });
    }

    /// <summary>Authors a seekable ZIP with ordinary local sizes using the platform compression implementation.</summary>
    /// <param name="compression">The requested compression for every entry.</param>
    /// <param name="files">Exact qualified names and independent source bytes.</param>
    /// <returns>The complete ZIP bytes after local headers and the central directory have been finalized.</returns>
    private static byte[] Zip(CompressionLevel compression, params (string Name, byte[] Bytes)[] files)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var file in files)
            {
                using var entry = archive.CreateEntry(file.Name, compression).Open();
                entry.Write(file.Bytes);
            }
        }
        return stream.ToArray();
    }

    /// <summary>Authors one valid native member so exclusion tests cannot pass merely because parsing failed.</summary>
    /// <param name="type">The independently encoded DDX, BON or CUT layout.</param>
    /// <returns>A complete one-member container accepted by its existing reader.</returns>
    private static byte[] NativeContainer(ArchiveAssetType type)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        switch (type)
        {
            case ArchiveAssetType.Ddx:
                writer.Write(0u);
                writer.Write(281u);
                writer.Write(280u);
                writer.Write(1u);
                writer.Write(0u);
                writer.Write(1u);
                writer.Write("texture.dds"u8);
                writer.Write(new byte[245]);
                break;
            case ArchiveAssetType.Bon:
                writer.Write("Bon\0"u8);
                writer.Write(4u);
                writer.Write(1u);
                writer.Write((ushort)0);
                writer.Write(new byte[12]);
                writer.Write((byte)1);
                writer.Write((ushort)1);
                writer.Write((byte)'x');
                writer.Write(new byte[3]);
                writer.Write(1u);
                break;
            case ArchiveAssetType.Cut:
                writer.Write(1u);
                writer.Write(1u);
                writer.Write(24u);
                writer.Write(1u);
                writer.Write(0u);
                writer.Write(0x2BBEA5C3u);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(type));
        }
        writer.Write((byte)7);
        return stream.ToArray();
    }

    /// <summary>Runs a check against one uniquely owned temporary file and removes only that owned directory.</summary>
    /// <param name="extension">The native filename extension used by format detection.</param>
    /// <param name="bytes">The fixture bytes to write without changing a private corpus.</param>
    /// <param name="check">The assertion callback, which owns and closes any opened filesystems.</param>
    private static void WithFile(string extension, byte[] bytes, Action<string> check)
    {
        var directory = Directory.CreateTempSubdirectory("NmtZipOptIn-");
        try
        {
            var path = Path.Combine(directory.FullName, "fixture" + extension);
            File.WriteAllBytes(path, bytes);
            check(path);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
