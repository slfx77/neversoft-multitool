// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Tests.Core.Formats.Qb;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>The cars and items that the nodes of a level place.</summary>
public sealed class LevelModelsTests(TestPaths paths)
{
    private const string Underground = "Tony Hawk's Underground (2003-10-2, PS2 - Final)";
    private const string Car = @"veh\ny\veh_policecar_ny\veh_policecar_ny.mdl";
    private const string Letter = @"gameobjects\skate\letter_s\letter_s.mdl";

    private const string Nodes = """
        NodeArray = [
        { Name = TRG_Car01 Class = Vehicle CreatedAtStart Model = "veh\ny\veh_policecar_ny\veh_policecar_ny.mdl" Pos = (10,0,5) }
        { Name = TRG_Car02 Class = Vehicle Model = "Veh\NY\Veh_PoliceCar_NY\Veh_PoliceCar_NY.mdl" Pos = (20,0,5) }
        { Name = TRG_Goal_Letter_S Class = GameObject Model = "gameobjects\skate\letter_s\letter_s.mdl" Pos = (30,0,5) }
        { Name = TRG_PreEvent_B_CopCar Class = GameObject CreatedAtStart AbsentInNetGames Model = "veh\missing.mdl" Pos = (40,0,5) }
        { Name = TRG_LightController Class = GameObject CreatedAtStart Model = "none" Pos = (50,0,5) }
        { Name = TRG_Skater01 Class = Pedestrian CreatedAtStart Model = "veh\ny\veh_policecar_ny\veh_policecar_ny.mdl" Pos = (60,0,5) }
        ]
        """;

    [Fact]
    public void OnlyCarsAndItemsHaveModelsToPlace()
    {
        var nodes = LevelNodes.Read(QbSource.Read(Nodes), "test", false, null);

        Assert.Equal(["TRG_Car01", "TRG_Car02", "TRG_Goal_Letter_S", "TRG_PreEvent_B_CopCar"], nodes!.Models.Select(static model => model.Name));
        Assert.Equal([Car[..^4], Car[..^4], Letter[..^4], @"veh\missing"],
            nodes.Models.Select(static model => model.Path.Replace('/', '\\')), StringComparer.OrdinalIgnoreCase);
        Assert.Equal([LevelNodes.ScriptedModelsId, LevelNodes.ScriptedModelsId, LevelNodes.ItemsIdPrefix + "skate", LevelNodes.ScriptedModelsId],
            nodes.Models.Select(static model => model.Gates.Switch));
    }

    [Theory]
    [InlineData(null, "TRG_Car01")]
    [InlineData(LevelNodes.ScriptedModelsId, "TRG_Car01", "TRG_Car02")]
    [InlineData(LevelNodes.ItemsIdPrefix + "skate", "TRG_Car01", "TRG_Goal_Letter_S")]
    public void EachPlaceOfAModelSharesItsMeshes(string? shown, params string[] expected)
    {
        var level = paths.FindSampleFiles(Underground, "NJ.geom.ps2").FirstOrDefault();
        Assert.SkipWhen(level is null, "The game is not available");
        var nodes = LevelNodes.Read(QbSource.Read(Nodes), "test", false, shown is null ? null : new Dictionary<string, bool> { [shown] = true });
        var document = new ModelDocument { Name = "level", SourceKind = ModelSourceKind.Ps2Geom };

        LevelModels.Append(document, nodes!, new FileSystemAssetSource(level), TestContext.Current.CancellationToken);

        Assert.Equal(["S-K-A-T-E letters", "Models that a script creates"], document.VisibilityGroups.Select(static group => group.Label));
        var places = document.Scenes[0].RootNodeIndices.ConvertAll(index => document.Nodes[index]);
        Assert.Equal(expected.Select(static name => LevelModels.Prefix + name), places.Select(static place => place.Name));
        Assert.Equal(new Vector3(10, 0, 5), places[0].Transform.Translation);
        Assert.All(places, static place => Assert.NotEmpty(place.ChildNodeIndices));
        var meshes = places.Select(place => place.ChildNodeIndices.ConvertAll(index => document.Nodes[index].MeshIndex)).ToArray();
        Assert.Equal(document.Meshes.Count, meshes.SelectMany(static mesh => mesh).Distinct().Count());
        if (shown == LevelNodes.ScriptedModelsId)
        {
            Assert.Equal(meshes[0], meshes[1]);
        }
    }
}
