using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class ThugGameMidletCorpusTests(TestPaths paths)
{
    private static readonly int[] ExpectedMetadataLengths = [4367, 4424, 5875, 4870, 4965, 4088, 3323];
    private static readonly int[] ExpectedDescriptorEnds = [437, 448, 472, 515, 601, 403, 95];
    private static readonly int[] ExpectedResourceCounts = [36, 37, 36, 36, 42, 29, 12];
    private static readonly int[] ExpectedImageCounts = [19, 20, 18, 16, 23, 16, 7];

    private static readonly string[] ImageHashes =
    [
        "7be35cee3fd3a8c30238d28a1bd90276490caa58adb299793e67f838ace006b2",
        "e57e59752d1942b90e1bf8ab18103bcbfde50259569d7ef14f2554e2055c57c3",
        "3327cdcdf3a6556412b381845f4533db6b5023bb4925b6ab2d74330d643b63a3",
        "9d655939699f559d1b8bcf33a6de1e6ff7c15eb17c7bffbefa94fbb228c214a3",
        "e984f58d21a96fbaab24fd2804dbb0b5398dd09c7ddf15a88900aebb3b55a761",
        "4bc81e19f9c817521e351e36a09e83d146a8e6fae35b35161fb3a2559f4e63a7",
        "60a3a989f9649eea16c1cc909b642d0a9f3c3f6b95690f83362093b80367a340"
    ];

    private static readonly int[] ProgramLengths =
        [1, 2, 1, 1, 1, 1, 1, 1, 1, 3, 1, 1, 1, 1, 3, 1, 1, 1, 1, 2, 1, 2, 1, 1, 1, 3, 1, 4, 1];

    [CorpusFact]
    public void BothGameMidletReleases_MatchAllEmbeddedImageAndSkaterReferencePixels()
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
            var encodedHashes = new HashSet<string>();
            var total = 0;
            for (var level = 0; level < 7; level++)
            {
                var data = File.ReadAllBytes(Path.Combine(directory, $"l{level}.bin"));
                var file = ThugGameMidletFile.Parse(data);
                Assert.Equal(ExpectedMetadataLengths[level], file.MetadataLength);
                Assert.Equal(ExpectedDescriptorEnds[level], file.DescriptorTableEnd);
                Assert.Equal(ExpectedResourceCounts[level], file.Resources.Count);
                var images = file.Resources.Where(resource => resource.Pixels != null).ToArray();
                Assert.Equal(ExpectedImageCounts[level], images.Length);
                Assert.Equal(ImageHashes[level], Hash(images.Select(resource => resource.Pixels!)));
                foreach (var image in images)
                {
                    Assert.Equal(image.Png, data.AsSpan(image.PayloadOffset!.Value, image.PayloadLength).ToArray());
                    encodedHashes.Add(image.PayloadSha256!);
                }

                total += images.Length;
                var sprites = ThugGameMidletSpriteFile.Parse(File.ReadAllBytes(Path.Combine(directory, "s.box")),
                    File.ReadAllBytes(Path.Combine(directory, "s.seq")), file);
                Assert.Equal("c3b060db18c3eb96d2ac498074e34d915e38596c2162b9e6e98ffa9fcdc54b2f",
                    Hash(sprites.Sprites.Select(sprite => sprite.Pixels)));
                Assert.Equal(level == 1 ? 3 : 0, sprites.Sprites[0].ImageIndex);
                Assert.Equal(level == 1 ? 4 : 1, sprites.Sprites[16].ImageIndex);
                Assert.Equal(230, sprites.Words.Count);
                for (var index = 0; index < 58; index++)
                {
                    var animation = sprites.TraceAnimation(index);
                    Assert.Equal(ProgramLengths[index % 29], animation.Steps.Count);
                    Assert.Equal(index < 29 ? 1 : -1, animation.Facing);
                    Assert.Equal(index % 29, animation.AnimationIndex);
                    Assert.InRange(animation.CycleStartStep, 0, animation.Steps.Count - 1);
                    Assert.All(animation.Steps, step => Assert.InRange(step.SpriteIndex, 0, 31));
                }

                AssertAnimation(sprites, 27, new ThugAnimationCanvas(-12, -17, 26, 24), [9, 13, 3, 14],
                    "91ba296c4117f3185bf3a0f67fdb1b81565bea2940eecb8d2a5bf912a1e72381");
                AssertAnimation(sprites, 56, new ThugAnimationCanvas(-14, -17, 26, 24), [22, 18, 28, 17],
                    "f1d37bf6eea0a0394f92d528ab464fd412c6ac873d64c632149e41a563a22b22");
            }

            Assert.Equal(119, total);
            Assert.Equal(83, encodedHashes.Count);
        }
    }

    private static void AssertAnimation(ThugGameMidletSpriteFile file, int index, ThugAnimationCanvas canvas,
        int[] frames, string expectedHash)
    {
        var animation = file.TraceAnimation(index);
        Assert.Equal(canvas, ThugGameMidletSpriteRenderer.GetCanvas(file, animation));
        Assert.Equal(frames, animation.Steps.Select(step => step.SpriteIndex));
        Assert.Equal(expectedHash,
            Hash(animation.Steps.Select(step => ThugGameMidletSpriteRenderer.RenderStep(file, step, canvas))));
    }

    private static string Hash(IEnumerable<byte[]> buffers)
    {
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var buffer in buffers)
        {
            digest.AppendData(buffer);
        }

        return Convert.ToHexStringLower(digest.GetHashAndReset());
    }
}