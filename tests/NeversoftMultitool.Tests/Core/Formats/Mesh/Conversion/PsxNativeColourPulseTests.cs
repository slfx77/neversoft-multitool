// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.Core.Presentation;
using ModelDocument = NeversoftMultitool.Core.Formats.Mesh.Conversion.ModelDocument;
using SharedModelDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Checks the authored pulse playhead independently of material identity and geometry animation.</summary>
public sealed class PsxNativeColourPulseTests
{
    private static readonly Vector4 Red = new(1, 0, 0, 1);
    private static readonly Vector4 Green = new(0, 1, 0, 1);
    private static readonly Vector4 Blue = new(0, 0, 1, 1);

    /// <summary>
    ///     The initial key is green, already ten frames into its twenty-frame interval. The expected colours are
    ///     display-domain lerps of the keys, linearized, as every consumer draws a v6 channel.
    /// </summary>
    [Theory]
    [InlineData(0, 0, .5f, .5f)]
    [InlineData(10, 0, 0, 1)]
    [InlineData(20, 1, 0, 0)]
    [InlineData(35, .5f, .5f, 0)]
    [InlineData(60, 0, .5f, .5f)]
    [InlineData(60020, 1, 0, 0)]
    public void InitialKeyAccumulatorIntervalsAndLateSeekKeepAuthoredPhase(int frame, float r, float g, float b)
    {
        var channel = Channel([Red, Green, Blue], [30, 20, 10], key: 1, accumulator: 10);
        var pulses = Read(Fixture([channel], [1, 0, 1]));
        AssertNear(Linear(r, g, b), pulses.Sample(1, frame / 60.0, Vector4.Zero));
    }

    /// <summary>
    ///     The engine passes a zero-interval key through in the same tick: from green (interval 0) the walk moves
    ///     straight on to blue, 7 of its 10 frames toward red (1234 s is a whole number of 40-frame cycles).
    /// </summary>
    [Fact]
    public void ZeroIntervalKeyIsPassedThroughNotHeld()
    {
        var channel = Channel([Red, Green, Blue], [30, 0, 10], key: 1, accumulator: 7);
        var pulses = Read(Fixture([channel], [1, 0, 1]));
        AssertNear(Linear(.7f, 0, .3f), pulses.Sample(1, 1234, Vector4.Zero));
        AssertNear(Linear(.7f, 0, .3f), pulses.Sample(1, 0, Vector4.Zero));
    }

    /// <summary>
    ///     Spider-Man PC lerps the key bytes before its gamma table (SpideyPC.exe 0x00476790). One frame into a
    ///     three-frame interval from red to blue that is the byte colour (170, 0, 85), and the sample is that colour
    ///     linearized, (0.402, 0, 0.091), not the (0.667, 0, 0.333) a lerp of the linear keys gives. Two keys of a
    ///     dim colour, (200, 160, 120) to (190, 170, 110), follow the same rule.
    /// </summary>
    [Fact]
    public void MidIntervalSampleIsTheDisplayDomainLerpOfTheKeys()
    {
        var dimFrom = Linear(200f / 255, 160f / 255, 120f / 255);
        var dimTo = Linear(190f / 255, 170f / 255, 110f / 255);
        var pulses = Read(Fixture([Channel([Red, Blue], [3, 3]), Channel([dimFrom, dimTo], [3, 3])], [1, 0, 2]));

        var sample = pulses.Sample(1, 1 / 60.0, Vector4.Zero);

        AssertNear(Linear(170f / 255, 0, 85f / 255), sample);
        Assert.True(Vector4.Distance(Vector4.Lerp(Red, Blue, 1f / 3), sample) > .3f);
        AssertNear(Linear(590f / 3 / 255, 490f / 3 / 255, 350f / 3 / 255), pulses.Sample(2, 1 / 60.0, Vector4.Zero));
    }

    /// <summary>A channel whose intervals are all zero (a hang in the engine) holds its initial key without dividing by zero.</summary>
    [Fact]
    public void ZeroCycleHoldsTheInitialKey()
    {
        var channel = Channel([Red, Green, Blue], [0, 0, 0], key: 1, accumulator: 7);
        var pulses = Read(Fixture([channel], [1, 0, 1]));
        Assert.Equal(Green, pulses.Sample(1, 1234, Vector4.Zero));
    }

    /// <summary>The existing viewer resets its surface clock at 2^20 frames, independently of channel periods.</summary>
    [Fact]
    public void SurfaceFrameWrapAndSubframeFloorAreExplicit()
    {
        Assert.Equal(0u, PsxNativeColourPulse.FrameAtTime(.99 / 60));
        Assert.Equal(1u, PsxNativeColourPulse.FrameAtTime(1.01 / 60));
        Assert.Equal(30u, PsxNativeColourPulse.FrameAtTime((PsxNativeColourPulse.FramePeriod + 30.0) / 60));
        var pulses = Read(Fixture([Channel([Red, Blue], [45, 15])], [1, 0, 1]));
        AssertNear(Linear(1f / 3, 0, 2f / 3),
            pulses.Sample(1, (PsxNativeColourPulse.FramePeriod + 30.0) / 60, Vector4.Zero));
    }

    /// <summary>Invalid presentation clocks never turn into unchecked shader indices.</summary>
    [Theory]
    [InlineData(-1)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.MaxValue)]
    public void InvalidTimeIsRefused(double seconds) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => PsxNativeColourPulse.FrameAtTime(seconds));

    /// <summary>Two channels on one primitive retain independent corners while channel zero remains static.</summary>
    [Fact]
    public void CopiedChannelsRemainIndependentOfMaterialAndMutableSource()
    {
        Vector4[] firstKeys = [Red, Blue];
        byte[] firstIntervals = [60, 60];
        var source = Fixture([Channel(firstKeys, firstIntervals), Channel([Green, Red], [120, 120])]);
        var original = source.Meshes[0].Primitives[0];
        var positions = original.Vertices.Select(static vertex => vertex.Position).ToArray();
        Assert.True(PsxV6StaticSceneAdapter.TryAdaptForNativePreview(source, "fixture:original", out var scene,
            out var reason, TestContext.Current.CancellationToken), reason);
        var primitive = Assert.Single(Assert.Single(scene.Meshes).Primitives);
        Assert.Equal(original.Indices, primitive.Indices);
        Assert.Equal(positions, primitive.Vertices.Select(static vertex => vertex.Position));
        Assert.Equal(new byte[] { 1, 0, 2 }, primitive.Attributes[1].CopyContent());
        Assert.Equal(PsxNativeColourPulse.Semantic, primitive.Attributes[1].Semantic);
        Assert.Equal(0, primitive.MaterialIndex);
        var pulses = Assert.IsType<PsxNativeColourPulse>(PsxNativeColourPulse.ReadScene(scene));
        AssertNear(Linear(.5f, 0, .5f), pulses.Sample(1, .5, Vector4.One));
        AssertNear(Linear(.25f, .75f, 0), pulses.Sample(2, .5, Vector4.One));
        Assert.Equal(new Vector4(.2f, .3f, .4f, .5f), pulses.Sample(0, .5, new Vector4(.2f, .3f, .4f, .5f)));

        firstKeys[0] = Vector4.Zero;
        firstIntervals[0] = 0;
        original.Vertices[0] = original.Vertices[0] with { ColourPulseChannel = 255 };
        source.NativeMetadata.Clear();
        AssertNear(Red, pulses.Sample(1, 0, Vector4.Zero));
        Assert.Equal((byte)1, primitive.Attributes[1].GetTupleBytes(0)[0]);
        PsxV6StaticSceneAdapter.ValidateScene(scene, TestContext.Current.CancellationToken);
    }

    /// <summary>Native transport advances and seeks the effect clock without manufacturing authored geometry animation.</summary>
    [Fact]
    public void PresentationClockAdvancementSeekAndWrapLeaveGeometryAndExportSourceUnchanged()
    {
        var token = TestContext.Current.CancellationToken;
        var source = Fixture();
        Assert.True(PsxV6StaticSceneAdapter.TryAdaptForNativePreview(source, "fixture", out var scene, out var reason, token), reason);
        var clip = Assert.Single(scene.Animations);
        Assert.Equal("Surface colors", clip.Name);
        Assert.Null(clip.Timing); // Viewer cadence is not an authored source FPS claim.
        Assert.Empty(clip.TransformTracks);
        Assert.Empty(clip.MatrixTracks);
        Assert.Empty(clip.MorphTracks);
        Assert.Empty(source.Animations);
        Assert.True(PsxV6SceneAdapter.TryAdapt(source, "fixture", out var structural, out reason, token), reason);
        Assert.Empty(structural.Animations); // A structural copy/export receives no presentation clip.

        var pulses = Assert.IsType<PsxNativeColourPulse>(PsxNativeColourPulse.ReadScene(scene));
        var evaluator = ScenePoseEvaluator.CreateRetainingSourceGeometry(scene, cancellationToken: token);
        var pose = evaluator.CreateWorkspace(0, cancellationToken: token);
        evaluator.EvaluateRest(pose, token);
        var originalPositions = pose.GetWorldPositions(0).ToArray();
        var timeline = new SceneAnimationTimeline(scene, [new SceneAnimationTimelineClip(0, clip.DurationSeconds, true)], token);
        var layers = new SceneAnimationLayer[1];
        double[] times = [0, .5, 1, .25, (PsxNativeColourPulse.FramePeriod + 30.0) / 60];
        Vector4[] colors = [Red, Linear(.5f, 0, .5f), Blue, Linear(.75f, 0, .25f), Linear(.5f, 0, .5f)];
        for (var index = 0; index < times.Length; index++)
        {
            timeline.Sample(times[index], layers, token);
            evaluator.EvaluateLayers(pose, layers, times[index], token);
            Assert.Equal(times[index], pose.PresentationTimeSeconds);
            Assert.Equal(originalPositions, pose.GetWorldPositions(0).ToArray());
            AssertNear(colors[index], pulses.Sample(1, pose.PresentationTimeSeconds, Vector4.One));
        }
        // The clip's single-sample path is the one used by the native play/pause/seek control.
        evaluator.EvaluateClip(pose, 0, .5f, .5, token);
        AssertNear(Linear(.5f, 0, .5f), pulses.Sample(1, pose.PresentationTimeSeconds, Vector4.One));
        Assert.Equal(originalPositions, pose.GetWorldPositions(0).ToArray());
    }

    /// <summary>Only the one transport descriptor is admitted; a clock label cannot hide authored animation.</summary>
    [Theory]
    [InlineData("missing")]
    [InlineData("duplicate")]
    [InlineData("transform")]
    [InlineData("duration")]
    [InlineData("clock")]
    [InlineData("metadata")]
    public void PresentationClockCannotAdmitOtherAnimation(string defect)
    {
        Assert.True(PsxV6StaticSceneAdapter.TryAdaptForNativePreview(Fixture(), "fixture", out var scene, out var reason), reason);
        var original = scene.Animations[0];
        var changed = new SceneAnimation(original.Name, [],
            extrasJson: defect == "metadata" ? null : original.ExtrasJson,
            transformTracks: defect == "transform"
                ? [new SceneTransformTrack(0, SceneTransformProperty.Translation, [0f], [0f, 0f, 0f])] : null,
            durationSeconds: defect == "duration" ? 10 : original.DurationSeconds,
            clock: defect == "clock" ? new SceneAnimationClock(2, 0, 0, original.DurationSeconds!.Value, SceneAnimationCycle.Loop) : original.Clock);
        SceneAnimation[] clips = defect == "missing" ? Array.Empty<SceneAnimation>()
            : defect == "duplicate" ? new[] { original, original } : [changed];
        var rebuilt = Rebuild(scene, clips);
        Assert.Throws<InvalidDataException>(() => PsxV6StaticSceneAdapter.ValidateScene(rebuilt, TestContext.Current.CancellationToken));
    }

    /// <summary>Paused or advancing pulse captures retain acknowledged effect time; unrelated and layered clips refuse.</summary>
    [Fact]
    public void StillCaptureAcceptsOnlyRestOrTheExactSurfaceClock()
    {
        Assert.True(PsxV6StaticSceneAdapter.TryAdaptForNativePreview(Fixture(), "fixture", out var scene, out var reason), reason);
        var selected = Capture(0, .25f, .5);
        Assert.True(PsxNativeColourPulse.CanCapture(scene, selected));
        Assert.Equal(.5, selected.PresentationTimeSeconds);
        Assert.True(PsxNativeColourPulse.CanCapture(scene, Capture(null, 0, 0))); // Existing CLI default.
        Assert.True(PsxNativeColourPulse.CanCapture(scene, Capture(null, 0, .5, [])));
        Assert.False(PsxNativeColourPulse.CanCapture(scene, Capture(1, 0, 0)));
        Assert.False(PsxNativeColourPulse.CanCapture(scene, Capture(null, 0, .5, [new SceneAnimationLayer(0, .5f)])));
        var plain = new SharedModelDocument("fixture", "rest", scene.Scenes, scene.Nodes, scene.Meshes, scene.Materials);
        Assert.True(PsxNativeColourPulse.CanCapture(plain, Capture(null, 0, 0)));
        Assert.False(PsxNativeColourPulse.CanCapture(plain, Capture(0, 0, 0)));
        var unrelated = new SharedModelDocument("fixture", "animated", scene.Scenes, scene.Nodes, scene.Meshes,
            scene.Materials, animations: [new SceneAnimation("authored", [], durationSeconds: 1,
                clock: new SceneAnimationClock(1, 0, 0, 1, SceneAnimationCycle.Loop))]);
        Assert.False(PsxNativeColourPulse.CanCapture(unrelated, Capture(0, 0, 0)));
        Assert.False(PsxNativeColourPulse.CanCapture(unrelated, Capture(null, 0, 0)));
    }

    /// <summary>The packed byte addresses and IEEE values are checked independently from the HLSL decoder.</summary>
    [Fact]
    public void ImmutableGpuTableHasBoundedExactHeadersAndKeys()
    {
        var pulses = Read(Fixture([Channel([Red, Blue], [60, 60]), Channel([Green, Red], [20, 30], 1, 7)]));
        var bytes = pulses.CreateBuffer(TestContext.Current.CancellationToken);
        Assert.Equal(120, bytes.Length);
        uint[] firstHeader = [40, 2, 0, 0, 120];
        uint[] secondHeader = [80, 2, 1, 7, 50];
        for (var word = 0; word < 5; word++)
        {
            Assert.Equal(firstHeader[word], BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(word * 4)));
            Assert.Equal(secondHeader[word], BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(20 + word * 4)));
        }
        Assert.Equal(1f, BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(40)));
        Assert.Equal(0f, BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(44)));
        Assert.Equal(0f, BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(48)));
        Assert.Equal(1f, BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(52)));
        Assert.Equal(60u, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(56)));
        Assert.Equal(1f, BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(84)));
        Assert.Equal(20u, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(96)));
    }

    /// <summary>Table shape and exact corner markers are required, rather than guessed from material labels.</summary>
    [Theory]
    [InlineData("missing-table")]
    [InlineData("duplicate-table")]
    [InlineData("missing-marker")]
    [InlineData("wrong-marker")]
    [InlineData("absent-channel")]
    [InlineData("negative-channel")]
    [InlineData("short-intervals")]
    [InlineData("nonfinite")]
    [InlineData("alpha")]
    [InlineData("packet-domain")]
    [InlineData("linear-interpolation")]
    [InlineData("too-many-keys")]
    [InlineData("too-many-channels")]
    public void IncompleteOrUnsupportedPulseDomainsRemainRefused(string defect)
    {
        var source = Fixture();
        var primitive = source.Meshes[0].Primitives[0];
        var channel = Channel([Red, Blue], [60, 60]);
        switch (defect)
        {
            case "missing-table": source.NativeMetadata.Clear(); break;
            case "duplicate-table": source.NativeMetadata.Add(source.NativeMetadata[0]); break;
            case "missing-marker": primitive.NativeMetadata.Clear(); break;
            case "wrong-marker": primitive.NativeMetadata[0] = new PsxColourPulseMetadata(1); break;
            case "absent-channel": primitive.Vertices[0] = primitive.Vertices[0] with { ColourPulseChannel = 3 }; break;
            case "negative-channel": primitive.Vertices[0] = primitive.Vertices[0] with { ColourPulseChannel = -1 }; break;
            case "short-intervals": channel = channel with { Intervals = [60] }; break;
            case "nonfinite": channel = Channel([new Vector4(float.NaN, 0, 0, 1)], [60]); break;
            case "alpha": channel = Channel([new Vector4(1, 0, 0, .5f)], [60]); break;
            case "packet-domain": channel = channel with { PacketKeys = [Blue, Red] }; break;
            // A channel other consumers lerp linearly would disagree with this route's display-domain lerp.
            case "linear-interpolation": channel = channel with { PortableDisplayInterpolation = false }; break;
            case "too-many-keys": channel = Channel(Enumerable.Repeat(Red, 257).ToArray(), new byte[257]); break;
            case "too-many-channels": source.NativeMetadata[0] = new PsxColourPulseTableMetadata(Enumerable.Repeat(channel, 256).ToArray()); break;
        }
        if (defect is "short-intervals" or "nonfinite" or "alpha" or "packet-domain" or "linear-interpolation"
            or "too-many-keys")
        {
            source.NativeMetadata[0] = new PsxColourPulseTableMetadata([channel, Channel([Green, Red], [60, 60])]);
        }
        Assert.False(PsxV6StaticSceneAdapter.TryAdaptForNativePreview(source, "fixture", out var scene,
            out var reason, TestContext.Current.CancellationToken));
        Assert.Null(scene);
        Assert.False(string.IsNullOrWhiteSpace(reason));
    }

    /// <summary>Color-pulse support does not admit the other observed complete-map domains.</summary>
    [Theory]
    [InlineData("sky")]
    [InlineData("blend")]
    [InlineData("visibility")]
    [InlineData("unknown-lighting")]
    [InlineData("draw-order")]
    public void WholeMapDomainsRemainExplicitlyRefused(string domain)
    {
        var source = Fixture();
        switch (domain)
        {
            case "sky": source.Meshes[0].Primitives[0].NativeMetadata.Add(new PsxSkyRenderMetadata(0, 2)); break;
            case "blend": source.Materials[0].AlphaMode = ModelAlphaMode.Blend; break;
            case "visibility": source.VisibilityGroups.Add(new ModelVisibilityGroup
                { Id = "alternate", Label = "alternate", DefaultEnabled = true, IsEnabled = true,
                    SourceReference = "fixture", Source = ModelVisibilityGroupSource.AlternateGeometry }); break;
            case "unknown-lighting":
                var primitive = source.Meshes[0].Primitives[0];
                primitive.Vertices[0] = primitive.Vertices[0] with { PsxDynamicLighting = null };
                break;
            case "draw-order": source.Meshes[0].Primitives[0].NativeMetadata.Add(new MeshDrawOrderMetadata(1, 0, 0)); break;
        }
        Assert.False(PsxV6StaticSceneAdapter.TryAdaptForNativePreview(source, "fixture", out var scene,
            out var reason, TestContext.Current.CancellationToken));
        Assert.Null(scene);
        Assert.False(string.IsNullOrWhiteSpace(reason));
    }

    /// <summary>The maximum retained table stays within the upload budget; cancellation preserves its token.</summary>
    [Fact]
    public void MaximumTableAndCancellationRemainBounded()
    {
        var channel = Channel(Enumerable.Repeat(Red, 256).ToArray(), Enumerable.Repeat((byte)255, 256).ToArray());
        var source = Fixture(Enumerable.Repeat(channel, 255).ToArray(), [255, 0, 1]);
        var pulses = Read(source);
        var bytes = pulses.CreateBuffer(TestContext.Current.CancellationToken);
        Assert.Equal((255 + 255 * 256) * 20, bytes.Length);
        Assert.True(bytes.Length <= PsxNativeColourPulse.MaximumBufferBytes);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var failure = Assert.Throws<OperationCanceledException>(() => pulses.CreateBuffer(cancellation.Token));
        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.Throws<OperationCanceledException>(() => PsxNativeColourPulse.TryReadSource(source, out _, out _, cancellation.Token));
    }

    /// <summary>A v6 channel as the writer publishes it: identical packet and portable keys, display-interpolated.</summary>
    private static ModelColourPulseChannel Channel(IReadOnlyList<Vector4> keys, IReadOnlyList<byte> intervals,
        byte key = 0, byte accumulator = 0) =>
        new(keys, keys, intervals, key, accumulator, PortableDisplayInterpolation: true);

    /// <summary>An opaque display-domain colour linearized with the writer's own transfer.</summary>
    private static Vector4 Linear(float r, float g, float b) =>
        PsxGeometryHelpers.DisplayRgbToLinear(new Vector4(r, g, b, 1));

    private static PsxNativeColourPulse Read(ModelDocument source)
    {
        Assert.True(PsxNativeColourPulse.TryReadSource(source, out var pulses, out var reason,
            TestContext.Current.CancellationToken), reason);
        return Assert.IsType<PsxNativeColourPulse>(pulses);
    }

    private static SharedModelDocument Rebuild(SharedModelDocument scene, IEnumerable<SceneAnimation> clips) =>
        new(scene.SourceFormat, scene.Name, scene.Scenes, scene.Nodes, scene.Meshes, scene.Materials, scene.Images,
            scene.Samplers, clips, sourceIdentity: scene.SourceIdentity, extrasJson: scene.ExtrasJson);

    private static SceneCaptureState Capture(int? clip, float clipTime, double presentationTime,
        IEnumerable<SceneAnimationLayer>? layers = null) => new(0, 64, 64,
        CameraPose.LookAt(new Vector3(0, 0, -2), Vector3.Zero, Vector3.UnitY),
        CameraLens.Perspective(MathF.PI / 3, .01f, 10), Vector3.Zero, Vector3.UnitY,
        new Vector3(.2f), .75f, false, clip, clipTime, presentationTime, layers);

    private static ModelDocument Fixture(IReadOnlyList<ModelColourPulseChannel>? channels = null, int[]? codes = null)
    {
        channels ??= [Channel([Red, Blue], [60, 60]), Channel([Green, Red], [120, 120])];
        codes ??= [1, 0, 2];
        var native = new PsxMeshFile { Version = 6, Objects = [], MeshNameHashes = [], TextureHashes = [], Meshes = [] };
        var document = new ModelDocument
        {
            Name = "pulse", SourceKind = ModelSourceKind.Psx,
            NativeSource = new PsxNativeSource(native, _ => throw new InvalidOperationException("No extra source read."), null)
        };
        document.NativeMetadata.Add(new PsxColourPulseTableMetadata(channels));
        document.Materials.Add(new RenderMaterial { Name = "one shared material" });
        var vertices = new[] { Vector3.Zero, Vector3.UnitX, Vector3.UnitY }
            .Select((position, index) => new ModelVertex(position, Vector3.UnitZ, Vector4.One, Vector2.Zero)
                { PsxDynamicLighting = false, ColourPulseChannel = codes[index] }).ToArray();
        var primitive = new ModelPrimitive { Name = "pulse", MaterialIndex = 0, Vertices = vertices, Indices = [0, 1, 2] };
        primitive.NativeMetadata.Add(new PsxColourPulseMetadata(codes.Count(static code => code != 0)));
        var mesh = new ModelMesh { Name = "pulse" };
        mesh.Primitives.Add(primitive);
        document.Meshes.Add(mesh);
        document.Nodes.Add(new ModelNode { Name = "pulse", MeshIndex = 0, Transform = Matrix4x4.Identity });
        var scene = new ModelScene { Name = "pulse" };
        scene.RootNodeIndices.Add(0);
        document.Scenes.Add(scene);
        return document;
    }

    private static void AssertNear(Vector4 expected, Vector4 actual) =>
        Assert.InRange(Vector4.Distance(expected, actual), 0, 0.000002f);
}
