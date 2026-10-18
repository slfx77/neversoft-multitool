using System.Numerics;
using System.Text.Json;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Gba;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using Slfx77.Multitool.Core.Models;
using ModelDocument = NeversoftMultitool.Core.Formats.Mesh.Conversion.ModelDocument;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Checks the prepared THPS3 rider projection without a ROM, GLB intermediate or rendering backend.</summary>
/// <remarks>The fixture has the existing writer's page, corner and morph shape; it does not establish parser or engine fidelity.</remarks>
public sealed class GbaThps3NativeMorphSceneAdapterTests
{
    /// <summary>Independent literal key times used only as the unchanged comparison oracle.</summary>
    private static readonly float[] ExpectedKeyTimes = [0, 1 / 60f, 2 / 60f, 3 / 60f];

    /// <summary>Independent complete key-major weight oracle, never passed to the mutable fixture.</summary>
    private static readonly float[] ExpectedWeights = [0, 0, 1, 0, 1, 0, 0, 1];

    /// <summary>Original triangle order retained after source buffers are mutated.</summary>
    private static readonly int[] ExpectedIndices = [0, 1, 2];

    /// <summary>Retains the complete prepared page, indexed appearance and clip while independently owning all mutable source buffers.</summary>
    /// <param name="nearest">Either explicit filter declaration, including the writer's existing automatic default.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PreparedPageAndCompleteMorphClipRetainNativeOwnership(bool nearest)
    {
        var token = TestContext.Current.CancellationToken;
        var document = CreateDocument(nearest);
        const string identity = "riders.pre::models/00_rider.chr.gba#occurrence=3";

        Assert.True(GbaMorphSceneAdapter.TryAdaptForNativePreview(document, identity, 13,
            out var scene, out var reason, token), reason);

        Assert.NotNull(scene);
        Assert.Null(reason);
        Assert.Equal(identity, scene.SourceIdentity);
        Assert.Equal(document.Name, scene.Name);
        Assert.Equal(document.Nodes[0].Transform, Assert.Single(scene.Nodes).LocalTransform);
        var image = Assert.Single(scene.Images);
        Assert.Equal("rider_page", image.Name);
        Assert.Equal(document.Textures[0].PngBytes, image.LegacyContent.ToArray());
        var sampler = Assert.Single(scene.Samplers);
        Assert.Equal(SceneTextureWrap.ClampToEdge, sampler.WrapU);
        Assert.Equal(SceneTextureWrap.ClampToEdge, sampler.WrapV);
        var expectedFilter = nearest ? SceneTextureFilter.Nearest : SceneTextureFilter.Automatic;
        Assert.Equal(expectedFilter, sampler.MinFilter);
        Assert.Equal(expectedFilter, sampler.MagFilter);
        Assert.Equal(2, scene.Materials.Count);
        var primitives = Assert.Single(scene.Meshes).Primitives;
        Assert.Equal(2, primitives.Count);
        for (var primitiveIndex = 0; primitiveIndex < primitives.Count; primitiveIndex++)
        {
            var original = document.Meshes[0].Primitives[primitiveIndex];
            var actual = primitives[primitiveIndex];
            var material = scene.Materials[primitiveIndex];
            Assert.Equal(primitiveIndex, actual.MaterialIndex);
            Assert.Equal(document.Materials[primitiveIndex].Name, material.Name);
            Assert.Equal(document.Materials[primitiveIndex].BaseColor, material.BaseColor);
            Assert.True(material.Unlit);
            Assert.True(material.DoubleSided);
            Assert.Equal(SceneAlphaMode.Opaque, material.AlphaMode);
            Assert.Equal(new SceneTextureBinding(0, 0), material.Texture);
            Assert.Equal(original.Indices, actual.Indices);
            for (var corner = 0; corner < original.Vertices.Length; corner++)
            {
                Assert.Equal(original.Vertices[corner].Position, actual.Vertices[corner].Position);
                Assert.Equal(original.Vertices[corner].Normal, actual.Vertices[corner].Normal);
                Assert.Equal(original.Vertices[corner].Color, actual.Vertices[corner].Color);
                Assert.Equal(original.Vertices[corner].TexCoord, actual.Vertices[corner].TexCoord);
            }
            Assert.Equal(2, actual.MorphTargets.Count);
            for (var target = 0; target < actual.MorphTargets.Count; target++)
            {
                Assert.Equal(original.MorphTargets![target].Name, actual.MorphTargets[target].Name);
                Assert.Equal(original.MorphTargets[target].PositionDeltas, actual.MorphTargets[target].PositionDeltas);
            }
        }
        var animation = Assert.Single(scene.Animations);
        var track = Assert.Single(animation.MorphTracks);
        Assert.Equal("anim_13", animation.Name);
        Assert.Equal(0, track.NodeIndex);
        Assert.Equal(2, track.TargetCount);
        Assert.Equal(ExpectedKeyTimes, track.Times);
        Assert.Equal(ExpectedWeights, track.Weights);
        Assert.Equal(3 / 60f, animation.DurationSeconds);
        Assert.Equal(SceneInterpolation.Linear, track.Interpolation);
        Assert.NotNull(animation.Timing);
        Assert.Equal(60d, animation.Timing.FramesPerSecond);
        Assert.Equal(SceneValueProvenance.Assumed, animation.Timing.Provenance);
        Assert.Null(animation.Timing.RawRate);
        Assert.Null(animation.Timing.RawRateUnit);
        Assert.Equal("Retains NMT's existing THPS3 GBA tick/60 seconds and LINEAR export/preview policy; the engine clock and interpolation are unverified.",
            animation.Timing.Evidence);
        Assert.NotNull(scene.ExtrasJson);
        using var extras = JsonDocument.Parse(scene.ExtrasJson);
        Assert.Equal("thps3-rider", extras.RootElement.GetProperty("neversoftGbaSourceFamily").GetString());
        Assert.Equal(13, extras.RootElement.GetProperty("neversoftGbaClipIndex").GetInt32());
        Assert.False(extras.RootElement.TryGetProperty("neversoftGbaCharacterIndex", out _));
        Assert.False(extras.RootElement.TryGetProperty("neversoftGbaOutfit", out _));
        var texturePolicy = extras.RootElement.GetProperty("neversoftGbaTexturePolicy").GetString();
        Assert.NotNull(texturePolicy);
        Assert.Contains("first part-list", texturePolicy);

        // The adapter feeds the actual Shared pose evaluator, including sub-key interpolation and repeated keys.
        var evaluator = new ScenePoseEvaluator(scene, token);
        var pose = evaluator.CreateWorkspace(0, token);
        evaluator.EvaluateClip(pose, 0, 0.5f / 60, token);
        Assert.InRange(Vector3.Distance(new Vector3(0, 0, 1), pose.GetWorldPositions(0).Span[0]), 0, 0.00001f);
        evaluator.EvaluateClip(pose, 0, 1.5f / 60, token);
        Assert.InRange(Vector3.Distance(new Vector3(0, 0, 2), pose.GetWorldPositions(0).Span[0]), 0, 0.00001f);
        evaluator.EvaluateClip(pose, 0, 2.5f / 60, token);
        Assert.InRange(Vector3.Distance(new Vector3(0, -1, 1), pose.GetWorldPositions(0).Span[0]), 0, 0.00001f);
        var originalPng = image.LegacyContent.ToArray();
        document.Textures[0].PngBytes![0] = 0;
        document.Materials[0].BaseColor = Vector4.Zero;
        document.Meshes[0].Primitives[0].Vertices[0] = new ModelVertex(new Vector3(99), Vector3.UnitZ,
            Vector4.One, Vector2.Zero);
        document.Meshes[0].Primitives[0].MorphTargets![1].PositionDeltas[0] = new Vector3(99);
        document.Meshes[0].Primitives[0].Indices[0] = 2;
        document.Animations[0].MorphChannel!.Times[3] = 99;
        document.Animations[0].MorphChannel!.Weights[7] = 0;
        evaluator.EvaluateRest(pose, token);
        Assert.Equal(Vector3.Zero, pose.GetWorldPositions(0).Span[0]);
        evaluator.EvaluateClip(pose, 0, 3 / 60f, token);
        Assert.Equal(new Vector3(0, -2, 0), pose.GetWorldPositions(0).Span[0]);
        Assert.Equal(originalPng, image.LegacyContent.ToArray());
        Assert.Equal(Vector4.One, scene.Materials[0].BaseColor);
        Assert.Equal(ExpectedIndices, primitives[0].Indices);
        Assert.Equal(3 / 60f, track.Times[3]);
        Assert.Equal(1f, track.Weights[7]);
    }

    /// <summary>Missing prepared appearance and unsupported source extensions retain compatibility without publishing a partial native scene.</summary>
    /// <param name="defect">One deliberately unsupported domain in the otherwise complete prepared rider.</param>
    [Theory]
    [InlineData("missing-page")]
    [InlineData("missing-png")]
    [InlineData("extra-page")]
    [InlineData("unbound-material")]
    [InlineData("transparency")]
    [InlineData("vertex-extension")]
    public void UnsupportedPreparedRiderNeverPublishesPartialScene(string defect)
    {
        var document = CreateDocument(false, defect);
        if (defect == "missing-page")
        {
            document.Textures.Clear();
        }
        if (defect == "extra-page")
        {
            document.Textures.Add(document.Textures[0]);
        }
        if (defect == "unbound-material")
        {
            document.Materials[1].TextureIndex = null;
        }
        if (defect == "transparency")
        {
            document.Materials[0].AlphaMode = ModelAlphaMode.Blend;
        }
        if (defect == "vertex-extension")
        {
            document.Meshes[0].Primitives[1].Vertices[0] =
                document.Meshes[0].Primitives[1].Vertices[0] with { PsxDynamicLighting = true };
        }

        Assert.False(GbaMorphSceneAdapter.TryAdaptForNativePreview(document, "fixture::rider#4", 13,
            out var scene, out var reason, TestContext.Current.CancellationToken));

        Assert.Null(scene);
        Assert.False(string.IsNullOrWhiteSpace(reason));
        Assert.Equal(2, document.Meshes[0].Primitives.Count);
        Assert.Single(document.Animations);
    }

    /// <summary>Builds the writer's prepared-page shape with literal corner/target/key data, without inventing a game ROM.</summary>
    /// <param name="nearest">The existing texture filter declaration to retain.</param>
    /// <param name="defect">An optional missing encoded-page payload.</param>
    /// <returns>A complete single-mesh, two-material THPS3 morph document with a real encoded 64-by-64 PNG.</returns>
    private static ModelDocument CreateDocument(bool nearest, string defect = "")
    {
        var document = ModelDocument.CreateNative("00_rider", ModelSourceKind.GbaModel,
            new GbaThps3RiderNativeSource([], []), triangleCount: 2);
        document.Scenes.Add(new ModelScene { Name = "scene", RootNodeIndices = { 0 } });
        document.Nodes.Add(new ModelNode { Name = "rider", MeshIndex = 0 });
        var rgba = new byte[GbaRiderPage.Size * GbaRiderPage.Size * 4];
        rgba[0] = 31;
        rgba[1] = 63;
        rgba[2] = 127;
        rgba[3] = 255;
        document.Textures.Add(new ModelTexture
        {
            Name = "rider_page",
            PngBytes = defect == "missing-png" ? null : ImageWriter.WritePngToMemory(GbaRiderPage.Size, GbaRiderPage.Size, rgba),
            WrapU = ModelTextureWrap.ClampToEdge,
            WrapV = ModelTextureWrap.ClampToEdge,
            NearestFilter = nearest
        });
        var mesh = new ModelMesh { Name = "rider" };
        for (var material = 0; material < 2; material++)
        {
            document.Materials.Add(new RenderMaterial { Name = "rider_m" + material, TextureIndex = 0 });
            mesh.Primitives.Add(CreatePrimitive(material));
        }
        document.Meshes.Add(mesh);
        document.Animations.Add(new ModelAnimation
        {
            Name = "anim_13",
            MorphChannel = new ModelMorphChannel
            {
                MeshIndex = 0,
                TargetCount = 2,
                Times = [0, 1 / 60f, 2 / 60f, 3 / 60f],
                Weights = [0, 0, 1, 0, 1, 0, 0, 1]
            }
        });
        return document;
    }

    /// <summary>Creates one distinct corner domain with two literal pose-delta targets, preserving material grouping.</summary>
    /// <param name="material">The original material ordinal and separate primitive offset.</param>
    /// <returns>One triangle and all position targets expected by the shared mesh-wide weight channel.</returns>
    private static ModelPrimitive CreatePrimitive(int material)
    {
        var offset = new Vector3(material * 4, 0, 0);
        return new ModelPrimitive
        {
            Name = "m" + material,
            MaterialIndex = material,
            Vertices =
            [
                new(offset, Vector3.UnitZ, Vector4.One, Vector2.Zero),
                new(offset + Vector3.UnitX, Vector3.UnitZ, Vector4.One, Vector2.UnitX),
                new(offset + Vector3.UnitY, Vector3.UnitZ, Vector4.One, Vector2.UnitY)
            ],
            Indices = [0, 1, 2],
            MorphTargets =
            [
                new() { Name = "pose_1", PositionDeltas = [new(0, 0, 2), Vector3.UnitX, Vector3.UnitY] },
                new() { Name = "pose_2", PositionDeltas = [new(0, -2, 0), new(0, 0, 4), new(-3, 0, 0)] }
            ]
        };
    }
}
