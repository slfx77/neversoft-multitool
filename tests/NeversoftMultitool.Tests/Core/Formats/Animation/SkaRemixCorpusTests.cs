using System.Numerics;
using System.Security.Cryptography;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Animation;

namespace NeversoftMultitool.Tests.Core.Formats.Animation;

public sealed class SkaRemixCorpusTests(TestPaths paths, ITestOutputHelper output)
{
    private static readonly uint[] SupportedAnimationFlags = [0x06919000u, 0x06919100u];

    private const string RemixBuild = "Tony Hawk's Underground 2 Remix (2005-2-15, PSP - Final)";

    [Fact]
    public void PeachPart2_SeparateTimestampPrecedesCompactHeaderAndComponents()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");
        var file = Path.Combine(paths.SampleBuildsDir!, RemixBuild,
            "PSP_GAME", "USRDIR", "datap", "cutscenes", "at_peachsceneprt2.cut.psp");
        Assert.True(File.Exists(file));
        var backend = ArchiveAssetBackend.TryOpenIncludingCut(file);
        Assert.NotNull(backend);
        using var archive = backend.FileSystem;
        var entry = Assert.Single(backend.Entries, static entry =>
            entry.Crc == 0xB2B6F627 && entry.Name.EndsWith(".ska", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(51028, entry.Offset);
        Assert.Equal(388, entry.Size);
        var source = new ArchiveAssetSource(backend, entry);
        var data = source.ReadBytes();
        Assert.Equal("1F5E3EB59F1047061E1B3150A972AC3A49F2A051EE3D4EFB87A37CEEC9AE623E",
            Convert.ToHexString(SHA256.HashData(data)));
        Assert.Equal(new byte[] { 0xD0, 0x06, 0, 0, 0x0D, 0, 0xF8 }, data[0x88..0x8F]);
        var table = SkaArchiveCompressionTableResolver.TryResolve(source);
        Assert.NotNull(table);
        var animation = SkaFile.Parse(data, table);

        Assert.Equal(0x06919100u, animation.Flags);
        Assert.Equal(25, animation.BoneTracks.Length);
        Assert.Equal(5, animation.BoneTracks.Sum(static track => track.RotationKeys.Length));
        Assert.Equal(25, animation.BoneTracks.Sum(static track => track.TranslationKeys.Length));
        Assert.Empty(animation.BoneTracks[0].RotationKeys);
        var key = Assert.Single(animation.BoneTracks[1].RotationKeys);
        Assert.Equal(1744 / 60f, key.Time);
        Assert.Equal(-13 / 64f, key.Rotation.X);
        Assert.Equal(0f, key.Rotation.Y);
        Assert.Equal(8 / 64f, key.Rotation.Z);
        Assert.True(key.Rotation.W > 0);
    }

    [CorpusFact]
    public void AllPhysicalRemixCuts_DecodeBothCompactFamiliesWithExactDeclaredCounts()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");
        var directory = Path.Combine(paths.SampleBuildsDir!, RemixBuild,
            "PSP_GAME", "USRDIR", "datap", "cutscenes");
        var files = Directory.GetFiles(directory, "*.cut.psp").Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(78, files.Length);

        var familyCounts = new Dictionary<uint, int>();
        long bytes = 0, bones = 0, rotations = 0, translations = 0;
        var clips = 0;
        var nonemptyCuts = 0;
        foreach (var file in files)
        {
            TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
            var backend = ArchiveAssetBackend.TryOpenIncludingCut(file);
            Assert.NotNull(backend);
            using var archive = backend.FileSystem;
            var entries = backend.Entries.Where(static entry =>
                entry.Name.EndsWith(".ska", StringComparison.OrdinalIgnoreCase)).ToArray();
            if (entries.Length != 0)
            {
                nonemptyCuts++;
            }

            SkaCompressTable? firstTable = null;
            foreach (var entry in entries)
            {
                var source = new ArchiveAssetSource(backend, entry);
                var table = SkaArchiveCompressionTableResolver.TryResolve(source);
                Assert.NotNull(table);
                firstTable ??= table;
                Assert.Same(firstTable, table);
                var data = source.ReadBytes();
                var animation = SkaFile.Parse(data, table);
                var probe = SkaFile.TryProbe(data);
                Assert.NotNull(probe);
                Assert.Equal(1u, animation.Version);
                Assert.Contains(animation.Flags, SupportedAnimationFlags);
                Assert.Equal(BitConverter.ToUInt32(data, 12), (uint)animation.BoneTracks.Length);
                Assert.Equal(probe.BoneCount, animation.BoneTracks.Length);
                Assert.Equal(probe.Duration, animation.Duration);
                Assert.Equal(BitConverter.ToUInt32(data, 16),
                    (uint)animation.BoneTracks.Sum(static track => track.RotationKeys.Length));
                Assert.Equal(BitConverter.ToUInt32(data, 20),
                    (uint)animation.BoneTracks.Sum(static track => track.TranslationKeys.Length));
                Assert.Equal(0u, BitConverter.ToUInt32(data, 24));
                Assert.Empty(animation.CustomKeys);
                Assert.InRange(animation.BoneTracks.Length, 2, 55);
                foreach (var track in animation.BoneTracks)
                {
                    var lastTime = -1f;
                    foreach (var key in track.RotationKeys)
                    {
                        Assert.True(float.IsFinite(key.Time) && key.Time >= lastTime,
                            $"{file}::{entry.Name}, bone {track.BoneIndex}: descending Q time");
                        AssertFinite(key.Rotation);
                        lastTime = key.Time;
                    }

                    lastTime = -1f;
                    foreach (var key in track.TranslationKeys)
                    {
                        Assert.True(float.IsFinite(key.Time) && key.Time >= lastTime,
                            $"{file}::{entry.Name}, bone {track.BoneIndex}: descending T time");
                        Assert.True(float.IsFinite(key.Translation.X)
                                    && float.IsFinite(key.Translation.Y)
                                    && float.IsFinite(key.Translation.Z));
                        lastTime = key.Time;
                    }
                }

                familyCounts[animation.Flags] = familyCounts.GetValueOrDefault(animation.Flags) + 1;
                clips++;
                bytes += data.Length;
                bones += animation.BoneTracks.Length;
                rotations += animation.BoneTracks.Sum(static track => track.RotationKeys.Length);
                translations += animation.BoneTracks.Sum(static track => track.TranslationKeys.Length);
            }
        }

        output.WriteLine($"Remix: {clips} clips, {bytes} bytes, {bones} tracks, "
                         + $"{rotations} Q keys, {translations} T keys");
        Assert.Equal(68, nonemptyCuts);
        Assert.Equal(5283, clips);
        Assert.Equal(209628, bones);
        Assert.Equal(1813021, rotations);
        Assert.Equal(981734, translations);
        Assert.Equal(2, familyCounts.Count);
        Assert.Equal(3337, familyCounts[0x06919000]);
        Assert.Equal(1946, familyCounts[0x06919100]);
    }

    private static void AssertFinite(Quaternion rotation)
    {
        Assert.True(float.IsFinite(rotation.X) && float.IsFinite(rotation.Y)
                                               && float.IsFinite(rotation.Z) && float.IsFinite(rotation.W));
    }
}