using System.Security.Cryptography;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Animation;

namespace NeversoftMultitool.Tests.Core.Formats.Animation;

public sealed class PspSkaFileTests(TestPaths paths)
{
    private const string QTableSha256 =
        "07C5975374246679DD72C8CD1162C00AB01EF93C20342DBB385F710F5ACDD876";

    private const string TranslationTableSha256 =
        "504C8D229389C48841E2013DDDC586765652FE65191EE53A99908F9B07B33548";

    private static readonly string[] Builds =
    [
        "Tony Hawk's Project 8 (2006-10-15, PSP - Final)",
        "Tony Hawk's Project 8 (2007-2-17, PSP - Rev1)"
    ];

    [Theory]
    [InlineData("anim.ska.psp", true)]
    [InlineData("ANIM.SKA.PSP", true)]
    [InlineData("anim.ska.psp.bak", false)]
    [InlineData("anim.ske.psp", false)]
    public void PspSuffixRoutesOnlyExactAnimationNames(string name, bool expected)
    {
        Assert.Equal(expected, AnimationDiscovery.IsAnimFileName(name));
    }

    [Theory]
    [InlineData("walk.ska.psp", "walk")]
    [InlineData("WALK.SKA.PSP", "WALK")]
    [InlineData(".ska.psp", "animation")]
    public void OutputStemStripsTheCompletePspSuffix(string name, string expected)
    {
        Assert.Equal(expected, SkaCommand.GetOutputStem(name));
    }

    [CorpusFact]
    public void Corpus_All1608PspClipsRouteAndParseExactly()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");

        long bytes = 0;
        long boneTracks = 0;
        long rotationKeys = 0;
        long translationKeys = 0;
        long customKeys = 0;
        var flags = new Dictionary<uint, int>();
        var finalHashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        for (var buildIndex = 0; buildIndex < Builds.Length; buildIndex++)
        {
            var build = Builds[buildIndex];
            var files = paths.FindSampleFiles(build, "*.ska.psp")
                .Order(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            Assert.Equal(804, files.Length);

            AssertTable(build, "standardkeyq.bin", QTableSha256);
            AssertTable(build, "standardkeyt.bin", TranslationTableSha256);

            var directory = Assert.Single(files
                .Select(Path.GetDirectoryName)
                .Distinct(StringComparer.OrdinalIgnoreCase));
            var probes = AnimationDiscovery.FindInDirectory(
                directory!, null, TestContext.Current.CancellationToken);
            Assert.Equal(804, probes.Count);
            Assert.Equal(402, probes.Count(static probe => probe.BoneCount == 52));
            Assert.Equal(402, probes.Count(static probe => probe.BoneCount == 1));
            Assert.Equal(
                files.Select(Path.GetFullPath).Order(StringComparer.OrdinalIgnoreCase),
                probes.Select(static probe => probe.Source.FileSystemPath!)
                    .Order(StringComparer.OrdinalIgnoreCase));

            long buildBytes = 0;
            long buildBoneTracks = 0;
            long buildRotationKeys = 0;
            long buildTranslationKeys = 0;

            foreach (var path in files)
            {
                Assert.True(AnimationDiscovery.IsAnimFileName(path));
                Assert.False(SkaCommand.GetOutputStem(path).EndsWith(
                    ".ska", StringComparison.OrdinalIgnoreCase));

                var data = File.ReadAllBytes(path);
                var relativePath = Path.GetRelativePath(
                    Path.Combine(paths.SampleBuildsDir!, build), path);
                var hash = Convert.ToHexString(SHA256.HashData(data));
                if (buildIndex == 0)
                {
                    finalHashes.Add(relativePath, hash);
                }
                else
                {
                    Assert.True(finalHashes.TryGetValue(relativePath, out var finalHash));
                    Assert.Equal(finalHash, hash);
                }

                var probe = Assert.IsType<SkaProbeResult>(SkaFile.TryProbe(data));
                var table = SkaCommand.FindCompressTable(path);
                var animation = SkaFile.Parse(data, table);

                Assert.Equal(0x28u, animation.Version);
                Assert.True(animation.IsThawFormat);
                Assert.Equal(probe.BoneCount!.Value, animation.BoneTracks.Length);
                Assert.Equal(probe.Duration, animation.Duration);
                Assert.Empty(animation.CustomKeys);
                AssertTimelines(animation);

                if (animation.UsesCompressTable)
                {
                    Assert.NotNull(table);
                    Assert.Equal(52, animation.BoneTracks.Length);
                }
                else
                {
                    Assert.True(animation.IsPlatformFormat);
                    Assert.NotEqual(0u, animation.Flags & SkaFile.FlagObjectAnimData);
                    Assert.Single(animation.BoneTracks);
                    Assert.NotNull(animation.BoneTracks[0].BoneNameChecksum);
                }

                bytes += data.Length;
                boneTracks += animation.BoneTracks.Length;
                rotationKeys += animation.BoneTracks.Sum(static track => track.RotationKeys.Length);
                translationKeys += animation.BoneTracks.Sum(static track => track.TranslationKeys.Length);
                customKeys += animation.CustomKeys.Length;
                flags[animation.Flags] = flags.GetValueOrDefault(animation.Flags) + 1;

                buildBytes += data.Length;
                buildBoneTracks += animation.BoneTracks.Length;
                buildRotationKeys += animation.BoneTracks.Sum(static track => track.RotationKeys.Length);
                buildTranslationKeys += animation.BoneTracks.Sum(static track => track.TranslationKeys.Length);
            }

            Assert.Equal(11_494_292, buildBytes);
            Assert.Equal(21_306, buildBoneTracks);
            Assert.Equal(1_404_353, buildRotationKeys);
            Assert.Equal(169_062, buildTranslationKeys);
        }

        Assert.Equal(804, finalHashes.Count);
        Assert.Equal(1_608, flags.Values.Sum());
        Assert.Equal(22_988_584, bytes);
        Assert.Equal(42_612, boneTracks);
        Assert.Equal(2_808_706, rotationKeys);
        Assert.Equal(338_124, translationKeys);
        Assert.Equal(0, customKeys);
        Assert.Equal(3, flags.Count);
        Assert.Equal(804, flags[0x06835000]);
        Assert.Equal(726, flags[0x17011000]);
        Assert.Equal(78, flags[0x17411000]);
    }

    private static void AssertTimelines(SkaAnimation animation)
    {
        var limit = animation.Duration + 1.5f / 60f;
        foreach (var track in animation.BoneTracks)
        {
            for (var index = 0; index < track.RotationKeys.Length; index++)
            {
                var key = track.RotationKeys[index];
                var time = key.Time;
                if (!float.IsFinite(time) || time < 0f || time > limit ||
                    (index > 0 && time < track.RotationKeys[index - 1].Time) ||
                    !float.IsFinite(key.Rotation.X) || !float.IsFinite(key.Rotation.Y) ||
                    !float.IsFinite(key.Rotation.Z) || !float.IsFinite(key.Rotation.W))
                {
                    throw new InvalidDataException(
                        $"Rotation key {index} is non-finite, out of order, or outside duration " +
                        $"{animation.Duration}.");
                }
            }

            for (var index = 0; index < track.TranslationKeys.Length; index++)
            {
                var key = track.TranslationKeys[index];
                var time = key.Time;
                if (!float.IsFinite(time) || time < 0f || time > limit ||
                    (index > 0 && time < track.TranslationKeys[index - 1].Time) ||
                    !float.IsFinite(key.Translation.X) || !float.IsFinite(key.Translation.Y) ||
                    !float.IsFinite(key.Translation.Z))
                {
                    throw new InvalidDataException(
                        $"Translation key {index} is non-finite, out of order, or outside duration " +
                        $"{animation.Duration}.");
                }
            }
        }
    }

    private void AssertTable(string build, string fileName, string expectedSha256)
    {
        var path = paths.FindSampleFile(build, fileName);
        Assert.NotNull(path);
        var data = File.ReadAllBytes(path);
        Assert.Equal(2_048, data.Length);
        Assert.Equal(expectedSha256, Convert.ToHexString(SHA256.HashData(data)));
    }
}