using System.IO.Compression;
using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class DhjAnimationCorpusTests(TestPaths paths)
{
    [CorpusFact]
    public void AllOrdinaryAnimatedBindingsMatchCompleteFieldsHistoriesAndIndependentPoses()
    {
        using var golden =
            JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, "DhjAnimationPoses.json")));
        var root = golden.RootElement;
        var package = root.GetProperty("packageSha256").GetString()!;
        var input = MobileCorpus.Package(paths.SampleBuildsDir, package,
            Path.Combine("Tony Hawk's Downhill Jam (J2ME - Variants)", "Variants", package));
        Assert.SkipWhen(!File.Exists(input), "Imported DHJ corpus unavailable.");
        Assert.Equal(package, Hash(File.ReadAllBytes(input)));
        using var archive = ZipFile.OpenRead(input);
        var options = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        var bindings = 0;
        var poses = 0;
        var updates = 0;
        foreach (var row in root.GetProperty("bindings").EnumerateArray())
        {
            var modelBytes = Read(row.GetProperty("modelMember").GetString()!);
            var actionBytes = Read(row.GetProperty("actionMember").GetString()!);
            Assert.Equal(row.GetProperty("modelSha256").GetString(), Hash(modelBytes));
            Assert.Equal(row.GetProperty("actionSha256").GetString(), Hash(actionBytes));
            var model = MascotCapsuleModel.Parse(modelBytes, TestContext.Current.CancellationToken);
            var action = MascotCapsuleActionTable.Parse(actionBytes, TestContext.Current.CancellationToken);
            var ticks = row.GetProperty("ticks").EnumerateArray().Select(tick => tick.GetInt64()).ToArray();
            var timeline = DhjAnimationTimeline.Create(action.Actions[0].FrameCount,
                row.GetProperty("caller").GetString()!, ticks,
                token: TestContext.Current.CancellationToken);
            Same("model", model);
            Same("action", action);
            Same("timeline", timeline);
            foreach (var sample in row.GetProperty("poses").EnumerateArray())
            {
                var frame = sample.GetProperty("frame").GetInt32();
                var transforms = model.BuildPosedBoneTransforms(action.Evaluate(0, frame));
                var positions = sample.GetProperty("positionsFloat64Base64").GetBytesFromBase64();
                var normals = sample.GetProperty("normalsFloat64Base64").GetBytesFromBase64();
                Assert.Equal(model.Vertices.Length * 24, positions.Length);
                Assert.Equal(model.Normals.Length * 24, normals.Length);
                for (var i = 0; i < model.Bones.Length; i++)
                {
                    var bone = model.Bones[i];
                    for (var vertex = bone.VertexStart; vertex < bone.VertexStart + bone.VertexCount; vertex++)
                    {
                        Compare(Vector3.Transform(model.Vertices[vertex].ToVector3(), transforms[i]), positions, vertex,
                            0.01);
                        if (model.Normals.Length != 0)
                        {
                            Compare(Vector3.TransformNormal(model.Normals[vertex].ToVector3(), transforms[i]), normals,
                                vertex, 0.002);
                        }
                    }
                }

                Assert.Equal(sample.GetProperty("patternMask").GetUInt32(), action.PatternAt(0, frame));
                var document = MascotCapsuleGeometryWriter.BuildPosedDocument(model, action, 0, frame, "reference",
                    token: TestContext.Current.CancellationToken);
                Assert.Equal(sample.GetProperty("visibleTriangles").GetInt32(), document.TriangleCount);
                poses++;
            }

            bindings++;
            updates += timeline.Updates.Count;

            void Same<T>(string name, T value)
            {
                var expected = JsonNode.Parse(row.GetProperty(name).GetRawText());
                Assert.True(JsonNode.DeepEquals(expected, JsonSerializer.SerializeToNode(value, options)),
                    row.GetProperty("modelMember").GetString() + ": " + name);
            }
        }

        Assert.Equal((13, 104, 44), (bindings, updates, poses));

        byte[] Read(string member)
        {
            using var stream = archive.GetEntry(member)!.Open();
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            return buffer.ToArray();
        }
    }

    private static string Hash(byte[] bytes)
    {
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    private static void Compare(Vector3 actual, byte[] expected, int index, double tolerance)
    {
        Assert.InRange(Math.Abs(actual.X - BitConverter.ToDouble(expected, index * 24)), 0, tolerance);
        Assert.InRange(Math.Abs(actual.Y - BitConverter.ToDouble(expected, index * 24 + 8)), 0, tolerance);
        Assert.InRange(Math.Abs(actual.Z - BitConverter.ToDouble(expected, index * 24 + 16)), 0, tolerance);
    }
}