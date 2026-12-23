// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;
using NeversoftMultitool.Core.QbKey;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>The parts of a level that are not there when it starts, because only a script creates them.</summary>
public sealed class WorldzoneScriptedPartsTests(TestPaths paths)
{
    private const string Ps2 = "Tony Hawk's American Wasteland (2005-8-22, PS2 - Final)/DATAP";
    private const string Pc = "Tony Hawk's American Wasteland (2006-3-1, PC - Final)/Installed/program files/Aspyr Media, Inc/THAW/Game/data";

    [Theory]
    [InlineData(Ps2)]
    [InlineData(Pc)]
    public void Gates_FollowTheScriptThatStartsTheLevel(string game)
    {
        var source = Find(game, "z_sm");
        var package = source.ReadBytes();
        var gates = Ps2WorldzoneQbObjectResolver.ResolveLevelGeometryGates(package,
            PakArchive.GetTypedEntries(package, sourceName: source.EntryName), TestContext.Current.CancellationToken);

        // Z_SM_InitializeLevel creates these while the story has not reached the Ferris wheel and the sea monster.
        foreach (var part in (string[])["Dummy", "Car01", "Car02", "Car03", "Car04"])
        {
            Assert.Equal(QbKey.HashLower("NODEFLAG_Z_SM_FERRISAFRAME_BEFORE"), gates[QbKey.HashLower("Z_SM_PacificParkRollerCoaster" + part)].CreatedFromVariable);
        }

        Assert.Equal(QbKey.HashLower("NODEFLAG_Z_SM_MONSTERHEAD_BEFORE"), gates[QbKey.HashLower("Z_SM_BeachPassageSharkFin")].CreatedFromVariable);
        Assert.True(gates[QbKey.HashLower("Z_SM_SM_HJ_SeaGull01")].CreatedAtStart);
        Assert.True(gates[QbKey.HashLower("Z_SM_TRGP_GraffitiGoalPre01")].IsScripted);
    }

    [Theory]
    [InlineData(Ps2, false)]
    [InlineData(Ps2, true)]
    [InlineData(Pc, false)]
    [InlineData(Pc, true)]
    public void Parse_LeavesOutWhatAScriptCreatesLater(string game, bool isShown)
    {
        var source = Find(game, "z_sz");
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source,
            FileName = source.EntryName,
            OutputStem = "zone",
            SourceKind = game == Ps2 ? ModelSourceKind.Ps2Worldzone : ModelSourceKind.XbxScene,
            VisibilityOverrides = isShown ? new Dictionary<string, bool> { [Ps2WorldzoneVisibility.ScriptedPartsId] = true } : null,
            CancellationToken = TestContext.Current.CancellationToken
        });

        var group = Assert.Single(document.VisibilityGroups, static group => group.Id == Ps2WorldzoneVisibility.ScriptedPartsId);
        Assert.Equal((false, isShown), (group.DefaultEnabled, group.IsEnabled));
        // The white boxes of a race's checkpoints, which stood in the level like buildings.
        var box = game == Ps2 ? "_world_leaf_00000" : "18CC50B3";
        var boxes = document.Meshes.Count(mesh => mesh.Name.EndsWith(box, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(isShown ? 1 : 0, boxes);
    }

    private FileSystemAssetSource Find(string game, string zone)
    {
        var build = game[..game.IndexOf('/')];
        Assert.SkipWhen(paths.SampleBuildsDir is null, "The game is not here.");
        var folder = Path.Combine(paths.SampleBuildsDir!, paths.ResolveBuildName(build), game[(build.Length + 1)..], "worlds/worldzones", zone);
        var file = Path.Combine(folder, zone + (game == Ps2 ? ".pak.ps2" : ".pak.wpc"));
        Assert.SkipUnless(File.Exists(file), "The game is not here.");
        return new FileSystemAssetSource(file);
    }
}
