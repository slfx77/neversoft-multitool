using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class ThugSpriteCorpusTests(TestPaths paths)
{
    private static readonly int[] ExpectedTicks =
    [
        2, 2, 6, 3, 3, 2, 4, 4, 6, 4, 4, 4, 4, 17, 4, 4, 4, 10, 10, 14, 4, 4, 4, 16, 2, 2, 2, 2, 2, 3, 3, 3, 2, 4, 4,
        10, 10, 9, 9, 9, 17, 9
    ];

    [CorpusFact]
    public void AllSixScreenPackages_MatchIndependentSpriteAndAnimationReference()
    {
        var packages = FindPackages();
        Assert.SkipWhen(packages.Length == 0, "Imported THUG Screen mobile corpus unavailable.");
        Assert.Equal(6, packages.Length);
        foreach (var path in packages)
        {
            var file = ThugSpriteFile.Read(new FileSystemAssetSource(path));
            Assert.Equal(85, file.Sprites.Count);
            Assert.Equal(83, file.Sprites.Count(sprite => sprite.Width > 0));
            Assert.Equal(56, file.Sprites.Count(sprite => sprite.PackedOffset != null));
            Assert.Equal(25_011,
                file.Sprites.Where(sprite => sprite.PackedOffset != null).Sum(sprite => sprite.Width * sprite.Height));
            Assert.Equal(42, file.AnimationOffsets.Count);
            using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            foreach (var sprite in file.Sprites)
            {
                digest.AppendData(sprite.Pixels);
            }

            var isLevelPack = path.Contains("Underground Level Pack", StringComparison.Ordinal);
            Assert.Equal(isLevelPack
                    ? "8a43db554519f736059b77b7c160d288ae488c3ec96f21b4c2add735b63d0216"
                    : "ccb4c85a1ab16aecddce366f1823946b654d7108807ddb510f2a4604020d49d3",
                Convert.ToHexStringLower(digest.GetHashAndReset()));
            // Independent Pillow + byte-level reference, after native RGB444
            // quantization, confirmed visually as coherent props and skaters.
            Assert.Equal(isLevelPack
                    ? "3a1124a8c30a927fb364a12b4f57a3d03d9561cd4edf5c90711d2bfc887d8520"
                    : "3c971064ca74d6f9475357665680a7833b4f07d210b56ac710e232fbc55d574b",
                Convert.ToHexStringLower(SHA256.HashData(file.Sprites[0].Pixels)));
            Assert.Equal("8c36ae64675b1ec0e628893619742fa9f7c95c4a22068b52d44cfbe73f2df445",
                Convert.ToHexStringLower(SHA256.HashData(file.Sprites[1].Pixels)));

            for (var index = 0; index < file.AnimationOffsets.Count; index++)
            {
                var animation = file.TraceAnimation(index);
                Assert.Equal("cycle", animation.EndReason);
                Assert.Equal(ExpectedTicks[index], animation.Frames.Count);
                Assert.NotNull(animation.CycleStartFrame);
                var canvas = ThugSpriteRenderer.GetCanvas(file, animation);
                foreach (var frame in animation.Frames)
                {
                    Assert.Equal(canvas.Width * canvas.Height * 4,
                        ThugSpriteRenderer.RenderFrame(file, frame, canvas).Length);
                }
            }

            AssertAnimationPixels(file, 8, new ThugAnimationCanvas(-13, -27, 21, 28), isLevelPack
                ? "71b2d40aaeb16f2f572dc5b5f3cb4b1546c1fe01e158b6258f238f8b5d9cad68"
                : "b9ff9b3b59465a80c6b60f18ebef947de736571932e5798520cbede3307e21ad");
            AssertAnimationPixels(file, 35, new ThugAnimationCanvas(-15, -30, 48, 40), isLevelPack
                ? "6bdbdc484e2b2fc44754ba86e953cc8550cf7b4ad4eb6fda2b1cf0539907b382"
                : "acd12198b923f2d9365b6d4fdea0f1433c6dba1638e42360927aa0ea618b8f21");
            var mirrored = file.TraceAnimation(8);
            Assert.Equal(5, mirrored.CycleStartFrame);
            Assert.True(mirrored.Frames[4].FlipHorizontal);
            Assert.Equal(0, mirrored.Frames[4].SpriteIndex);
            var moving = file.TraceAnimation(35);
            Assert.Equal([1, 3, 5, 7, 9, 10, 11, 12, 12, 12], moving.Frames.Select(frame => frame.X));
            Assert.Equal([-2, -5, -6, -7, -7, -6, -3, 0, 0, 0], moving.Frames.Select(frame => frame.Y));
            Assert.Equal(32, file.TraceAnimation(17).Frames[5].EventFlags);
        }
    }

    private static void AssertAnimationPixels(ThugSpriteFile file, int index, ThugAnimationCanvas expectedCanvas,
        string expectedHash)
    {
        var animation = file.TraceAnimation(index);
        var canvas = ThugSpriteRenderer.GetCanvas(file, animation);
        Assert.Equal(expectedCanvas, canvas);
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var frame in animation.Frames)
        {
            digest.AppendData(ThugSpriteRenderer.RenderFrame(file, frame, canvas));
        }

        Assert.Equal(expectedHash, Convert.ToHexStringLower(digest.GetHashAndReset()));
    }

    private string[] FindPackages()
    {
        var root = paths.SampleBuildsDir;
        if (root == null || !File.Exists(Path.Combine(root, "mobile-catalog.json")))
        {
            return [];
        }

        using var catalog = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "mobile-catalog.json")));
        return catalog.RootElement.GetProperty("variants").EnumerateArray()
            .Where(item => item.GetProperty("status").GetString() == "imported" &&
                           item.GetProperty("title").GetProperty("platform").GetString() == "J2ME")
            .SelectMany(item => Directory.GetFiles(Path.Combine(root, item.GetProperty("outputPath").GetString()!),
                "anim.anm", SearchOption.AllDirectories))
            .ToArray();
    }
}