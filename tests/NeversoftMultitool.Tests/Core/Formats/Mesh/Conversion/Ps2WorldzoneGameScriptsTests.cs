// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Qb;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class Ps2WorldzoneGameScriptsTests(TestPaths paths)
{
    private const string Game = "Tony Hawk's American Wasteland (2005-8-22, PS2 - Final)";
    private const string Zone = "worlds/worldzones/z_sm/z_sm.pak.ps2";
    private const string Chapter = "scripts/game/menu/chapter_info.qb.ps2";

    [CorpusTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void OriginalChapterInfoResolvesFromLooseOrRetainedSantaMonica(bool packed)
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "Original THAW PS2 install unavailable.");
        var root = Path.Combine(paths.SampleBuildsDir!, paths.ResolveBuildName(Game));
        var data = Path.Combine(root, "DATAP");
        var wad = Path.Combine(root, "DATAP.WAD");
        var token = TestContext.Current.CancellationToken;
        QbFile? chapter;
        if (packed)
        {
            Assert.SkipUnless(File.Exists(wad) && File.Exists(Path.Combine(root, "DATAP.HED")),
                "Original THAW PS2 WAD and HED unavailable.");
            var backend = ArchiveAssetBackend.TryOpen(wad);
            Assert.NotNull(backend);
            using (backend.FileSystem)
            {
                var zone = Assert.Single(backend.Entries, entry => entry.FullName == Zone);
                chapter = Ps2WorldzoneGameScripts.TryRead(new ArchiveAssetSource(backend, zone), Chapter, token);
                var copy = new ArchiveEntry { Directory = zone.Directory, Name = zone.Name, Size = zone.Size, Offset = zone.Offset };
                Assert.Null(Ps2WorldzoneGameScripts.TryRead(new ArchiveAssetSource(backend, copy), Chapter, token));
            }
        }
        else
        {
            var zone = Path.Combine(data, Zone);
            Assert.SkipUnless(File.Exists(zone) && File.Exists(Path.Combine(data, "pak/qb.pak.ps2")) &&
                File.Exists(Path.Combine(data, "pak/qb.pab.ps2")), "Original THAW PS2 zone and split scripts unavailable.");
            chapter = Ps2WorldzoneGameScripts.TryRead(new FileSystemAssetSource(zone), Chapter, token);
        }
        Assert.NotNull(chapter);
        Assert.Equal(Chapter, chapter.FileName);
        Assert.Single(chapter.Items, item => item.Kind == QbItemKind.Script && item.NameChecksum == 0x4C763C30);
    }

    [Fact]
    public void DetachedAndFabricatedSourcesCannotResolveAnInstall()
    {
        var token = TestContext.Current.CancellationToken;
        var isolated = new BufferedAssetSource("DATAP/" + Zone, "z_sm.pak.ps2", []);
        Assert.Null(Ps2WorldzoneGameScripts.TryRead(isolated, Chapter, token));
        var zone = new ArchiveEntry { Directory = "worlds/worldzones/z_sm", Name = "z_sm.pak.ps2", Size = 1 };
        using var fake = new BufferArchiveFileSystem([0], "DATAP.WAD", "DATAP.WAD", ArchiveAssetType.Wad, 0,
            [zone], null, static () => [0], null, null);
        var backend = ArchiveAssetBackend.TryBorrowLegacy(fake);
        Assert.NotNull(backend);
        Assert.Null(Ps2WorldzoneInstall.FromZone(new ArchiveAssetSource(backend, zone), token));
    }

    [Fact]
    public void CancellationPrecedesResolvingAnyPackage()
    {
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        var zone = new BufferedAssetSource(Zone, "z_sm.pak.ps2", []);
        var error = Assert.Throws<OperationCanceledException>(() => Ps2WorldzoneGameScripts.TryRead(zone, Chapter, stop.Token));
        Assert.Equal(stop.Token, error.CancellationToken);
    }
}
