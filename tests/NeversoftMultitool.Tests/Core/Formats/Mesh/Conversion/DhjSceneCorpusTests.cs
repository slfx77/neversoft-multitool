using System.IO.Compression;
using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class DhjSceneCorpusTests(TestPaths paths)
{
    [CorpusFact]
    public void All1118PlacedModelsMatchIndependentTexturedObjPositionsNormalsBindingsAndNativeBases()
    {
        using var golden = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, "DhjScenes.json")));
        var root = golden.RootElement;
        var package = root.GetProperty("packageSha256").GetString()!;
        var input = MobileCorpus.Package(paths.SampleBuildsDir, package,
            Path.Combine("Tony Hawk's Downhill Jam (J2ME - Variants)", "Variants", package));
        Assert.SkipWhen(!File.Exists(input), "Imported Downhill Jam scene corpus unavailable.");
        Assert.Equal(package, Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(input))));
        using var archive = ZipFile.OpenRead(input);
        var count = 0;
        var tracks = 0;
        foreach (var reference in root.GetProperty("tracks").EnumerateArray())
        {
            var member = reference.GetProperty("member").GetString()!;
            var bytes = Read(member)!;
            Assert.Equal(reference.GetProperty("sha256").GetString(), Hash(bytes));
            var track = DhjTrackFile.Parse(bytes);
            var result = DhjSceneGeometryWriter.Build(track, Path.GetFileNameWithoutExtension(member), Read);
            var expected = reference.GetProperty("objects").EnumerateArray().ToArray();
            var positions = Inflate(reference.GetProperty("positionsZlibFloat64Base64").GetString()!);
            var normals = Inflate(reference.GetProperty("normalsZlibFloat64Base64").GetString()!);
            Assert.Equal(expected.Length, result.Instances.Length);
            Assert.Equal(reference.GetProperty("submittedTriangles").GetInt32(), result.Scene.TriangleCount);
            Assert.True(result.Scene.PreserveVertexNormals);
            Assert.All(result.Scene.Nodes, node => Assert.Equal(Matrix4x4.Identity, node.Transform));
            for (var index = 0; index < expected.Length; index++)
            {
                var row = expected[index];
                var actual = result.Instances[index];
                Assert.Equal(row.GetProperty("name").GetString(), actual.Name);
                Assert.Equal(row.GetProperty("model").GetString(), actual.Binding.Model);
                Assert.Equal(row.GetProperty("texture").GetString(), actual.Binding.Texture);
                Assert.Equal(row.GetProperty("sourceOffset").GetInt32(), actual.Placement.Offset);
                Assert.Equal(row.GetProperty("cell")[0].GetInt32(), actual.Cell.X);
                Assert.Equal(row.GetProperty("cell")[1].GetInt32(), actual.Cell.Y);
                Assert.Equal(row.GetProperty("patternMask").GetUInt32(), actual.PatternMask);
                Assert.Equal(row.GetProperty("matrix").EnumerateArray().Select(value => value.GetSingle()),
                    actual.WorldMatrix);
                var source = Assert.Single(result.Models, model => model.Member == actual.Binding.Model);
                Assert.Equal(row.GetProperty("modelSha256").GetString(), source.Sha256);
                Assert.Equal(row.GetProperty("actionSha256").GetString(), source.ActionSha256);
                Assert.Equal(source.Action != null, actual.HasAction);
                Assert.Equal(row.GetProperty("textureSha256").GetString(),
                    Assert.Single(result.Textures, texture => texture.Member == actual.Binding.Texture).Sha256);
                var groups = source.Data.Polygons.Where(polygon =>
                        polygon.PatternIndex == 0 || (actual.PatternMask & (1u << polygon.PatternIndex)) != 0)
                    .GroupBy(polygon => (polygon.PatternIndex, polygon.Material)).ToArray();
                var mesh = result.Scene.Meshes[index];
                Assert.Equal(groups.Length, mesh.Primitives.Count);
                foreach (var group in groups)
                {
                    var name = $"pattern_{group.Key.PatternIndex:D2}_flags_{group.Key.Material:X4}";
                    var primitive = Assert.Single(mesh.Primitives, value => value.Name == name);
                    Assert.Equal(actual.Binding.Texture + $"__mbac_flags_{group.Key.Material:X4}",
                        result.Scene.Materials[primitive.MaterialIndex].Name);
                    var corner = 0;
                    foreach (var polygon in group)
                    {
                        foreach (var vertex in polygon.Indices)
                        {
                            var point = primitive.Vertices[corner++];
                            Compare(point.Position, positions, row.GetProperty("vertexStart").GetInt32() + vertex,
                                root.GetProperty("positionTolerance").GetDouble());
                            if (row.GetProperty("normalCount").GetInt32() > 0)
                            {
                                Compare(point.Normal, normals, row.GetProperty("normalStart").GetInt32() + vertex,
                                root.GetProperty("normalTolerance").GetDouble());
                            }
                        }
                    }

                    Assert.Equal(corner, primitive.Vertices.Length);
                }

                count++;
            }

            Assert.All(result.Sky.Meshes.SelectMany(mesh => mesh.Primitives),
                primitive => Assert.Single(primitive.NativeMetadata.OfType<PsxSkyRenderMetadata>()));
            tracks++;
        }

        Assert.Equal(10, tracks);
        Assert.Equal(1118, count);

        byte[]? Read(string member)
        {
            var entry = archive.GetEntry(member);
            if (entry == null)
            {
                return null;
            }

            Assert.InRange(entry.Length, 1, 4 * 1024 * 1024);
            using var source = entry.Open();
            using var buffer = new MemoryStream();
            source.CopyTo(buffer);
            return buffer.ToArray();
        }
    }

    private static byte[] Inflate(string value)
    {
        using var encoded = new MemoryStream(Convert.FromBase64String(value));
        using var stream = new ZLibStream(encoded, CompressionMode.Decompress);
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }

    private static void Compare(Vector3 actual, byte[] bytes, int index, double tolerance)
    {
        Assert.InRange(Math.Abs(actual.X - BitConverter.ToDouble(bytes, index * 24)), 0, tolerance);
        Assert.InRange(Math.Abs(actual.Y - BitConverter.ToDouble(bytes, index * 24 + 8)), 0, tolerance);
        Assert.InRange(Math.Abs(actual.Z - BitConverter.ToDouble(bytes, index * 24 + 16)), 0, tolerance);
    }

    private static string Hash(byte[] bytes)
    {
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }
}