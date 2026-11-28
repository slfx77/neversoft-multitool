// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class Ps2WorldzoneStoryGeometryTests(TestPaths paths)
{
    private const string Game = "Tony Hawk's American Wasteland (2005-8-22, PS2 - Final)";
    private const string Intact = "thaw.variant.nodeflag_z_sm_courthouseroof_before";
    private const string Broken = "thaw.variant.nodeflag_z_sm_courthouseroof_after";

    [CorpusTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void InstalledWorldzoneRestoresTheIntactRoofAndHonoursAnExplicitState(bool changeState)
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "Original THAW PS2 install unavailable.");
        var data = Path.Combine(paths.SampleBuildsDir!, paths.ResolveBuildName(Game), "DATAP");
        var zone = Path.Combine(data, "worlds/worldzones/z_sm/z_sm.pak.ps2");
        Assert.SkipUnless(File.Exists(zone) && File.Exists(Path.Combine(data, "pak/qb.pab.ps2")) &&
            File.Exists(Path.Combine(data, "pak/qb.pak.ps2")), "Original WorldZone and game scripts required.");
        var scene = new MeshModelParser().Parse(new MeshImportRequest
        {
            FileName = "z_sm.pak.ps2",
            OutputStem = "z_sm",
            Source = new FileSystemAssetSource(zone),
            SourceKind = ModelSourceKind.Ps2Worldzone,
            WorldzoneTimeOfDay = WorldzoneTimeOfDay.Day,
            CancellationToken = TestContext.Current.CancellationToken,
            VisibilityOverrides = changeState ? new Dictionary<string, bool> { [Intact] = false, [Broken] = true } : null
        });

        var intact = Assert.Single(scene.VisibilityGroups, group => group.Id == Intact);
        var broken = Assert.Single(scene.VisibilityGroups, group => group.Id == Broken);
        Assert.True(intact.DefaultEnabled);
        Assert.False(broken.DefaultEnabled);
        Assert.Equal(!changeState, intact.IsEnabled);
        Assert.Equal(changeState, broken.IsEnabled);
        Assert.Equal(!changeState, scene.Meshes.Exists(mesh => mesh.Name == "003A11E0_world_leaf_01589"));
        Assert.Equal(!changeState, scene.Meshes.Exists(mesh => mesh.Name == "003A11E0_world_leaf_03035"));
    }
}
