// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Qb;
using NeversoftMultitool.Core.Formats.Script;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>
///     A THPS3 level places its cars, props, people and animals by its nodes, from the models in its own package, and the script
///     each one starts with puts it on the ground and turns it toward its path before it first waits.
/// </summary>
public sealed class Thps3Ps2LevelModelTests(TestPaths paths)
{
    private const string Build = "Tony Hawk's Pro Skater 3 (2001-10-25, PS2 - Final)";
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void Read_FollowsACarAndAPedestrianOfLosAngelesUntilTheyFirstWait()
    {
        var nodes = ScriptAssetParser.ParseQb(new FileSystemAssetSource(Retail("SKATE3/pre/La/Levels/La/La.qb")), Token);
        var scripts = Thps3Ps2LevelScripts.ReadBeside(new FileSystemAssetSource(Retail("SKATE3/Scripts/levels.qb")), Token);
        var set = new QbScriptSet([new Thps3ProQb(nodes, Token), .. scripts.Select(script => new Thps3ProQb(script, Token))]);

        // The car is put on the road, six feet up and down, and drives off along its path. Its own script sets no ground offset
        // ("0 feet"), but Car_Generic01 then sets 0.1 with no unit, which is feet: 1.2 inches.
        var car = Thps3Ps2NodeScript.Read(set, QbChecksum.HashLower("LATRG_Car_Stop3_02Script"));
        Assert.True(car.FacesNext);
        Assert.Equal([(72f, 72f)], car.Snaps);
        Assert.Equal(1.2f, car.GroundOffset, 0.001f);
        Assert.Null(car.Clip);

        // The pedestrian takes DefaultParams, since it is not a chick: 3.1 feet above the ground, walking off.
        var person = Thps3Ps2NodeScript.Read(set, QbChecksum.HashLower("LATRG_Ped_North_01Script"));
        Assert.True(person.FacesNext);
        Assert.Equal([(36f, 72f)], person.Snaps);
        Assert.Equal(37.2f, person.GroundOffset, 0.001f);
        Assert.Equal(QbChecksum.HashLower("IdleToWalk"), person.Clip);
    }

    [Fact]
    public void Parse_PutsLosAngelesCarsAndPeopleOnTheGroundFacingTheirPaths()
    {
        var level = Parse(new FileSystemAssetSource(Retail("SKATE3/pre/LaBSP/Levels/La/La.bsp")));

        // Its node stands 45 units above the road and has no angles; its script sets it down on the road, whose top is at -419.94
        // there, draws it 1.2 inches above that, and its path leads west.
        var car = Place(level, LevelModels.Prefix + "TRG_Car_Stop1_03");
        Near(new Vector3(-0.999958f, 0, -0.009147f), Vector3.TransformNormal(Vector3.UnitZ, car));
        Assert.Equal(-418.74f, car.Translation.Y, 0.05f);

        // Its node stands 15 inches above the pavement; drawn 3.1 feet above it, its feet touch it.
        var person = Place(level, LevelPeople.Prefix + "TRG_Ped_North_01");
        Near(new Vector3(-0.996879f, 0, 0.078926f), Vector3.TransformNormal(Vector3.UnitZ, person));
        Assert.Equal(-220.89f, person.Translation.Y, 0.05f);
        Assert.Equal(new Vector2(-597.4204f, 1670.4287f), new Vector2(person.Translation.X, person.Translation.Z));
    }

    [Fact]
    public void Parse_LeavesOutTheSecretTapeOfTheFoundryThatTakesItselfAwayOutsideACareer()
    {
        var nodes = ScriptAssetParser.ParseQb(new FileSystemAssetSource(Retail("SKATE3/pre/Foun/Levels/Foun/Foun.qb")), Token);
        var scripts = Thps3Ps2LevelScripts.ReadBeside(new FileSystemAssetSource(Retail("SKATE3/Scripts/levels.qb")), Token);
        var set = new QbScriptSet([new Thps3ProQb(nodes, Token), .. scripts.Select(script => new Thps3ProQb(script, Token))]);
        Assert.True(Thps3Ps2NodeScript.Read(set, QbChecksum.HashLower("FounTRG_Goal_Secret_TapeScript")).IsGone);

        var level = Parse(new FileSystemAssetSource(Retail("SKATE3/pre/FounBSP/Levels/Foun/Foun.bsp")));
        Assert.DoesNotContain(level.Nodes, static node => node.Name == LevelModels.Prefix + "TRG_Goal_Secret_Tape");
    }

    [Theory]
    [InlineData("SI", "SITRG_Ped05Script", true)]
    [InlineData("SI", "SITRG_Ped_Norm_Judge01Script", true)]
    [InlineData("Sub", "SubTRG_Ped_ThinManScript", true)]
    [InlineData("Shp", "shpTRG_NeversoftGirl01Script", false)]
    public void Read_TakesAnObjectAwayOnlyWhenNothingGuessedLedThere(string name, string function, bool isGone)
    {
        // The crowd, the judges and the thin man take themselves away outside a career. Whether the skater is near decides the
        // other's goodbye, which is not known before the level is played.
        var nodes = ScriptAssetParser.ParseQb(new FileSystemAssetSource(Retail($"SKATE3/pre/{name}/Levels/{name}/{name}.qb")), Token);
        var scripts = Thps3Ps2LevelScripts.ReadBeside(new FileSystemAssetSource(Retail("SKATE3/Scripts/levels.qb")), Token);
        var set = new QbScriptSet([new Thps3ProQb(nodes, Token), .. scripts.Select(script => new Thps3ProQb(script, Token))]);
        Assert.Equal(isGone, Thps3Ps2NodeScript.Read(set, QbChecksum.HashLower(function)).IsGone);
    }

    [Theory]
    [InlineData("La", 24)]
    [InlineData("Ap", 9)]
    public void Parse_LeavesOutTheMaterialsTheLoaderHides(string name, int count)
    {
        // The loader clears the draw count of a material whose pass flags carry 0x02. They are the plain grey walls that only
        // stop the skater, which otherwise stood in the sky as untextured panes.
        var document = Parse(new FileSystemAssetSource(Retail($"SKATE3/pre/{name}BSP/Levels/{name}/{name}.bsp")));
        var source = Assert.IsType<RenderWareBspNativeSource>(document.NativeSource);
        var world = source.World;
        // The sky's materials come first in the document.
        var start = Assert.IsType<RenderWareBspNativeSource>(source.Sky).World.Materials.Length;
        var hidden = Enumerable.Range(0, world.Materials.Length).Where(index =>
                world.Materials[index].NeversoftMaterial is { } pass && RwBspDrawMaterial.IsHiddenAtLoad(pass.PassHeader2))
            .Select(index => start + index).ToHashSet();

        Assert.Equal(count, hidden.Count);
        Assert.DoesNotContain(document.Meshes.Where(static mesh => mesh.Name == "level").SelectMany(static mesh => mesh.Primitives),
            primitive => hidden.Contains(primitive.MaterialIndex));
    }

    private static Matrix4x4 Place(ModelDocument document, string name) =>
        Assert.Single(document.Nodes, node => node.Name == name).Transform;

    private static ModelDocument Parse(AssetSource level) =>
        new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = level,
            FileName = level.EntryName,
            OutputStem = Path.GetFileNameWithoutExtension(level.EntryName),
            SourceKind = ModelSourceKind.RenderWareBsp,
            CancellationToken = Token
        });

    private static void Near(Vector3 expected, Vector3 actual) =>
        Assert.True(Vector3.Distance(expected, actual) < 1e-4f, $"Expected {expected}, got {actual}.");

    private string Retail(string relative)
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "The THPS3 PS2 retail disc is unavailable.");
        var path = Path.Combine(paths.SampleBuildsDir!, paths.ResolveBuildName(Build), relative);
        Assert.SkipUnless(File.Exists(path), $"The retail source {relative} is unavailable.");
        return path;
    }
}
