using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Gbc;

namespace NeversoftMultitool.Tests.CLI;

public sealed class GbcAudioEventsCommandTests(TestPaths paths)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExportsSelectionsNativeStatesAndOrderedUntimedSteps(bool sequel)
    {
        WithSource(sequel, (root, input, original) =>
        {
            var output = Path.Combine(root, "export");
            Assert.Equal(0, GbcAudioEventsCommand.Execute(input, 1, 2, 3, output));
            Assert.Equal(5, Directory.GetFiles(output).Length);
            using var manifest =
                JsonDocument.Parse(File.ReadAllBytes(Path.Combine(output, "gbc-audio-events-manifest.json")));
            using var events = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(output, "gbc-audio-events.json")));
            var record = manifest.RootElement;
            Assert.Equal(Hash(original), record.GetProperty("sourceSha256").GetString());
            Assert.Equal(Hash(original), events.RootElement.GetProperty("sourceSha256").GetString());
            Assert.Equal(sequel ? "thps2-gbc" : "thps-gbc", record.GetProperty("titleId").GetString());
            Assert.Contains("no interrupts", record.GetProperty("schedulePolicy").GetString());
            Assert.Contains("untimed", record.GetProperty("timingPolicy").GetString());
            Assert.Equal(3, record.GetProperty("vBlanks").GetInt32());
            Assert.Equal(2, record.GetProperty("catalog").GetProperty("banks").GetArrayLength());
            Assert.Equal(15, record.GetProperty("catalog").GetProperty("musicSelections").GetArrayLength());
            Assert.Equal("Accepted", record.GetProperty("selection").GetProperty("effectRequestResult").GetString());
            Assert.Equal(1, record.GetProperty("selection").GetProperty("musicSlot").GetInt32());
            Assert.Equal(2, record.GetProperty("selection").GetProperty("effectSlot").GetInt32());
            Assert.Equal(GbcAudioEventsCommand.MaximumEvents, record.GetProperty("maximumEvents").GetInt32());
            foreach (var artifact in record.GetProperty("artifacts").EnumerateArray())
            {
                var bytes = File.ReadAllBytes(Path.Combine(output, artifact.GetProperty("path").GetString()!));
                Assert.Equal(bytes.Length, artifact.GetProperty("bytes").GetInt32());
                Assert.Equal(Hash(bytes), artifact.GetProperty("sha256").GetString());
            }

            Assert.Equal(4, record.GetProperty("artifacts").GetArrayLength());
            Assert.True(Directory.GetFiles(output).Sum(path => new FileInfo(path).Length) <=
                        GbcAudioEventsCommand.MaximumOutputBytes);

            // Check the CLI request/step contract against the separately tested state API.
            // Native correctness is covered by the BizHawk/source golden test classes.
            var catalog = GbcThps12AudioCatalog.Load(original);
            var sequencer = GbcThps12AudioSequencer.CreateCold(catalog);
            AssertState("initial", sequencer.CaptureState());
            AssertWrites(sequencer.InitialRegisterWrites, events.RootElement.GetProperty("nativeInitialization"));
            sequencer.SelectMusic(1);
            sequencer.RequestEffect(2);
            AssertState("requested", sequencer.CaptureState());
            Assert.Equal(1, record.GetProperty("requestedState").GetProperty("mappedBank").GetInt32());
            Assert.Equal(sequel ? 1 : 8, record.GetProperty("requestedState").GetProperty("selectedBank").GetInt32());
            var steps = events.RootElement.GetProperty("steps");
            Assert.Equal(3, steps.GetArrayLength());
            var writeCount = sequencer.InitialRegisterWrites.Count;
            for (var index = 0; index < 3; index++)
            {
                sequencer.EnqueueVBlank();
                var drain = sequencer.DrainPendingWork();
                Assert.Equal(index, steps[index].GetProperty("index").GetInt32());
                Assert.Equal(4, steps[index].GetProperty("phases").GetInt32());
                Assert.True(steps[index].GetProperty("drained").GetBoolean());
                Assert.Equal(Hash(drain.State.NativeBytes.ToArray()),
                    steps[index].GetProperty("after").GetProperty("sha256").GetString());
                AssertWrites(drain.Writes, steps[index].GetProperty("writes"));
                writeCount += drain.Writes.Count;
            }

            Assert.Equal(writeCount, record.GetProperty("eventCount").GetInt32());
            AssertState("final", sequencer.CaptureState());
            Assert.Equal(original, File.ReadAllBytes(input));

            void AssertState(string name, GbcThps12AudioSequencer.Snapshot expected)
            {
                var bytes = File.ReadAllBytes(Path.Combine(output, name + "-state.bin"));
                Assert.Equal(expected.NativeBytes, bytes);
                Assert.Equal(288, bytes.Length);
                var metadata = record.GetProperty(name + "State");
                Assert.Equal(Hash(bytes), metadata.GetProperty("sha256").GetString());
                Assert.Equal(expected.WriteOrdinal, metadata.GetProperty("writeOrdinal").GetUInt64());
                Assert.Equal(expected.NextPhase.ToString(), metadata.GetProperty("nextPhase").GetString());
            }
        });
    }

    [Fact]
    public void SequelStopKeepsColdBankAndOmittedEffectMakesNoRequest()
    {
        WithSource(true, (root, input, _) =>
        {
            var output = Path.Combine(root, "export");
            Assert.Equal(0, GbcAudioEventsCommand.Execute(input, 0, null, 1, output));
            using var manifest =
                JsonDocument.Parse(File.ReadAllBytes(Path.Combine(output, "gbc-audio-events-manifest.json")));
            var selection = manifest.RootElement.GetProperty("selection");
            Assert.Equal(JsonValueKind.Null, selection.GetProperty("effectSlot").ValueKind);
            Assert.Equal(JsonValueKind.Null, selection.GetProperty("effectRequestResult").ValueKind);
            Assert.Equal(JsonValueKind.Null, selection.GetProperty("effectDescriptor").ValueKind);
            Assert.True(selection.GetProperty("musicSelector").GetProperty("preserveCurrentBank").GetBoolean());
            Assert.Equal(1, manifest.RootElement.GetProperty("finalState").GetProperty("mappedBank").GetInt32());
            Assert.Equal(0x80, File.ReadAllBytes(Path.Combine(output, "requested-state.bin"))[2]);
        });
    }

    [Fact]
    public void InvalidBoundsSlotsAndUnknownCartridgeCreateNoOutput()
    {
        WithSource(false, (root, input, original) =>
        {
            var output = Path.Combine(root, "export");
            foreach (var (music, effect, steps) in new[]
                         { (-1, 1, 1), (15, 1, 1), (1, -1, 1), (1, 29, 1), (1, 1, 0), (1, 1, 3601) })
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
    public void LastDestinationConflictAndAdjacentOriginalPreventAllPublication()
    {
        WithSource(false, (root, input, original) =>
        {
            var output = Path.Combine(root, "export");
            Directory.CreateDirectory(Path.Combine(output, "gbc-audio-events-manifest.json"));
            Assert.Equal(1, GbcAudioEventsCommand.Execute(input, 1, null, 1, output));
            Assert.Empty(Directory.GetFiles(output, "*", SearchOption.AllDirectories));
            var adjacent = Path.Combine(root, "gbc-audio-events-manifest.json");
            File.WriteAllBytes(adjacent, [3, 1, 4, 1]);
            Assert.Equal(1, GbcAudioEventsCommand.Execute(input, 1, null, 1, root));
            Assert.Equal(new byte[] { 3, 1, 4, 1 }, File.ReadAllBytes(adjacent));
            Assert.Equal(2, Directory.GetFiles(root, "*", SearchOption.AllDirectories).Length);
            Assert.Equal(original, File.ReadAllBytes(input));
        });
    }

    [Fact]
    public void SerializationBudgetRejectsBeforeReturningPartialJson()
    {
        var value = new GbcAudioEventsCommand.Events(1, new string('a', 8192), "untimed", [], []);
        Assert.Throws<InvalidDataException>(() => GbcAudioEventsCommand.SerializeBounded(value,
            GbcAudioEventsJsonContext.Default.Events, 64));
        var bytes = GbcAudioEventsCommand.SerializeBounded(value, GbcAudioEventsJsonContext.Default.Events, 16384);
        using var parsed = JsonDocument.Parse(bytes);
        Assert.Equal(8192, parsed.RootElement.GetProperty("sourceSha256").GetString()!.Length);
    }

    [Fact]
    public void RequiredMusicAndCancellationAreHonored()
    {
        Assert.NotEmpty(GbcAudioEventsCommand.Create().Parse("source.gbc").Errors);
        Assert.Empty(GbcAudioEventsCommand.Create().Parse("source.gbc --music 2").Errors);
        Assert.Throws<OperationCanceledException>(() =>
            GbcAudioEventsCommand.Execute("absent.gbc", 1, null, 120, null, new CancellationToken(true)));
    }

    private static void AssertWrites(IReadOnlyList<GbcThps12AudioSequencer.RegisterWrite> expected, JsonElement actual)
    {
        Assert.Equal(expected.Count, actual.GetArrayLength());
        for (var index = 0; index < expected.Count; index++)
        {
            var source = expected[index];
            var item = actual[index];
            Assert.Equal(source.Ordinal, item.GetProperty("ordinal").GetUInt64());
            Assert.Equal(source.Phase.ToString(), item.GetProperty("phase").GetString());
            Assert.Equal(source.Bank, item.GetProperty("bank").GetInt32());
            Assert.Equal(source.Register, item.GetProperty("register").GetInt32());
            Assert.Equal(source.Value, item.GetProperty("value").GetInt32());
            Assert.Equal(source.IsMusic, item.GetProperty("isMusic").GetBoolean());
            Assert.Equal(source.HandlerAddress, item.GetProperty("handlerAddress").GetInt32());
            Assert.Equal(source.Channel,
                item.GetProperty("channel").ValueKind == JsonValueKind.Null
                    ? null
                    : item.GetProperty("channel").GetInt32());
            Assert.Equal((int?)source.CommandAddress,
                item.GetProperty("commandAddress").ValueKind == JsonValueKind.Null
                    ? null
                    : item.GetProperty("commandAddress").GetInt32());
            Assert.False(item.TryGetProperty("timestamp", out _));
        }
    }

    private void WithSource(bool sequel, Action<string, string, byte[]> action)
    {
        var source =
            paths.FindSampleFile(
                sequel ? "Tony Hawk's Pro Skater 2 (GBC - Variants)" : "Tony Hawk's Pro Skater (GBC - Variants)",
                "game.gbc");
        Assert.SkipWhen(source == null, "THPS1/2 GBC cartridge not available");
        var original = File.ReadAllBytes(source!);
        var parent = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(paths.SampleBuildsDir!)!)!, "TestOutput");
        var root = Path.Combine(parent, "gbc-audio-events-test-" + Guid.NewGuid().ToString("N"));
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
                || !Path.GetFileName(full).StartsWith("gbc-audio-events-test-", StringComparison.Ordinal)
                || (File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0
                || Directory.EnumerateDirectories(full, "*", SearchOption.AllDirectories)
                    .Any(directory => (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0))
                throw new InvalidOperationException("Unexpected GBC audio test cleanup path");
            Directory.Delete(full, true);
        }
    }

    private static string Hash(byte[] bytes)
    {
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }
}