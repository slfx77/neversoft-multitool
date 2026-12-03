using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Audio;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

public sealed class NokiaOtaAudioCorpusTests(TestPaths paths)
{
    [CorpusFact]
    public void AllLooseEmbeddedAndBundledToneLocationsMatchIndependentInstructionsAndRationalTimeline()
    {
        var root = paths.SampleBuildsDir;
        Assert.SkipWhen(root == null || !File.Exists(Path.Combine(root, "mobile-catalog.json")),
            "Imported mobile corpus unavailable.");
        using var golden =
            JsonDocument.Parse(File.ReadAllText(Path.Combine(paths.GoldenFilesDir!, "NokiaOtaAudio.json")));
        var locations = 0;
        var distinctNotes = 0;
        var distinctFrames = 0;
        Assert.Equal(16, golden.RootElement.GetArrayLength());
        foreach (var expected in golden.RootElement.EnumerateArray())
        {
            var expectedNotes = expected.GetProperty("notes").EnumerateArray().ToArray();
            distinctNotes += expectedNotes.Length;
            distinctFrames += expected.GetProperty("frameCount").GetInt32();
            foreach (var source in expected.GetProperty("sources").EnumerateArray())
            {
                locations++;
                string sourcePath;
                if (source.TryGetProperty("packageSha256", out var package))
                {
                    var packageHash = package.GetString()!;
                    if (source.TryGetProperty("member", out var member))
                    {
                        sourcePath = Path.Combine(MobileCorpus.Contents(root, packageHash), member.GetString()!);
                    }
                    else
                    {
                        sourcePath = source.TryGetProperty("path", out var legacyPath)
                            ? MobileCorpus.Package(root, packageHash, Path.GetDirectoryName(legacyPath.GetString()!)!)
                            : MobileCorpus.Package(root, packageHash);
                    }
                }
                else
                {
                    sourcePath = Path.Combine(root, source.GetProperty("path").GetString()!);
                }
                var bytes = source.TryGetProperty("packageSha256", out _)
                    ? File.ReadAllBytes(sourcePath)
                    : MobileCorpus.ReadLegacyContent(root, source.GetProperty("path").GetString()!);
                if (source.TryGetProperty("bundle", out var bundleName))
                {
                    Assert.Equal(source.GetProperty("packageSha256").GetString(), Hash(bytes));
                    using var jar = ArchiveFileSystem.TryOpen(sourcePath);
                    Assert.NotNull(jar);
                    var bundleEntry = Assert.Single(jar.Entries, entry => entry.Name == bundleName.GetString());
                    Assert.Equal(source.GetProperty("bundleSha256").GetString(), Hash(jar.ReadEntry(bundleEntry)));
                    using var bundle = jar.TryOpenNested(bundleEntry);
                    Assert.NotNull(bundle);
                    var name = $"resource_{source.GetProperty("resourceId").GetInt32():D3}_type_02.ott";
                    var entry = Assert.Single(bundle.Entries, entry => entry.Name == name);
                    Assert.Equal(source.GetProperty("offset").GetInt32(), entry.Offset);
                    bytes = bundle.ReadEntry(entry);
                }

                if (source.TryGetProperty("field", out var field))
                {
                    Assert.Equal(source.GetProperty("classSha256").GetString(), Hash(bytes));
                    var tone = Assert.Single(ThugGameMidletEmbeddedAudio.Parse(bytes).Tones
, t => t.Field == field.GetString());
                    Assert.Equal(source.GetProperty("classFileOffset").GetInt32(), tone.ClassFileOffset);
                    bytes = tone.Bytes;
                }

                Assert.Equal(expected.GetProperty("sourceSha256").GetString(), Hash(bytes));
                var actual = NokiaOtaAudio.ReadTimeline(bytes);
                Assert.Equal(expected.GetProperty("frameCount").GetInt32(), actual.FrameCount);
                Assert.Equal(expectedNotes.Length, actual.Notes.Length);
                for (var i = 0; i < expectedNotes.Length; i++)
                {
                    var n = expectedNotes[i];
                    Assert.Equal(new NokiaOtaAudio.Note(n.GetProperty("pitch").GetInt32(),
                        n.GetProperty("scale").GetInt32(),
                        n.GetProperty("tempo").GetInt32(), n.GetProperty("volume").GetInt32(),
                        n.GetProperty("style").GetInt32(),
                        n.GetProperty("startFrame").GetInt32(), n.GetProperty("frameCount").GetInt32(),
                        n.GetProperty("audibleFrames").GetInt32()), actual.Notes[i]);
                }

                var song = expected.GetProperty("song");
                Assert.Equal(song.GetProperty("title").GetString(), actual.Song.Title);
                var patterns = song.GetProperty("patterns").EnumerateArray().ToArray();
                Assert.Equal(patterns.Length, actual.Song.Patterns.Length);
                for (var p = 0; p < patterns.Length; p++)
                {
                    var pattern = patterns[p];
                    Assert.Equal(pattern.GetProperty("id").GetInt32(), actual.Song.Patterns[p].Id);
                    Assert.Equal(pattern.GetProperty("repeats").GetInt32(), actual.Song.Patterns[p].Repeats);
                    var instructions = pattern.GetProperty("instructions").EnumerateArray().ToArray();
                    Assert.Equal(instructions.Length, actual.Song.Patterns[p].Instructions.Length);
                    for (var i = 0; i < instructions.Length; i++)
                    {
                        var instruction = instructions[i];
                        var op = Enum.Parse<NokiaOtaAudio.Op>(instruction.GetProperty("op").GetString()!, true);
                        var note = op == NokiaOtaAudio.Op.Note;
                        Assert.Equal(new NokiaOtaAudio.Instruction(op,
                                instruction.GetProperty(note ? "note" : "value").GetInt32(),
                                note ? instruction.GetProperty("duration").GetInt32() : 0,
                                note ? instruction.GetProperty("modifier").GetInt32() : 0),
                            actual.Song.Patterns[p].Instructions[i]);
                    }
                }
            }
        }

        // Notes and frames are per distinct tone (golden-internal); locations are wherever the corpus holds them.
        Assert.NotEqual(0, locations);
        Assert.Equal(456, distinctNotes);
        Assert.Equal(1463060, distinctFrames);
    }

    private static string Hash(byte[] data)
    {
        return Convert.ToHexStringLower(SHA256.HashData(data));
    }
}