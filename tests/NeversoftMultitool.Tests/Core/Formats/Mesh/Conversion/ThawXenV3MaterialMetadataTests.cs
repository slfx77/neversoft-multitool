using System.Numerics;
using System.Text;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class ThawXenV3MaterialMetadataTests
{
    private static readonly uint[] ExpectedColorWords = [0x3F000000u, 0x3E800000u, 0x3E000000u, 0x00000000u];

    [Fact]
    public void BlendPackageManifest_SerializesEveryActivePassWithoutInterpretingRawWords()
    {
        var document = new ModelDocument
        {
            Name = "thaw-xen-material",
            SourceKind = ModelSourceKind.XbxScene
        };
        var material = new RenderMaterial { Name = "89ABCDEF" };
        material.NativeMetadata.Add(CreateMetadata());
        document.Materials.Add(material);

        var manifest = BlendPackageManifest.FromDocument(document, "thaw-xen-material.blend");
        var dictionary = Assert.Single(Assert.Single(manifest.Materials).NativeMetadata);

        Assert.Equal("thaw_xen_v3_material", dictionary["kind"]);
        Assert.Equal(0x89ABCDEFu, dictionary["checksum"]);
        Assert.Equal((byte)3, dictionary["version"]);
        Assert.Equal((byte)0x10, dictionary["headerSize"]);
        Assert.Equal(0x11223344u, dictionary["rawNameLikeWord"]);
        Assert.Equal(0x000100AAu, dictionary["rawHeaderWord"]);
        Assert.Equal(0x80000055u, dictionary["rawAlphaWord"]);
        Assert.Equal(0x3F800000u, dictionary["rawWord2C"]);
        Assert.Equal((byte)1, dictionary["doubleSidedByte"]);
        Assert.Equal((byte)0x80, dictionary["rawCutoffByte"]);
        Assert.True(Assert.IsType<bool>(dictionary["cutoffEnabled"]));
        Assert.Equal(2, dictionary["sourcePassCount"]);
        Assert.Equal(2, dictionary["projectedPassCount"]);
        Assert.Equal(0, dictionary["auxiliaryPassCount"]);

        var passes = Assert.IsType<List<Dictionary<string, object?>>>(dictionary["passes"]);
        Assert.Equal(2, passes.Count);
        Assert.Equal(0, passes[0]["sourceIndex"]);
        Assert.Equal(0u, passes[0]["role"]);
        Assert.Equal(0x00000010u, passes[0]["rawFlags"]);
        Assert.Equal(0xDEADBEEFu, passes[0]["textureChecksum"]);
        Assert.Equal(
            ExpectedColorWords,
            Assert.IsType<uint[]>(passes[0]["colorRawBits"]));
        Assert.Equal(0x00040001u, passes[0]["rawBlendWord"]);
        Assert.Equal(0x00010000u, passes[0]["rawAddressingWord"]);
        Assert.True(Assert.IsType<bool>(passes[0]["projected"]));

        Assert.Equal(1, passes[1]["sourceIndex"]);
        Assert.Equal(0u, passes[1]["role"]);
        Assert.Equal(0x00000020u, passes[1]["rawFlags"]);
        Assert.Equal(0xCAFEBABEu, passes[1]["textureChecksum"]);
        Assert.True(Assert.IsType<bool>(passes[1]["projected"]));

        var json = JsonSerializer.Serialize(manifest, BlendPackageManifest.JsonOptions);
        using var parsed = JsonDocument.Parse(json);
        var serialized = parsed.RootElement
            .GetProperty("Materials")[0]
            .GetProperty("NativeMetadata")[0];
        Assert.Equal("thaw_xen_v3_material", serialized.GetProperty("kind").GetString());
        Assert.Equal(0xCAFEBABEu,
            serialized.GetProperty("passes")[1].GetProperty("textureChecksum").GetUInt32());
    }

    [Fact]
    public void BuildGlbBytes_MergesThawMaterialMetadataWithExistingMaterialExtras()
    {
        var document = new ModelDocument
        {
            Name = "thaw-xen-material",
            SourceKind = ModelSourceKind.XbxScene
        };
        var material = new RenderMaterial
        {
            Name = "89ABCDEF",
            AlphaMode = ModelAlphaMode.Blend
        };
        material.NativeMetadata.Add(new Ps2GsRenderMetadata(
            0x48,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            "merge-sentinel"));
        material.NativeMetadata.Add(CreateMetadata());
        document.Materials.Add(material);
        AddTriangle(document);

        var (glbBytes, _) = new GltfModelExporter().BuildGlbBytes(document);
        Assert.NotNull(glbBytes);

        using var json = ParseGlbJson(glbBytes);
        var extras = json.RootElement.GetProperty("materials")[0].GetProperty("extras");
        Assert.Equal("additive", extras.GetProperty("neversoftBlendClass").GetString());

        var thaw = extras.GetProperty("neversoftThawXenMaterial");
        Assert.Equal("thaw_xen_v3_material", thaw.GetProperty("kind").GetString());
        Assert.Equal(0x89ABCDEFu, thaw.GetProperty("checksum").GetUInt32());
        Assert.Equal(2, thaw.GetProperty("sourcePassCount").GetInt32());
        Assert.Equal(2, thaw.GetProperty("passes").GetArrayLength());
        Assert.True(thaw.GetProperty("passes")[0].GetProperty("projected").GetBoolean());
        Assert.True(thaw.GetProperty("passes")[1].GetProperty("projected").GetBoolean());
        Assert.Equal(
            0x3F000000u,
            thaw.GetProperty("passes")[0].GetProperty("colorRawBits")[0].GetUInt32());
    }

    private static ThawXenV3MaterialRenderMetadata CreateMetadata()
    {
        var source = new ThawXenV3MaterialInfo(
            3,
            0x10,
            0x11223344,
            0x000100AA,
            0x80000055,
            0x3F800000,
            [
                new ThawXenV3PassInfo(
                    0,
                    0x00000010,
                    0xDEADBEEF,
                    0x3F000000,
                    0x3E800000,
                    0x3E000000,
                    0x00000000,
                    0x00040001,
                    0x00010000),
                new ThawXenV3PassInfo(
                    1,
                    0x00000020,
                    0xCAFEBABE,
                    0x3F800000,
                    0x3F400000,
                    0x3F000000,
                    0x3E800000,
                    0xFFFF0006,
                    0x00000001)
            ]);

        return ThawXenV3MaterialRenderMetadata.From(0x89ABCDEF, source);
    }

    private static void AddTriangle(ModelDocument document)
    {
        var mesh = new ModelMesh { Name = "tri" };
        mesh.Primitives.Add(new ModelPrimitive
        {
            Name = "tri",
            MaterialIndex = 0,
            Vertices =
            [
                new ModelVertex(Vector3.Zero, Vector3.UnitZ, Vector4.One, Vector2.Zero),
                new ModelVertex(Vector3.UnitX, Vector3.UnitZ, Vector4.One, Vector2.UnitX),
                new ModelVertex(Vector3.UnitY, Vector3.UnitZ, Vector4.One, Vector2.UnitY)
            ],
            Indices = [0, 1, 2]
        });
        document.Meshes.Add(mesh);
        document.Nodes.Add(new ModelNode
        {
            Name = "tri",
            MeshIndex = 0,
            Transform = Matrix4x4.Identity
        });
    }

    private static JsonDocument ParseGlbJson(byte[] glbBytes)
    {
        var jsonLength = BitConverter.ToInt32(glbBytes, 12);
        return JsonDocument.Parse(
            Encoding.UTF8.GetString(glbBytes, 20, jsonLength).TrimEnd('\0'));
    }
}