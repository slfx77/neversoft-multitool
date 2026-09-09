using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Audio;
using NeversoftMultitool.Core.Formats.Video;
using TempDirectory = NeversoftMultitool.Tests.Core.Formats.Audio.MobileAudioTempDirectory;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

public sealed class MobileAudioCorpusTests(TestPaths paths)
{
    [Fact]
    public void Kvag_AllTenZodiacSongsMatchIndependentFfmpegPcm()
    {
        using var golden = Golden();
        var root = Assert.Single(Imported("Zodiac"));
        using var archive =
            ArchiveFileSystem.TryOpen(Directory.GetFiles(root, "THSL.dat", SearchOption.AllDirectories).Single());
        Assert.NotNull(archive);
        foreach (var expected in golden.RootElement.GetProperty("kvag").EnumerateArray())
        {
            var name = expected.GetProperty("name").GetString();
            var entry = Assert.Single(archive.Entries, entry => entry.Name == name);
            var data = archive.ReadEntry(entry);
            Assert.Equal(expected.GetProperty("sourceSha256").GetString(), Hash(data));
            var pcm = KvagAudio.Decode(data);
            var bytes = MemoryMarshal.AsBytes(pcm.AsSpan());
            Assert.Equal(expected.GetProperty("pcmBytes").GetInt32(), bytes.Length);
            Assert.Equal(expected.GetProperty("pcmSha256").GetString(), Hash(bytes));
        }

        Assert.Equal(10, golden.RootElement.GetProperty("kvag").GetArrayLength());
    }

    [Theory]
    [InlineData(1, "fdb4db031c178ed5540cb6f6ad063c5f02769f24993b6541b3d905843654982a")]
    [InlineData(2, "a912e26b6127e62cf97efd6c0f39581e51077a23211363358dd51127d8ac8206")]
    public void Kvag_AllNibbleValuesMatchIndependentMonoAndStereoReference(int channels, string expected)
    {
        var pcm = KvagAudio.Decode(MobileAudioTests.Kvag(Enumerable.Range(0, 256).Select(i => (byte)i).ToArray(),
            channels));
        Assert.Equal(expected, Hash(MemoryMarshal.AsBytes(pcm.AsSpan())));
    }

    [Fact(Explicit = true)]
    public void Ogg_AllSevenNgageSongsConvertToReferencePcm()
    {
        Assert.SkipWhen(SfdConverter.FindFfmpeg(TestContext.Current.CancellationToken) == null, "FFmpeg unavailable.");
        using var golden = Golden();
        var root = Assert.Single(Imported("N-Gage"));
        using var temp = new TempDirectory();
        foreach (var expected in golden.RootElement.GetProperty("ogg").EnumerateArray())
        {
            var name = expected.GetProperty("name").GetString()!;
            var file = Directory.GetFiles(root, name, SearchOption.AllDirectories).Single();
            ConvertAndCheck(File.ReadAllBytes(file), "OGG", name, temp.Path, expected);
        }

        Assert.Equal(7, golden.RootElement.GetProperty("ogg").GetArrayLength());
    }

    [Fact(Explicit = true)]
    public void Mp3_DownhillJamAlternateSoundtrackMatchesReferencePcm()
    {
        Assert.SkipWhen(SfdConverter.FindFfmpeg(TestContext.Current.CancellationToken) == null, "FFmpeg unavailable.");
        using var golden = Golden();
        var expected = Assert.Single(golden.RootElement.GetProperty("mp3").EnumerateArray());
        var file = Assert.Single(Imported("J2ME").SelectMany(root => Directory.GetFiles(
            Path.Combine(root, "Contents"), "*.mp3", SearchOption.AllDirectories)));
        var data = File.ReadAllBytes(file);
        Assert.Equal(expected.GetProperty("sourceSha256").GetString(), Hash(data));
        var info = Assert.IsType<MobileAudioFormatSupport.Info>(MobileAudioFormatSupport.Probe(data));
        Assert.Equal("MP3", info.Format);
        Assert.Equal(93, info.PayloadOffset);
        Assert.Equal(237600, info.PayloadLength);
        Assert.Equal(3974, info.TrailingPadding);
        Assert.Equal(59.4, info.DurationSeconds);
        using var temp = new TempDirectory();
        ConvertAndCheck(data, "MP3", "music", temp.Path, expected);
        Assert.Equal(expected.GetProperty("sourceSha256").GetString(), Hash(File.ReadAllBytes(file)));
    }

    [Fact(Explicit = true)]
    public void Amr_AllPackagesProbeAndEveryDistinctClipMatchesReferencePcm()
    {
        Assert.SkipWhen(SfdConverter.FindFfmpeg(TestContext.Current.CancellationToken) == null, "FFmpeg unavailable.");
        using var golden = Golden();
        var expected = golden.RootElement.GetProperty("amr").EnumerateArray()
            .ToDictionary(item => item.GetProperty("sourceSha256").GetString()!);
        var seen = new HashSet<string>();
        using var temp = new TempDirectory();
        var count = 0;
        foreach (var root in Imported("J2ME"))
        {
            foreach (var file in Directory.GetFiles(Path.Combine(root, "Contents"), "*.amr", SearchOption.AllDirectories))
            {
                count++;
                var data = File.ReadAllBytes(file);
                Assert.Equal("AMR", MobileAudioFormatSupport.Probe(data)?.Format);
                var digest = Hash(data);
                if (seen.Add(digest))
                {
                    ConvertAndCheck(data, "AMR", digest, temp.Path, expected[digest]);
                }
            }
        }

        Assert.Equal(204, count);
        Assert.Equal(expected.Count, seen.Count);
    }

    private static void ConvertAndCheck(byte[] data, string format, string stem, string output, JsonElement expected)
    {
        var result = MobileAudioFormatSupport.ConvertToWav(format, data, stem, output);
        Assert.NotNull(result);
        Assert.True(result.Success, result.ErrorMessage);
        var wave = File.ReadAllBytes(Path.Combine(output, stem + ".wav"));
        Assert.True(RiffWaveReader.TryRead(wave, out var info));
        var pcm = wave.AsSpan(info.DataOffset, info.DataLength);
        Assert.Equal(expected.GetProperty("pcmBytes").GetInt32(), pcm.Length);
        Assert.Equal(expected.GetProperty("pcmSha256").GetString(), Hash(pcm));
    }

    private JsonDocument Golden()
    {
        Assert.NotNull(paths.GoldenFilesDir);
        return JsonDocument.Parse(File.ReadAllText(Path.Combine(paths.GoldenFilesDir, "MobileAudio.json")));
    }

    private string[] Imported(string platform)
    {
        var root = paths.SampleBuildsDir;
        Assert.SkipWhen(root == null || !File.Exists(Path.Combine(root, "mobile-catalog.json")),
            "Mobile corpus unavailable.");
        using var catalog = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "mobile-catalog.json")));
        return catalog.RootElement.GetProperty("variants").EnumerateArray()
            .Where(item => item.GetProperty("status").GetString() == "imported"
                           && item.GetProperty("title").GetProperty("platform").GetString() == platform)
            .Select(item => Path.Combine(root, item.GetProperty("outputPath").GetString()!)).ToArray();
    }

    private static string Hash(ReadOnlySpan<byte> bytes)
    {
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }
}