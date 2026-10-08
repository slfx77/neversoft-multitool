using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Animation;

namespace NeversoftMultitool.Tests.Core.Formats.Animation;

public sealed class SkaArchiveCompressionTableTests(TestPaths paths)
{
    private const string ThawXenBuild =
        "Tony Hawk's American Wasteland (2005-10-29, X360 - Final)";

    [Fact]
    public void ThawXenClip_ResolvesOnlyItsSameArchiveDirectoryTablePair()
    {
        var qTable = new byte[2048];
        var tTable = new byte[2048];
        WriteTableEntry(qTable, 7, 4096, 0, 0);
        WriteTableEntry(tTable, 9, 32, 64, 96);

        using var fixture = OpenWad(
            ("anims/ped_walk.ska.xen", BuildCompressedThawXenClip()),
            ("anims/standardkeyQ.bin.xen", qTable),
            ("anims/standardkeyT.bin.xen", tTable),
            ("other/standardkeyQ.bin.xen", new byte[2048]),
            ("other/standardkeyT.bin.xen", new byte[2048]));
        var clipEntry = fixture.Backend.FindByPath("anims/ped_walk.ska.xen");
        Assert.NotNull(clipEntry);
        var source = new ArchiveAssetSource(fixture.Backend, clipEntry);

        var table = SkaArchiveCompressionTableResolver.TryResolve(source);
        Assert.NotNull(table);
        Assert.Same(table, SkaArchiveCompressionTableResolver.TryResolve(source));
        var animation = SkaFile.Parse(source.ReadBytes(), table);

        var track = Assert.Single(animation.BoneTracks);
        var rotation = Assert.Single(track.RotationKeys).Rotation;
        Assert.Equal(-0.25f, rotation.X, 5);
        Assert.Equal(Vector3.Zero, new Vector3(rotation.Y, rotation.Z, 0));
        Assert.Equal(new Vector3(1, 2, 3),
            Assert.Single(track.TranslationKeys).Translation);

        var discovered = Assert.Single(AnimationDiscovery.FindInArchive(
            fixture.Backend,
            1,
            TestContext.Current.CancellationToken));
        Assert.Same(clipEntry, Assert.IsType<ArchiveAssetSource>(discovered.Source).Entry);
        Assert.True(discovered.MatchesSkeleton);
    }

    [Fact]
    public void DuplicateSameDirectoryTableEntry_FailsClosed()
    {
        using var fixture = OpenWad(
            ("anims/ped_walk.ska.xen", BuildCompressedThawXenClip()),
            ("anims/standardkeyQ.bin.xen", new byte[2048]),
            ("anims/standardkeyQ.bin.xen", new byte[2048]),
            ("anims/standardkeyT.bin.xen", new byte[2048]));
        var clipEntry = fixture.Backend.FindByPath("anims/ped_walk.ska.xen");
        Assert.NotNull(clipEntry);
        fixture.WriteExternalTablePair(new byte[2048], new byte[2048]);

        Assert.Null(SkaArchiveCompressionTableResolver.TryResolve(
            new ArchiveAssetSource(fixture.Backend, clipEntry)));
        Assert.Empty(AnimationDiscovery.FindInArchive(
            fixture.Backend,
            1,
            TestContext.Current.CancellationToken));
    }

    [Fact]
    public void LocallyAbsentPair_UsesOuterBuildTableAndCachesParsedInstance()
    {
        var qTable = new byte[2048];
        var tTable = new byte[2048];
        WriteTableEntry(qTable, 7, 4096, 0, 0);
        WriteTableEntry(tTable, 9, 32, 64, 96);

        using var fixture = OpenWad(
            ("anims/ped_walk.ska.xen", BuildCompressedThawXenClip()));
        fixture.WriteExternalTablePair(qTable, tTable);
        var clipEntry = fixture.Backend.FindByPath("anims/ped_walk.ska.xen");
        Assert.NotNull(clipEntry);
        var source = new ArchiveAssetSource(fixture.Backend, clipEntry);

        Assert.Equal(
            SkaCompressionTableResolutionKind.Absent,
            SkaArchiveCompressionTableResolver.ResolveLocal(source).Kind);
        var first = SkaArchiveCompressionTableResolver.TryResolve(source);
        var second = SkaArchiveCompressionTableResolver.TryResolve(source);

        Assert.NotNull(first);
        Assert.Same(first, second);
        var animation = SkaFile.Parse(source.ReadBytes(), first);
        Assert.Single(animation.BoneTracks);
        Assert.Single(AnimationDiscovery.FindInArchive(
            fixture.Backend,
            1,
            TestContext.Current.CancellationToken));
    }

    /// <summary>Keeps a failed table lookup immutable per backend while an asynchronously opened catalog observes repaired tables.</summary>
    [Fact]
    public async Task FileSystemFallback_IsOneBackendSnapshotAndReopenSeesARepairedBuild()
    {
        var qTable = new byte[2048];
        var tTable = new byte[2048];
        WriteTableEntry(qTable, 7, 4096, 0, 0);
        WriteTableEntry(tTable, 9, 32, 64, 96);
        using var fixture = OpenWad(
            ("anims/idle.ska.ps2", BuildUncompressedPlatformClip()),
            ("anims/ped_walk.ska.xen", BuildCompressedThawXenClip()));
        var compressedEntry = fixture.Backend.FindByPath("anims/ped_walk.ska.xen");
        Assert.NotNull(compressedEntry);
        var source = new ArchiveAssetSource(fixture.Backend, compressedEntry);

        Assert.Null(SkaArchiveCompressionTableResolver.TryResolve(source));
        fixture.WriteExternalTablePair(qTable, tTable);

        // Deferred probes from one open catalog must keep the table decision they
        // were validated with. Reopening is the explicit rescan boundary.
        Assert.Null(SkaArchiveCompressionTableResolver.TryResolve(source));
        await using var reopened = new ArchiveAnimationCatalog();
        await reopened.LoadAsync(
            fixture.ArchivePath,
            1,
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(2, reopened.Probes.Count);
        Assert.Contains(reopened.Probes, static probe => probe.Source.EntryName.EndsWith(
            ".ska.xen", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void PartialLocalPair_DoesNotFallBackToOuterBuildTable()
    {
        using var fixture = OpenWad(
            ("anims/ped_walk.ska.xen", BuildCompressedThawXenClip()),
            ("anims/standardkeyQ.bin.xen", new byte[2048]));
        fixture.WriteExternalTablePair(new byte[2048], new byte[2048]);
        var clipEntry = fixture.Backend.FindByPath("anims/ped_walk.ska.xen");
        Assert.NotNull(clipEntry);
        var source = new ArchiveAssetSource(fixture.Backend, clipEntry);

        Assert.Equal(
            SkaCompressionTableResolutionKind.InvalidOrAmbiguous,
            SkaArchiveCompressionTableResolver.ResolveLocal(source).Kind);
        Assert.Null(SkaArchiveCompressionTableResolver.TryResolve(source));
        Assert.Empty(AnimationDiscovery.FindInArchive(
            fixture.Backend,
            1,
            TestContext.Current.CancellationToken));
    }

    [Fact]
    public void TablePairInAnotherDirectory_IsNotBorrowed()
    {
        using var fixture = OpenWad(
            ("clips/ped_walk.ska.xen", BuildCompressedThawXenClip()),
            ("anims/standardkeyQ.bin.xen", new byte[2048]),
            ("anims/standardkeyT.bin.xen", new byte[2048]));
        var clipEntry = fixture.Backend.FindByPath("clips/ped_walk.ska.xen");
        Assert.NotNull(clipEntry);

        Assert.Null(SkaArchiveCompressionTableResolver.TryResolve(
            new ArchiveAssetSource(fixture.Backend, clipEntry)));
        Assert.Empty(AnimationDiscovery.FindInArchive(
            fixture.Backend,
            1,
            TestContext.Current.CancellationToken));
    }

    [Fact]
    public void UncompressedArchiveSka_RemainsDiscoverableWithoutTables()
    {
        var bytes = BuildUncompressedPlatformClip();
        Assert.Single(SkaFile.Parse(bytes).BoneTracks);
        using var fixture = OpenWad(
            ("anims/idle.ska.ps2", bytes));

        var discovered = Assert.Single(AnimationDiscovery.FindInArchive(
            fixture.Backend,
            1,
            TestContext.Current.CancellationToken));

        Assert.Equal(1, discovered.BoneCount);
        Assert.True(discovered.MatchesSkeleton);
    }

    /// <summary>Keeps a discovered clip readable until its asynchronously owned archive is retired.</summary>
    [Fact]
    public async Task ArchiveAnimationCatalog_KeepsDeferredProbeReadableUntilDisposed()
    {
        var bytes = BuildUncompressedPlatformClip();
        using var fixture = OpenWad(("anims/idle.ska.ps2", bytes));
        await using var catalog = new ArchiveAnimationCatalog();
        await catalog.LoadAsync(
            fixture.ArchivePath,
            1,
            cancellationToken: TestContext.Current.CancellationToken);
        var probe = Assert.Single(catalog.Probes);

        Assert.Equal(bytes, probe.Source.ReadBytes());
        await catalog.DisposeAsync();
        Assert.ThrowsAny<Exception>(() => probe.Source.ReadBytes());
    }

    /// <summary>Discovers all 463 known corpus clips using the verified build tables and the owning asynchronous catalog.</summary>
    [CorpusFact]
    public async Task ThawXenPermArchive_UsesPinnedBuildTableAndDiscoversAll463Clips()
    {
        var pakPath = paths.FindSampleFiles(ThawXenBuild, "perm_anims.pak.xen")
            .SingleOrDefault(path => path.Replace('\\', '/').Contains(
                "/Compressed/Pak/perm_anims/perm_anims.pak.xen",
                StringComparison.OrdinalIgnoreCase));
        var qPath = paths.FindSampleFile(ThawXenBuild, "standardkeyQ.bin");
        var tPath = paths.FindSampleFile(ThawXenBuild, "standardkeyT.bin");
        Assert.SkipWhen(
            pakPath is null || qPath is null || tPath is null,
            "THAW Xen perm_anims archive and build tables are not available");

        Assert.Equal(
            "07C5975374246679DD72C8CD1162C00AB01EF93C20342DBB385F710F5ACDD876",
            Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(qPath, TestContext.Current.CancellationToken))));
        Assert.Equal(
            "504C8D229389C48841E2013DDDC586765652FE65191EE53A99908F9B07B33548",
            Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(tPath, TestContext.Current.CancellationToken))));

        await using var catalog = new ArchiveAnimationCatalog();
        await catalog.LoadAsync(
            pakPath,
            null,
            cancellationToken: TestContext.Current.CancellationToken);
        var clips = catalog.Probes;

        Assert.Equal(463, clips.Count);
        Assert.All(clips, static clip => Assert.EndsWith(
            ".ska.xen", clip.Source.EntryName, StringComparison.OrdinalIgnoreCase));

        // Discovery must consume the table selected for this exact backend, not
        // merely any length-valid 2 KiB pair. Pin both known table entries and a
        // stable decoded clip whose compressed keys depend on that identity.
        var knownProbe = Assert.Single(clips, static clip => string.Equals(
            clip.Source.EntryName,
            "12D80A0E.ska.xen",
            StringComparison.OrdinalIgnoreCase));
        var knownSource = Assert.IsType<ArchiveAssetSource>(knownProbe.Source);
        var table = SkaArchiveCompressionTableResolver.TryResolve(knownSource);
        Assert.NotNull(table);
        Assert.Equal(11585, table.Q48[7].X);
        Assert.Equal(124, table.Q48[7].Scalar);
        Assert.Equal(36, table.T48[9].X);
        Assert.Equal(-8, table.T48[9].Scalar);

        var animation = SkaFile.Parse(knownSource.ReadBytes(), table);
        Assert.Equal(52, animation.BoneTracks.Length);
        Assert.Equal(345, animation.BoneTracks.Sum(static track => track.RotationKeys.Length));
        Assert.Equal(39, animation.BoneTracks.Sum(static track => track.TranslationKeys.Length));
        var rotation = animation.BoneTracks[1].RotationKeys[0].Rotation;
        Assert.Equal(-0.053771973f, rotation.X, 6);
        Assert.Equal(-0.0036621094f, rotation.Y, 6);
        Assert.Equal(0.00018310547f, rotation.Z, 6);
        Assert.Equal(0.9985465f, rotation.W, 6);
        Assert.Equal(
            new Vector3(0.125f, 2.71875f, 0.0625f),
            animation.BoneTracks[1].TranslationKeys[0].Translation);
    }

    private static byte[] BuildCompressedThawXenClip()
    {
        var data = new byte[0x3C];
        WriteU32BigEndian(data, 0x00, SkaThawParser.ThawVersion);
        WriteU32BigEndian(data, 0x04, SkaFile.FlagUseCompressTable);
        WriteU32BigEndian(data, 0x08, BitConverter.SingleToUInt32Bits(1f));
        data[0x0D] = 1;
        WriteU16BigEndian(data, 0x0E, 1);
        WriteU16BigEndian(data, 0x10, 1);
        data.AsSpan(0x14, 20).Fill(0xFF);
        WriteU32BigEndian(data, 0x28, 3);
        WriteU32BigEndian(data, 0x2C, 2);
        WriteU16BigEndian(data, 0x30, 3);
        WriteU16BigEndian(data, 0x32, 2);

        // THAW compressed key blobs remain little-endian on Xen. Q index 7 and
        // T index 9 force both archive-resolved lookup tables to be consumed.
        data[0x34] = 0x00;
        data[0x35] = 0x40;
        data[0x36] = 7;
        data[0x37] = 0xC0;
        data[0x38] = 9;
        return data;
    }

    private static byte[] BuildUncompressedPlatformClip()
    {
        var data = new byte[0x20];
        BinaryPrimitives.WriteUInt32LittleEndian(data, 1);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), SkaFile.FlagPlatform);
        BinaryPrimitives.WriteUInt32LittleEndian(
            data.AsSpan(8), BitConverter.SingleToUInt32Bits(1f));
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(12), 1);
        return data;
    }

    private static void WriteTableEntry(
        Span<byte> table,
        int index,
        short x,
        short y,
        short z)
    {
        var entry = table.Slice(index * 8, 8);
        BinaryPrimitives.WriteInt16LittleEndian(entry, x);
        BinaryPrimitives.WriteInt16LittleEndian(entry[2..], y);
        BinaryPrimitives.WriteInt16LittleEndian(entry[4..], z);
    }

    private static void WriteU16BigEndian(Span<byte> data, int offset, ushort value)
    {
        BinaryPrimitives.WriteUInt16BigEndian(data[offset..], value);
    }

    private static void WriteU32BigEndian(Span<byte> data, int offset, uint value)
    {
        BinaryPrimitives.WriteUInt32BigEndian(data[offset..], value);
    }

    private static WadFixture OpenWad(params (string Name, byte[] Data)[] files)
    {
        var tempDir = Path.Combine(
            Path.GetTempPath(),
            "NsMultitool_Test_SkaArchive_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tempDir);

        using var wad = new MemoryStream();
        using var hed = new MemoryStream();
        using (var writer = new BinaryWriter(hed, Encoding.ASCII, true))
        {
            foreach (var (name, data) in files)
            {
                var offset = checked((uint)wad.Length);
                wad.Write(data);
                writer.Write(Encoding.ASCII.GetBytes(name + "\0"));
                writer.Write(new byte[(4 - hed.Length % 4) % 4]);
                writer.Write(offset);
                writer.Write(checked((uint)data.Length));
            }

            writer.Write((byte)0xFF);
        }

        var wadPath = Path.Combine(tempDir, "TEST.WAD");
        File.WriteAllBytes(wadPath, wad.ToArray());
        File.WriteAllBytes(Path.Combine(tempDir, "TEST.HED"), hed.ToArray());
        var backend = ArchiveAssetBackend.TryOpen(wadPath);
        Assert.NotNull(backend);
        return new WadFixture(backend, tempDir, wadPath);
    }

    private sealed class WadFixture(
        ArchiveAssetBackend backend,
        string tempDir,
        string archivePath) : IDisposable
    {
        public ArchiveAssetBackend Backend { get; } = backend;
        public string ArchivePath { get; } = archivePath;

        public void Dispose()
        {
            Backend.FileSystem.Dispose();
            Directory.Delete(tempDir, true);
        }

        public void WriteExternalTablePair(byte[] qTable, byte[] tTable)
        {
            var tableDirectory = Path.Combine(tempDir, "data", "anims");
            Directory.CreateDirectory(tableDirectory);
            File.WriteAllBytes(Path.Combine(tableDirectory, "standardkeyQ.bin"), qTable);
            File.WriteAllBytes(Path.Combine(tableDirectory, "standardkeyT.bin"), tTable);
        }
    }
}
