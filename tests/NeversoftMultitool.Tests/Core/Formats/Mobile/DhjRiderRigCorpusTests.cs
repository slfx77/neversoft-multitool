// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.Numerics;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Mobile;
using Slfx77.Multitool.Core.Models;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class DhjRiderRigCorpusTests(TestPaths paths)
{
    [CorpusFact]
    public void JointLocalRigsMatchIndependentSourcePosesAtKeysAndBetweenKeys()
    {
        using var golden =
            JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, "DhjAnimationPoses.json")));
        var expected = golden.RootElement;
        var package = expected.GetProperty("packageSha256").GetString()!;
        var input = MobileCorpus.Package(paths.SampleBuildsDir, package,
            Path.Combine("Tony Hawk's Downhill Jam (J2ME - Variants)", "Variants", package));
        Assert.SkipWhen(!File.Exists(input), "Imported DHJ corpus unavailable.");
        Verify(input, expected, TestContext.Current.CancellationToken);
    }

    internal static void Verify(string input, JsonElement expected, CancellationToken token)
    {
        using var catalog = DhjLevelCatalog.TryOpen(input, token);
        Assert.NotNull(catalog);
        Assert.Equal(5, catalog.Riders.Count);
        var sourceBindings = expected.GetProperty("bindings").EnumerateArray()
            .Where(entry => entry.GetProperty("caller").GetString() == "rider")
            .ToDictionary(entry => entry.GetProperty("modelMember").GetString()!, StringComparer.Ordinal);

        foreach (var rider in catalog.Riders)
        {
            var samples = sourceBindings[rider.Member].GetProperty("poses");
            VerifyLoop(catalog, rider, samples, "tutorial", 0.016, token);
            VerifyLoop(catalog, rider, samples, "race", 0.018, token);
        }
    }

    private static void VerifyLoop(DhjLevelCatalog catalog, DhjHandsetRider rider, JsonElement samples,
        string loop, double secondsPerFrame, CancellationToken token)
    {
        var rig = catalog.BuildRiderRig(rider, loop, 0, null, token);
        var skin = Assert.Single(rig.Skins);
        Assert.Equal(SceneSkinBindMode.JointLocalIdentity, skin.BindMode);
        Assert.Equal(28, skin.JointNodeIndices.Count);
        Assert.Empty(skin.InverseBindMatrices);
        Assert.Single(rig.Meshes);
        var clip = Assert.Single(rig.Animations);
        Assert.InRange(clip.DurationSeconds!.Value, (float)(rider.FrameCount * secondsPerFrame) - 0.00001f,
            (float)(rider.FrameCount * secondsPerFrame) + 0.00001f);
        Assert.All(clip.TransformTracks, track => Assert.Equal(SceneInterpolation.Step, track.Interpolation));

        // The pinned evaluator admits joint-local binds and source point maps through separate entry points.
        // Evaluate the same joint-local geometry while retaining the correspondence on the original document.
        var posePrimitives = rig.Meshes[0].Primitives.Select(primitive => new ScenePrimitive(primitive.Name,
            primitive.Vertices, primitive.Indices, primitive.MaterialIndex, skinInfluences: primitive.SkinInfluences));
        var poseDocument = new ModelDocument(rig.SourceFormat, rig.Name, rig.Scenes, rig.Nodes,
            [new SceneMesh(rig.Name, posePrimitives)], rig.Materials, rig.Images, rig.Samplers,
            rig.Animations, skins: rig.Skins);
        var evaluator = ScenePoseEvaluator.CreateSourceSpace(poseDocument, token);
        var pose = evaluator.CreateWorkspace(0, token);
        foreach (var sample in samples.EnumerateArray())
        {
            var frame = sample.GetProperty("frame").GetInt32();
            var positions = sample.GetProperty("positionsFloat64Base64").GetBytesFromBase64();
            var normals = sample.GetProperty("normalsFloat64Base64").GetBytesFromBase64();
            var triangleCount = sample.GetProperty("visibleTriangles").GetInt32();
            Assert.Equal(triangleCount, rig.Meshes[0].Primitives.Sum(primitive => primitive.Indices.Count / 3));
            VerifyAt((float)(frame * secondsPerFrame));
            if (frame < rider.FrameCount)
            {
                VerifyAt((float)((frame + 0.5) * secondsPerFrame));
            }

            void VerifyAt(float time)
            {
                evaluator.EvaluateClip(pose, 0, time, token);
                var matrices = pose.GetSkinMatrices(0).Span;
                for (var instance = 0; instance < pose.Instances.Count; instance++)
                {
                    var primitive = rig.Meshes[0].Primitives[pose.Instances[instance].PrimitiveIndex];
                    var pointIndices = primitive.PointIndices!.Values;
                    var influences = primitive.SkinInfluences!;
                    Assert.Equal(1, influences.InfluencesPerVertex);
                    var posed = pose.GetWorldPositions(instance).Span;
                    for (var corner = 0; corner < posed.Length; corner++)
                    {
                        var point = pointIndices[corner];
                        Assert.InRange(Vector3.Distance(posed[corner], ReadVector(positions, point)), 0, 0.01f);
                        var joint = matrices[influences.JointIndices[corner]];
                        var actual = Vector3.Normalize(Vector3.TransformNormal(primitive.Vertices[corner].Normal, joint));
                        var expectedNormal = Vector3.Normalize(ReadVector(normals, point));
                        Assert.InRange(Vector3.Distance(actual, expectedNormal), 0, 0.00004f);
                    }
                }
            }
        }
    }

    private static Vector3 ReadVector(ReadOnlySpan<byte> values, int index)
    {
        var bytes = values[(index * 24)..];
        return new Vector3((float)BinaryPrimitives.ReadDoubleLittleEndian(bytes),
            (float)BinaryPrimitives.ReadDoubleLittleEndian(bytes[8..]),
            (float)BinaryPrimitives.ReadDoubleLittleEndian(bytes[16..]));
    }
}
