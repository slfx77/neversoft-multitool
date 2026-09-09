using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class ThugGameMidletSceneViewCorpusTests(TestPaths paths)
{
    private static readonly int[] ExpectedAdjacencyIndices = [0, 4, 2, 35, 83, 1, 2];
    private static readonly int[] ExpectedPlayerIndices = [6, 3, 5, 38, 84, 2, 4];
    private static readonly int[] ExpectedVisibleDrawCounts = [37, 29, 38, 19, 22, 21, 11];

    // Independent Pillow composition from the static Java drawing branches.
    private static readonly string[] RgbaHashes =
    [
        "7bf55e951c94ca46e09dbe87b284bfa69d82538a5b825a14cd950f31a02003e4",
        "ad9af3ad2d785bb4f6894231f65c8aa92f83f50b198beea0686617a0c0573ee2",
        "29f4e3b0d4b8985f6dbd662d101ab665c3c6fd4131b10b2678d5b397efbc76bd",
        "6569df19d95dfe9fc172c4707846169f898f328d61ecdaf8a583a24bfd5cb675",
        "0e0b88f7323141ee30f589fbee50a14a0a364d0077b2e9e0f7affb7a10be5e81",
        "4ac3813ca2eafdf490490cb68fc0dfa4ed52875b3c45eb5235bcdce18969f23b",
        "92cf7d74b6010b547cc40c3f723d92433871192f1fb157c4989979fdf4f5d190"
    ];

    [CorpusFact]
    public void BothReleases_AllAuthoredSpawnViewsMatchIndependentPillowComposition()
    {
        var root = paths.SampleBuildsDir;
        Assert.SkipWhen(root == null || !File.Exists(Path.Combine(root, "mobile-catalog.json")),
            "Imported GameMIDlet corpus unavailable.");
        using var catalog = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "mobile-catalog.json")));
        var directories = catalog.RootElement.GetProperty("variants").EnumerateArray()
            .Where(item => item.GetProperty("status").GetString() == "imported" &&
                           item.GetProperty("title").GetProperty("platform").GetString() == "J2ME")
            .SelectMany(item => Directory.GetFiles(Path.Combine(root, item.GetProperty("outputPath").GetString()!),
                "s.box", SearchOption.AllDirectories))
            .Select(path => Path.GetDirectoryName(path)!).ToArray();
        Assert.Equal(2, directories.Length);
        foreach (var directory in directories)
        {
            for (var level = 0; level < 7; level++)
            {
                var bytes = File.ReadAllBytes(Path.Combine(directory, $"l{level}.bin"));
                var originalHash = SHA256.HashData(bytes);
                var scene = ThugGameMidletSceneFile.Parse(bytes);
                var sprites = ThugGameMidletSpriteFile.Parse(File.ReadAllBytes(Path.Combine(directory, "s.box")),
                    File.ReadAllBytes(Path.Combine(directory, "s.seq")), scene.ResourceFile);
                var view = ThugGameMidletSceneRenderer.Render(scene, sprites, level);
                Assert.Equal(RgbaHashes[level], Convert.ToHexStringLower(SHA256.HashData(view.Pixels)));
                Assert.Equal(ExpectedAdjacencyIndices[level], view.AdjacencyIndex);
                Assert.Equal(ExpectedPlayerIndices[level], view.PlayerInstanceIndex);
                Assert.Equal(ExpectedVisibleDrawCounts[level], view.VisibleDraws.Count);
                Assert.Equal(scene.Adjacency[view.AdjacencyIndex].InstanceIds, view.CandidateOrder);
                Assert.Single(view.VisibleDraws, item => item.Kind == "player");
                Assert.Equal(level is 3 or 4 ? 31 : 0, view.SpriteIndex);
                Assert.Equal(originalHash, SHA256.HashData(bytes));
            }
        }
    }
}