using System.IO.Compression;
using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class MascotCapsuleActionCorpusTests(TestPaths paths)
{
    [CorpusFact]
    public void EveryActionFieldAndFiftySixComposedPosesMatchIndependentReference()
    {
        using var golden =
            JsonDocument.Parse(File.ReadAllText(Path.Combine(paths.GoldenFilesDir!, "MascotCapsuleActions.json")));
        var package = golden.RootElement.GetProperty("packageSha256").GetString()!;
        var input = MobileCorpus.Package(paths.SampleBuildsDir, package,
            Path.Combine("Tony Hawk's Downhill Jam (J2ME - Variants)", "Variants", package));
        Assert.SkipWhen(!File.Exists(input), "Imported Downhill Jam corpus unavailable.");
        Assert.Equal(package, Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(input))));
        using var archive = ZipFile.OpenRead(input);
        var tables = 0;
        var poses = 0;
        var keys = 0;
        foreach (var expected in golden.RootElement.GetProperty("actions").EnumerateArray())
        {
            var bytes = Read(expected.GetProperty("member").GetString()!);
            Assert.Equal(expected.GetProperty("sha256").GetString(), Convert.ToHexStringLower(SHA256.HashData(bytes)));
            var table = MascotCapsuleActionTable.Parse(bytes);
            var data = expected.GetProperty("data");
            Assert.Equal(data.GetProperty("boneCount").GetInt32(), table.BoneCount);
            Assert.Equal(data.GetProperty("declaredDataSize").GetUInt32(), table.DeclaredDataSize);
            Assert.Equal(Ints(data.GetProperty("transformCounts")), table.TransformCounts.Select(value => (int)value));
            Assert.Equal(data.GetProperty("footer").GetProperty("offset").GetInt32(), table.FooterOffset);
            Assert.Equal(data.GetProperty("footer").GetProperty("hex").GetString(),
                Convert.ToHexStringLower(table.Footer));
            var expectedAction = Assert.Single(data.GetProperty("actions").EnumerateArray());
            var action = Assert.Single(table.Actions);
            Assert.Equal(expectedAction.GetProperty("frameCount").GetInt32(), action.FrameCount);
            var expectedBones = expectedAction.GetProperty("bones").EnumerateArray().ToArray();
            Assert.Equal(expectedBones.Length, action.Bones.Length);
            for (var i = 0; i < expectedBones.Length; i++)
            {
                var reference = expectedBones[i];
                var bone = action.Bones[i];
                Assert.Equal(reference.GetProperty("offset").GetInt32(), bone.Offset);
                Assert.Equal(reference.GetProperty("type").GetByte(), bone.Type);
                Shorts(reference, "affineRaw", bone.AffineRaw);
                Shorts(reference, "translationConstant", bone.TranslationConstant);
                Assert.Equal(reference.TryGetProperty("rollConstant", out var roll) ? roll.GetInt16() : null,
                    bone.RollConstant);
                Track(reference, "translation", bone.Translation);
                Track(reference, "scale", bone.Scale);
                Track(reference, "rotationAxis", bone.RotationAxis);
                Track(reference, "roll", bone.Roll);
            }

            var dynamic = expectedAction.GetProperty("dynamic").EnumerateArray().ToArray();
            Assert.Equal(dynamic.Length, action.DynamicPatterns.Length);
            for (var i = 0; i < dynamic.Length; i++)
            {
                Assert.Equal((dynamic[i][0].GetInt32(), dynamic[i][1].GetUInt32()),
                    (action.DynamicPatterns[i].Frame, action.DynamicPatterns[i].Mask));
            }

            var modelBytes = Read(expected.GetProperty("modelMember").GetString()!);
            Assert.Equal(expected.GetProperty("modelSha256").GetString(),
                Convert.ToHexStringLower(SHA256.HashData(modelBytes)));
            var model = MascotCapsuleModel.Parse(modelBytes);
            foreach (var sample in expected.GetProperty("poses").EnumerateArray())
            {
                var frame = sample.GetProperty("frame").GetDouble();
                var matrices = table.Evaluate(0, frame);
                var world = new Matrix4x4[model.Bones.Length];
                Assert.Equal(sample.GetProperty("patternMask").GetUInt32(), table.PatternAt(0, frame));
                var expectedPositions =
                    Convert.FromBase64String(sample.GetProperty("positionsFloat64Base64").GetString()!);
                var expectedNormals = Convert.FromBase64String(sample.GetProperty("normalsFloat64Base64").GetString()!);
                for (var i = 0; i < model.Bones.Length; i++)
                {
                    var bone = model.Bones[i];
                    var raw = bone.AffineRaw;
                    var local = new Matrix4x4(raw[0] / 4096f, raw[4] / 4096f, raw[8] / 4096f, 0,
                        raw[1] / 4096f, raw[5] / 4096f, raw[9] / 4096f, 0,
                        raw[2] / 4096f, raw[6] / 4096f, raw[10] / 4096f, 0, raw[3], raw[7], raw[11], 1);
                    world[i] = matrices[i] * local * (bone.Parent < 0 ? Matrix4x4.Identity : world[bone.Parent]);
                    for (var v = bone.VertexStart; v < bone.VertexStart + bone.VertexCount; v++)
                    {
                        Compare(Vector3.Transform(model.Vertices[v].ToVector3(), world[i]), expectedPositions, v,
                            0.01f);
                        if (model.Normals.Length != 0)
                        {
                            Compare(Vector3.TransformNormal(model.Normals[v].ToVector3(), world[i]), expectedNormals, v,
                                0.002f);
                        }
                    }
                }

                poses++;
            }

            tables++;
        }

        Assert.Equal((14, 56, 47987), (tables, poses, keys));

        byte[] Read(string member)
        {
            var entry = archive.GetEntry(member)!;
            Assert.InRange(entry.Length, 1, MascotCapsuleActionTable.MaximumBytes);
            using var stream = entry.Open();
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            return buffer.ToArray();
        }

        void Track(JsonElement expected, string name, MascotCapsuleActionTable.Key[]? actual)
        {
            if (!expected.TryGetProperty(name, out var field))
            {
                Assert.Null(actual);
                return;
            }

            Assert.NotNull(actual);
            var rows = field.EnumerateArray().ToArray();
            Assert.Equal(rows.Length, actual.Length);
            for (var i = 0; i < rows.Length; i++)
            {
                var row = Ints(rows[i]);
                Assert.Equal(row[0], actual[i].Frame);
                Assert.Equal(row.Skip(1), actual[i].Values.Select(value => (int)value));
                keys++;
            }
        }
    }

    private static int[] Ints(JsonElement field)
    {
        return field.EnumerateArray().Select(value => value.GetInt32()).ToArray();
    }

    private static void Shorts(JsonElement expected, string name, short[]? actual)
    {
        if (!expected.TryGetProperty(name, out var field))
        {
            Assert.Null(actual);
            return;
        }

        Assert.NotNull(actual);
        Assert.Equal(Ints(field), actual.Select(value => (int)value));
    }

    private static void Compare(Vector3 actual, byte[] expected, int vertex, float tolerance)
    {
        var x = BitConverter.ToDouble(expected, vertex * 24);
        var y = BitConverter.ToDouble(expected, vertex * 24 + 8);
        var z = BitConverter.ToDouble(expected, vertex * 24 + 16);
        Assert.InRange(Math.Abs(actual.X - x), 0, tolerance);
        Assert.InRange(Math.Abs(actual.Y - y), 0, tolerance);
        Assert.InRange(Math.Abs(actual.Z - z), 0, tolerance);
    }
}