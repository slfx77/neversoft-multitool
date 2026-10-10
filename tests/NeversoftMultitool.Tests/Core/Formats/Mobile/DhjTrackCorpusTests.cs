using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class DhjTrackCorpusTests(TestPaths paths)
{
    [CorpusFact]
    public void AllTenTracksMatchEveryIndependentRawFieldAndBinding()
    {
        using var golden = JsonDocument.Parse(File.ReadAllText(Path.Combine(paths.GoldenFilesDir!, "DhjTracks.json")));
        var package = golden.RootElement.GetProperty("packageSha256").GetString()!;
        var input = MobileCorpus.Package(paths.SampleBuildsDir, package,
            Path.Combine("Tony Hawk's Downhill Jam (J2ME - Variants)", "Variants", package));
        Assert.SkipWhen(!File.Exists(input), "Imported Downhill Jam corpus unavailable.");
        Assert.Equal(package, Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(input))));
        using var archive = ZipFile.OpenRead(input);
        var count = 0;
        var cells = 0;
        var placements = 0;
        foreach (var expected in golden.RootElement.GetProperty("tracks").EnumerateArray())
        {
            using var member = archive.GetEntry(expected.GetProperty("member").GetString()!)!.Open();
            using var copy = new MemoryStream();
            member.CopyTo(copy);
            var bytes = copy.ToArray();
            Assert.Equal(expected.GetProperty("sha256").GetString(), Convert.ToHexStringLower(SHA256.HashData(bytes)));
            var track = DhjTrackFile.Parse(bytes);
            var actual = JsonSerializer.SerializeToNode(Project(track));
            var reference = JsonNode.Parse(expected.GetProperty("data").GetRawText());
            Assert.True(JsonNode.DeepEquals(reference, actual), expected.GetProperty("member").GetString());
            foreach (var binding in track.Models.Append(track.Sky))
            {
                Assert.NotNull(archive.GetEntry(binding.Model));
                Assert.NotNull(archive.GetEntry(binding.Texture));
            }

            count++;
            cells += track.Cells.Length;
            placements += track.Cells.Sum(cell => cell.Models.Length);
        }

        Assert.Equal(10, count);
        Assert.Equal(565, cells);
        Assert.Equal(1118, placements);
    }

    private static int[] V(DhjTrackFile.Vector v)
    {
        return [v.X, v.Y, v.Z];
    }

    private static int[] P(DhjTrackFile.Pair p)
    {
        return [p.X, p.Y];
    }

    private static object Project(DhjTrackFile t)
    {
        return new
        {
            gridSize = P(t.GridSize),
            startCell = P(t.StartCell),
            startPosition = V(t.StartPosition),
            startRotationRaw = V(t.StartRotationRaw),
            textures = t.Textures,
            sky = new
            {
                offset = t.Sky.Offset,
                model = t.Sky.Model,
                textureIndex = t.Sky.TextureIndex,
                texture = t.Sky.Texture
            },
            models = t.Models.Select(b => new
            {
                offset = b.Offset,
                model = b.Model,
                textureIndex = b.TextureIndex,
                rawConstructorArgument = b.CullingRadius,
                texture = b.Texture
            }),
            collision = t.CollisionModels.Select(c => new
            {
                offset = c.Offset,
                flag = c.Flag,
                vertices = c.Vertices.Select(V),
                triangles = c.Triangles.Select(V),
                unusedSixShortRecords = c.UnusedSixShortRecords.Select(row => row.Select(v => (int)v))
            }),
            auxiliary = t.AuxiliaryModels.Select(c => new
            { offset = c.Offset, vertices = c.Vertices.Select(V), triangles = c.Triangles.Select(V) }),
            cells = t.Cells.Select(c => new
            {
                offset = c.Offset,
                xy = P(c.Xy),
                models = c.Models.Select(p => new
                {
                    offset = p.Offset,
                    modelIndex = p.Index,
                    flags = p.Flags,
                    translation = V(p.Translation),
                    rotationRaw = V(p.RotationRaw)
                }),
                collision = c.Collision.Select(p => new
                {
                    offset = p.Offset,
                    index = p.Index,
                    translation = V(p.Translation),
                    rotationRaw = V(p.RotationRaw)
                }),
                auxiliary = c.Auxiliary.Select(p => new
                {
                    offset = p.Offset,
                    index = p.Index,
                    rawValues = P(p.RawValues!.Value),
                    translation = V(p.Translation),
                    rotationRaw = V(p.RotationRaw)
                })
            }),
            paths = t.Paths.Select(p => new
            { offset = p.Offset, cells = p.Cells.Select(P), points = p.Points.Select(V) }),
            navigation = t.Navigation.Select(n => new
            {
                offset = n.Offset,
                position = V(n.Position),
                rawValues = P(n.RawValues),
                links = n.Links.Select(i => new[] { i })
            }),
            parsedEnd = t.ParsedEnd
        };
    }
}