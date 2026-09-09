using System.Buffers.Binary;
using System.Numerics;
using System.Text.Json;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.CLI;

public sealed class ZodiacModelPoseExportTests(TestPaths paths)
{
    [CorpusFact]
    public void EveryStaticModelUsesNativePositionsAndRecomputesFacetNormalsWithoutChangingUvOrMaterial()
    {
        foreach (var entry in ZodiacModelBank.Parse(ZodiacCorpus.ReadMember(paths, "modldata.lvc")))
        {
            var pose = ZodiacModelPose.TryCreate(entry.Model.Data)!;
            var vertices = pose.ReadGlbFrame(0).ToHashSet();
            var actual = ZodiacModelCommand.BuildDocument(entry.Model, null);
            var ordinary = new ModelDocument { Name = "ordinary" };
            var appearance = entry.Index == 0 ? ZodiacRiderAppearance.TryCreate(entry.Model.Data) : null;
            GbaThps4RiderGeometryWriter.Populate(ordinary, entry.Model,
                selectedFaces: appearance?.ReadSelectedFaces(entry.Model).Select(row => row.Face).ToArray());
            Assert.Equal(ordinary.TriangleCount, actual.TriangleCount);
            Assert.Equal(ordinary.Materials.Count, actual.Materials.Count);
            var mesh = Assert.Single(actual.Meshes);
            var old = Assert.Single(ordinary.Meshes);
            Assert.Equal(old.Primitives.Count, mesh.Primitives.Count);
            for (var part = 0; part < mesh.Primitives.Count; part++)
            {
                var primitive = mesh.Primitives[part];
                Assert.Equal(old.Primitives[part].Indices, primitive.Indices);
                Assert.Equal(old.Primitives[part].MaterialIndex, primitive.MaterialIndex);
                Assert.Equal(old.Primitives[part].Vertices.Select(v => v.TexCoord),
                    primitive.Vertices.Select(v => v.TexCoord));
                foreach (var vertex in primitive.Vertices)
                {
                    Assert.Contains(vertex.Position, vertices);
                }

                for (var i = 0; i < primitive.Indices.Length; i += 3)
                {
                    var a = primitive.Vertices[primitive.Indices[i]];
                    var b = primitive.Vertices[primitive.Indices[i + 1]];
                    var c = primitive.Vertices[primitive.Indices[i + 2]];
                    var normal = Vector3.Normalize(Vector3.Cross(b.Position - a.Position, c.Position - a.Position));
                    Assert.InRange(Vector3.Distance(normal, a.Normal), 0, 0.00001f);
                    Assert.Equal(a.Normal, b.Normal);
                    Assert.Equal(a.Normal, c.Normal);
                }
            }
        }
    }

    [CorpusFact]
    public void RiderMorphTargetsReconstructCorrectedRigidPosesAndAnchorMotion()
    {
        var model = ZodiacModelBank.Parse(ZodiacCorpus.ReadMember(paths, "modldata.lvc"))[0].Model;
        var pose = ZodiacModelPose.TryCreate(model.Data)!;
        var document = ZodiacModelCommand.BuildDocument(model, 0, 37);
        var mesh = Assert.Single(document.Meshes);
        var channel = Assert.Single(document.Animations).MorphChannel!;
        Assert.Equal(1f / 37, channel.Times[1]);
        var targetCount = 0;
        foreach (var primitive in mesh.Primitives)
        {
            foreach (var target in primitive.MorphTargets ?? [])
            {
                var frame = int.Parse(target.Name[(target.Name.LastIndexOf("_f", StringComparison.Ordinal) + 2)..]);
                var expected = pose.ReadGlbFrame(frame);
                for (var i = 0; i < primitive.Vertices.Length; i++)
                {
                    var actual = primitive.Vertices[i].Position + target.PositionDeltas[i];
                    Assert.Contains(expected, point => Vector3.Distance(point, actual) < 0.00002f);
                }

                targetCount++;
            }
        }

        Assert.True(targetCount > 0);
        var (bytes, _) = ModelExportService.BuildGlbBytes(document);
        Assert.NotNull(bytes);
        using var json =
            JsonDocument.Parse(bytes.AsMemory(20, BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(12, 4))));
        foreach (var primitive in json.RootElement.GetProperty("meshes")[0].GetProperty("primitives").EnumerateArray())
        {
            foreach (var target in primitive.GetProperty("targets").EnumerateArray())
            {
                Assert.True(target.TryGetProperty("POSITION", out _));
                Assert.False(target.TryGetProperty("NORMAL", out _)); // Explicit existing morph-lighting limitation.
            }
        }
    }

    [CorpusFact]
    public void ActualCommandManifestRetainsEveryRawFrameHeaderAndIdentifiesAppliedProfiles()
    {
        var root = Path.Combine(Path.GetTempPath(), "zodiac-native-pose-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var bank = ZodiacCorpus.ReadMember(paths, "modldata.lvc");
            var input = Path.Combine(root, "modldata.bin");
            var output = Path.Combine(root, "export");
            File.WriteAllBytes(input, bank);
            Assert.Equal(0, ZodiacModelCommand.Execute(input, output, token: TestContext.Current.CancellationToken));
            Assert.Equal(bank, File.ReadAllBytes(input));
            using var manifest =
                JsonDocument.Parse(File.ReadAllBytes(Path.Combine(output, "zodiac-model-manifest.json")));
            Assert.Equal(3, manifest.RootElement.GetProperty("schemaVersion").GetInt32());
            Assert.Equal(ZodiacModelPose.ArmImageSha256,
                manifest.RootElement.GetProperty("nativePoseArmSha256").GetString());
            Assert.Contains("position deltas only", manifest.RootElement.GetProperty("normalPolicy").GetString());
            var models = ZodiacModelBank.Parse(bank);
            foreach (var row in manifest.RootElement.GetProperty("models").EnumerateArray())
            {
                var model = models[row.GetProperty("index").GetInt32()].Model;
                Assert.True(row.GetProperty("nativePoseApplied").GetBoolean());
                var headers = row.GetProperty("rawFrameHeaders").GetBytesFromBase64();
                Assert.Equal(model.FrameCount * 4, headers.Length);
                for (var frame = 0; frame < model.FrameCount; frame++)
                {
                    Assert.Equal(model.Data.AsSpan(model.PoseOffset + frame * model.FrameStride, 4).ToArray(),
                        headers.AsSpan(frame * 4, 4).ToArray());
                }
            }

            Assert.Equal(6, Directory.GetFiles(output, "*.glb").Length);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }
}