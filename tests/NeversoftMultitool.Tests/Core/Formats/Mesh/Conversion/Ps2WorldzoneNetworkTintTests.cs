// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class Ps2WorldzoneNetworkTintTests(TestPaths paths)
{
    [CorpusFact]
    public void NetworkParkAppliesSelectedNightPresetToPierFloorAndKeepsCareerLampUnspawned()
    {
        const string game = "Tony Hawk's American Wasteland (2005-8-22, PS2 - Final)";
        const string zone = "worlds/worldzones/z_sm/z_sm_net.pak.ps2";
        Assert.SkipWhen(paths.SampleBuildsDir is null, "Original THAW PS2 install unavailable.");
        var install = Path.Combine(paths.SampleBuildsDir!, paths.ResolveBuildName(game));
        var wad = Path.Combine(install, "DATAP.WAD");
        Assert.SkipUnless(File.Exists(wad) && File.Exists(Path.Combine(install, "DATAP.HED")),
            "Original THAW PS2 WAD and HED unavailable.");
        var archive = ArchiveAssetBackend.TryOpen(wad);
        Assert.NotNull(archive);
        using (archive.FileSystem)
        {
            var member = Assert.Single(archive.Entries, entry => entry.FullName == zone);
            var source = new Ps2WorldzoneNativeSource(new ArchiveAssetSource(archive, member));
            var scene = source.Prepare(WorldzoneTimeOfDay.Night, 1, token: TestContext.Current.CancellationToken);

            // Z_SM_PierRampFloor01, outdoor lightgroup. All four coplanar passes use VU slot 60.
            var main = scene.Draws.Where(draw => draw.Id.MdlName == "0031D570").ToArray();
            var ground = main.Where(draw => draw.Id.LeafIndex is 2797 or 2537 or 1683 or 1716).ToArray();
            Assert.Equal(new[] { 2797, 2537, 1683, 1716 }, ground.Select(draw => draw.Id.LeafIndex));
            Assert.All(ground, draw => Assert.Equal(0x8046413Cu, draw.SectorColour));
            Assert.Equal(0x161005u, Assert.IsType<Ps2WorldzoneFog>(scene.Fog).Rgb);

            // Z_SM_PierThreeLampPost00Pre is enabled by the offline initial story state.
            Assert.DoesNotContain(main, draw => draw.Id.LeafIndex == 38);
        }
    }
}
