// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Qb;

namespace NeversoftMultitool.Tests.Core.Formats.Qb;

public sealed class DhjWiiGhostCourseCatalogTests(TestPaths paths)
{
    [CorpusFact]
    public void OriginalEventDeclarationsBindTheRecordedGhostsToTheirHeadzone()
    {
        var root = Path.Combine(paths.SampleBuildsDir ?? "",
            paths.ResolveBuildName("Tony Hawk's Downhill Jam (2006-11-19, Wii - Final)"));
        var ghosts = Path.Combine(root, "ghosts");
        var package = Path.Combine(root, "pak", "qb.pak.ngc");
        Assert.SkipUnless(Directory.Exists(ghosts) && File.Exists(package), "The original Downhill Jam Wii install is unavailable.");
        var token = TestContext.Current.CancellationToken;
        var catalog = DhjWiiGhostCourseCatalog.Read(package, token);
        var events = new List<uint>();
        foreach (var folder in new[] { ghosts, Path.Combine(ghosts, "superghosts") })
        {
            foreach (var file in Directory.EnumerateFiles(folder, "Ghost_*"))
            {
                using var source = File.OpenRead(file);
                events.Add(DhjWiiGhostFile.Read(source, token).Id);
            }
        }
        Assert.Equal(212, events.Count);
        var original = events.GroupBy(id => id).ToArray();
        Assert.Equal(106, original.Length);
        foreach (var group in original)
        {
            Assert.Equal(2, group.Count());
            var result = catalog.Resolve(group.Key, token);
            if (group.Key == 0xBD2F466B)
            {
                // Rio declares the same event twice with different course loaders.
                Assert.Equal(DhjWiiGhostCourseStatus.Ambiguous, result.Status);
                Assert.Null(result.Course);
                continue;
            }

            Assert.True(result.Status == DhjWiiGhostCourseStatus.Resolved, $"{group.Key:X8}: {result.Reason}");
            var course = Assert.IsType<DhjWiiGhostCourse>(result.Course);
            Assert.Equal(course.Texture.PakAssetChecksum, course.Scene.PakParentChecksum);
            switch (group.Key)
            {
                case 0x26AC_CBAF:
                case 0xC841_6E90:
                    // These events inherit Load_Z_RIO from one unnamed literal structure.
                    Assert.Equal(0xD45FB870u, course.LoadScriptChecksum);
                    break;
                case 0x1059_779E:
                    Assert.Equal("Hong Kong", course.DisplayName);
                    Assert.Equal("Z_HK", course.Zone);
                    Assert.Equal("HK_Sky", course.Sky);
                    Assert.Equal(0xBAAB09FBu, course.LoadScriptChecksum);
                    Assert.Equal(0xA3B8ABF8u, course.LevelChecksum);
                    Assert.Equal(0x253D63E2u, course.Scene.PakAssetChecksum);
                    Assert.Equal(0x82FC67B0u, course.Texture.PakAssetChecksum);
                    Assert.Equal(32068L, course.Scene.Size);
                    Assert.Equal(154912L, course.Texture.Size);
                    Assert.Equal("z_hk.pak.ngc", Path.GetFileName(course.PackagePath));
                    break;
            }
        }
        Assert.Equal(DhjWiiGhostCourseStatus.Missing, catalog.Resolve(0, token).Status);
    }

    [CorpusFact]
    public void OriginalHongKongHeadzoneIsExclusiveToTheLevelsSlice()
    {
        var root = Path.Combine(paths.SampleBuildsDir ?? "",
            paths.ResolveBuildName("Tony Hawk's Downhill Jam (2006-11-19, Wii - Final)"));
        var package = Path.Combine(root, "worlds", "worldZones", "Z_HK", "z_hk.pak.ngc");
        Assert.SkipUnless(File.Exists(package), "The original Hong Kong Wii headzone is unavailable.");
        using var fileSystem = ArchiveFileSystem.TryOpen(package);
        Assert.NotNull(fileSystem);
        var backend = Assert.IsType<ArchiveAssetBackend>(ArchiveAssetBackend.TryBorrowLegacy(fileSystem));
        var scene = Assert.Single(backend.Entries, static entry => entry.PakAssetChecksum == 0x253D63E2u);
        var texture = Assert.Single(backend.Entries, static entry => entry.PakAssetChecksum == 0x82FC67B0u);
        var source = new ArchiveAssetSource(backend, scene);

        var name = MeshLevelPolicy.GetWiiZoneName(source);
        Assert.Equal("Z_HK", name);
        Assert.Null(MeshLevelPolicy.GetWiiZoneName(new ArchiveAssetSource(backend, texture)));
        var facts = default(MeshLevelFacts) with { FileName = source.EntryName, IsWiiZoneScene = name is not null };
        Assert.True(MeshScanSlicing.Includes(MeshScanSlice.Levels, facts));
        Assert.False(MeshScanSlicing.Includes(MeshScanSlice.Models, facts));
        Assert.True(MeshScanSlicing.Includes(MeshScanSlice.Models, facts with { IsWiiZoneScene = false }));
    }

    [Fact]
    public void ReplayAppearanceCanStillUseAStandaloneQbWithoutCourseSources()
    {
        var catalog = DhjWiiGhostCourseCatalog.Read(Path.Combine(Path.GetTempPath(), "qb.pak.ngc"),
            TestContext.Current.CancellationToken);
        Assert.Null(catalog.Install);
        Assert.Equal(DhjWiiGhostCourseStatus.Missing,
            catalog.Resolve(0x1059779E, TestContext.Current.CancellationToken).Status);
    }
}
