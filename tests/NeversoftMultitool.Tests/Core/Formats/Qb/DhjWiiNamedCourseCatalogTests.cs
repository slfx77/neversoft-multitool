// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Qb;

namespace NeversoftMultitool.Tests.Core.Formats.Qb;

public sealed class DhjWiiNamedCourseCatalogTests(TestPaths paths)
{
    [CorpusTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void OriginalInstallAndPrimaryPakSelectAuthoredPlayableHeads(bool selectPackage)
    {
        var install = Path.Combine(paths.SampleBuildsDir ?? "",
            paths.ResolveBuildName("Tony Hawk's Downhill Jam (2006-11-19, Wii - Final)"));
        var package = Path.Combine(install, "pak", "qb.pak.ngc");
        Assert.SkipUnless(File.Exists(package), "The original Downhill Jam Wii install is unavailable.");
        var token = TestContext.Current.CancellationToken;
        var catalog = Assert.IsType<DhjWiiNamedCourseCatalog>(
            DhjWiiNamedCourseCatalog.TryOpen(selectPackage ? package : install, token));

        Assert.Equal(50, catalog.Courses.Count);
        Assert.Equal(["Z_MPSR1", "Z_MPSR2", "Z_MPSR3"], catalog.Courses.Take(3).Select(course => course.Zone));
        Assert.Equal("Z_RIO", catalog.Courses[^1].Zone);
        var ambiguous = Assert.Throws<InvalidDataException>(() => catalog.Select("Machu Picchu Slalom"));
        Assert.Contains("Z_MPSR1, Z_MPSR2, Z_MPSR3", ambiguous.Message, StringComparison.Ordinal);
        Assert.Equal("Machu Picchu Slalom", catalog.Select("z_mpsr2").DisplayName);
        Assert.Throws<InvalidDataException>(() => catalog.Select("Z_TestLevel"));
        Assert.Throws<InvalidDataException>(() => catalog.Select("Z_Mainmenu"));
        Assert.Throws<InvalidDataException>(() => catalog.Select("Z_HK01"));

        var hongKong = catalog.Select("Hong Kong");
        Assert.Same(hongKong, catalog.Select("Z_HK"));
        Assert.Equal(0x253D63E2u, hongKong.Scene.PakAssetChecksum);
        var sections = catalog.Graph.Reachable(hongKong, token);
        Assert.Equal(13, sections.Count);
        Assert.Equal(["Z_HK", "Z_HK01", "Z_HK02"], sections.Take(3).Select(section => section.Zone));
        var sky = DhjWiiZoneSection.OpenSky(catalog.Install, hongKong.Sky, token);
        Assert.Equal("hk_sky.pak.ngc", Path.GetFileName(sky.PackagePath));
        Assert.Equal(0x003112D1u, sky.Scene.PakAssetChecksum);
        Assert.Equal(0xA7F01683u, sky.Texture.PakAssetChecksum);
        Assert.Equal(sky.Texture.PakAssetChecksum, sky.Scene.PakParentChecksum);
    }

    [CorpusFact]
    public void ProvingGroundWiiDoesNotEnterDownhillJamSelection()
    {
        var install = Path.Combine(paths.SampleBuildsDir ?? "",
            paths.ResolveBuildName("Tony Hawk's Proving Ground (2007-10-16, Wii - Final)"));
        Assert.SkipUnless(File.Exists(Path.Combine(install, "opening.bnr")), "The original Proving Ground Wii install is unavailable.");
        var token = TestContext.Current.CancellationToken;
        Assert.Null(DhjWiiNamedCourseCatalog.TryOpen(install, token));
        Assert.Null(DhjWiiNamedCourseCatalog.TryOpen(Path.Combine(install, "pak", "qb.pak.ngc"), token));
    }
}
