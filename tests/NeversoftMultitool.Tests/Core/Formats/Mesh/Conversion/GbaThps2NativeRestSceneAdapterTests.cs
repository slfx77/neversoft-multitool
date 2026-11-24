using System.Numerics;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Gba;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using Slfx77.Multitool.Core.Models;
using Document = NeversoftMultitool.Core.Formats.Mesh.Conversion.ModelDocument;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Checks the game roster's frame-zero geometry and original display palette at the native scene boundary.</summary>
public sealed class GbaThps2NativeRestSceneAdapterTests(TestPaths paths)
{
    [CorpusFact]
    public async Task CartridgeRosterKeepsItsStandingPosePartMaskAndOutfitColors()
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "THPS2 GBA cartridge unavailable.");
        var path = Path.Combine(paths.SampleBuildsDir,
            paths.ResolveBuildName("Tony Hawk's Pro Skater 2 (2001-6-11, GBA - Final)"),
            "Tony Hawk's Pro Skater 2 (USA, Europe).gba");
        Assert.SkipWhen(!File.Exists(path), "THPS2 GBA cartridge unavailable.");
        var token = TestContext.Current.CancellationToken;
        var rom = await File.ReadAllBytesAsync(path, token);
        var model = GbaSkaterModel.TryLocate(rom);
        Assert.NotNull(model);
        Assert.Equal(15, model.CharacterCount);
        var faces = GbaSkaterModel.ReadFaces(rom, model);
        var frame = GbaSkaterModel.ReadFrameVertices(rom, model, 0);
        for (var character = 0; character < model.CharacterCount; character++)
        {
            var record = rom.AsSpan(model.CharacterTableOffset + character * GbaSkaterModel.CharacterRecordSize,
                GbaSkaterModel.CharacterRecordSize).ToArray();
            using var source = new GbaClipExportTestSource(record, rom);
            var document = new MeshModelParser().Parse(new MeshImportRequest
            {
                Source = source, FileName = source.EntryName, OutputStem = $"skater_{character}",
                SourceKind = ModelSourceKind.GbaModel, CancellationToken = token
            });
            Assert.True(GbaMorphSceneAdapter.TryAdaptRestForNativePreview(document, document.Name, out var scene,
                out var reason, token), reason);
            Assert.NotNull(scene);
            Assert.Empty(scene.Animations);
            Assert.Empty(scene.Images);
            using var extras = JsonDocument.Parse(scene.ExtrasJson!);
            Assert.Equal("thps2-skater", extras.RootElement.GetProperty("neversoftGbaSourceFamily").GetString());
            Assert.Equal(character, extras.RootElement.GetProperty("neversoftGbaCharacterIndex").GetInt32());
            Assert.Equal(0, extras.RootElement.GetProperty("neversoftGbaOutfit").GetInt32());
            Assert.Equal(0, extras.RootElement.GetProperty("neversoftGbaFrameIndex").GetInt32());
            Assert.False(extras.RootElement.TryGetProperty("neversoftGbaClipIndex", out _));
            var mesh = Assert.Single(scene.Meshes);
            var partMask = GbaSkaterModel.GetPartMask(rom, model, character);
            var expectedFaces = faces.Where(face => (partMask & (1u << face.SubObject)) != 0)
                .OrderBy(face => face.Material);
            var expectedPositions = expectedFaces.SelectMany(face => TrianglePositions(face, frame));
            var actualPositions = mesh.Primitives.SelectMany(p => p.Indices.Select(index => p.Vertices[index].Position));
            Assert.Equal(expectedPositions, actualPositions);
            Assert.All(mesh.Primitives, p => Assert.Empty(p.MorphTargets));
            Assert.All(scene.Materials, material =>
            {
                Assert.True(material.Unlit);
                Assert.Null(material.Texture);
                Assert.Equal(SceneAlphaMode.Opaque, material.AlphaMode);
            });
            // Middle-shade RGB555 entries read directly from each selected cartridge outfit.
            switch (character)
            {
                case 0:
                    AssertMiddleSwatch(scene.Materials, "Tony Hawk_m15", 7, 9, 20);
                    break;
                case 1:
                    AssertMiddleSwatch(scene.Materials, "Bob Burnquist_m15", 14, 16, 21);
                    break;
                case 13:
                    AssertMiddleSwatch(scene.Materials, "Spider-Man_m00", 23, 1, 3);
                    AssertInspectionRamp(document, token);
                    break;
            }
        }
    }

    [Fact]
    public void RestSceneRetainsAnUnsupportedVertexExtensionOnTheCompatibilityPath()
    {
        var document = Document.CreateNative("skater", ModelSourceKind.GbaModel, new GbaModelNativeSource([], [], 0, "Tony", 0));
        document.Materials.Add(new RenderMaterial { Name = "outfit" });
        var mesh = new ModelMesh { Name = "skater" };
        var vertex = new ModelVertex(Vector3.Zero, Vector3.UnitZ, Vector4.One, Vector2.Zero) { PsxDynamicLighting = true };
        mesh.Primitives.Add(new ModelPrimitive { Name = "face", MaterialIndex = 0, Vertices = [vertex], Indices = [0, 0, 0] });
        ModelDocumentGeometryAdapter.AddMeshNode(document, "skater", mesh);
        Assert.False(GbaMorphSceneAdapter.TryAdaptRestForNativePreview(document, "skater", out var scene, out var reason,
            TestContext.Current.CancellationToken));
        Assert.Null(scene);
        Assert.Contains("vertex", reason, StringComparison.OrdinalIgnoreCase);
    }

    private static Vector3[] TrianglePositions(GbaSkaterModel.Face face, sbyte[][][] frame)
    {
        var vertices = frame[face.SubObject];
        Vector3 Convert(int index) => new(vertices[index][0] * 2, vertices[index][2] * 2, -vertices[index][1] * 2);
        var a = Convert(face.V0);
        var b = Convert(face.V1);
        var c = Convert(face.V2);
        return Vector3.Cross(b - a, c - a).LengthSquared() == 0 ? [] : [a, b, c];
    }

    private static void AssertMiddleSwatch(IReadOnlyList<SceneMaterial> materials, string name, int r, int g, int b)
    {
        var material = Assert.Single(materials, m => m.Name == name);
        Assert.Equal((Expand5(r), Expand5(g), Expand5(b)), DisplayRgb(material.BaseColor));
    }

    private static void AssertInspectionRamp(Document document, CancellationToken token)
    {
        var original = Assert.Single(document.Meshes[0].Primitives, p => p.Name == "m00");
        var normal = original.Vertices[0].Normal;
        // Each endpoint and the middle come from the red mask ramp in Spider-Man's first outfit.
        foreach (var (light, r, g, b) in new[] { (normal, 31, 1, 4), (-normal, 8, 0, 1) })
        {
            Assert.True(GbaMorphSceneAdapter.TryAdaptRestForNativePreview(document, "Spider-Man", out var scene,
                out var reason, token, light), reason);
            Assert.NotNull(scene);
            var primitive = Assert.Single(scene.Meshes[0].Primitives, p => p.Name == "m00");
            Assert.Equal(original.Indices, primitive.Indices);
            Assert.Equal(original.Vertices.Select(v => v.Position), primitive.Vertices.Select(v => v.Position));
            Assert.Equal(Vector4.One, scene.Materials[original.MaterialIndex].BaseColor);
            Assert.Equal((Expand5(r), Expand5(g), Expand5(b)), DisplayRgb(primitive.Vertices[0].Color));
            Assert.Equal(1, primitive.Vertices[0].Color.W);
            Assert.True(primitive.Vertices.Select(v => DisplayRgb(v.Color)).Distinct().Count() > 1);
        }
    }

    // sRGB target transfer applied after the native unlit shader writes a linear material or vertex factor.
    private static (int R, int G, int B) DisplayRgb(Vector4 color)
    {
        static int Byte(float value) => (int)Math.Round(255 * (value <= .0031308
            ? 12.92 * value : 1.055 * Math.Pow(value, 1 / 2.4) - .055));
        return (Byte(color.X), Byte(color.Y), Byte(color.Z));
    }

    private static int Expand5(int channel) => (channel << 3) | (channel >> 2);
}
