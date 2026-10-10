using System.IO.Compression;
using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class MascotCapsuleModelCorpusTests(TestPaths paths)
{
    [CorpusFact]
    public void All256ModelsMatchEveryRawFieldAndIndependentStaticPose()
    {
        using var golden =
            JsonDocument.Parse(File.ReadAllText(Path.Combine(paths.GoldenFilesDir!, "MascotCapsuleModels.json")));
        var package = golden.RootElement.GetProperty("packageSha256").GetString()!;
        var input = MobileCorpus.Package(paths.SampleBuildsDir, package,
            Path.Combine("Tony Hawk's Downhill Jam (J2ME - Variants)", "Variants", package));
        Assert.SkipWhen(!File.Exists(input), "Imported Downhill Jam corpus unavailable.");
        Assert.Equal(package, Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(input))));
        using var archive = ZipFile.OpenRead(input);
        var count = 0;
        var vertices = 0;
        var polygons = 0;
        foreach (var expected in golden.RootElement.GetProperty("models").EnumerateArray())
        {
            var entry = archive.GetEntry(expected.GetProperty("member").GetString()!)!;
            Assert.InRange(entry.Length, 1, MascotCapsuleModel.MaximumFileSize);
            using var source = entry.Open();
            using var buffer = new MemoryStream();
            source.CopyTo(buffer);
            var bytes = buffer.ToArray();
            Assert.Equal(expected.GetProperty("bytes").GetInt32(), bytes.Length);
            Assert.Equal(expected.GetProperty("sha256").GetString(), Convert.ToHexStringLower(SHA256.HashData(bytes)));
            var model = MascotCapsuleModel.Parse(bytes);
            Assert.Equal(expected.GetProperty("fieldsSha256").GetString(), Fingerprint(model));
            var pose = expected.GetProperty("pose");
            var referencePositions = Convert.FromBase64String(pose.GetProperty("positionsFloat64Base64").GetString()!);
            var referenceNormals = Convert.FromBase64String(pose.GetProperty("normalsFloat64Base64").GetString()!);
            Assert.Equal(model.Vertices.Length * 24, referencePositions.Length);
            Assert.Equal(model.Normals.Length * 24, referenceNormals.Length);
            var matrices = model.BuildStaticBoneTransforms();
            for (var boneIndex = 0; boneIndex < model.Bones.Length; boneIndex++)
            {
                var bone = model.Bones[boneIndex];
                for (var i = bone.VertexStart; i < bone.VertexStart + bone.VertexCount; i++)
                {
                    Compare(Vector3.Transform(model.Vertices[i].ToVector3(), matrices[boneIndex]), referencePositions,
                        i, 0.01);
                    if (model.Normals.Length != 0)
                    {
                        Compare(Vector3.TransformNormal(model.Normals[i].ToVector3(), matrices[boneIndex]),
                            referenceNormals, i, 0.002);
                    }
                }
            }

            var document =
                MascotCapsuleGeometryWriter.BuildDocument(model, Path.GetFileNameWithoutExtension(entry.Name));
            Assert.Equal(pose.GetProperty("visibleTriangles").GetInt32(), document.TriangleCount);
            Assert.All(document.Meshes.SelectMany(mesh => mesh.Primitives).SelectMany(primitive => primitive.Vertices),
                vertex => Assert.True(float.IsFinite(vertex.Position.X) && float.IsFinite(vertex.Position.Y) &&
                                      float.IsFinite(vertex.Position.Z)));
            count++;
            vertices += model.Vertices.Length;
            polygons += model.Polygons.Length;
        }

        Assert.Equal((256, 35326, 37740), (count, vertices, polygons));
    }

    private static string Fingerprint(MascotCapsuleModel model)
    {
        using var stream = new MemoryStream();
        using var w = new BinaryWriter(stream);
        Array(model.Formats.Select(value => (int)value));
        w.Write(model.VertexOffset);
        w.Write(model.NormalOffset);
        w.Write(model.PolygonOffset);
        w.Write(model.BoneOffset);
        w.Write(model.MaterialBits);
        w.Write(model.IndexBits);
        w.Write(model.UvBits);
        w.Write(model.TriangleCount);
        w.Write(model.QuadCount);
        w.Write(model.Patterns.Length);
        foreach (var value in model.Patterns)
        {
            w.Write(value.TriangleCount);
            w.Write(value.QuadCount);
        }

        Vectors(model.Vertices);
        Vectors(model.Normals);
        w.Write(model.Polygons.Length);
        foreach (var polygon in model.Polygons)
        {
            w.Write(polygon.BitOffset);
            w.Write(polygon.Material);
            w.Write(polygon.PatternIndex);
            w.Write(polygon.TextureIndex);
            Array(polygon.Indices);
            w.Write(polygon.Uv.Length);
            foreach (var uv in polygon.Uv)
            {
                w.Write(uv.U);
                w.Write(uv.V);
            }
        }

        w.Write(model.Bones.Length);
        foreach (var bone in model.Bones)
        {
            w.Write(bone.Offset);
            w.Write(bone.VertexStart);
            w.Write(bone.VertexCount);
            w.Write(bone.Parent);
            Array(bone.AffineRaw.Select(value => (int)value));
        }

        w.Write(model.SectionPadding.Length);
        foreach (var value in model.SectionPadding)
        {
            w.Write(value.BitOffset);
            w.Write(value.BitCount);
            w.Write(value.Value);
        }

        w.Write(model.FooterOffset);
        w.Write(model.Footer);
        w.Flush();
        return Convert.ToHexStringLower(SHA256.HashData(stream.ToArray()));

        void Array(IEnumerable<int> values)
        {
            var items = values.ToArray();
            w.Write(items.Length);
            foreach (var value in items)
            {
                w.Write(value);
            }
        }

        void Vectors(MascotCapsuleModel.IntVector[] values)
        {
            w.Write(values.Length);
            foreach (var value in values)
            {
                w.Write(value.X);
                w.Write(value.Y);
                w.Write(value.Z);
            }
        }
    }

    private static void Compare(Vector3 actual, byte[] bytes, int index, double tolerance)
    {
        Assert.InRange(Math.Abs(actual.X - BitConverter.ToDouble(bytes, index * 24)), 0, tolerance);
        Assert.InRange(Math.Abs(actual.Y - BitConverter.ToDouble(bytes, index * 24 + 8)), 0, tolerance);
        Assert.InRange(Math.Abs(actual.Z - BitConverter.ToDouble(bytes, index * 24 + 16)), 0, tolerance);
    }
}