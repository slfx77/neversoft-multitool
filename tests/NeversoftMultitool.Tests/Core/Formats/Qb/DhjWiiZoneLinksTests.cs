// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Qb;

namespace NeversoftMultitool.Tests.Core.Formats.Qb;

public sealed class DhjWiiZoneLinksTests(TestPaths paths)
{
    [CorpusFact]
    public void HongKongCoursesFollowTheirOriginalLinksAndCanShareAPhysicalScene()
    {
        var root = Path.Combine(paths.SampleBuildsDir ?? "",
            paths.ResolveBuildName("Tony Hawk's Downhill Jam (2006-11-19, Wii - Final)"));
        var package = Path.Combine(root, "pak", "qb.pak.ngc");
        Assert.SkipUnless(File.Exists(package), "The original Downhill Jam Wii installation is unavailable.");
        var token = TestContext.Current.CancellationToken;
        var courses = DhjWiiGhostCourseCatalog.Read(package, token);
        var graph = DhjWiiZoneLinks.Read(package, token);
        var main = Assert.IsType<DhjWiiGhostCourse>(courses.Resolve(0x1059779E, token).Course);
        var alternate = Assert.IsType<DhjWiiGhostCourse>(courses.Resolve(0x1734B387, token).Course);

        var nodes = graph.Reachable(main, token);
        Assert.Equal(["Z_HK", "Z_HK01", "Z_HK02", "Z_HK03", "Z_HK04", "Z_HK05", "Z_HK06",
            "Z_HK07", "Z_HK08", "Z_HK09", "Z_HK10", "Z_HK11", "Z_HK12"], nodes.Select(node => node.Zone));
        Assert.Equal(0xCA9D50E9u, nodes[0].NodeChecksum);
        Assert.Equal([0x6A4FE505u, 0xF346B4BFu], nodes[0].Links);
        Assert.Equal([nodes[0].NodeChecksum, nodes[2].NodeChecksum], nodes[1].Links);
        Assert.Equal([nodes[0].NodeChecksum, nodes[1].NodeChecksum, nodes[3].NodeChecksum], nodes[2].Links);
        Assert.Equal([nodes[0].NodeChecksum, nodes[11].NodeChecksum], nodes[^1].Links);

        var alternateNodes = graph.Reachable(alternate, token);
        Assert.Equal(["Z_HKSR1", "Z_HK01", "Z_HK02", "Z_HK03", "Z_HK04", "Z_HK05"],
            alternateNodes.Select(node => node.Zone));
        Assert.Equal(0x7501A32Eu, alternateNodes[1].NodeChecksum);
        Assert.NotEqual(nodes[1].NodeChecksum, alternateNodes[1].NodeChecksum);
        var firstTerrain = graph.OpenSection(nodes[1], token);
        var reusedTerrain = graph.OpenSection(alternateNodes[1], token);
        Assert.Equal(firstTerrain.PackagePath, reusedTerrain.PackagePath);
        Assert.Equal(0x72CDF7DDu, firstTerrain.Scene.PakAssetChecksum);
        Assert.Equal(0xD50CF38Fu, firstTerrain.Texture.PakAssetChecksum);
        Assert.Equal(firstTerrain.Texture.PakAssetChecksum, firstTerrain.Scene.PakParentChecksum);
        Assert.Equal(707268L, firstTerrain.Scene.Size);
        Assert.Equal(firstTerrain.Scene.Offset, reusedTerrain.Scene.Offset);
        Assert.Throws<InvalidDataException>(() => graph.OpenSection(nodes[1] with { Zone = "Z_HK13" }, token));
    }
}
