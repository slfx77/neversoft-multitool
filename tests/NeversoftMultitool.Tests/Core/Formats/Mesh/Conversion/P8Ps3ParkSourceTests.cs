// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Tests.Core.Formats.Archives;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Browsing;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class P8Ps3ParkSourceTests(TestPaths paths)
{
    private const uint Zone = 0xB6DDC4AA;
    private const uint MainKey = 0x344C4166;
    private const uint BankKey = 0x938D4534;
    private const uint SceneType = 0x7EA7357B;
    private const uint BankType = 0x8BFA5E8E;
    private const uint GeometryType = 0x3C828389;
    private const uint PixelsType = 0x1CD4C0A7;
    private const string PrimaryName = "z_cretepark.pak.ps3";
    private const string VramName = "z_cretepark_vram.pak.ps3";

    [Fact]
    public async Task ExploreFolderRetainsOriginalSceneAndCompanionOccurrencesThroughItsJobLease()
    {
        var root = Directory.CreateTempSubdirectory("nmt-p8-explore-");
        try
        {
            var zones = Directory.CreateDirectory(Path.Combine(root.FullName, "PS3_GAME", "USRDIR", "DATA", "ZONES"));
            WritePair(zones.FullName);
            var token = TestContext.Current.CancellationToken;
            await using var session = new BrowserSession();
            await session.ReplaceAsync(new FolderAssetSource(root.FullName), token);
            await using var folder = new ExploreSourceLifetime(Assert.IsType<BrowserSnapshot>(session.Current));
            var package = Path.Combine(zones.FullName, PrimaryName);
            using var park = P8Ps3ParkSource.ReadFolderPackage(package, folder, token);
            Assert.NotNull(park);
            var main = Assert.IsType<ArchiveAssetSource>(park.Main);
            var geometry = Assert.IsType<ArchiveAssetSource>(park.GeometryVram);
            Assert.Equal(new Uri(package).AbsoluteUri, folder.GetReference(main).SourceId);
            Assert.Equal(new Uri(Path.Combine(zones.FullName, VramName)).AbsoluteUri, folder.GetReference(geometry).SourceId);
            folder.CompleteScan();
            await using var job = folder.AcquireLease();
            await folder.DisposeAsync();
            Assert.Equal((byte)11, Assert.Single(main.ReadBytes()));
            Assert.Equal((byte)22, Assert.Single(geometry.ReadBytes()));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void SubzoneFlagRetainsEarlierEntriesAndExactResourceKeys()
    {
        var bytes = Package(
            ("main.mdl.ps3", SceneType, MainKey, BankKey, 0, [11]),
            ("subzone.mdl.ps3", SceneType, 7, 8, 4, [22]),
            ("prop.mdl.ps3", 0x9BCC234D, 9, 0, 0, [33]));
        var entries = PakArchive.GetFileList(bytes, sourceName: PrimaryName);
        var typed = PakArchive.GetTypedEntries(bytes, sourceName: PrimaryName);
        Assert.Equal(3, entries.Count);
        Assert.Equal(3, typed.Count);
        Assert.Equal(MainKey, entries[0].PakFullNameChecksum);
        Assert.Equal(BankKey, entries[0].PakParentChecksum);
        Assert.Equal(Zone, entries[0].PakAssetChecksum);
        Assert.Equal(Zone, entries[0].Crc);
        Assert.Equal(0x24u, entries[1].PakFlags);
        Assert.Equal(entries.Select(static entry => entry.PakFullNameChecksum),
            typed.Select(static item => item.Entry.PakFullNameChecksum));
        // The flag leaves the layout of the entry alone on the other platforms too.
        Assert.Equal(3, PakArchive.GetFileList(bytes, sourceName: "probe.pak.xen").Count);
    }

    [Theory]
    [InlineData("")]
    [InlineData("ZONES")]
    [InlineData("DATA/ZONES")]
    [InlineData("USRDIR/DATA/ZONES")]
    [InlineData("PS3_GAME/USRDIR/DATA/ZONES")]
    public void NormalFolderAndDirectPackageResolveOriginalFourResources(string relative)
    {
        var root = Directory.CreateTempSubdirectory("nmt-p8-park-");
        try
        {
            var folder = Directory.CreateDirectory(Path.Combine(root.FullName, relative));
            WritePair(folder.FullName);
            var path = Path.Combine(folder.FullName, PrimaryName);
            Assert.Equal(path, P8Ps3ParkSource.FindPrimaryPackage(root.FullName));
            using var fromFolder = P8Ps3ParkSource.TryOpen(root.FullName, TestContext.Current.CancellationToken);
            Assert.NotNull(fromFolder);
            Assert.Equal((byte)11, Assert.Single(fromFolder.Main.ReadBytes()));
            Assert.Equal((byte)22, Assert.Single(fromFolder.GeometryVram.ReadBytes()));
            Assert.Equal((byte)33, Assert.Single(fromFolder.Textures.ReadBytes()));
            Assert.Equal((byte)44, Assert.Single(fromFolder.TextureVram.ReadBytes()));
            Assert.Same(Assert.IsType<ArchiveAssetSource>(fromFolder.Main).Backend,
                Assert.IsType<ArchiveAssetSource>(fromFolder.Textures).Backend);
            Assert.Same(Assert.IsType<ArchiveAssetSource>(fromFolder.GeometryVram).Backend,
                Assert.IsType<ArchiveAssetSource>(fromFolder.TextureVram).Backend);
            using var fromFile = P8Ps3ParkSource.TryOpen(path, TestContext.Current.CancellationToken);
            Assert.NotNull(fromFile);
            Assert.Equal(fromFolder.Main.DisplayName, fromFile.Main.DisplayName);
        }
        finally
        {
            root.Delete(true);
        }
    }

    [Fact]
    public void BorrowedMainRetainsExactOccurrenceAndDoesNotRetireCaller()
    {
        var root = Directory.CreateTempSubdirectory("nmt-p8-park-");
        try
        {
            WritePair(root.FullName);
            using var fs = ArchiveFileSystem.TryOpen(Path.Combine(root.FullName, PrimaryName));
            Assert.NotNull(fs);
            var backend = ArchiveAssetBackend.TryBorrowLegacy(fs);
            Assert.NotNull(backend);
            var main = new ArchiveAssetSource(backend, Assert.Single(backend.Entries,
                static entry => entry.PakTypeHash == SceneType));
            using (var source = P8Ps3ParkSource.TryOpen(main, TestContext.Current.CancellationToken))
            {
                Assert.NotNull(source);
                Assert.Same(main, source.Main);
                Assert.Equal((byte)22, Assert.Single(source.GeometryVram.ReadBytes()));
            }
            Assert.Equal((byte)11, Assert.Single(main.ReadBytes()));
            var foreign = new ArchiveAssetSource(backend, new ArchiveEntry
            {
                Name = main.Entry.Name,
                PakTypeHash = SceneType,
                PakAssetChecksum = Zone,
                PakFullNameChecksum = MainKey,
                PakParentChecksum = BankKey,
                Size = 1
            });
            Assert.Null(P8Ps3ParkSource.TryOpen(foreign, TestContext.Current.CancellationToken));
        }
        finally
        {
            root.Delete(true);
        }
    }

    [Fact]
    public void ExpandedMainUsesItsOriginalTablesAndCanBorrowUnexpandedCompanions()
    {
        var root = Directory.CreateTempSubdirectory("nmt-p8-park-");
        try
        {
            WritePair(root.FullName);
            var expanded = Directory.CreateDirectory(Path.Combine(root.FullName, "z_cretepark.pak", "worlds"));
            var main = Path.Combine(expanded.FullName, "main.mdl.ps3");
            File.WriteAllBytes(main, [11]);
            using (var source = P8Ps3ParkSource.TryOpen(new FileSystemAssetSource(main), TestContext.Current.CancellationToken))
            {
                Assert.NotNull(source);
                Assert.Equal(main, Assert.IsType<FileSystemAssetSource>(source.Main).FileSystemPath);
                Assert.IsType<ArchiveAssetSource>(source.Textures);
                Assert.Equal((byte)44, Assert.Single(source.TextureVram.ReadBytes()));
            }
            var wrong = Path.Combine(expanded.FullName, "different.mdl.ps3");
            File.WriteAllBytes(wrong, [11]);
            Assert.Throws<InvalidDataException>(() => P8Ps3ParkSource.TryOpen(wrong, TestContext.Current.CancellationToken));
            Assert.Null(P8Ps3ParkSource.TryOpen(new FileSystemAssetSource(wrong), TestContext.Current.CancellationToken));
            // A damaged park companion must not take over an unrelated Models entry.
            File.WriteAllBytes(Path.Combine(root.FullName, VramName), [0]);
            Assert.Null(P8Ps3ParkSource.TryOpen(new FileSystemAssetSource(wrong), TestContext.Current.CancellationToken));
            WritePair(root.FullName);
            File.WriteAllBytes(main, [11, 12]);
            Assert.Throws<InvalidDataException>(() => P8Ps3ParkSource.TryOpen(main, TestContext.Current.CancellationToken));
        }
        finally
        {
            root.Delete(true);
        }
    }

    [Theory]
    [InlineData("main-parent")]
    [InlineData("geometry-parent")]
    [InlineData("pixels-parent")]
    [InlineData("wrong-zone")]
    [InlineData("duplicate-bank")]
    [InlineData("duplicate-geometry")]
    public void InconsistentOrAmbiguousOriginalLinksDeclineAndRetireOwnedPackages(string variant)
    {
        var root = Directory.CreateTempSubdirectory("nmt-p8-park-");
        try
        {
            WritePair(root.FullName, variant);
            Assert.Throws<InvalidDataException>(() => P8Ps3ParkSource.TryOpen(root.FullName, TestContext.Current.CancellationToken));
            // Both original owners have retired even when the second package was already admitted.
            using var primary = new FileStream(Path.Combine(root.FullName, PrimaryName), FileMode.Open,
                FileAccess.ReadWrite, FileShare.None);
            using var vram = new FileStream(Path.Combine(root.FullName, VramName), FileMode.Open,
                FileAccess.ReadWrite, FileShare.None);
        }
        finally
        {
            root.Delete(true);
        }
    }

    [Fact]
    public void MissingSiblingAndCancellationDoNotSearchAnotherOwner()
    {
        var root = Directory.CreateTempSubdirectory("nmt-p8-park-");
        try
        {
            WritePair(root.FullName);
            var unrelated = Directory.CreateDirectory(Path.Combine(root.FullName, "other"));
            File.Move(Path.Combine(root.FullName, VramName), Path.Combine(unrelated.FullName, VramName));
            Assert.Null(P8Ps3ParkSource.TryOpen(root.FullName, TestContext.Current.CancellationToken));
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            Assert.Throws<OperationCanceledException>(() => P8Ps3ParkSource.TryOpen(root.FullName, cancellation.Token));
        }
        finally
        {
            root.Delete(true);
        }
    }

    [CorpusFact]
    public void OriginalConcreteParkHasCompleteMainAndBothSameOwnerVramResources()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds unavailable");
        var root = Path.Combine(paths.SampleBuildsDir!,
            paths.ResolveBuildName("Tony Hawk's Project 8 (2006-10-6, PS3 - Final)"), "PS3_GAME", "USRDIR", "DATA");
        var package = Path.Combine(root, "ZONES", PrimaryName);
        Assert.SkipWhen(!File.Exists(package) || !File.Exists(Path.Combine(root, "ZONES", VramName)),
            "Original Concrete Park PAK pair unavailable");
        using var source = P8Ps3ParkSource.TryOpen(root, TestContext.Current.CancellationToken);
        Assert.NotNull(source);
        var main = Assert.IsType<ArchiveAssetSource>(source.Main);
        var geometry = Assert.IsType<ArchiveAssetSource>(source.GeometryVram);
        var textures = Assert.IsType<ArchiveAssetSource>(source.Textures);
        var pixels = Assert.IsType<ArchiveAssetSource>(source.TextureVram);
        Assert.Equal(24, main.Backend.Entries.Count);
        Assert.Equal(6, geometry.Backend.Entries.Count);
        Assert.Equal(5, main.Backend.Entries.Count(static entry => entry.PakFlags == 4));
        Assert.Equal(MainKey, main.Entry.PakFullNameChecksum);
        Assert.Equal(BankKey, main.Entry.PakParentChecksum);
        Assert.Equal(BankKey, textures.Entry.PakFullNameChecksum);
        Assert.Equal(MainKey, geometry.Entry.PakParentChecksum);
        Assert.Equal(BankKey, pixels.Entry.PakParentChecksum);
        Assert.Equal(0x10A60L, main.Entry.Offset);
        Assert.Equal(0x889E0L, main.Entry.Size);
        Assert.Equal(0x7A1A60L, geometry.Entry.Offset);
        Assert.Equal(0x271560L, geometry.Entry.Size);
        Assert.Equal(0x95E0L, textures.Entry.Offset);
        Assert.Equal(0x7480L, textures.Entry.Size);
        Assert.Equal(0x180L, pixels.Entry.Offset);
        Assert.Equal(0x7A18D0L, pixels.Entry.Size);
        using var input = main.OpenRead(TestContext.Current.CancellationToken);
        Span<byte> version = stackalloc byte[8];
        input.ReadExactly(version);
        Assert.Equal(0u, BinaryPrimitives.ReadUInt32BigEndian(version));
        Assert.Equal(0xFAAABACAu, BinaryPrimitives.ReadUInt32BigEndian(version[4..]));
    }

    private static void WritePair(string directory, string variant = "")
    {
        var primary = new List<(string Name, uint Type, uint Key, uint Parent, uint Flags, byte[] Payload)>
        {
            ("main.mdl.ps3", SceneType, MainKey, variant == "main-parent" ? 77u : BankKey, 0, [11]),
            ("bank.tex.ps3", BankType, BankKey, 0, 0, [33])
        };
        var vram = new List<(string Name, uint Type, uint Key, uint Parent, uint Flags, byte[] Payload)>
        {
            ("main.vgeom.ps3", GeometryType, 91, variant == "geometry-parent" ? 77u : MainKey, 0, [22]),
            ("bank.vtex.ps3", PixelsType, 92, variant == "pixels-parent" ? 77u : BankKey, 0, [44])
        };
        if (variant == "duplicate-bank")
        {
            primary.Add(("other.tex.ps3", BankType, BankKey, 0, 0, [55]));
        }
        if (variant == "duplicate-geometry")
        {
            vram.Add(("other.vgeom.ps3", GeometryType, 93, MainKey, 0, [66]));
        }
        var primaryBytes = Package(primary.ToArray());
        if (variant == "wrong-zone")
        {
            BinaryPrimitives.WriteUInt32BigEndian(primaryBytes.AsSpan(0x0C), 123);
        }
        File.WriteAllBytes(Path.Combine(directory, PrimaryName), primaryBytes);
        File.WriteAllBytes(Path.Combine(directory, VramName), Package(vram.ToArray()));
    }

    private static byte[] Package(params (string Name, uint Type, uint Key, uint Parent, uint Flags, byte[] Payload)[] entries)
    {
        var bytes = PakRetainedArchiveFixture.Stored(true, true,
            entries.Select(static entry => ("worlds/" + entry.Name, entry.Type, entry.Key, entry.Payload)).ToArray());
        for (var index = 0; index < entries.Length; index++)
        {
            var header = bytes.AsSpan(index * 192, 32);
            BinaryPrimitives.WriteUInt32BigEndian(header[0x0C..], Zone);
            BinaryPrimitives.WriteUInt32BigEndian(header[0x10..], entries[index].Key);
            BinaryPrimitives.WriteUInt32BigEndian(header[0x14..], Zone);
            BinaryPrimitives.WriteUInt32BigEndian(header[0x18..], entries[index].Parent);
            BinaryPrimitives.WriteUInt32BigEndian(header[0x1C..], entries[index].Flags | 0x20u);
        }
        return bytes;
    }
}
