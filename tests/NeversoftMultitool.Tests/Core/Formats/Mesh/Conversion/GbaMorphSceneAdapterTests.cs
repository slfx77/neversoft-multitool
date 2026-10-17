using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Gba;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using Slfx77.Multitool.Core.Models;
using ModelDocument = NeversoftMultitool.Core.Formats.Mesh.Conversion.ModelDocument;
using SharedModelDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Checks native GBA morph adaptation against complete parser documents without a GLB or rendering roundtrip.</summary>
/// <param name="paths">The existing fixture root used by one explicitly selected THPS2 character/clip case.</param>
public sealed class GbaMorphSceneAdapterTests(TestPaths paths)
{
    private const string TimingEvidence =
        "Retains NMT's existing 60 Hz, LINEAR GBA preview/export policy; the engine clock is unverified.";

    /// <summary>Coincident primitive corners, authored surface data and distinct target deltas survive independent scene ownership without welding or normalization.</summary>
    [Fact]
    public void CopiesEveryCornerTargetAndTrackBeforeSourceMutation()
    {
        var document = CreateDocument();
        var identity = "fixture.pre::models/13_character.chr.gba#occurrence=7";

        Assert.True(GbaMorphSceneAdapter.TryAdaptForNativePreview(document, identity, 20,
            out var scene, out var reason, TestContext.Current.CancellationToken), reason);

        Assert.NotNull(scene);
        Assert.Null(reason);
        Assert.Equal(identity, scene.SourceIdentity);
        AssertCopied(document, scene);
        AssertProvenance(scene, 13, 2, 20);
        var primitives = Assert.Single(scene.Meshes).Primitives;
        Assert.Equal(2, primitives.Count);
        Assert.Equal(primitives[0].Vertices[0].Position, primitives[1].Vertices[0].Position);
        Assert.NotEqual(primitives[0].Vertices[0].Color, primitives[1].Vertices[0].Color);
        Assert.NotEqual(primitives[0].Vertices[0].TexCoord, primitives[1].Vertices[0].TexCoord);
        Assert.Equal([2, 1, 0], primitives[1].Indices);
        var position = primitives[0].Vertices[0].Position;
        var delta = primitives[0].MorphTargets[0].PositionDeltas[0];
        var track = Assert.Single(Assert.Single(scene.Animations).MorphTracks);
        document.Meshes[0].Primitives[0].Vertices[0] = document.Meshes[0].Primitives[0].Vertices[0] with
        {
            Position = new Vector3(99, 98, 97)
        };
        document.Meshes[0].Primitives[0].Indices[0] = 2;
        document.Meshes[0].Primitives[0].MorphTargets![0].PositionDeltas[0] = new Vector3(96, 95, 94);
        document.Animations[0].MorphChannel!.Times[1] = 50;
        document.Animations[0].MorphChannel!.Weights[2] = 0.25f;

        Assert.Equal(position, primitives[0].Vertices[0].Position);
        Assert.Equal([0, 1, 2], primitives[0].Indices);
        Assert.Equal(delta, primitives[0].MorphTargets[0].PositionDeltas[0]);
        Assert.Equal(1 / 60f, track.Times[1]);
        Assert.Equal(1f, track.Weights[2]);
    }

    /// <summary>Unsupported complete domains reject the document rather than silently dropping a primitive or material.</summary>
    /// <param name="defect">The one unsupported declaration in the otherwise complete document.</param>
    [Theory]
    [InlineData("morph-count")]
    [InlineData("alpha")]
    public void UnsupportedContentNeverPublishesPartialScene(string defect)
    {
        var document = CreateDocument(defect);

        Assert.False(GbaMorphSceneAdapter.TryAdaptForNativePreview(document, "fixture.gba", 20,
            out var scene, out var reason, TestContext.Current.CancellationToken));

        Assert.Null(scene);
        Assert.False(string.IsNullOrWhiteSpace(reason));
        Assert.Equal(2, document.Meshes[0].Primitives.Count);
    }

    /// <summary>Malformed indices, key order or per-corner target buffers fail Shared validation before scene publication.</summary>
    /// <param name="defect">The invalid data domain retained for the existing scene validator.</param>
    [Theory]
    [InlineData("index")]
    [InlineData("clock")]
    [InlineData("target-length")]
    public void MalformedGeometryOrTimingFailsValidationWithoutPublishing(string defect)
    {
        var document = CreateDocument(defect);
        SharedModelDocument? scene = null;

        Assert.Throws<InvalidDataException>(() => GbaMorphSceneAdapter.TryAdaptForNativePreview(
            document, "fixture.gba", 20, out scene, out _, TestContext.Current.CancellationToken));

        Assert.Null(scene);
        Assert.Equal(2, document.Meshes[0].Primitives.Count);
    }

    /// <summary>Cancellation is observed before scene copying and retains the original token.</summary>
    /// <returns>Completion after pre-admission cancellation is checked.</returns>
    [Fact]
    public async Task PreCancellationPreventsSceneAdmission()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        await cancellation.CancelAsync();

        var failure = Assert.ThrowsAny<OperationCanceledException>(() =>
            GbaMorphSceneAdapter.TryAdaptForNativePreview(CreateDocument(), "fixture.gba", 20,
                out _, out _, cancellation.Token));

        Assert.Equal(cancellation.Token, failure.CancellationToken);
    }

    /// <summary>Invalid ownership identity or clip arguments fail explicitly before capability adaptation.</summary>
    [Fact]
    public void InvalidArgumentsRetainExplicitAdmissionErrors()
    {
        var token = TestContext.Current.CancellationToken;
        Assert.Throws<ArgumentNullException>("document", () =>
            GbaMorphSceneAdapter.TryAdaptForNativePreview(null!, "fixture.gba", 20, out _, out _, token));
        Assert.Throws<ArgumentException>("sourceIdentity", () =>
            GbaMorphSceneAdapter.TryAdaptForNativePreview(CreateDocument(), " ", 20, out _, out _, token));
        Assert.Throws<ArgumentOutOfRangeException>("clipIndex", () =>
            GbaMorphSceneAdapter.TryAdaptForNativePreview(CreateDocument(), "fixture.gba", -1, out _, out _, token));
    }

    /// <summary>The actual Spider-Man Kickflip parser document retains its masked outfit geometry, original per-tick keys and complete corner morph data in Shared.</summary>
    /// <returns>Completion after the 234-triangle source contract is checked without exporting or rendering a model.</returns>
    [CorpusFact]
    public async Task RealSpiderManKickflipPreservesMaskedGeometryOriginalTicksAndAssumedTiming()
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "Existing THPS2 GBA fixture unavailable.");
        var path = Path.Combine(paths.SampleBuildsDir,
            paths.ResolveBuildName("Tony Hawk's Pro Skater 2 (2001-6-11, GBA - Final)"),
            "Tony Hawk's Pro Skater 2 (USA, Europe).gba");
        Assert.SkipWhen(!File.Exists(path), "Existing named THPS2 GBA fixture unavailable.");
        Assert.InRange(new FileInfo(path).Length, 1, 32L * 1024 * 1024);
        var token = TestContext.Current.CancellationToken;
        var rom = await File.ReadAllBytesAsync(path, token);
        var originalHash = SHA256.HashData(rom);
        var model = GbaSkaterModel.TryLocate(rom);
        Assert.NotNull(model);
        var record = rom.AsSpan(model.CharacterTableOffset + 13 * GbaSkaterModel.CharacterRecordSize,
            GbaSkaterModel.CharacterRecordSize).ToArray();
        var originalRecord = record.ToArray();
        using var source = new GbaClipExportTestSource(record, rom);
        var document = GbaClipExportOperation.BuildDocument(source, source.EntryName, "original_character", 20, token);
        var native = Assert.IsType<GbaModelNativeSource>(document.NativeSource);
        Assert.Equal(13, native.CharacterIndex);
        Assert.Equal(0, native.Outfit);
        Assert.Equal(originalRecord, native.Record);
        Assert.Equal(234, document.TriangleCount);
        var partMask = GbaSkaterModel.GetPartMask(rom, model, 13);
        Assert.Equal(BinaryPrimitives.ReadUInt32LittleEndian(record.AsSpan(4)), partMask);
        var frameZero = GbaSkaterModel.ReadFrameVertices(rom, model, 0);
        var activeFaces = GbaSkaterModel.ReadFaces(rom, model)
            .Where(face => ((partMask >> face.SubObject) & 1) != 0)
            .Where(face =>
            {
                var vertices = frameZero[face.SubObject];
                if (face.V0 >= vertices.Length || face.V1 >= vertices.Length || face.V2 >= vertices.Length)
                {
                    return false;
                }
                var first = ToDocumentPosition(vertices[face.V0]);
                return Vector3.Cross(ToDocumentPosition(vertices[face.V1]) - first,
                    ToDocumentPosition(vertices[face.V2]) - first).LengthSquared() >= 1e-12f;
            }).ToArray();
        Assert.Equal(234, activeFaces.Length);
        var expectedCorners = activeFaces.GroupBy(face => face.Material).OrderBy(group => group.Key)
            .SelectMany(group => group.SelectMany(face => new[]
            {
                ToDocumentPosition(frameZero[face.SubObject][face.V0]),
                ToDocumentPosition(frameZero[face.SubObject][face.V1]),
                ToDocumentPosition(frameZero[face.SubObject][face.V2])
            })).ToArray();
        var documentCorners = document.Meshes.SelectMany(mesh => mesh.Primitives)
            .SelectMany(primitive => primitive.Indices.Select(index => primitive.Vertices[index].Position));
        Assert.Equal(expectedCorners, documentCorners);
        var sourceAnimation = Assert.Single(document.Animations);
        Assert.Equal("Kickflip (20)", sourceAnimation.Name);
        var originalTrack = sourceAnimation.MorphChannel;
        Assert.NotNull(originalTrack);
        var clip = GbaSkaterModel.ReadClips(rom, model)[20];
        var originalTicks = GbaSkaterModel.ClipFrames(rom, model, clip);
        Assert.Equal(clip.TickCount, originalTicks.Length);
        Assert.Equal(originalTicks.Length, originalTrack.Times.Length);
        for (var tick = 0; tick < originalTicks.Length; tick++)
        {
            Assert.Equal(tick / 60f, originalTrack.Times[tick]);
        }

        Assert.True(GbaMorphSceneAdapter.TryAdaptForNativePreview(document, source.DisplayName, 20,
            out var scene, out var reason, token), reason);

        Assert.NotNull(scene);
        AssertCopied(document, scene);
        AssertProvenance(scene, 13, 0, 20);
        Assert.Equal(234, scene.Meshes.SelectMany(mesh => mesh.Primitives).Sum(primitive => primitive.Indices.Count / 3));
        Assert.True(source.PrimaryReads > 0);
        Assert.True(source.CompanionReads > 0);
        Assert.False(source.Disposed);
        Assert.Equal(originalRecord, record);
        Assert.Equal(originalHash, SHA256.HashData(rom));
    }

    /// <summary>Creates an explicit portable parser-document contract without encoding a fake game ROM.</summary>
    /// <param name="defect">The optional rejected domain under test.</param>
    /// <returns>Two independent primitive-corner domains with literal target and key data.</returns>
    private static ModelDocument CreateDocument(string defect = "")
    {
        var document = new ModelDocument
        {
            Name = "GBA corners",
            SourceKind = ModelSourceKind.GbaModel,
            NativeSource = new GbaModelNativeSource([], [], 13, "Contract actor", 2),
            TriangleCount = 2
        };
        document.Scenes.Add(new ModelScene { Name = "scene", RootNodeIndices = { 0 } });
        document.Nodes.Add(new ModelNode { Name = "actor", MeshIndex = 0 });
        document.Materials.Add(new RenderMaterial
        {
            Name = "outfit",
            BaseColor = new Vector4(0.25f, 0.5f, 0.75f, 1),
            AlphaMode = defect == "alpha" ? ModelAlphaMode.Blend : ModelAlphaMode.Opaque,
            Unlit = true
        });
        var mesh = new ModelMesh { Name = "actor" };
        for (var primitive = 0; primitive < 2; primitive++)
        {
            var color = primitive == 0 ? new Vector4(1, 0, 0, 1) : new Vector4(0, 0, 1, 1);
            ModelMorphTarget[] targets =
            [
                new()
                {
                    Name = "pose_a",
                    PositionDeltas = primitive == 1 && defect == "target-length"
                        ? [Vector3.UnitZ, Vector3.UnitX]
                        : [Vector3.UnitZ, Vector3.UnitX, Vector3.UnitY]
                },
                new() { Name = "pose_b", PositionDeltas = [new Vector3(0, -2, 0), new Vector3(0, 0, 4), new Vector3(-3, 0, 0)] }
            ];
            var lastIndex = defect == "index" ? 99 : 0;
            mesh.Primitives.Add(new ModelPrimitive
            {
                Name = "corners_" + primitive,
                MaterialIndex = 0,
                Vertices =
                [
                    new(Vector3.Zero, Vector3.UnitZ, color, new Vector2(primitive, 0)),
                    new(Vector3.UnitX, Vector3.UnitZ, color, new Vector2(1, 0)),
                    new(Vector3.UnitY, Vector3.UnitZ, color, new Vector2(0, 1))
                ],
                Indices = primitive == 0 ? [0, 1, 2] : [2, 1, lastIndex],
                MorphTargets = primitive == 1 && defect == "morph-count" ? [targets[0]] : targets
            });
        }
        document.Meshes.Add(mesh);
        document.Animations.Add(new ModelAnimation
        {
            Name = "clip 20",
            MorphChannel = new ModelMorphChannel
            {
                MeshIndex = 0,
                TargetCount = 2,
                Times = defect == "clock" ? [0, 2 / 60f, 1 / 60f] : [0, 1 / 60f, 2 / 60f],
                Weights = [0, 0, 1, 0, 0, 1]
            }
        });
        return document;
    }

    /// <summary>Checks every source corner and morph element alongside exact track values and declared playback timing.</summary>
    /// <param name="document">The complete unchanged parser document.</param>
    /// <param name="scene">The independently owned Shared representation.</param>
    private static void AssertCopied(ModelDocument document, SharedModelDocument scene)
    {
        Assert.Equal(document.Name, scene.Name);
        var mesh = Assert.Single(scene.Meshes);
        Assert.Equal(document.Meshes[0].Primitives.Count, mesh.Primitives.Count);
        for (var index = 0; index < mesh.Primitives.Count; index++)
        {
            var expected = document.Meshes[0].Primitives[index];
            var actual = mesh.Primitives[index];
            Assert.Equal(expected.Name, actual.Name);
            Assert.Equal(expected.Indices, actual.Indices);
            Assert.Equal(expected.Vertices.Length, actual.Vertices.Count);
            for (var corner = 0; corner < actual.Vertices.Count; corner++)
            {
                Assert.Equal(expected.Vertices[corner].Position, actual.Vertices[corner].Position);
                Assert.Equal(expected.Vertices[corner].Normal, actual.Vertices[corner].Normal);
                Assert.Equal(expected.Vertices[corner].Color, actual.Vertices[corner].Color);
                Assert.Equal(expected.Vertices[corner].TexCoord, actual.Vertices[corner].TexCoord);
            }
            Assert.NotNull(expected.MorphTargets);
            Assert.Equal(expected.MorphTargets.Count, actual.MorphTargets.Count);
            for (var target = 0; target < actual.MorphTargets.Count; target++)
            {
                Assert.Equal(expected.MorphTargets[target].Name, actual.MorphTargets[target].Name);
                Assert.Equal(expected.MorphTargets[target].PositionDeltas, actual.MorphTargets[target].PositionDeltas);
            }
        }
        Assert.Equal(document.Materials.Select(material => material.BaseColor), scene.Materials.Select(material => material.BaseColor));
        Assert.All(scene.Materials, material =>
        {
            Assert.True(material.Unlit);
            Assert.Null(material.Texture);
            Assert.Equal(SceneAlphaMode.Opaque, material.AlphaMode);
        });
        var animation = Assert.Single(scene.Animations);
        var sourceAnimation = Assert.Single(document.Animations);
        var sourceTrack = sourceAnimation.MorphChannel;
        Assert.NotNull(sourceTrack);
        var track = Assert.Single(animation.MorphTracks);
        Assert.Equal(0, track.NodeIndex);
        Assert.Equal(sourceTrack.TargetCount, track.TargetCount);
        Assert.Equal(sourceTrack.Times, track.Times);
        Assert.Equal(sourceTrack.Weights, track.Weights);
        Assert.Equal(SceneInterpolation.Linear, track.Interpolation);
        Assert.Equal(sourceTrack.Times[^1], animation.DurationSeconds);
        Assert.NotNull(animation.Timing);
        Assert.Equal(60d, animation.Timing.FramesPerSecond);
        Assert.Equal(SceneValueProvenance.Assumed, animation.Timing.Provenance);
        Assert.Equal(TimingEvidence, animation.Timing.Evidence);
    }

    /// <summary>Checks original appearance and clip identities without inferring source rate or coordinate conversion anew.</summary>
    /// <param name="scene">The admitted Shared scene.</param>
    /// <param name="character">The original character record index.</param>
    /// <param name="outfit">The resolved original outfit.</param>
    /// <param name="clip">The selected original clip index.</param>
    private static void AssertProvenance(SharedModelDocument scene, int character, int outfit, int clip)
    {
        Assert.NotNull(scene.ExtrasJson);
        using var extras = JsonDocument.Parse(scene.ExtrasJson);
        Assert.Equal(character, extras.RootElement.GetProperty("neversoftGbaCharacterIndex").GetInt32());
        Assert.Equal(outfit, extras.RootElement.GetProperty("neversoftGbaOutfit").GetInt32());
        Assert.Equal(clip, extras.RootElement.GetProperty("neversoftGbaClipIndex").GetInt32());
        Assert.False(string.IsNullOrWhiteSpace(extras.RootElement.GetProperty("neversoftGbaCoordinatePolicy").GetString()));
    }

    /// <summary>States the existing source writer's right-handed coordinate mapping explicitly for masked-face counting.</summary>
    /// <param name="source">One original signed model-unit vertex.</param>
    /// <returns>The existing doubled (x,z,-y) parser-document position.</returns>
    private static Vector3 ToDocumentPosition(sbyte[] source) => new(source[0] * 2, source[2] * 2, -source[1] * 2);
}
