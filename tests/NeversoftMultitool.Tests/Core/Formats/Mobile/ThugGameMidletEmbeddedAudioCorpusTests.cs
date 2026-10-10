using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class ThugGameMidletEmbeddedAudioCorpusTests(TestPaths paths)
{
    private static readonly string[] ExpectedFieldNames = ["db", "dc", "dd"];
    private static readonly int[] ExpectedBytecodeOffsets = [335, 427, 519];
    private static readonly int[] ExpectedBytecodeEnds = [427, 519, 634];
    private static readonly int[] ExpectedClassFileOffsets = [56254, 56346, 56438];
    private static readonly int[] ExpectedFieldReferences = [696, 697, 695];

    private static readonly string[] Releases =
    [
        "f4d087113f3ebff8cfa3e9450430eccbd687e5e5facf158f30b9e49fe427d1cc",
        "2d467bf3d7dde56ea862cf356239ec20bc462ad2fcbe0031166a35465634e297"
    ];

    private static readonly string[] Payloads =
    [
        "024a3a4004000d1c5a06e08350270000",
        "024a3a4004000d1c82d4210334394000",
        "024a3a400400131c82d4210334234210493a0000"
    ];

    [CorpusFact]
    public void BothAuditedClassProfiles_ReconstructExactIndependentToneGoldens()
    {
        var directories = Directories();
        for (var release = 0; release < directories.Length; release++)
        {
            var bytes = File.ReadAllBytes(Path.Combine(directories[release], "h.class"));
            var before = SHA256.HashData(bytes);
            var audio = ThugGameMidletEmbeddedAudio.Parse(bytes);
            Assert.Equal(release == 0 ? 0 : 3, audio.Tones.Count);
            for (var index = 0; index < audio.Tones.Count; index++)
            {
                var tone = audio.Tones[index];
                Assert.Equal(Payloads[index], Convert.ToHexStringLower(tone.Bytes));
                Assert.Equal(ExpectedFieldNames[index], tone.Field);
                Assert.Equal(ExpectedBytecodeOffsets[index], tone.BytecodeOffset);
                Assert.Equal(ExpectedBytecodeEnds[index], tone.BytecodeEndExclusive);
                Assert.Equal(ExpectedClassFileOffsets[index], tone.ClassFileOffset);
                Assert.Equal(ExpectedFieldReferences[index], tone.FieldReference);
                Assert.Equal(new int[][] { [2, 6], [7], [0, 3, 5] }[index], tone.CueIds);
                Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(Convert.FromHexString(Payloads[index]))),
                    tone.Sha256);
            }

            Assert.Equal(before, SHA256.HashData(bytes));
            bytes[^1] ^= 1;
            Assert.Throws<NotSupportedException>(() => ThugGameMidletEmbeddedAudio.Parse(bytes));
        }
    }

    [CorpusFact]
    public void OptionalAudioExport_PreservesOriginalClassesAndEmitsProvenanceWithoutInlineBytes()
    {
        var directories = Directories();
        var output = Path.Combine(Path.GetTempPath(), "nmt-gamemidlet-ota-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(output);
        try
        {
            for (var release = 0; release < directories.Length; release++)
            {
                var folder = Path.Combine(output, release.ToString());
                var source = Path.Combine(directories[release], "h.class");
                var before = SHA256.HashData(File.ReadAllBytes(source));
                Assert.Equal(0, ThugGameMidletCommand.Execute(directories[release], folder, embeddedAudio: true));
                Assert.Equal(before, SHA256.HashData(File.ReadAllBytes(source)));
                using var json =
                    JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "audio", "embedded_tones.json")));
                Assert.Equal(Path.GetFullPath(source), json.RootElement.GetProperty("source").GetString());
                var tones = json.RootElement.GetProperty("audio").GetProperty("tones").EnumerateArray().ToArray();
                Assert.Equal(release == 0 ? 0 : 3, tones.Length);
                for (var index = 0; index < tones.Length; index++)
                {
                    Assert.False(tones[index].TryGetProperty("bytes", out _));
                    Assert.Equal(Convert.FromHexString(Payloads[index]),
                        File.ReadAllBytes(Path.Combine(folder, "audio",
                            tones[index].GetProperty("fileName").GetString()!)));
                }
            }
        }
        finally
        {
            Directory.Delete(output, true);
        }
    }

    private string[] Directories()
    {
        var root = paths.SampleBuildsDir;
        Assert.SkipWhen(root == null, "Imported GameMIDlet corpus unavailable.");
        var pathsToCheck = Releases.Select(release =>
                MobileCorpus.Contents(root, release,
                    Path.Combine("Tony Hawk's Underground (J2ME - Variants)", "Variants", release)))
            .ToArray();
        Assert.SkipWhen(pathsToCheck.Any(directory => !File.Exists(Path.Combine(directory, "h.class"))),
            "Imported GameMIDlet corpus unavailable.");
        return pathsToCheck;
    }
}