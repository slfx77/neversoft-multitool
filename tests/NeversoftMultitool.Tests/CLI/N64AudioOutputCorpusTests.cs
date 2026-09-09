using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.CLI;

public sealed class N64AudioOutputCorpusTests(TestPaths paths, ITestOutputHelper output)
{
    [CorpusTheory]
    [InlineData("thps1", "Tony Hawk's Pro Skater (2000-2-29, N64 - Final)", "Tony Hawk's Pro Skater (USA).z64", 178,
        178, 0)]
    [InlineData("thps2", "Tony Hawk's Pro Skater 2 (2001-8-21, N64 - Final)", "Tony Hawk's Pro Skater 2 (USA).z64", 993,
        911, 82)]
    [InlineData("thps3", "Tony Hawk's Pro Skater 3 (2002-8-20, N64 - Final)", "Tony Hawk's Pro Skater 3 (USA).z64", 758,
        696, 62)]
    [InlineData("spiderman", "Spider-Man (2000-11-21, N64 - Final)", "Spider-Man (USA).z64", 2923, 2690, 233)]
    public void FullRomExport_WritesEveryPlayableReferenceWithCompleteWavAndCatalogIdentity(
        string game, string build, string romName, int expectedRows, int expectedWritten, int expectedUnavailable)
    {
        var token = TestContext.Current.CancellationToken;
        var romPath = paths.FindSampleFile(build, romName);
        Assert.SkipWhen(romPath == null, $"{build} ROM sample not available");
        using var session = new N64RomAudioSession(new FileSystemAssetSource(romPath));
        var catalog = session.GetCatalog(token);
        var entries = session.Enumerate(token);
        Assert.Equal(expectedRows, entries.Count);
        Assert.Equal(expectedWritten, entries.Count(entry => entry.IsPlayable));
        Assert.Equal(expectedUnavailable, entries.Count(entry => !entry.IsPlayable));

        // Retain real outputs and failed/in-progress reports for inspection.
        // A fresh private run leaf never overwrites a previous acceptance run.
        var outputRoot = FindRepositoryTestOutput();
        var destination = Path.Combine(outputRoot, "n64-audio-tab-20260905", "exports", game,
            "run-" + DateTime.UtcNow.ToString("yyyyMMddTHHmmssfffZ") + "-" + Guid.NewGuid().ToString("N"));
        output.WriteLine($"Retained N64 {game} export: {destination}");
        var result = N64AudioOutput.ExportAll(session, destination, [romPath], token);
        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(expectedWritten, result.SamplesWritten);

        var reportPath = Path.Combine(destination, "catalog.json");
        using var report = JsonDocument.Parse(File.ReadAllBytes(reportPath));
        var root = report.RootElement;
        Assert.Equal("completed", root.GetProperty("completionState").GetString());
        Assert.Equal(1, root.GetProperty("schemaVersion").GetInt32());
        Assert.Equal(expectedWritten, root.GetProperty("samplesWritten").GetInt32());
        Assert.Equal(expectedUnavailable, root.GetProperty("unavailableEntries").GetInt32());
        Assert.Equal(expectedRows, root.GetProperty("entries").GetArrayLength());
        Assert.Equal(0, root.GetProperty("failures").GetArrayLength());
        var identity = root.GetProperty("identity");
        Assert.Equal(catalog.Identity.RomSha256, identity.GetProperty("romSha256").GetString());
        Assert.Equal(catalog.Identity.RomLength, identity.GetProperty("romLength").GetInt32());
        Assert.Equal(catalog.Identity.PointerSource, identity.GetProperty("pointerSource").GetString());
        Assert.Equal(catalog.Identity.WaveSource, identity.GetProperty("waveSource").GetString());
        Assert.Equal(catalog.Identity.FxSource, identity.GetProperty("fxSource").GetString());
        Assert.Equal(catalog.Identity.RuntimeProfile.BootSha256,
            identity.GetProperty("runtimeProfile").GetProperty("bootSha256").GetString());
        Assert.All(root.GetProperty("entries").EnumerateArray(), row =>
            Assert.Equal(catalog.Identity.RomSha256, row.GetProperty("id").GetProperty("romSha256").GetString()));

        foreach (var entry in entries)
        {
            token.ThrowIfCancellationRequested();
            var wavPath = N64AudioOutput.ResolveOutputPath(destination, entry.OutputRelativePath);
            Assert.Equal(entry.IsPlayable, File.Exists(wavPath));
            if (entry.IsPlayable)
            {
                AssertWav(wavPath, entry);
            }
        }

        Assert.Equal(expectedWritten, Directory.GetFiles(destination, "*.wav", SearchOption.AllDirectories).Length);
        Assert.Empty(Directory.GetFiles(destination, ".*.tmp", SearchOption.AllDirectories));
        using var source = File.OpenRead(romPath);
        Assert.Equal(catalog.Identity.RomSha256, Convert.ToHexString(SHA256.HashData(source)));
        output.WriteLine(
            $"Verified {expectedWritten} complete WAVs; {expectedUnavailable} unavailable rows; source SHA unchanged.");
    }

    private static string FindRepositoryTestOutput()
    {
        // TestPaths.TestOutputDir selects the nearest existing directory; a
        // previous test can have created one beside the compiled executable.
        // Retained acceptance artifacts belong beside the root solution only.
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory != null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "NeversoftMultitool.slnx")))
            {
                return Path.Combine(directory.FullName, "TestOutput");
            }
        }

        throw new DirectoryNotFoundException("Could not locate repository solution for retained N64 audio exports.");
    }

    private static void AssertWav(string path, N64RomAudioEntry entry)
    {
        using var stream = File.OpenRead(path);
        using var reader = new BinaryReader(stream, Encoding.ASCII);
        Assert.Equal("RIFF", Encoding.ASCII.GetString(reader.ReadBytes(4)));
        Assert.Equal(stream.Length - 8, reader.ReadUInt32());
        Assert.Equal("WAVE", Encoding.ASCII.GetString(reader.ReadBytes(4)));
        var formatCount = 0;
        var dataCount = 0;
        var loopCount = 0;
        while (stream.Position < stream.Length)
        {
            Assert.True(stream.Length - stream.Position >= 8, "Truncated WAV chunk header");
            var kind = Encoding.ASCII.GetString(reader.ReadBytes(4));
            var size = reader.ReadUInt32();
            var start = stream.Position;
            var end = checked(start + size);
            Assert.InRange(end, start, stream.Length);
            switch (kind)
            {
                case "fmt ":
                    formatCount++;
                    Assert.Equal(16u, size);
                    Assert.Equal(1, reader.ReadUInt16());
                    Assert.Equal(entry.ChannelCount, reader.ReadUInt16());
                    Assert.Equal(entry.SampleRateHz, (int)reader.ReadUInt32());
                    Assert.Equal(entry.SampleRateHz * entry.ChannelCount * 2, (long)reader.ReadUInt32());
                    Assert.Equal(entry.ChannelCount * 2, reader.ReadUInt16());
                    Assert.Equal(16, reader.ReadUInt16());
                    break;
                case "data":
                    dataCount++;
                    Assert.Equal((long)entry.OutputSampleFrameCount * entry.ChannelCount * 2, size);
                    Assert.True(size > 0);
                    break;
                case "smpl":
                    loopCount++;
                    Assert.Equal(60u, size);
                    stream.Position = start + 28;
                    Assert.Equal(1u, reader.ReadUInt32());
                    Assert.Equal(0u, reader.ReadUInt32());
                    Assert.Equal(0u, reader.ReadUInt32());
                    Assert.Equal(0u, reader.ReadUInt32());
                    var loopStart = reader.ReadUInt32();
                    var loopEnd = reader.ReadUInt32();
                    Assert.InRange(loopEnd, loopStart, entry.OutputSampleFrameCount - 1L);
                    Assert.Equal(0u, reader.ReadUInt32());
                    Assert.Equal(0u, reader.ReadUInt32());
                    break;
                default:
                    Assert.Fail($"Unexpected generated WAV chunk {kind}");
                    break;
            }

            stream.Position = checked(end + (size & 1));
            Assert.True(stream.Position <= stream.Length);
        }

        Assert.Equal(stream.Length, stream.Position);
        Assert.Equal(1, formatCount);
        Assert.Equal(1, dataCount);
        Assert.InRange(loopCount, 0, 1);
    }
}