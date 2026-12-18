// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Scene;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Ps2Scene.Geom;

public sealed class Ps2WorldzonePlacedModelsTests(TestPaths paths)
{
    private const string Build = "Tony Hawk's American Wasteland (2005-8-22, PS2 - Final)";
    private static readonly string[] Wheels = ["Car_Wheel01", "Car_Wheel02", "Car_Wheel03", "Car_Wheel04"];

    [Fact]
    public void Assemble_RefusesAModelWithAPartThatHasNoPlace()
    {
        var part = new Ps2GeomLeaf { Checksum = 1, Vertices = [At(1, 2, 3)] };
        var scene = new Ps2GeomScene { Leaves = [part, new Ps2GeomLeaf { Checksum = 2, Vertices = [At(0, 0, 0)] }] };
        var places = new Dictionary<uint, Matrix4x4> { [1] = Matrix4x4.CreateTranslation(10, 0, 0) };

        Assert.Null(Ps2WorldzonePlacedModels.Assemble(scene, places));

        places[2] = Matrix4x4.Identity;
        var whole = Assert.IsType<Ps2GeomScene>(Ps2WorldzonePlacedModels.Assemble(scene, places));
        Assert.Equal(new Vector3(11, 2, 3), whole.Leaves[0].Vertices[0].Position);
        Assert.Equal(Vector3.Zero, whole.Leaves[1].Vertices[0].Position);
    }

    [CorpusFact]
    public void Assemble_PutsEveryCarOverItsShadowAndOnItsWheels()
    {
        var cars = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var zone in (string[])["z_at", "z_bh", "z_dn", "z_dt", "z_ho", "z_sr", "z_testlevel"])
        {
            if (Open(zone) is not var (bytes, entries))
            {
                continue;
            }

            foreach (var model in Ps2WorldzonePlacedModels.Read(bytes, entries, TestContext.Current.CancellationToken).Models)
            {
                if (model is not { Parts: not null, Geometry: { } entry })
                {
                    continue;
                }

                var car = Ps2WorldzonePlacedModels.Assemble(
                    Ps2GeomFile.ParsePakMdl(bytes.AsSpan((int)entry.Offset, (int)entry.Size).ToArray()), model.Parts);
                Assert.NotNull(car);
                cars.Add(Path.GetFileName(model.Model.Replace('\\', '/')));

                var body = Extent(car, "car");
                var shadow = Extent(car, "Car_Shadow");
                Assert.InRange(shadow.High.Y, 0, 5);
                Assert.True(body.Low.Y > 0 && body.High.Y > 40, $"{model.Model} stands at {body.Low.Y} to {body.High.Y}");
                Assert.True(MathF.Abs(body.Low.X - shadow.Low.X) < 8 && MathF.Abs(body.High.X - shadow.High.X) < 8,
                    $"{model.Model}: across {body.Low.X} to {body.High.X}, shadow {shadow.Low.X} to {shadow.High.X}");
                Assert.True(MathF.Abs(body.Low.Z - shadow.Low.Z) < 25 && MathF.Abs(body.High.Z - shadow.High.Z) < 25,
                    $"{model.Model}: along {body.Low.Z} to {body.High.Z}, shadow {shadow.Low.Z} to {shadow.High.Z}");
                foreach (var name in Wheels)
                {
                    var wheel = Extent(car, name);
                    Assert.InRange(wheel.Low.Y, -3, 3);
                    Assert.True(wheel.Low.Z > body.Low.Z && wheel.High.Z < body.High.Z, $"{model.Model}: {name} outside the body");
                }
            }
        }

        Assert.SkipWhen(cars.Count == 0, "American Wasteland for PS2 is not available");
        Assert.Equal(["veh_commander", "veh_cop", "veh_corolla_3door", "veh_explorer", "veh_liberty", "veh_lowrider",
            "veh_pickup", "veh_solara", "veh_test", "veh_van", "veh_wrangler"], cars);
    }

    [CorpusFact]
    public void PopulatePs2Worldzone_PlacesTheCarsOfBeverlyHills()
    {
        // Three police cars are there from the start, two belong to a state of the story and one jeep to a script.
        Assert.Equal((3, 0), CountCars([]));
        Assert.Equal((5, 0), CountCars(new() { [Ps2WorldzoneVisibility.StoryStateIdPrefix + "nodeflag_z_bh_hotelpre"] = true }));
        Assert.Equal((3, 1), CountCars(new() { [Ps2WorldzoneVisibility.ScriptedModelsId] = true }));
    }

    [CorpusFact]
    public void Parse_OffersTheLettersAndFlagsThatEveryLevelShares()
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "American Wasteland for PS2 is not available");
        var zone = Path.Combine(paths.SampleBuildsDir!, paths.ResolveBuildName(Build), "DATAP/worlds/worldzones/z_bh/z_bh.pak.ps2");
        Assert.SkipUnless(File.Exists(zone), "American Wasteland for PS2 is not available");
        var token = TestContext.Current.CancellationToken;
        var source = new FileSystemAssetSource(zone);
        string[] switches = ["skate", "combo", "secret_tape", "flags"];
        var choices = switches.ToDictionary(static name => Ps2WorldzoneVisibility.ItemsIdPrefix + name, static name => name == "skate");

        var scene = new MeshModelParser().Parse(new MeshImportRequest
        {
            FileName = "z_bh.pak.ps2",
            OutputStem = "z_bh",
            Source = source,
            SourceKind = ModelSourceKind.Ps2Worldzone,
            VisibilityOverrides = choices,
            CancellationToken = token
        });

        Assert.All(choices.Keys, id => Assert.False(Assert.Single(scene.VisibilityGroups, group => group.Id == id).DefaultEnabled));
        var letters = scene.Meshes.Where(static mesh => mesh.Name.StartsWith("letter_", StringComparison.Ordinal)).ToList();
        Assert.Equal(["letter_a", "letter_e", "letter_k", "letter_s", "letter_t"],
            letters.Select(static mesh => mesh.Name[..8]).Distinct().Order());
        Assert.All(letters.SelectMany(static mesh => mesh.Primitives),
            primitive => Assert.NotNull(scene.Materials[primitive.MaterialIndex].TextureIndex));
        Assert.DoesNotContain(scene.Meshes, static mesh => mesh.Name.StartsWith("flag_", StringComparison.Ordinal));

        var native = new Ps2WorldzoneNativeSource(source).Prepare(WorldzoneTimeOfDay.Day, 1, choices, false, token);
        // The app's zone view draws no people yet, so it offers everything but their two switches.
        Assert.Equal(scene.VisibilityGroups.Where(static group => group.Id is not (LevelNodes.PeopleId or LevelNodes.ScriptedPeopleId)),
            native.VisibilityGroups);
        var draws = native.Draws.Where(static draw => draw.Id.MdlName.StartsWith("letter_", StringComparison.Ordinal)).ToList();
        Assert.Equal(letters.Count, draws.Count);
        Assert.All(draws, static draw => Assert.NotNull(draw.Texture));
    }

    private (int Police, int Jeeps) CountCars(Dictionary<string, bool> choices)
    {
        var zone = Open("z_bh");
        Assert.SkipWhen(zone is null, "American Wasteland for PS2 is not available");
        var document = new ModelDocument { Name = "z_bh" };
        Ps2WorldzoneGeometryWriter.PopulatePs2Worldzone(document, zone.Value.Bytes, "z_bh.pak.ps2", null, null, null, null, null,
            WorldzoneTimeOfDay.All, 1f, visibilityOverrides: choices);
        return (Places("0000C070"), Places("0001DC70"));

        int Places(string model) => document.Nodes.Where(node => node.Name.StartsWith(model, StringComparison.Ordinal))
            .GroupBy(static node => node.Name.Split("_p")[0]).Select(static leaf => leaf.Count()).DefaultIfEmpty().Max();
    }

    private (byte[] Bytes, IReadOnlyList<(uint TypeHash, ArchiveEntry Entry)> Entries)? Open(string zone)
    {
        if (paths.FindSampleFile(Build, zone + ".pak.ps2") is not { } path)
        {
            return null;
        }

        var bytes = File.ReadAllBytes(path);
        return (bytes, PakArchive.GetTypedEntries(bytes));
    }

    private static (Vector3 Low, Vector3 High) Extent(Ps2GeomScene car, string part)
    {
        var corners = car.Leaves.Where(leaf => leaf.Checksum == QbChecksum.HashLower(part))
            .SelectMany(static leaf => leaf.Vertices).Select(static corner => corner.Position).ToList();
        return (corners.Aggregate(Vector3.Min), corners.Aggregate(Vector3.Max));
    }

    private static Ps2Vertex At(float x, float y, float z) =>
        new(new Vector3(x, y, z), Vector3.Zero, 128, 128, 128, 128, 0, 0, false, true, false, false);
}
