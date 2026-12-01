// SPDX-License-Identifier: 0BSD
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mobile;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class ThawRiderPoseSourceTests(TestPaths paths)
{
    private const string LargeChunks = "Tony Hawk's American Wasteland (2005-10-28, J2ME - Final; 1.2.67)";
    private const string SmallChunks = "Tony Hawk's American Wasteland (2005-11-9, J2ME - Final; 1.0.83-1330e9a8)";
    private const int LoopSequence = 2;
    private const int AuthoredKeyMilliseconds = 140;

    [CorpusTheory]
    [InlineData(LargeChunks, "1.2.67", false)]
    [InlineData(LargeChunks, "1.2.67", true)]
    [InlineData(SmallChunks, "1.0.83", false)]
    [InlineData(SmallChunks, "1.0.83", true)]
    public void OriginalRiderUsesAuthoredMillisecondsAndFacingBanks(string build, string profile, bool packed)
    {
        var install = Path.Combine(paths.SampleBuildsDir ?? "", build);
        var primaryPath = Path.Combine(install, "Contents", "game.0");
        var loaderPath = Path.Combine(install, "Contents", "i.class");
        Assert.SkipUnless(File.Exists(primaryPath) && File.Exists(loaderPath),
            "Original American Wasteland handset chunks unavailable.");
        var token = TestContext.Current.CancellationToken;
        var original = ThawAnimationFile.Parse(ThawGraphBundleFile.Parse(JamdatArchive.ReadData(primaryPath),
            File.ReadAllBytes(loaderPath), token: token), token);

        if (!packed)
        {
            using var loose = ArchiveFileSystem.TryOpen(primaryPath);
            Assert.NotNull(loose);
            CheckRider(new FileSystemAssetSource(primaryPath), loose, original, profile, token);
            return;
        }

        var package = MobileCorpus.PackageIn(install);
        Assert.SkipUnless(File.Exists(package), "Original American Wasteland handset package unavailable.");
        using var jar = ArchiveFileSystem.TryOpen(package);
        Assert.NotNull(jar);
        var backend = ArchiveAssetBackend.TryBorrowLegacy(jar);
        Assert.NotNull(backend);
        var primary = Assert.Single(backend.FindAllByName("game.0"));
        using var nested = jar.TryOpenNested(primary, token);
        Assert.NotNull(nested);
        CheckRider(new ArchiveAssetSource(backend, primary), nested, original, profile, token);
    }

    private void CheckRider(AssetSource primary, IArchiveFileSystem bundle, ThawAnimationFile original,
        string profile, CancellationToken token)
    {
        var open = ThawRiderPoseSource.TryBind(primary, bundle, token);
        Assert.NotNull(open);
        var source = open(token);
        Assert.True(source.UsesMilliseconds);
        Assert.Equal(original.SkaterSequences.Select(sequence => sequence.Index), source.ClipIds);

        var loop = original.Table(original.SkaterSequences[LoopSequence].Table);
        Assert.Equal(700, loop.PeriodMilliseconds);
        Assert.Equal([0, 140, 280, 420, 560], loop.KeyMilliseconds);
        Assert.Equal(loop.KeyMilliseconds.Select((time, index) => (index, time)), source.GetKeys(LoopSequence));
        Assert.Equal(loop.KeyMilliseconds[0], source.GetInitialPhase(LoopSequence));
        var loopTiming = source.GetClipTiming(LoopSequence);
        Assert.NotNull(loopTiming);
        Assert.Equal((AuthoredKeyMilliseconds, false), loopTiming.Sample(loop.PeriodMilliseconds + AuthoredKeyMilliseconds));

        using var goldens = JsonDocument.Parse(File.ReadAllText(Path.Combine(paths.GoldenFilesDir!, "ThawAnimation.json")));
        var golden = Assert.Single(goldens.RootElement.EnumerateArray(), row => row.GetProperty("profile").GetString() == profile);
        var budget = new ThawSkaterRenderBudget();
        var wrappedTime = AuthoredKeyMilliseconds - loop.PeriodMilliseconds;
        Assert.True(source.SupportsPhase(LoopSequence, wrappedTime));
        foreach (var alternateFacing in new[] { false, true })
        {
            var expected = ThawSkaterRenderer.Render(original, LoopSequence, AuthoredKeyMilliseconds, alternateFacing, budget, token);
            var sampled = source.Render(LoopSequence, AuthoredKeyMilliseconds, alternateFacing, token);
            AssertPose(expected, sampled);
            AssertPose(expected, source.RenderPlaybackFrame(LoopSequence, wrappedTime, alternateFacing, token));

            var reference = Assert.Single(golden.GetProperty("poses").EnumerateArray(), row =>
                row.GetProperty("sequenceIndex").GetInt32() == LoopSequence &&
                row.GetProperty("milliseconds").GetInt32() == AuthoredKeyMilliseconds &&
                row.GetProperty("positiveDirection").GetBoolean() == alternateFacing);
            Assert.Equal(reference.GetProperty("rgbaSha256").GetString(),
                Convert.ToHexStringLower(SHA256.HashData(sampled.Pixels.Span)));
        }

        const int holdSequence = 0;
        var hold = original.Table(original.SkaterSequences[holdSequence].Table);
        Assert.Equal(0, hold.PeriodMilliseconds);
        var finalKey = hold.KeyMilliseconds[^1];
        var holdTiming = source.GetClipTiming(holdSequence);
        if (finalKey > 0)
        {
            Assert.NotNull(holdTiming);
            Assert.Equal((finalKey, true), holdTiming.Sample(finalKey + 100));
        }
        var terminal = ThawSkaterRenderer.Render(original, holdSequence, finalKey, false, budget, token);
        AssertPose(terminal, source.RenderPlaybackFrame(holdSequence, finalKey + 100, false, token));
    }

    private static void AssertPose(ThawSkaterPose expected, DecodedImage actual)
    {
        Assert.Equal((expected.Width, expected.Height), (actual.Width, actual.Height));
        Assert.Equal(expected.Pixels, actual.Pixels.ToArray());
    }
}
