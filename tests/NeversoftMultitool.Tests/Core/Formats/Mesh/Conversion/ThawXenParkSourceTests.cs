// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Tests.Core.Formats.Archives;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class ThawXenParkSourceTests(TestPaths paths)
{
    private const string Retail = "Tony Hawk's American Wasteland (2005-10-29, X360 - Final)";
    private const string Scene = "worlds/worldzones/z_sm/z_sm_sfx.scn.mdl.xen";
    private const string Bank = "worlds/worldzones/z_sm/z_sm_sfx.tex.tex.xen";
    private const uint SceneKey = 0x43A557D2;
    private const uint BankKey = 0xE4645380;
    private const uint SceneType = 0x7EA7357B;
    private const uint BankType = 0x8BFA5E8E;
    private static readonly byte[] PngHeader = [137, 80, 78, 71, 13, 10, 26, 10];

    [Theory]
    [InlineData("main", true)]
    [InlineData("bad-parent", false)]
    [InlineData("wrong-type", false)]
    [InlineData("ambiguous-bank", false)]
    [InlineData("other-directory", false)]
    [InlineData("other-package", false)]
    public void RetainedRouteRequiresAnUnambiguousOriginalOwner(string variant, bool qualifies)
    {
        var entries = new List<(string Name, uint Type, uint NameKey, byte[] Payload)>
        {
            (variant == "other-directory" ? "models/decoy.tex.tex.xen" : Bank, BankType, BankKey, [23]),
            (Scene, variant == "wrong-type" ? 0x9BCC234D : SceneType, SceneKey, [42])
        };
        if (variant == "ambiguous-bank")
        {
            entries.Add((Bank, BankType, BankKey, [24]));
        }
        var bytes = PakRetainedArchiveFixture.Stored(true, true, entries.ToArray());
        for (var i = 0; i < entries.Count; i++)
        {
            BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(192 * i + 0x0C), entries[i].NameKey);
        }
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(192 + 0x18), variant == "bad-parent" ? 37u : BankKey);
        var name = variant == "other-package" ? "z_mainmenu.pak.xen" : "z_sm.pak.xen";
        using var fs = ArchiveFileSystem.TryOpen(bytes, name, name);
        Assert.NotNull(fs);
        var backend = ArchiveAssetBackend.TryBorrowLegacy(fs);
        Assert.NotNull(backend);
        var scene = new ArchiveAssetSource(backend, Assert.Single(backend.Entries, e => e.PakAssetChecksum == SceneKey));
        var source = ThawXenParkSource.TryResolve(scene, TestContext.Current.CancellationToken);
        if (qualifies)
        {
            var selected = Assert.IsType<ArchiveAssetSource>(source);
            Assert.Same(backend, selected.Backend);
            Assert.Equal(BankKey, selected.Entry.PakAssetChecksum);
            Assert.Equal((byte)23, Assert.Single(selected.ReadBytes()));
        }
        else
        {
            Assert.Null(source);
        }
    }

    [Fact]
    public void CollidingExpandedNamesAloneDoNotIdentifyThePark()
    {
        var root = Directory.CreateTempSubdirectory("nmt-xen-park-");
        try
        {
            var directory = Directory.CreateDirectory(Path.Combine(root.FullName, "z_sm", "z_sm.pak", "worlds", "worldzones", "z_sm"));
            var scene = Path.Combine(directory.FullName, "z_sm_sfx_01D7F000.scn.mdl.xen");
            File.WriteAllBytes(scene, [1]);
            File.WriteAllBytes(Path.Combine(directory.FullName, "z_sm_sfx_000E9000.tex.tex.xen"), [2]);
            Assert.Null(ThawXenParkSource.TryResolve(new FileSystemAssetSource(scene), TestContext.Current.CancellationToken));
        }
        finally
        {
            root.Delete(true);
        }
    }

    [CorpusFact]
    public void RetailSantaMonicaMainSelectsItsOwnBankAndDeclinesTheEffectsScene()
    {
        var root = WorldZones();
        var folder = Path.Combine(root, "Z_SM");
        var pak = Path.Combine(folder, "z_sm.pak.xen");
        var expanded = Path.Combine(folder, "z_sm.pak", "worlds", "worldzones", "z_sm");
        const string main = "z_sm_sfx_01D7F000.scn.mdl.xen";
        const string bank = "z_sm_sfx_000E9000.tex.tex.xen";
        var token = TestContext.Current.CancellationToken;
        Assert.SkipWhen(!File.Exists(pak) || !File.Exists(Path.Combine(expanded, main)), "Retail Santa Monica PAK and extraction unavailable");
        var loose = ThawXenParkSource.TryResolve(new FileSystemAssetSource(Path.Combine(expanded, main)), token);
        Assert.Equal(Path.Combine(expanded, bank), Assert.IsType<FileSystemAssetSource>(loose).FileSystemPath);
        using var fs = ArchiveFileSystem.TryOpen(pak);
        Assert.NotNull(fs);
        var backend = ArchiveAssetBackend.TryBorrowLegacy(fs);
        Assert.NotNull(backend);
        var mainEntry = Assert.Single(backend.Entries, entry => entry.PakAssetChecksum == SceneKey);
        var packed = ThawXenParkSource.TryResolve(new ArchiveAssetSource(backend, mainEntry), token);
        var texture = Assert.IsType<ArchiveAssetSource>(packed);
        Assert.Same(backend, texture.Backend);
        Assert.Equal(BankKey, texture.Entry.PakAssetChecksum);
        Assert.Equal(0xE9000L, texture.Entry.Offset);
        Assert.Equal(29_974_528L, texture.Entry.Size);
        var effects = Assert.Single(backend.Entries, entry => entry.PakAssetChecksum == 0xF41C0901);
        Assert.Null(ThawXenParkSource.TryResolve(new ArchiveAssetSource(backend, effects), token));
    }

    [CorpusFact]
    public void RetailMarseillesBankResolvesAnOriginal128By128Texture()
    {
        var folder = Path.Combine(WorldZones(), "Z_MS", "z_ms.pak", "worlds", "worldzones", "z_ms");
        var scene = Path.Combine(folder, "z_ms_sfx_0024C000.scn.mdl.xen");
        Assert.SkipWhen(!File.Exists(scene), "Retail Marseilles park unavailable");
        var token = TestContext.Current.CancellationToken;
        var bank = ThawXenParkSource.TryResolve(new FileSystemAssetSource(scene), token);
        Assert.NotNull(bank);
        Assert.Equal("z_ms_sfx_0001D000.tex.tex.xen", bank.EntryName);
        var resolver = ThawXenParkSource.BuildTextureProvider(bank, token);
        Assert.NotNull(resolver);
        var png = resolver(0x5F82EEAF);
        Assert.NotNull(png);
        Assert.Equal(PngHeader, png[..PngHeader.Length]);
        Assert.Equal(128, BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16)));
        Assert.Equal(128, BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20)));
        Assert.Same(png, resolver(0x5F82EEAF));
    }

    private string WorldZones()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds unavailable");
        return Path.Combine(paths.SampleBuildsDir!, paths.ResolveBuildName(Retail), "Compressed", "Worlds", "worldZones");
    }
}
