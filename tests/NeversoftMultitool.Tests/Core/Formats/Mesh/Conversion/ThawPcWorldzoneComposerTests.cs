// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Detection;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>The zones of American Wasteland's Windows version, whose nodes put cars and props into the level.</summary>
public sealed class ThawPcWorldzoneComposerTests(TestPaths paths)
{
    private const string Build = "Tony Hawk's American Wasteland (2006-3-1, PC - Final)";
    private const string Zones = "Installed/program files/Aspyr Media, Inc/THAW/Game/data/worlds/worldzones";

    [Fact]
    public void Compose_PutsHollywoodsCarsAndPropsInTheirPlaces()
    {
        var document = Parse("Z_HO/z_ho.pak.wpc");

        Assert.Equal((12, 6, 6), (Count(document, "veh_liberty"), Count(document, "veh_explorer"), Count(document, "veh_commander")));
        Assert.Equal((39, 13, 7, 8), (Count(document, "chair_iron_01"), Count(document, "table_iron_01"),
            Count(document, "plant_big_01"), Count(document, "barricade_01")));

        // A chair is stored once and stands in 39 places.
        Assert.Single(document.Nodes.Where(static node => node.Name.StartsWith("chair_iron_01__", StringComparison.Ordinal))
            .Select(static node => node.MeshIndex).Distinct());

        // The wheels stand under the body: a wheel is 32 across and the body begins 11 above the road.
        var parts = document.Nodes.Where(static node => node.Name.StartsWith("veh_commander__", StringComparison.Ordinal))
            .Select(node => Heights(document, node)).OrderBy(static part => part.High).ToArray();
        Assert.InRange(parts[^1].High - parts[1].High, 45, 55);
        Assert.All(parts[1..^1], wheel => Assert.InRange(wheel.Low - parts[0].Low, -3, 1));
    }

    [Fact]
    public void Compose_TurnsACarAlongTheRoadThatItsNodeLinksTo()
    {
        var document = Parse("Z_HO/z_ho.pak.wpc");

        // The node has the angles 0 and links to one 1,667 to the west: the front, +Z of the car, is west too.
        var body = document.Nodes.First(node => node.Name.StartsWith("veh_commander__", StringComparison.Ordinal) &&
            Heights(document, node).High > 60);
        var points = document.Meshes[body.MeshIndex!.Value].Primitives.SelectMany(static primitive => primitive.Vertices)
            .Select(vertex => Vector3.Transform(vertex.Position, body.Transform)).ToArray();
        Assert.InRange(points.Max(static point => point.X) - points.Min(static point => point.X), 180, 195);
        Assert.InRange(points.Max(static point => point.Z) - points.Min(static point => point.Z), 80, 95);
    }

    [Fact]
    public void Compose_DrawsTheOpaquePartsOfACarSolid()
    {
        var document = Parse("Z_HO/z_ho.pak.wpc");

        var modes = document.Nodes.Where(static node => node.Name.StartsWith("veh_commander__", StringComparison.Ordinal))
            .SelectMany(node => document.Meshes[node.MeshIndex!.Value].Primitives)
            .ToLookup(primitive => document.Materials[primitive.MaterialIndex].AlphaMode, static primitive => primitive.TriangleCount);
        Assert.True(modes[ModelAlphaMode.Opaque].Sum() > modes[ModelAlphaMode.Blend].Sum());
        Assert.NotEmpty(modes[ModelAlphaMode.Blend]);

        // The tyres are cut out of their picture: nothing of a wheel is mixed.
        Assert.All(document.Nodes.Where(static node => node.Name.StartsWith("veh_commander__", StringComparison.Ordinal))
                .OrderBy(node => Heights(document, node).High).Skip(1).Take(4),
            wheel => Assert.DoesNotContain(document.Meshes[wheel.MeshIndex!.Value].Primitives,
                primitive => document.Materials[primitive.MaterialIndex].AlphaMode == ModelAlphaMode.Blend));
    }

    [Theory]
    [InlineData("Z_HO/z_ho.pak.wpc", true)]
    [InlineData("z_ho_skateshop/z_ho_skateshop.pak.wpc", true)]
    [InlineData("Z_HO/z_hoped.pak.wpc", false)]
    public void Detect_TakesAPackageWithALevel(string zone, bool isZone)
    {
        var route = MeshTypeDetector.Detect(Find(zone));

        Assert.Equal(isZone ? MeshFileKind.PcWorldzone : MeshFileKind.None, route.Kind);
        // Archives still open it as an archive.
        Assert.False(MeshTypeDetector.IsMeshCandidate(Path.GetFileName(zone)));
    }

    [Fact]
    public void Compose_PutsTheGamesSkyBehindTheLevel()
    {
        var document = Parse("z_ho_skateshop/z_ho_skateshop.pak.wpc");

        Assert.Contains(document.Nodes, static node => node.Name.StartsWith("sky__", StringComparison.Ordinal));
        Assert.All(document.Meshes.Where(static mesh => mesh.Name.StartsWith("sky__", StringComparison.Ordinal))
            .SelectMany(static mesh => mesh.Primitives), static primitive =>
            Assert.Single(primitive.NativeMetadata.OfType<PsxSkyRenderMetadata>()));
    }

    [Fact]
    public void Split_LeavesMixedWhatShowsAClearTexelOrAFadedCorner()
    {
        using var image = new Image<Rgba32>(4, 1, new Rgba32(9, 9, 9, 255));
        image[2, 0] = image[3, 0] = new Rgba32(9, 9, 9, 100);
        using var png = new MemoryStream();
        image.SaveAsPng(png);
        var document = new ModelDocument { Name = "car", SourceKind = ModelSourceKind.XbxScene };
        document.Textures.Add(new ModelTexture { Name = "paint", PngBytes = png.ToArray() });
        document.Materials.Add(new RenderMaterial { Name = "paint", TextureIndex = 0, AlphaMode = ModelAlphaMode.Blend });
        var mesh = new ModelMesh { Name = "car" };
        mesh.Primitives.Add(new ModelPrimitive
        {
            Name = "faces",
            MaterialIndex = 0,
            Vertices = [At(0.1f, 1), At(0.4f, 1), At(0.1f, 1, 0.9f), At(0.95f, 1), At(0.1f, 0.5f), At(0.95f, 1, 0.9f)],
            Indices = [0, 1, 2, 0, 3, 5, 4, 1, 2]
        });
        document.Meshes.Add(mesh);

        SolidModelFaces.Split(document, 0);

        Assert.Equal([1, 2], mesh.Primitives.Select(static primitive => primitive.TriangleCount));
        Assert.Equal([ModelAlphaMode.Opaque, ModelAlphaMode.Blend],
            mesh.Primitives.Select(primitive => document.Materials[primitive.MaterialIndex].AlphaMode));

        static ModelVertex At(float u, float alpha, float v = 0.1f) =>
            new(new Vector3(u, v, 0), Vector3.UnitZ, new Vector4(1, 1, 1, alpha), new Vector2(u, v));
    }

    private static int Count(ModelDocument document, string model) =>
        document.Nodes.Count(node => node.Name.StartsWith(model + "__", StringComparison.Ordinal));

    private static (float Low, float High) Heights(ModelDocument document, ModelNode node)
    {
        var heights = document.Meshes[node.MeshIndex!.Value].Primitives.SelectMany(static primitive => primitive.Vertices)
            .Select(vertex => Vector3.Transform(vertex.Position, node.Transform).Y).ToArray();
        return (heights.Min(), heights.Max());
    }

    private ModelDocument Parse(string zone)
    {
        var source = new FileSystemAssetSource(Find(zone));
        return new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source,
            FileName = source.EntryName,
            OutputStem = "zone",
            SourceKind = ModelSourceKind.XbxScene,
            CancellationToken = TestContext.Current.CancellationToken
        });
    }

    private string Find(string zone)
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "The sample builds are unavailable.");
        var path = Path.Combine(paths.SampleBuildsDir!, paths.ResolveBuildName(Build), Zones, zone);
        Assert.SkipUnless(File.Exists(path), $"{zone} is unavailable.");
        return path;
    }
}
