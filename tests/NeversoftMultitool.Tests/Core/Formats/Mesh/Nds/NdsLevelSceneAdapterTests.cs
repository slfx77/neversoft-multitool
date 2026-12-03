using System.Buffers.Binary;
using System.Numerics;
using System.Text.Json;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Nds;
using NeversoftMultitool.Core.Formats.Texture.Nds;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Slfx77.Multitool.Core.Models;
using ModelDocument = NeversoftMultitool.Core.Formats.Mesh.Conversion.ModelDocument;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Nds;

public sealed class NdsLevelSceneAdapterTests
{
    [Theory]
    [InlineData(1.9375f, true)]
    [InlineData(2f, false)]
    public void ShortTextureBindsOnlyWhenTheTriangleStaysInStoredRows(float lastT, bool binds)
    {
        const uint palette16 = (uint)NdsTextureFormat.Palette16 << 26;
        var group = new NdsGeometryGroup { Material = new NdsMaterialKey(palette16, 0, 0x001F00C0, 0) };
        group.Vertices.AddRange([
            new(Vector3.Zero, Vector4.One, Vector2.Zero),
            new(Vector3.UnitX, Vector4.One, Vector2.UnitX),
            new(Vector3.UnitY, Vector4.One, new Vector2(0, lastT))
        ]);
        group.Indices.AddRange([0, 1, 2]);
        var texels = new byte[] { 0x01, 0, 0, 0, 0x10, 0, 0, 0 };
        var texture = new NdsTextureEntry(1, texels.Length, palette16, NdsTextureFormat.Palette16,
            8, 8, false, [0x001F, 0x7C00]);
        var document = ModelDocument.CreateNative("park", ModelSourceKind.NdsLevel, new NdsLevelNativeSource(1));

        NdsGeometryWriter.PopulateNdsGeometry(document, EmptyGeometry(), [group], new NdsTextureSource([texture], _ => texels));

        if (!binds)
        {
            Assert.Empty(document.Textures);
            Assert.Null(Assert.Single(document.Materials).TextureIndex);
            return;
        }

        var image = Assert.Single(document.Textures);
        using var pixels = Image.Load<Rgba32>(image.PngBytes!);
        Assert.True(image.NearestFilter);
        Assert.Equal(8, pixels.Height);
        Assert.Equal(new Rgba32(0, 0, 255, 255), pixels[0, 0]);
        Assert.Equal(new Rgba32(0, 0, 255, 255), pixels[1, 1]);
        Assert.Equal(new Rgba32(0, 0, 0, 0), pixels[0, 2]);
    }

    [Fact]
    public void ModelTextureUsesTheBankColorZeroFlagAndKeepsNonzeroPaletteColors()
    {
        var geometry = EmptyGeometry();

        const uint palette16 = (uint)NdsTextureFormat.Palette16 << 26;
        var group = new NdsGeometryGroup { Material = new NdsMaterialKey(palette16, 0, 0x001F00C0, 0) };
        group.Vertices.AddRange([
            new(Vector3.Zero, Vector4.One, Vector2.Zero),
            new(Vector3.UnitX, Vector4.One, Vector2.UnitX),
            new(Vector3.UnitY, Vector4.One, Vector2.UnitY)
        ]);
        group.Indices.AddRange([0, 1, 2]);
        var texels = new byte[32];
        texels[0] = 0x10;
        var entry = new NdsTextureEntry(1, texels.Length, palette16 | 1u << 29,
            NdsTextureFormat.Palette16, 8, 8, true, [0x7C1F, 0x7C1F]);
        var textures = new NdsTextureSource([entry], id => id == entry.PixelId ? texels : null);
        var native = new NdsLevelNativeSource(1);
        var document = ModelDocument.CreateNative("park", ModelSourceKind.NdsLevel, native);
        document.NativeMetadata.Add(new NdsLevelCompositionMetadata(native.SetId));

        NdsGeometryWriter.PopulateNdsGeometry(document, geometry, [group], textures);
        var token = TestContext.Current.CancellationToken;
        Assert.True(NdsLevelSceneAdapter.TryAdapt(document, "cart", out var scene, out var reason, token), reason);
        Assert.Equal(SceneAlphaMode.Mask, Assert.Single(scene.Materials).AlphaMode);
        using var pixels = Image.Load<Rgba32>(Assert.Single(scene.Images).CopyContent());
        Assert.Equal(new Rgba32(255, 0, 255, 0), pixels[0, 0]);
        Assert.Equal(new Rgba32(255, 0, 255, 255), pixels[1, 0]);
    }

    [Fact]
    public void KeepsReturningMaterialOrderAndBothTrianglesOfAQuadAfterGeometryFiltering()
    {
        const uint repeatMaterial = 0x1E0900C0;
        const uint quadMaterial = 0x001F08C0;
        var gx = new NdsGxInterpreter(null, retainPolygonOrder: true);

        gx.Execute(NdsGxCommand.PolygonAttr, [repeatMaterial]);
        AddPolygon(0, 0, 0, 0);
        AddPolygon(0, 0, 64, 64u << 10);
        gx.Execute(NdsGxCommand.PolygonAttr, [quadMaterial]);
        AddPolygon(1, 0, 64, 64 | 64u << 10, 64u << 10);
        gx.Execute(NdsGxCommand.PolygonAttr, [repeatMaterial]);
        AddPolygon(0, 0, 64, 64u << 10);

        var level = new NdsLevelNativeSource(17);
        var document = ModelDocument.CreateNative("park", ModelSourceKind.NdsLevel, level);
        document.NativeMetadata.Add(new NdsLevelCompositionMetadata(level.SetId));
        NdsGeometryWriter.PopulateNdsGeometry(document, EmptyGeometry(), gx.Groups);
        NdsGeometryWriter.PopulateNdsGeometry(document, EmptyGeometry(), gx.Groups, namePrefix: "second_");
        var token = TestContext.Current.CancellationToken;
        Assert.True(NdsLevelSceneAdapter.TryAdapt(document, "cart", out var scene, out var reason, token), reason);
        Assert.Equal(4, scene.Meshes.Count);
        Assert.Equal(new uint[] { 1, 1, 1, 3, 3, 3 }, ReadOrdinals(scene.Meshes[0]));
        Assert.Equal(new uint[] { 2, 2, 2, 2, 2, 2 }, ReadOrdinals(scene.Meshes[1]));
        Assert.Equal(ReadOrdinals(scene.Meshes[0]), ReadOrdinals(scene.Meshes[2]));
        Assert.Equal(SceneAlphaMode.Blend, scene.Materials[0].AlphaMode);
        for (var index = 0; index < scene.Materials.Count; index++)
        {
            using var extras = JsonDocument.Parse(scene.Materials[index].ExtrasJson!);
            Assert.Equal(index / 2, extras.RootElement.GetProperty(NdsPolygonMetadata.DisplayListProperty).GetInt32());
            Assert.Equal(index % 2 == 0 ? repeatMaterial : quadMaterial,
                extras.RootElement.GetProperty(NdsPolygonMetadata.PolygonAttrProperty).GetUInt32());
        }

        void AddPolygon(uint topology, params uint[] vertices)
        {
            gx.Execute(NdsGxCommand.BeginVertices, [topology]);
            foreach (var vertex in vertices)
            {
                gx.Execute(NdsGxCommand.Vertex10, [vertex]);
            }
            gx.Execute(NdsGxCommand.EndVertices, []);
        }

        static uint[] ReadOrdinals(SceneMesh mesh)
        {
            var stream = Assert.Single(Assert.Single(mesh.Primitives).Attributes);
            Assert.Equal(NdsPolygonMetadata.OrdinalSemantic, stream.Semantic);
            return Enumerable.Range(0, stream.Count)
                .Select(index => BinaryPrimitives.ReadUInt32LittleEndian(stream.GetTupleBytes(index))).ToArray();
        }
    }

    [Fact]
    public void KeepsTerrainSkySamplerAndOppositeCullingInTheOwnedScene()
    {
        var document = Level();
        var token = TestContext.Current.CancellationToken;
        Assert.True(NdsLevelSceneAdapter.TryAdapt(document, "cart", out var scene, out var reason, token), reason);
        Assert.Equal("NDS", scene.SourceFormat);
        Assert.Null(scene.Nodes[0].Presentation);
        Assert.True(scene.Nodes[1].Presentation?.IsSky);
        Assert.Equal(SceneAlphaMode.Mask, scene.Materials[0].AlphaMode);
        Assert.True(scene.Materials[0].Unlit);
        var sampler = Assert.Single(scene.Samplers);
        Assert.Equal(SceneTextureWrap.MirroredRepeat, sampler.WrapU);
        Assert.Equal(SceneTextureWrap.ClampToEdge, sampler.WrapV);
        Assert.Equal(SceneTextureFilter.Nearest, sampler.MinFilter);
        Assert.Equal(new[] { 0, 2, 1 }, scene.Meshes[0].Primitives[0].Indices);
        Assert.Equal(new[] { 0, 1, 2 }, document.Meshes[0].Primitives[0].Indices);
        Assert.Contains(1, scene.Scenes[0].RootNodeIndices);
    }

    [Fact]
    public void MissingOriginalTextureOrSpecialGxStateStaysOnTheCompatibilityRoute()
    {
        var document = Level();
        var token = TestContext.Current.CancellationToken;
        document.Materials[0].TextureIndex = null;
        Assert.False(NdsLevelSceneAdapter.TryAdapt(document, "cart", out _, out var reason, token));
        Assert.Contains("texture", reason, StringComparison.OrdinalIgnoreCase);
        document.Materials[0].TextureIndex = 0;
        var source = Assert.IsType<NdsLevelNativeSource>(document.NativeSource);
        var original = source.Surfaces[0];
        source.Surfaces[0] = original with { UsesUnresolvedVertexState = true };
        Assert.False(NdsLevelSceneAdapter.TryAdapt(document, "cart", out _, out reason, token));
        Assert.Contains("GX", reason, StringComparison.Ordinal);
        source.Surfaces[0] = original with { Material = original.Material with { PolygonAttr = 0xC0 } };
        Assert.False(NdsLevelSceneAdapter.TryAdapt(document, "cart", out _, out reason, token));
        Assert.Contains("polygon", reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AlcatrazTextureMatrixKeepsOnlyItsSTProjectionAndLatchesAtTexCoord()
    {
        var gx = new NdsGxInterpreter();
        gx.Execute(NdsGxCommand.TexImageParam, [0x4db30000]);
        gx.Execute(NdsGxCommand.MatrixMode, [3]);
        // Matched in Alcatraz piece f153989e: scales Z and W by sixteen without changing S or T.
        gx.Execute(NdsGxCommand.MatrixLoad4x4, [4096, 0, 0, 0, 0, 4096, 0, 0, 0, 0, 65536, 0, 0, 0, 0, 65536]);
        gx.Execute(NdsGxCommand.TexCoord, [0x3aa433d7]);
        gx.Execute(NdsGxCommand.BeginVertices, [0]);
        gx.Execute(NdsGxCommand.Vertex10, [0]);
        // This transform mixes S into T and adds offsets in 1/16-texel units. Matrix changes
        // cannot replace the previous pair until another TEXCOORD is written.
        gx.Execute(NdsGxCommand.MatrixLoad4x4, [4096, 2048, 0, 0, 0, 4096, 0, 0, 8192, 0, 4096, 0, 4096, 4096, 0, 4096]);
        gx.Execute(NdsGxCommand.Vertex10, [1]);
        gx.Execute(NdsGxCommand.TexCoord, [0x0010fffd]);
        gx.Execute(NdsGxCommand.Vertex10, [2]);
        var group = Assert.Single(gx.Groups);
        Assert.False(group.UsesUnresolvedVertexState);
        Assert.Equal(new Vector2(0x33d7 / 16f, 0x3aa4 / 16f), group.Vertices[0].TexCoord);
        Assert.Equal(group.Vertices[0].TexCoord, group.Vertices[1].TexCoord);
        Assert.Equal(new Vector2(0, 15 / 16f), group.Vertices[2].TexCoord);
    }

    [Theory]
    [InlineData("Alcatraz", true)]
    [InlineData("Level_Alcatraz", true)]
    [InlineData("level_alcatraz_visual", true)]
    [InlineData("Alcatraz_Sky", false)]
    [InlineData("catraz", false)]
    public void CatalogMatchesTheWholeAuthoredOrDisplayedParkName(string selector, bool expected) =>
        Assert.Equal(expected, NdsLevelCatalog.MatchesName("Level_Alcatraz_Visual", selector));

    private static NdsGeometryFile EmptyGeometry()
    {
        var header = new byte[NdsGeometryFile.HeaderSize];
        BinaryPrimitives.WriteUInt32LittleEndian(header, 4);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(60), NdsGeometryFile.HeaderSize);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(72), NdsGeometryFile.HeaderSize);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(76), NdsGeometryFile.HeaderSize - 76);
        Assert.True(NdsGeometryFile.TryParse(header, out var geometry));
        return geometry;
    }

    private static ModelDocument Level()
    {
        var source = new NdsLevelNativeSource(17);
        var document = ModelDocument.CreateNative("park", ModelSourceKind.NdsLevel, source);
        document.NativeMetadata.Add(new NdsLevelCompositionMetadata(source.SetId));
        var native = new NdsMaterialKey(3u << 26, 0, 0x001F0040, 0);
        source.Surfaces.Add(0, new NdsLevelSurface(native, false));
        document.Textures.Add(new ModelTexture
        {
            Name = "ground", PngBytes = ImageWriter.WritePngToMemory(1, 1, [255, 255, 255, 255]), NearestFilter = true,
            WrapU = ModelTextureWrap.MirroredRepeat, WrapV = ModelTextureWrap.ClampToEdge
        });
        document.Materials.Add(new RenderMaterial { Name = "ground", TextureIndex = 0, DoubleSided = false, AlphaMode = ModelAlphaMode.Mask });
        foreach (var name in new[] { "terrain", "sky" })
        {
            var mesh = new ModelMesh { Name = name };
            var p = new ModelPrimitive
            {
                Name = name, MaterialIndex = 0, Indices = [0, 1, 2],
                Vertices = [new(Vector3.Zero, Vector3.UnitY, Vector4.One, Vector2.Zero),
                    new(Vector3.UnitX, Vector3.UnitY, Vector4.One, Vector2.UnitX),
                    new(Vector3.UnitZ, Vector3.UnitY, Vector4.One, Vector2.UnitY)]
            };
            if (name == "sky") p.NativeMetadata.Add(new PsxSkyRenderMetadata(LayerIndex: 0));
            mesh.Primitives.Add(p);
            ModelDocumentGeometryAdapter.AddMeshNode(document, name, mesh);
        }
        return document;
    }
}
