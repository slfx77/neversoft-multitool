using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Audio;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

public sealed class FluidSynthMidiCorpusTests(TestPaths paths)
{
    [CorpusFact]
    public void All51StreamsMatchIndependentlyScheduledFloatToPcmWithCompleteVoiceReleases()
    {
        var builds = paths.SampleBuildsDir;
        Assert.SkipWhen(builds == null, "Imported mobile corpus unavailable.");
        var repository = Path.GetFullPath(Path.Combine(builds, "..", ".."));
        var tools = Path.Combine(repository, "output", "research-tools", "mobile-midi");
        var library = Path.Combine(tools, "fluidsynth", "fluidsynth-v2.6.0-win10-x64-cpp11", "bin",
            "libfluidsynth-3.dll");
        var font = Path.Combine(tools, "GeneralUser-GS.sf2");
        Assert.SkipWhen(!OperatingSystem.IsWindows() || !File.Exists(library) || !File.Exists(font),
            "Pinned isolated FluidSynth/SoundFont reference unavailable.");
        using var golden =
            JsonDocument.Parse(File.ReadAllText(Path.Combine(paths.GoldenFilesDir!, "MobileMidiAudio.json")));
        using var midiGolden =
            JsonDocument.Parse(File.ReadAllText(Path.Combine(paths.GoldenFilesDir!, "MobileMidi.json")));
        using var catalog = JsonDocument.Parse(File.ReadAllText(Path.Combine(builds, "mobile-catalog.json")));
        var packages = catalog.RootElement.GetProperty("variants").EnumerateArray()
            .Where(v => v.GetProperty("status").GetString() == "imported")
            .ToDictionary(v => v.GetProperty("sha256").GetString()!, v => v.GetProperty("outputPath").GetString()!);
        Assert.Equal(golden.RootElement.GetProperty("librarySha256").GetString(), Hash(File.ReadAllBytes(library)));
        Assert.Equal(
            golden.RootElement.GetProperty("toolchain").GetProperty("soundFont").GetProperty("sha256").GetString(),
            Hash(File.ReadAllBytes(font)));
        var sources = midiGolden.RootElement.EnumerateArray().ToDictionary(e => e.GetProperty("sha256").GetString()!);
        var records = golden.RootElement.GetProperty("streams");
        Assert.Equal(51, records.GetArrayLength());
        long totalFrames = 0;
        var substitutions = 0;
        foreach (var expected in records.EnumerateArray())
        {
            var digest = expected.GetProperty("sourceSha256").GetString()!;
            var source = sources[digest];
            var raw = ReadOriginal(builds, packages, source);
            Assert.Equal(digest, Hash(raw));
            using var pcm = new MemoryStream();
            var result = FluidSynthMidiRenderer.Render(StandardMidiFile.Parse(raw), pcm, library, font);
            Assert.Equal("2.6.0", result.SynthVersion);
            Assert.Equal(expected.GetProperty("eventEndFrame").GetInt32(), result.EventEndFrame);
            Assert.Equal(expected.GetProperty("releaseFrames").GetInt32(), result.ReleaseFrames);
            Assert.Equal(expected.GetProperty("channelEvents").GetInt32(), result.ChannelEvents);
            Assert.Equal(expected.GetProperty("frames").GetInt32(), result.Frames);
            Assert.Equal(result.Frames * 4L, pcm.Length);
            var selections = expected.GetProperty("presetSelections").EnumerateArray().ToArray();
            Assert.Equal(selections.Length, result.PresetSelections.Count);
            for (var index = 0; index < selections.Length; index++)
            {
                var item = selections[index];
                var actual = result.PresetSelections[index];
                Assert.Equal(NullableInt(item, "track"), actual.Track);
                Assert.Equal(NullableInt(item, "order"), actual.Order);
                Assert.Equal(item.GetProperty("tick").GetInt64(), actual.Tick);
                Assert.Equal(item.GetProperty("channel").GetInt32(), actual.Channel);
                Assert.Equal(item.GetProperty("requestedBank").GetInt32(), actual.RequestedBank);
                Assert.Equal(item.GetProperty("requestedProgram").GetInt32(), actual.RequestedProgram);
                Assert.Equal(NullableInt(item, "actualBank"), actual.ActualBank);
                Assert.Equal(NullableInt(item, "actualProgram"), actual.ActualProgram);
                Assert.Equal(item.GetProperty("name").GetString(), actual.Name);
                Assert.Equal(item.GetProperty("substituted").GetBoolean(), actual.Substituted);
            }

            substitutions += result.PresetSelections.Count(item => item.Substituted);
            Assert.Equal(expected.GetProperty("pcmSha256").GetString(),
                Convert.ToHexStringLower(SHA256.HashData(pcm.GetBuffer().AsSpan(0, (int)pcm.Length))));
            totalFrames += result.Frames;
        }

        Assert.Equal(52626584, totalFrames);
        Assert.Equal(3, substitutions);
    }

    private static int? NullableInt(JsonElement item, string name)
    {
        return item.GetProperty(name).ValueKind == JsonValueKind.Null
            ? null
            : item.GetProperty(name).GetInt32();
    }

    internal static byte[] ReadOriginal(string builds, IReadOnlyDictionary<string, string> packages, JsonElement source)
    {
        var location = source.GetProperty("locations")[0];
        var hash = location.GetProperty("package").GetString()!;
        var directory = Path.Combine(builds, packages[hash]);
        var jarPath = Path.Combine(directory, "original.jar");
        Assert.Equal(hash, Hash(File.ReadAllBytes(jarPath)));
        var member = location.GetProperty("member").GetString()!;
        using var jar = ZipFile.OpenRead(jarPath);
        if (member.StartsWith("graph:", StringComparison.Ordinal))
        {
            foreach (var entry in jar.Entries.Where(e => !e.FullName.EndsWith('/')))
            {
                using var encoded = entry.Open();
                using var output = new MemoryStream();
                encoded.CopyTo(output);
                Assert.Equal(output.ToArray(), File.ReadAllBytes(Path.Combine(directory, "Contents", entry.FullName)));
            }

            var bundle = ThawGraphBundleFile.Parse(
                JamdatArchive.ReadData(Path.Combine(directory, "Contents", "game.0")),
                File.ReadAllBytes(Path.Combine(directory, "Contents", "i.class")));
            var match = Regex.Match(member, @"^graph:(\d+)/node:(\d+)@(\d+)$");
            Assert.True(match.Success);
            var node = bundle.Graphs[int.Parse(match.Groups[1].Value)].Nodes[int.Parse(match.Groups[2].Value)];
            Assert.Equal(int.Parse(match.Groups[3].Value), node.Offset);
            return node.Bytes!;
        }

        var marker = member.IndexOf("#id=", StringComparison.Ordinal);
        var name = marker < 0 ? member : member[..marker];
        var item = jar.GetEntry(name);
        Assert.NotNull(item);
        using var input = item.Open();
        using var bytes = new MemoryStream();
        input.CopyTo(bytes);
        if (marker < 0)
        {
            return bytes.ToArray();
        }

        var offset = int.Parse(member[(member.LastIndexOf('@') + 1)..]);
        return bytes.ToArray().AsSpan(offset, source.GetProperty("bytes").GetInt32()).ToArray();
    }

    private static string Hash(byte[] raw)
    {
        return Convert.ToHexStringLower(SHA256.HashData(raw));
    }
}