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
        var token = TestContext.Current.CancellationToken;
        var source = new FileSystemAssetSource(zone);
        var visibility = changeState ? new Dictionary<string, bool> { [Intact] = false, [Broken] = true } : null;
        var scene = new MeshModelParser().Parse(new MeshImportRequest
        {
            FileName = "z_sm.pak.ps2",
            OutputStem = "z_sm",
            Source = source,
            SourceKind = ModelSourceKind.Ps2Worldzone,
            WorldzoneTimeOfDay = WorldzoneTimeOfDay.Day,
            CancellationToken = token,
            VisibilityOverrides = visibility
        });

        var intact = Assert.Single(scene.VisibilityGroups, group => group.Id == Intact);
        var broken = Assert.Single(scene.VisibilityGroups, group => group.Id == Broken);
        Assert.True(intact.DefaultEnabled);
        Assert.False(broken.DefaultEnabled);
        Assert.Equal(!changeState, intact.IsEnabled);
        Assert.Equal(changeState, broken.IsEnabled);
        var meshes = scene.Meshes.Select(static mesh => mesh.Name).ToHashSet(StringComparer.Ordinal);
        // Original main-MDL child links: B15D3AD3 is CourthouseTheater_NotBroken_a,
        // 9B6A18C1 is CourthouseTheater_Broken, and 826AC12C is the startup PierSectionQP.
        foreach (var intactLeaf in (ReadOnlySpan<int>)[1586, 1587, 1588, 3032, 3033, 3034])
        {
            Assert.Equal(!changeState, meshes.Contains($"003A11E0_world_leaf_{intactLeaf:D5}"));
        }
        foreach (var brokenLeaf in (ReadOnlySpan<int>)[1984, 2426])
        {
            Assert.Equal(changeState, meshes.Contains($"003A11E0_world_leaf_{brokenLeaf:D5}"));
        }
        foreach (var pierLeaf in (ReadOnlySpan<int>)[1589, 2366, 3035])
        {
            Assert.Contains($"003A11E0_world_leaf_{pierLeaf:D5}", meshes);
        }

        var native = new Ps2WorldzoneNativeSource(source).Prepare(WorldzoneTimeOfDay.Day, 1, visibility, false, token);
        // The app's zone view draws no people yet, so it offers everything but their two switches.
        Assert.Equal(scene.VisibilityGroups.Where(static group => group.Id is not (LevelNodes.PeopleId or LevelNodes.ScriptedPeopleId)),
            native.VisibilityGroups);
        var nativeLeaves = native.Draws.Where(draw => draw.Id.MdlName == "003A11E0" && draw.Id.Space == "world")
            .Select(draw => draw.Id.LeafIndex).ToHashSet();
        Assert.Equal(!changeState, nativeLeaves.Contains(1586));
        Assert.Equal(changeState, nativeLeaves.Contains(1984));
        Assert.Contains(1589, nativeLeaves);
    }
}
