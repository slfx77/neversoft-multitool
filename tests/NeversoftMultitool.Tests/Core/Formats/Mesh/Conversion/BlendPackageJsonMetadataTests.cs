using System.IO.Compression;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class BlendPackageJsonMetadataTests
{
    [Theory]
    [InlineData(ModelSourceKind.RenderWareBsp, true)]
    [InlineData(ModelSourceKind.RenderWareDff, false)]
    public void FramesRenderWareWorldsWithoutOptionalComposition(ModelSourceKind kind, bool frameOnOpen)
    {
        using var payload = new MemoryStream();
        BlendPackageWriter.Write(Triangle(kind), payload, "opening-view.blend");
        payload.Position = 0;
        using var archive = new ZipArchive(payload, ZipArchiveMode.Read);
        using var stream = archive.GetEntry("manifest.json")!.Open();
        using var json = JsonDocument.Parse(stream);

        Assert.Equal(frameOnOpen, json.RootElement.TryGetProperty("FrameParkOnOpen", out var frame) && frame.GetBoolean());
    }

    [Fact]
    public void ActualPackagePreservesAllBoxedKindsAndOnlyTheUnknownKind()
    {
        var document = Triangle();
        document.NativeMetadata.Add(new Ps2GsRenderMetadata(
            ulong.MaxValue, null, null, null, null, null, uint.MaxValue, null, -17, null));
        document.NativeMetadata.Add(new DdmBlendRenderMetadata(9, 10, "literal-ddm", 255, 128, 7, 0));
        document.NativeMetadata.Add(new RwBspCollisionFlagsRenderMetadata(ushort.MaxValue));
        document.NativeMetadata.Add(new MeshDrawOrderMetadata(-3, 2, 1, .125f, -.5f, 1f));
        document.NativeMetadata.Add(new ThawXenV3MaterialRenderMetadata(
            0xABCDEF12, 3, 16, 0, 0x00010000, 0xFF000000, 0,
            [new ThawXenV3PassRenderMetadata(0, 4, 8, 0xCAFEBABE,
                uint.MaxValue, 0x80000000, 1, 0, 32, 64, true)]));
        document.NativeMetadata.Add(new UnrecognizedMetadata(123456));

        using var payload = new MemoryStream();
        BlendPackageWriter.Write(document, payload, "literal.blend");
        payload.Position = 0;
        using var archive = new ZipArchive(payload, ZipArchiveMode.Read);
        using var stream = archive.GetEntry("manifest.json")!.Open();
        using var json = JsonDocument.Parse(stream);
        var root = json.RootElement;
        Assert.Equal(1, root.GetProperty("PackageVersion").GetInt32());
        Assert.Equal("literal", root.GetProperty("Name").GetString());
        Assert.False(root.TryGetProperty("packageVersion", out _));
        var rows = root.GetProperty("NativeMetadata");
        Assert.Equal(6, rows.GetArrayLength());
        // These literal tokens must not pass through double or a signed integer conversion.
        Assert.Equal("18446744073709551615", rows[0].GetProperty("alpha").GetRawText());
        Assert.Equal(ulong.MaxValue, rows[0].GetProperty("alpha").GetUInt64());
        Assert.Equal("4294967295", rows[0].GetProperty("textureChecksum").GetRawText());
        Assert.Equal(-17, rows[0].GetProperty("alphaRef").GetInt32());
        // Ignore-null applies to DTO properties, not to dictionary entries.
        Assert.Equal(JsonValueKind.Null, rows[0].GetProperty("test").ValueKind);
        Assert.Equal(JsonValueKind.Null, rows[0].GetProperty("source").ValueKind);
        Assert.Equal("literal-ddm", rows[1].GetProperty("textureName").GetString());
        Assert.Equal(9u, rows[1].GetProperty("flags").GetUInt32());
        Assert.Equal(10u, rows[1].GetProperty("psxTextureIndex").GetUInt32());
        Assert.Equal(9u, rows[1].GetProperty("blendMode").GetUInt32());
        Assert.Equal(10u, rows[1].GetProperty("drawOrder").GetUInt32());
        Assert.Equal("Unknown", rows[1].GetProperty("sourceAlphaMode").GetString());
        Assert.Equal(JsonValueKind.Null, rows[1].GetProperty("psxTextureFlags").ValueKind);
        Assert.Equal(255, rows[1].GetProperty("diffuseR").GetInt32());
        Assert.Equal(128, rows[1].GetProperty("diffuseG").GetInt32());
        Assert.Equal(0, rows[1].GetProperty("diffuseA").GetInt32());
        Assert.Equal(65535, rows[2].GetProperty("collisionFlags").GetInt32());
        Assert.Equal([.125f, -.5f, 1f],
            rows[3].GetProperty("blendOffset").EnumerateArray().Select(item => item.GetSingle()));
        var pass = Assert.Single(rows[4].GetProperty("passes").EnumerateArray());
        Assert.True(pass.GetProperty("projected").GetBoolean());
        Assert.Equal(0xCAFEBABEu, pass.GetProperty("textureChecksum").GetUInt32());
        Assert.Equal([uint.MaxValue, 0x80000000u, 1u, 0u],
            pass.GetProperty("colorRawBits").EnumerateArray().Select(item => item.GetUInt32()));
        Assert.Equal("future-literal", Assert.Single(rows[5].EnumerateObject()).Value.GetString());
        Assert.Equal("kind", Assert.Single(rows[5].EnumerateObject()).Name);
    }

    [Fact]
    public void ContextPreservesPrimitivePoseDomNullOmissionAndStrictFloats()
    {
        var document = Triangle();
        var pose = new JsonObject
        {
            ["version"] = 1,
            ["clock"] = "literal-profile",
            ["nodes"] = new JsonArray(JsonValue.Create(0)),
            ["startTime"] = JsonValue.Create(.125f),
            ["endTime"] = JsonValue.Create(2f)
        };
        var manifest = BlendPackageManifest.FromDocument(document, "literal.blend", animations:
        [
            new BlendAnimationManifest { Name = "pose", Channels = [], NativePspPose = pose, NativePspSkeletonIndex = 0 }
        ]);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(manifest, BlendPackageManifest.TypeInfo);
        using var json = JsonDocument.Parse(bytes);
        var animation = Assert.Single(json.RootElement.GetProperty("Animations").EnumerateArray());
        Assert.False(animation.TryGetProperty("MorphChannel", out _));
        Assert.Equal(0, animation.GetProperty("NativePspSkeletonIndex").GetInt32());
        var actualPose = animation.GetProperty("NativePspPose");
        Assert.Equal(1, actualPose.GetProperty("version").GetInt32());
        Assert.Equal("literal-profile", actualPose.GetProperty("clock").GetString());
        Assert.Equal(0, Assert.Single(actualPose.GetProperty("nodes").EnumerateArray()).GetInt32());
        Assert.Equal(.125f, actualPose.GetProperty("startTime").GetSingle());
        Assert.Equal(2f, actualPose.GetProperty("endTime").GetSingle());
        Assert.Equal(.125f, pose["startTime"]!.GetValue<float>());

        document.NativeMetadata.Add(new MeshDrawOrderMetadata(0, 0, 0, float.NaN));
        using var refused = new MemoryStream();
        Assert.Throws<ArgumentException>(() => BlendPackageWriter.Write(document, refused, "invalid.blend"));
    }

    [Fact]
    public void ActualGlbPreservesSceneMetadataArraysAndPrimitiveNodes()
    {
        var document = Triangle();
        document.NativeMetadata.Add(new Thps4Ps2CollisionOverlayMetadata(
            "literal-structure", "literal-owner", "literal.col.ps2", false, 7));
        document.NativeMetadata.Add(new Ps2WorldzoneLevelLightsMetadata(
        [
            new Ps2WorldzoneLevelLight(0x12345678, new Vector3(-2f, 3f, 4.5f),
                255, 32, 0, .75f, 1f, 8f, true, false, 0, 0)
        ]));
        document.NativeMetadata.Add(new PsxColourPulseTableMetadata(
        [
            new ModelColourPulseChannel([new Vector4(1f, .5f, .25f, 1f)],
                [new Vector4(.25f, .125f, .0625f, 1f)], [7], 0, 3)
        ]));
        document.Meshes[0].Primitives[0].NativeMetadata.Add(new PsxCollisionFlagsRenderMetadata(0xBEEF, true));

        var (glb, _) = new GltfModelExporter().BuildGlbBytes(document);
        Assert.NotNull(glb);
        using var json = ReadGlbJson(glb);
        var extras = json.RootElement.GetProperty("scenes")[0].GetProperty("extras");
        var collision = Assert.Single(extras.GetProperty("neversoftThps4Ps2Collision").EnumerateArray());
        Assert.Equal("literal-structure", collision.GetProperty("structureName").GetString());
        Assert.Equal("literal-owner", collision.GetProperty("ownerName").GetString());
        Assert.Equal("literal.col.ps2", collision.GetProperty("companionName").GetString());
        Assert.False(collision.GetProperty("isDictionary").GetBoolean());
        Assert.Equal(7, collision.GetProperty("matchedRenderObjects").GetInt32());
        var light = Assert.Single(extras.GetProperty("neversoftLevelLights").EnumerateArray());
        Assert.Equal([-2f, 3f, 4.5f], light.GetProperty("position").EnumerateArray().Select(item => item.GetSingle()));
        Assert.Equal([255, 32, 0], light.GetProperty("color").EnumerateArray().Select(item => item.GetInt32()));
        Assert.Equal(.75f, light.GetProperty("brightness").GetSingle());
        Assert.True(light.GetProperty("excludeLevel").GetBoolean());
        Assert.False(light.TryGetProperty("excludeSkater", out _));
        var pulse = Assert.Single(extras.GetProperty("neversoftColourPulseChannels").EnumerateArray());
        Assert.Equal([1f, .5f, .25f, 1f], pulse.GetProperty("keys")[0].EnumerateArray().Select(item => item.GetSingle()));
        Assert.Equal([.25f, .125f, .0625f, 1f], pulse.GetProperty("portableKeys")[0].EnumerateArray().Select(item => item.GetSingle()));
        Assert.Equal(7f, Assert.Single(pulse.GetProperty("intervals").EnumerateArray()).GetSingle());
        Assert.Equal(3f, pulse.GetProperty("accumulator").GetSingle());
        var group = Assert.Single(json.RootElement.GetProperty("meshes")[0].GetProperty("extras")
            .GetProperty("neversoftCollisionGroups").EnumerateArray());
        Assert.Equal(0xBEEF, group.GetProperty("collisionFlags").GetInt32());
        Assert.True(group.GetProperty("loaderInvisible").GetBoolean());
    }

    private sealed record UnrecognizedMetadata(int IgnoredPayload) : NativeRenderMetadata("future-literal");

    private static ModelDocument Triangle(ModelSourceKind kind = ModelSourceKind.Generic)
    {
        var document = new ModelDocument { Name = "literal", SourceKind = kind };
        document.Materials.Add(new RenderMaterial { Name = "base", BaseColor = Vector4.One });
        var mesh = new ModelMesh { Name = "triangle" };
        mesh.Primitives.Add(new ModelPrimitive
        {
            Name = "triangle",
            Vertices =
            [
                new ModelVertex(Vector3.Zero, Vector3.UnitZ, Vector4.One, Vector2.Zero),
                new ModelVertex(Vector3.UnitX, Vector3.UnitZ, Vector4.One, Vector2.UnitX),
                new ModelVertex(Vector3.UnitY, Vector3.UnitZ, Vector4.One, Vector2.UnitY)
            ],
            Indices = [0, 1, 2]
        });
        document.Meshes.Add(mesh);
        document.Nodes.Add(new ModelNode { Name = "triangle", MeshIndex = 0 });
        return document;
    }

    private static JsonDocument ReadGlbJson(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes, false);
        using var reader = new BinaryReader(stream);
        Assert.Equal(0x46546C67u, reader.ReadUInt32());
        Assert.Equal(2u, reader.ReadUInt32());
        Assert.Equal(checked((uint)bytes.Length), reader.ReadUInt32());
        var count = reader.ReadUInt32();
        Assert.Equal(0x4E4F534Au, reader.ReadUInt32());
        return JsonDocument.Parse(reader.ReadBytes(checked((int)count)));
    }
}
