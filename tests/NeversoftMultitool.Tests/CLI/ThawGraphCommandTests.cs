using System.Text.Json;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Tests.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.CLI;

public sealed class ThawGraphCommandTests
{
    [Fact]
    public void MixedGraphExport_PreservesAllOriginalsAndReportsUnresolvedMembers()
    {
        InDirectory(root =>
        {
            var source = Path.Combine(root, "in");
            var output = Path.Combine(root, "out");
            var image = ThawGraphFixture.Images();
            var unknown = ThawGraphFixture.Graph(1, 1, stream =>
            {
                ThawGraphFixture.Node(stream, 23);
                stream.Write([99, 88]);
            });
            ThawGraphFixture.WriteBundle(source, image, unknown);
            var before = File.ReadAllBytes(Path.Combine(source, "game.0"));
            Assert.Equal(0, ThawGraphCommand.Execute(Path.Combine(source, "game.0"), output));
            Assert.Equal(before, File.ReadAllBytes(Path.Combine(source, "game.0")));
            Assert.Equal(image, File.ReadAllBytes(Path.Combine(output, "member_000", "original.bin")));
            Assert.Equal(unknown, File.ReadAllBytes(Path.Combine(output, "member_001", "original.bin")));
            Assert.Equal(2, Directory.GetFiles(Path.Combine(output, "member_000"), "*.png").Length);
            Assert.Equal(2, Directory.GetFiles(Path.Combine(output, "member_001")).Length);
            using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "bundle.json")));
            var members = manifest.RootElement.GetProperty("members");
            Assert.True(members[0].GetProperty("complete").GetBoolean());
            Assert.False(members[1].GetProperty("complete").GetBoolean());
            Assert.Contains("type 23", members[1].GetProperty("unsupportedReason").GetString());
            using var graph = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "member_000", "graph.json")));
            var nodes = graph.RootElement.GetProperty("graph").GetProperty("nodes");
            Assert.False(nodes[0].TryGetProperty("pixels", out _));
            Assert.False(nodes[0].TryGetProperty("png", out _));
            Assert.Equal(0, nodes[2].GetProperty("templateNode").GetInt32());
        });
    }

    [Fact]
    public void LaterManifestAlias_RejectsWholePlanWithoutReplacingOriginals()
    {
        InDirectory(root =>
        {
            var source = Path.Combine(root, "in");
            var output = Path.Combine(root, "out");
            ThawGraphFixture.WriteBundle(source, ThawGraphFixture.Images(), ThawGraphFixture.Images());
            var path = Path.Combine(output, "member_001", "graph.json");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var original = File.ReadAllBytes(Path.Combine(source, "game.0"));
            File.WriteAllBytes(path, original);
            Assert.Equal(1, ThawGraphCommand.Execute(Path.Combine(source, "game.0"), output));
            Assert.Single(Directory.GetFiles(output, "*", SearchOption.AllDirectories));
            Assert.Equal(original, File.ReadAllBytes(path));
        });
    }

    [Fact]
    public void LaterMalformedSupportedMember_WritesNothing()
    {
        InDirectory(root =>
        {
            var source = Path.Combine(root, "in");
            var output = Path.Combine(root, "out");
            ThawGraphFixture.WriteBundle(source, ThawGraphFixture.Images(), ThawGraphFixture.Images()[..^1]);
            Assert.Equal(1, ThawGraphCommand.Execute(Path.Combine(source, "game.0"), output));
            Assert.False(Directory.Exists(output));
            Assert.Equal(1, ThawGraphCommand.Execute("missing", output, token: new CancellationToken(true)));
            Assert.False(Directory.Exists(output));
        });
    }

    private static void InDirectory([JetBrains.Annotations.InstantHandle] Action<string> action)
    {
        var directory = Path.Combine(Path.GetTempPath(), "nmt-thaw-graph-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            action(directory);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }
}