using System.CommandLine;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Gbc;

namespace NeversoftMultitool.Tests.CLI;

public sealed class GbcAudioEventsThps3Tests(TestPaths paths)
{
    [Fact]
    public void SharedCommandExportsPrimaryRequestAndUntimedUpdatesWithCompleteStates()
    {
        WithSource((root, input, rom) =>
        {
            var output = Path.Combine(root, "export");
            Assert.Equal(0, GbcAudioEventsCommand.Execute(input, 1, 2, 3, output));
            Assert.Equal(5, Directory.GetFiles(output).Length);
            using var manifest =
                JsonDocument.Parse(File.ReadAllBytes(Path.Combine(output, "gbc-audio-events-manifest.json")));
            using var events = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(output, "gbc-audio-events.json")));
            var m = manifest.RootElement;
            var e = events.RootElement;
            Assert.Equal("thps3-gbc", m.GetProperty("titleId").GetString());
            Assert.Equal(Hash(rom), m.GetProperty("sourceSha256").GetString());
            Assert.Equal(Hash(rom), e.GetProperty("sourceSha256").GetString());
            Assert.Equal(63, m.GetProperty("driverBank").GetInt32());
            Assert.Equal(0xC400, m.GetProperty("nativeStateAddress").GetInt32());
            Assert.Equal(3, m.GetProperty("updates").GetInt32());
            Assert.False(m.TryGetProperty("vBlanks", out _));
            Assert.Contains("no frame/cycle duration", m.GetProperty("timingPolicy").GetString());
            Assert.Contains("not a stop", m.GetProperty("selection").GetProperty("primaryZeroPolicy").GetString());
            Assert.True(m.GetProperty("selection").GetProperty("effectAccepted").GetBoolean());
            var catalogJson = m.GetProperty("catalog");
            Assert.Equal(7, catalogJson.GetProperty("primarySequences").GetArrayLength());
            Assert.Equal(32, catalogJson.GetProperty("secondaryEffects").GetArrayLength());
            Assert.Equal(2, catalogJson.GetProperty("allowedSourceRanges").GetArrayLength());
            Assert.Contains("not consumed", catalogJson.GetProperty("sourceReadPolicy").GetString());

            // Integration metadata is checked here; original-instruction/native
            // correctness belongs to the independent sequencer golden tests.
            var sequencer = GbcThps3AudioSequencer.CreateCold(GbcThps3AudioCatalog.Load(rom));
            State("initial", sequencer.CaptureState());
            Writes(sequencer.InitialRegisterWrites, e.GetProperty("nativeInitialization"));
            var primary = sequencer.SelectPrimary(1);
            Operation(primary, e.GetProperty("primarySelection"));
            var secondary = sequencer.RequestSecondary(2);
            Writes(secondary.Writes, e.GetProperty("secondaryRequest").GetProperty("writes"));
            Assert.Equal(secondary.SourceReads,
                e.GetProperty("secondaryRequest").GetProperty("sourceReads").GetInt32());
            State("requested", secondary.State);
            var count = sequencer.InitialRegisterWrites.Count + primary.Writes.Count + secondary.Writes.Count;
            var updates = e.GetProperty("updates");
            Assert.Equal(3, updates.GetArrayLength());
            for (var index = 0; index < 3; index++)
            {
                var step = sequencer.AdvanceUpdate();
                Assert.Equal(index, updates[index].GetProperty("index").GetInt32());
                Operation(step, updates[index]);
                count += step.Writes.Count;
            }

            State("final", sequencer.CaptureState());
            Assert.Equal(count, m.GetProperty("eventCount").GetInt32());
            Assert.Equal(4, m.GetProperty("artifacts").GetArrayLength());
            foreach (var artifact in m.GetProperty("artifacts").EnumerateArray())
            {
                var raw = File.ReadAllBytes(Path.Combine(output, artifact.GetProperty("path").GetString()!));
                Assert.Equal(raw.Length, artifact.GetProperty("bytes").GetInt32());
                Assert.Equal(Hash(raw), artifact.GetProperty("sha256").GetString());
            }

            Assert.Equal(rom, File.ReadAllBytes(input));

            void State(string name, GbcThps3AudioSequencer.Snapshot expected)
            {
                var raw = File.ReadAllBytes(Path.Combine(output, name + "-state.bin"));
                Assert.Equal(111, raw.Length);
                Assert.Equal(expected.NativeBytes, raw);
                Metadata(expected, m.GetProperty(name + "State"));
            }
        });
    }

    [Fact]
    public void PrimaryZeroStillInitializesAndAnOmittedEffectMakesNoRequest()
    {
        WithSource((root, input, _) =>
        {
            var output = Path.Combine(root, "export");
            Assert.Equal(0, GbcAudioEventsCommand.Execute(input, 0, null, 1, output));
            using var manifest =
                JsonDocument.Parse(File.ReadAllBytes(Path.Combine(output, "gbc-audio-events-manifest.json")));
            using var events = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(output, "gbc-audio-events.json")));
            Assert.Equal(JsonValueKind.Null, events.RootElement.GetProperty("secondaryRequest").ValueKind);
            Assert.Equal(27, events.RootElement.GetProperty("primarySelection").GetProperty("writes").GetArrayLength());
            var selection = manifest.RootElement.GetProperty("selection");
            Assert.Equal(JsonValueKind.Null, selection.GetProperty("effectAccepted").ValueKind);
            Assert.Equal(JsonValueKind.Null, selection.GetProperty("secondary").ValueKind);
            Assert.Equal(0, selection.GetProperty("musicSlot").GetInt32());
        });
    }

    [Fact]
    public void TitleSpecificLimitsAndUnknownSourceRejectBeforePublication()
    {
        WithSource((root, input, original) =>
        {
            var output = Path.Combine(root, "export");
            foreach (var (music, effect, steps) in new[]
                         { (-1, 1, 1), (7, 1, 1), (1, -1, 1), (1, 32, 1), (1, 1, 0), (1, 1, 3601) })
            {
                Assert.Equal(1, GbcAudioEventsCommand.Execute(input, music, effect, steps, output));
                Assert.False(Directory.Exists(output));
            }

            original[^1] ^= 1;
            File.WriteAllBytes(input, original);
            Assert.Equal(1, GbcAudioEventsCommand.Execute(input, 1, null, 1, output));
            Assert.False(Directory.Exists(output));
            Assert.Equal(original, File.ReadAllBytes(input));
        });
    }

    [Fact]
    public void FinalPathConflictAndAdjacentOriginalProtectTheWholeFixedPlan()
    {
        WithSource((root, input, original) =>
        {
            var output = Path.Combine(root, "export");
            Directory.CreateDirectory(Path.Combine(output, "gbc-audio-events-manifest.json"));
            Assert.Equal(1, GbcAudioEventsCommand.Execute(input, 1, null, 1, output));
            Assert.Empty(Directory.GetFiles(output, "*", SearchOption.AllDirectories));
            var adjacent = Path.Combine(root, "final-state.bin");
            File.WriteAllBytes(adjacent, [1, 2, 3]);
            Assert.Equal(1, GbcAudioEventsCommand.Execute(input, 1, null, 1, root));
            Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(adjacent));
            Assert.Equal(2, Directory.GetFiles(root, "*", SearchOption.AllDirectories).Length);
            Assert.Equal(original, File.ReadAllBytes(input));
        });
    }

    [Fact]
    public void OutputSerializationLimitAndCancellationFailWithoutPartialArtifacts()
    {
        var state = new GbcAudioEventsThps3Export.StateMetadata(111, new string('a', 64), new string('0', 222), 0);
        var events = new GbcAudioEventsThps3Export.Events(1, new string('a', 8192), "untimed", [],
            new GbcAudioEventsThps3Export.Operation(state, 1, []), null, []);
        Assert.Throws<InvalidDataException>(() => GbcAudioEventsCommand.SerializeBounded(events,
            GbcAudioEventsThps3JsonContext.Default.Events, 64));
        Assert.Throws<OperationCanceledException>(() =>
            GbcAudioEventsCommand.Execute("absent.gbc", 1, null, 120, null, new CancellationToken(true)));
    }

    [Fact]
    public void PreferredStepsOptionAndLegacyVblanksAliasShareTheSameValue()
    {
        var command = GbcAudioEventsCommand.Create();
        var option = command.Options.OfType<Option<int>>().Single(row => row.Name == "--steps");
        foreach (var name in new[] { "--steps", "--vblanks" })
        {
            var parsed = command.Parse($"source.gbc --music 1 {name} 3");
            Assert.Empty(parsed.Errors);
            Assert.Equal(3, parsed.GetValue(option));
        }

        Assert.Equal(120, command.Parse("source.gbc --music 1").GetValue(option));
    }

    private static void Operation(GbcThps3AudioSequencer.OperationResult expected, JsonElement actual)
    {
        Assert.Equal(expected.SourceReads, actual.GetProperty("sourceReads").GetInt32());
        Metadata(expected.State, actual.GetProperty("after"));
        Writes(expected.Writes, actual.GetProperty("writes"));
    }

    private static void Metadata(GbcThps3AudioSequencer.Snapshot expected, JsonElement actual)
    {
        Assert.Equal(expected.NativeBytes.Count, actual.GetProperty("bytes").GetInt32());
        Assert.Equal(Hash(expected.NativeBytes.ToArray()), actual.GetProperty("sha256").GetString());
        Assert.Equal(Convert.ToHexStringLower(expected.NativeBytes.ToArray()), actual.GetProperty("hex").GetString());
        Assert.Equal(expected.WriteOrdinal, actual.GetProperty("writeOrdinal").GetUInt64());
    }

    private static void Writes(IReadOnlyList<GbcThps3AudioSequencer.RegisterWrite> expected, JsonElement actual)
    {
        Assert.Equal(expected.Count, actual.GetArrayLength());
        for (var index = 0; index < expected.Count; index++)
        {
            var row = expected[index];
            var value = actual[index];
            Assert.Equal(row.Ordinal, value.GetProperty("ordinal").GetUInt64());
            Assert.Equal(row.Phase.ToString(), value.GetProperty("phase").GetString());
            Assert.Equal(row.CodeBank, value.GetProperty("codeBank").GetInt32());
            Assert.Equal(row.MappedBank, value.GetProperty("mappedBank").GetInt32());
            Assert.Equal(row.InstructionAddress, value.GetProperty("instructionAddress").GetInt32());
            Assert.Equal(row.Register, value.GetProperty("register").GetInt32());
            Assert.Equal(row.Value, value.GetProperty("value").GetInt32());
            Assert.False(value.TryGetProperty("timestamp", out _));
        }
    }

    private void WithSource(Action<string, string, byte[]> action)
    {
        var path = paths.FindSampleFile("Tony Hawk's Pro Skater 3 (GBC - Variants)", "game.gbc");
        Assert.SkipWhen(path == null, "THPS3 GBC cartridge not available");
        var original = File.ReadAllBytes(path!);
        var parent = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(paths.SampleBuildsDir!)!)!, "TestOutput");
        var root = Path.Combine(parent, "gbc-thps3-audio-events-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var input = Path.Combine(root, "source.gbc");
            File.WriteAllBytes(input, original);
            action(root, input, original);
        }
        finally
        {
            var full = Path.GetFullPath(root);
            if (!string.Equals(Path.GetDirectoryName(full), parent, StringComparison.OrdinalIgnoreCase)
                || !Path.GetFileName(full).StartsWith("gbc-thps3-audio-events-test-", StringComparison.Ordinal)
                || (File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0
                || Directory.EnumerateDirectories(full, "*", SearchOption.AllDirectories)
                    .Any(directory => (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0))
                throw new InvalidOperationException("Unexpected THPS3 audio test cleanup path");
            Directory.Delete(full, true);
        }
    }

    private static string Hash(byte[] bytes)
    {
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }
}