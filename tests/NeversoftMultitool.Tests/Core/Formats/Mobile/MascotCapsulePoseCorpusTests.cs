using System.IO.Compression;
using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class MascotCapsulePoseCorpusTests(TestPaths paths)
{
    [CorpusFact]
    public void AllFiftySixVisiblePosedDocumentsMatchIndependentNumpyPositionsNormalsAndPatterns()
    {
        using var golden =
            JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, "MascotCapsuleActions.json")));
        var package = golden.RootElement.GetProperty("packageSha256").GetString()!;
        var path = MobileCorpus.Package(paths.SampleBuildsDir, package,
            Path.Combine("Tony Hawk's Downhill Jam (J2ME - Variants)", "Variants", package));
        Assert.SkipWhen(!File.Exists(path), "Imported Downhill Jam corpus unavailable.");
        Assert.Equal(package, Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path))));
        using var archive = ZipFile.OpenRead(path);
        var count = 0;
        foreach (var entry in golden.RootElement.GetProperty("actions").EnumerateArray())
        {
            var modelBytes = Read(entry.GetProperty("modelMember").GetString()!);
            var actionBytes = Read(entry.GetProperty("member").GetString()!);
            Assert.Equal(entry.GetProperty("modelSha256").GetString(),
                Convert.ToHexStringLower(SHA256.HashData(modelBytes)));
            Assert.Equal(entry.GetProperty("sha256").GetString(),
                Convert.ToHexStringLower(SHA256.HashData(actionBytes)));
            var model = MascotCapsuleModel.Parse(modelBytes);
            var actions = MascotCapsuleActionTable.Parse(actionBytes);
            foreach (var pose in entry.GetProperty("poses").EnumerateArray())
            {
                var mask = pose.GetProperty("patternMask").GetUInt32();
                var document = MascotCapsuleGeometryWriter.BuildPosedDocument(model, actions, 0,
                    pose.GetProperty("frame").GetDouble(), "reference");
                var positions = Convert.FromBase64String(pose.GetProperty("positionsFloat64Base64").GetString()!);
                var normals = Convert.FromBase64String(pose.GetProperty("normalsFloat64Base64").GetString()!);
                var groups = model.Polygons.Where(polygon =>
                        polygon.PatternIndex == 0 || (mask & (1u << polygon.PatternIndex)) != 0)
                    .GroupBy(polygon => (polygon.PatternIndex, polygon.Material)).ToArray();
                Assert.Equal(groups.Length, document.Meshes.Count);
                foreach (var group in groups)
                {
                    var name = $"pattern_{group.Key.PatternIndex:D2}_flags_{group.Key.Material:X4}";
                    var primitive =
                        Assert.Single(Assert.Single(document.Meshes, mesh => mesh.Name == name).Primitives);
                    var corner = 0;
                    foreach (var polygon in group)
                    {
                        foreach (var index in polygon.Indices)
                        {
                            var actual = primitive.Vertices[corner++];
                            Compare(actual.Position, positions, index, 0.01, false);
                            if (normals.Length != 0)
                            {
                                Compare(actual.Normal, normals, index, 0.002, true);
                            }
                        }
                    }

                    Assert.Equal(corner, primitive.Vertices.Length);
                }

                Assert.Equal(pose.GetProperty("visibleTriangles").GetInt32(), document.TriangleCount);
                Assert.Equal(model.Normals.Length != 0, document.PreserveVertexNormals);
                count++;
            }
        }

        Assert.Equal(56, count);

        byte[] Read(string member)
        {
            using var source = archive.GetEntry(member)!.Open();
            using var buffer = new MemoryStream();
            source.CopyTo(buffer);
            return buffer.ToArray();
        }
    }

    private static void Compare(Vector3 actual, byte[] bytes, int vertex, double tolerance, bool normalize)
    {
        var expected = new[]
        {
            BitConverter.ToDouble(bytes, vertex * 24), BitConverter.ToDouble(bytes, vertex * 24 + 8),
            BitConverter.ToDouble(bytes, vertex * 24 + 16)
        };
        if (normalize)
        {
            var magnitude = Math.Sqrt(expected.Sum(value => value * value));
            expected = magnitude.Equals(0d) ? [0, 0, 1] : expected.Select(value => value / magnitude).ToArray();
        }

        Assert.InRange(Math.Abs(actual.X - expected[0]), 0, tolerance);
        Assert.InRange(Math.Abs(actual.Y - expected[1]), 0, tolerance);
        Assert.InRange(Math.Abs(actual.Z - expected[2]), 0, tolerance);
    }
}