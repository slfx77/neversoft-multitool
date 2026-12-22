// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>The skies over the zones of American Wasteland, Project 8 and Proving Ground.</summary>
public sealed class WorldzoneSkyTests(TestPaths paths)
{
    private const string Wasteland = "Tony Hawk's American Wasteland (2005-8-22, PS2 - Final)/DATAP";
    private const string WastelandPc = "Tony Hawk's American Wasteland (2006-3-1, PC - Final)/Installed/program files/Aspyr Media, Inc/THAW/Game/data";

    [Theory]
    [InlineData(Wasteland, "z_ho", WorldzoneTimeOfDay.All, "default_sky 118 128 155")]
    [InlineData(Wasteland, "z_ho", WorldzoneTimeOfDay.Night, "default_sky 38 30 28")]
    [InlineData(Wasteland, "z_sm", WorldzoneTimeOfDay.Night, "default_sky 35 20 28")]
    [InlineData(Wasteland, "z_lv", WorldzoneTimeOfDay.Day, "default_sky 95 120 134")]
    [InlineData(Wasteland, "z_sv", WorldzoneTimeOfDay.All, "default_sky 32 32 32")]
    [InlineData(WastelandPc, "z_ho", WorldzoneTimeOfDay.All, "default_sky 118 128 155")]
    [InlineData(WastelandPc, "z_lv", WorldzoneTimeOfDay.Night, "default_sky 45 40 74")]
    public void TryRead_ReadsTheSkyOfALevelAndItsColour(string game, string zone, WorldzoneTimeOfDay time, string sky) =>
        Assert.Equal(sky, Describe(Read(Find(game, zone), time)));

    [CorpusTheory]
    [InlineData("Tony Hawk's Project 8 (2006-9-22, PS2 - Final)/DATAP",
        "z_center: center_sky 131 131 131; z_cf: cloudy_sky 111 121 111; z_cretepark: crete_sky 131 131 131; z_funpark: center_sky 120 120 120; " +
        "z_houses: center_sky 121 121 235; z_inschool: center_sky 131 121 111; z_mainmenu: none; z_ms: default_sky 118 128 155; " +
        "z_navmesh: default_sky 118 128 155; z_riod: default_sky 88 71 33; z_shabatestlevel: default_sky 118 128 155; z_shops: sunset_sky 181 181 181; " +
        "z_sz: default_sky 131 131 131; z_testbedroom: default_sky 118 128 155; z_training: none; z_world: default_sky 118 128 155")]
    [InlineData("Tony Hawk's Proving Ground (2007-9-2, PS2 - Final)/DATAP",
        "z_bcity: a_bcity_sky 105 100 105; z_bedroom: default_sky 118 128 155; z_fdr: a_fdr_sky 95 95 90; z_harbor: a_harbor_sky 105 100 105; " +
        "z_lansdowne: a_lansdowne_sky 95 95 90; z_love: a_love_sky 72 71 75; z_mainmenu: none; z_monuments: a_monuments_sky 118 128 155; " +
        "z_museum_int: a_museum_int_sky 118 128 155; z_museums: a_museums_sky 105 100 105; z_navmesh: default_sky 118 128 155; z_page44testlevel: default_sky 118 128 155; " +
        "z_slums: a_slums_sky 95 95 90; z_testbedroom: bedroom_black_sky_clouds 145 140 145; z_training: none; z_world: default_sky 118 128 155")]
    public void TryRead_ReadsTheSkiesOfTheLaterGames(string game, string skies)
    {
        var folder = Find(game, null);
        var found = Directory.EnumerateFiles(folder, "z_*.pak.ps2", SearchOption.AllDirectories)
            .Where(static file => Path.GetFileName(file) == Path.GetFileName(Path.GetDirectoryName(file)) + ".pak.ps2")
            .Order(StringComparer.Ordinal)
            .Select(static file => $"{Path.GetFileName(file)[..^".pak.ps2".Length]}: {Describe(Read(file, WorldzoneTimeOfDay.All))}");
        Assert.Equal(skies.Split("; "), found);
    }

    [Theory]
    [InlineData(Wasteland)]
    [InlineData(WastelandPc)]
    public void Parse_PutsTheSkyAndTheShopsIntoALevel(string game)
    {
        var source = new FileSystemAssetSource(Find(game, "z_ho"));
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source,
            FileName = source.EntryName,
            OutputStem = "zone",
            SourceKind = game == Wasteland ? ModelSourceKind.Ps2Worldzone : ModelSourceKind.XbxScene,
            CancellationToken = TestContext.Current.CancellationToken
        });

        var sky = document.Meshes.SelectMany(static mesh => mesh.Primitives)
            .Where(static primitive => primitive.NativeMetadata.OfType<PsxSkyRenderMetadata>().Any()).ToList();
        Assert.Equal((4, 80), (sky.Count, sky.Sum(static primitive => primitive.TriangleCount)));
        Assert.All(sky, primitive => Assert.NotNull(document.Materials[primitive.MaterialIndex].TextureIndex));

        // The rooms where the barber and the owner of the skate shop stand are zones of their own.
        Assert.Equal(["z_ho_barbershop", "z_ho_skateshop"], document.Nodes.Where(static node => node.Name.StartsWith("z_ho_", StringComparison.Ordinal))
            .Select(static node => node.Name[..node.Name.IndexOf("__", StringComparison.Ordinal)]).Distinct().Order());
        // The chrome under the barber's chairs has no texture coordinates of its own on PC, and both versions have it.
        var chrome = document.Meshes.Where(static mesh => mesh.Name.StartsWith("z_ho_barbershop", StringComparison.Ordinal))
            .SelectMany(static mesh => mesh.Primitives)
            .Where(part => document.Materials[part.MaterialIndex].TextureIndex is { } picture && document.Textures[picture].NativeChecksum == 0x1FB82340)
            .ToList();
        Assert.NotEmpty(chrome);
        // On PS2 some of it shows the picture up to three times in half a turn.
        Assert.All(chrome.SelectMany(static part => part.Vertices), static vertex => Assert.InRange(vertex.TexCoord.X, -4f, 5f));
        Assert.Equal(document.VisibilityGroups.Count, document.VisibilityGroups.DistinctBy(static group => group.Id).Count());
        if (game == Wasteland)
        {
            // The steel of a wall in the skate shop is a layer on the wall, which hides whatever lies behind it.
            var steel = document.Meshes.Single(static mesh => mesh.Name == "z_ho_skateshop__0002DAB0_world_leaf_00034").Primitives.Single();
            Assert.Equal(System.Numerics.Vector3.Zero, steel.NativeMetadata.OfType<Ps2WorldzoneLeafRenderMetadata>().Single().GltfSeparation);

            // The grass of a hill lies exactly on its bare earth, which would show through it in streaks.
            var grass = Assert.Single(document.Meshes, static mesh => mesh.Name == "003BA5E0_world_leaf_03491");
            Assert.All(grass.Primitives, part => Assert.Equal(ModelAlphaMode.Blend, document.Materials[part.MaterialIndex].AlphaMode));
        }
    }

    [CorpusTheory]
    [InlineData("Tony Hawk's American Wasteland (2005-8-22, PS2 - Final)/DATAP")]
    [InlineData("Tony Hawk's Project 8 (2006-9-22, PS2 - Final)/DATAP")]
    [InlineData("Tony Hawk's Proving Ground (2007-9-2, PS2 - Final)/DATAP")]
    public void AppendTo_FindsTheTexturesOfEverySky(string game)
    {
        var folder = Path.GetFullPath(Path.Combine(Find(game, null), "../../skies"));
        var problems = new List<string>();
        foreach (var file in Directory.EnumerateFiles(folder, "*_sky*.pak.ps2", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            var document = new ModelDocument { Name = "sky" };
            new WorldzoneSky(new FileSystemAssetSource(file), 128, 128, 128).AppendTo(document, 1, TestContext.Current.CancellationToken);
            var parts = document.Meshes.SelectMany(static mesh => mesh.Primitives).ToList();
            var bare = parts.Count(part => document.Materials[part.MaterialIndex].TextureIndex is null);
            if (parts.Count == 0 || bare > 0)
            {
                problems.Add($"{Path.GetFileName(file)}: {bare} of {parts.Count} without a texture");
            }
        }

        Assert.Empty(problems);
    }

    [Theory]
    [InlineData("Tony Hawk's Project 8 (2006-9-22, PS2 - Final)/DATAP", "center_sky", 9, 7, 1f)]
    [InlineData("Tony Hawk's Proving Ground (2007-9-2, PS2 - Final)/DATAP", "a_bcity_sky", 3, 3, 0.0254f)]
    public void AppendTo_TellsTexturesWithOneNumberApart(string game, string name, int parts, int textures, float inch)
    {
        var file = Path.Combine(Find(game, null), "../../skies", name, name + ".pak.ps2");
        var document = new ModelDocument { Name = "sky" };

        new WorldzoneSky(new FileSystemAssetSource(file), 128, 128, 128).AppendTo(document, 1, TestContext.Current.CancellationToken);

        var materials = document.Meshes.SelectMany(static mesh => mesh.Primitives).Select(part => document.Materials[part.MaterialIndex]).ToList();
        Assert.Equal((parts, textures), (materials.Count, materials.Select(static material => material.TextureIndex).Distinct().Count()));

        // The dome of Baltimore is 176 kilometres wide; read in sixteenths of an inch it would be 256 times larger.
        var reach = document.Meshes.SelectMany(static mesh => mesh.Primitives).SelectMany(static part => part.Vertices).Max(static vertex => vertex.Position.X);
        Assert.InRange(reach, inch < 1 ? 100_000 : 10_000, 1_000_000);
    }

    [Fact]
    public void Tint_MultipliesAPictureAsTheConsoleDoes()
    {
        using var picture = new Image<Rgba32>(1, 1, new Rgba32(100, 200, 240, 77));
        using var stream = new MemoryStream();
        picture.SaveAsPng(stream);
        var sky = new WorldzoneSky(new BufferedAssetSource("sky", "sky", []), 64, 128, 155);

        using var tinted = Image.Load<Rgba32>(sky.Tint(_ => stream.ToArray())!(1)!);

        Assert.Equal(new Rgba32(50, 200, 255, 77), tinted[0, 0]);
    }

    private static WorldzoneSky? Read(string path, WorldzoneTimeOfDay time)
    {
        var bytes = File.ReadAllBytes(path);
        return WorldzoneSky.TryRead(new FileSystemAssetSource(path), bytes, PakArchive.GetTypedEntries(bytes), time,
            TestContext.Current.CancellationToken);
    }

    private static string Describe(WorldzoneSky? sky) => sky is null
        ? "none"
        : $"{Path.GetFileName(sky.Package.EntryName).Split('.')[0]} {sky.Red} {sky.Green} {sky.Blue}";

    private string Find(string game, string? zone)
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "The sample builds are unavailable.");
        var (build, rest) = (game[..game.IndexOf('/')], game[(game.IndexOf('/') + 1)..]);
        var path = Path.Combine(paths.SampleBuildsDir!, paths.ResolveBuildName(build), rest, "worlds/worldzones");
        path = zone is null ? path : Path.Combine(path, zone, zone + (game == WastelandPc ? ".pak.wpc" : ".pak.ps2"));
        Assert.SkipUnless(Path.Exists(path), $"{path} is unavailable.");
        return path;
    }
}
