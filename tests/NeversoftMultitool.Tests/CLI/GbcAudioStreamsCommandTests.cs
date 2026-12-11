using NeversoftMultitool.Tests.Helpers;
using System.Buffers.Binary;
using System.CommandLine;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Gbc;

namespace NeversoftMultitool.Tests.CLI;

public sealed class GbcAudioStreamsCommandTests(TestPaths paths)
{
    [Fact]
    public void AllStreamsExportIndependentSourceBytesAndInstructionGoldenSteps()
    {
        WithSource((root, input, original) =>
        {
            var output = Path.Combine(root, "export");
            Assert.Equal(0, GbcAudioStreamsCommand.Execute(input, null, output));
            using var manifest =
                JsonDocument.Parse(File.ReadAllBytes(Path.Combine(output, "gbc-audio-streams-manifest.json")));
            using var golden =
                JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, "GbcThps3Audio.json")));
            var record = manifest.RootElement;
            Assert.Equal("thps3-gbc", record.GetProperty("titleId").GetString());
            Assert.Equal(Hash(original), record.GetProperty("sourceSha256").GetString());
            Assert.Equal(43, record.GetProperty("catalog").GetProperty("gameSelectors").GetArrayLength());
            Assert.Equal(2, record.GetProperty("catalog").GetProperty("drivers").GetArrayLength());
            Assert.Equal(8, record.GetProperty("selectedStreams").GetArrayLength());
            Assert.Equal(1462, record.GetProperty("blockCount").GetInt32());
            Assert.Equal(33674, record.GetProperty("eventCount").GetInt32());
            Assert.Equal(65536, record.GetProperty("maximumEvents").GetInt32());
            Assert.Equal(0xC467, record.GetProperty("nativeStateAddress").GetInt32());
            Assert.Contains("untimed", record.GetProperty("schedulePolicy").GetString());
            Assert.Contains("no audible duration", record.GetProperty("streamExtentPolicy").GetString());
            Assert.Contains("no trigger/sample-buffer", record.GetProperty("nibblePolicy").GetString());
            Assert.Equal(
                GbcThps3AudioCatalog.SequenceExtentPolicy,
                record.GetProperty("sequenceExtentPolicy").GetString());
            CheckInputs(record);
            foreach (var artifact in record.GetProperty("artifacts").EnumerateArray())
            {
                var bytes = File.ReadAllBytes(Path.Combine(output, artifact.GetProperty("path").GetString()!));
                Assert.Equal(bytes.Length, artifact.GetProperty("bytes").GetInt32());
                Assert.Equal(Hash(bytes), artifact.GetProperty("sha256").GetString());
            }

            Assert.Equal(46, record.GetProperty("artifacts").GetArrayLength());
            var files = Directory.GetFiles(output, "*", SearchOption.AllDirectories);
            Assert.Equal(47, files.Length);
            Assert.DoesNotContain(files, file => Path.GetExtension(file) == ".wav");
            Assert.True(files.Sum(path => new FileInfo(path).Length) <= GbcAudioStreamsCommand.ExportByteLimit);

            var events = 0;
            foreach (var stream in golden.RootElement.GetProperty("streams").EnumerateArray())
            {
                var index = stream.GetProperty("index").GetInt32();
                var directory = Path.Combine(output, $"stream_{index:D2}");
                Assert.Equal(stream.GetProperty("descriptorHex").GetString(),
                    Convert.ToHexStringLower(File.ReadAllBytes(Path.Combine(directory, "descriptor.bin"))));
                Assert.Equal(stream.GetProperty("source").GetProperty("sha256").GetString(),
                    Hash(File.ReadAllBytes(Path.Combine(directory, "wave-ram-blocks.bin"))));
                Assert.Equal(stream.GetProperty("nibbleSha256").GetString(),
                    Hash(File.ReadAllBytes(Path.Combine(directory, "u4-memory-order.bin"))));
                var replay = stream.GetProperty("sourceReplay");
                using var trace = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(directory, "timer-events.json")));
                var value = trace.RootElement;
                CheckInputs(value);
                Assert.Equal(Hash(original), value.GetProperty("sourceSha256").GetString());
                Assert.True(value.GetProperty("requestAccepted").GetBoolean());
                Assert.Equal(index, value.GetProperty("streamIndex").GetInt32());
                CheckState(replay.GetProperty("beforeHex").GetString()!, value.GetProperty("initialState"));
                CheckState(replay.GetProperty("afterSetupHex").GetString()!, value.GetProperty("requestedState"));
                var setup = value.GetProperty("setupWrites");
                Assert.Equal(5, setup.GetArrayLength());
                for (var i = 0; i < setup.GetArrayLength(); i++)
                {
                    Assert.Equal(replay.GetProperty("setupWrites")[i][0].GetInt32(),
                        setup[i].GetProperty("register").GetInt32());
                    Assert.Equal(replay.GetProperty("setupWrites")[i][1].GetInt32(),
                        setup[i].GetProperty("value").GetInt32());
                    Assert.Equal(i + 1, setup[i].GetProperty("ordinal").GetInt32());
                    Assert.Equal("Setup", setup[i].GetProperty("phase").GetString());
                }

                var ordinal = 5;
                var expectedSteps = replay.GetProperty("steps");
                var actualSteps = value.GetProperty("steps");
                Assert.Equal(expectedSteps.GetArrayLength(), actualSteps.GetArrayLength());
                for (var block = 0; block < actualSteps.GetArrayLength(); block++)
                {
                    var expected = expectedSteps[block];
                    var actual = actualSteps[block];
                    Assert.Equal(block, actual.GetProperty("index").GetInt32());
                    Assert.Equal(block == actualSteps.GetArrayLength() - 1,
                        actual.GetProperty("finalBlock").GetBoolean());
                    Assert.Equal(0x3D, actual.GetProperty("restoredBank").GetInt32());
                    Assert.Equal(index, actual.GetProperty("block").GetProperty("streamIndex").GetInt32());
                    Assert.Equal(block, actual.GetProperty("block").GetProperty("blockIndex").GetInt32());
                    CheckState(expected.GetProperty("afterHex").GetString()!, actual.GetProperty("after"));
                    var writes = actual.GetProperty("writes");
                    Assert.Equal(expected.GetProperty("writeCount").GetInt32(), writes.GetArrayLength());
                    Assert.Equal(expected.GetProperty("writesSha256").GetString(), WriteHash(writes));
                    foreach (var write in writes.EnumerateArray())
                    {
                        Assert.Equal(++ordinal, write.GetProperty("ordinal").GetInt32());
                        Assert.Equal("Timer", write.GetProperty("phase").GetString());
                        Assert.Equal(0, write.GetProperty("codeBank").GetInt32());
                        Assert.False(write.TryGetProperty("timestamp", out _));
                    }

                    Assert.Equal(ordinal, actual.GetProperty("after").GetProperty("writeOrdinal").GetInt32());
                }

                events += ordinal;
                var final = File.ReadAllBytes(Path.Combine(directory, "final-state.bin"));
                Assert.Equal(8, final.Length);
                CheckState(Convert.ToHexStringLower(final), value.GetProperty("finalState"));
                Assert.Equal(expectedSteps[expectedSteps.GetArrayLength() - 1].GetProperty("afterHex").GetString(),
                    Convert.ToHexStringLower(final));
            }

            Assert.Equal(33674, events);
            Assert.Equal(original, File.ReadAllBytes(input));
        });
    }

    [Fact]
    public void SingleBlockSelectionRetainsFinalRetriggerAndUnpan()
    {
        WithSource((root, input, _) =>
        {
            var output = Path.Combine(root, "export");
            Assert.Equal(0, GbcAudioStreamsCommand.Execute(input, 0, output));
            Assert.Equal(12, Directory.GetFiles(output, "*", SearchOption.AllDirectories).Length);
            Assert.False(Directory.Exists(Path.Combine(output, "stream_01")));
            using var trace =
                JsonDocument.Parse(File.ReadAllBytes(Path.Combine(output, "stream_00/timer-events.json")));
            var steps = trace.RootElement.GetProperty("steps");
            Assert.Equal(1, steps.GetArrayLength());
            Assert.True(steps[0].GetProperty("finalBlock").GetBoolean());
            var writes = steps[0].GetProperty("writes");
            Assert.Equal(24, writes.GetArrayLength());
            Assert.Equal(0xFF1E, writes[21].GetProperty("register").GetInt32());
            Assert.Equal(0x87, writes[21].GetProperty("value").GetInt32());
            Assert.Equal(0xFF25, writes[23].GetProperty("register").GetInt32());
            Assert.Equal(0xBB, writes[23].GetProperty("value").GetInt32());
            Assert.Equal(0x3D, writes[23].GetProperty("mappedBank").GetInt32());
            Assert.Equal(0x09FC, writes[23].GetProperty("instructionAddress").GetInt32());
        });
    }

    [Fact]
    public void WaveAuditionPreservesEveryStoredSampleInTheSelectedRetailStream()
    {
        WithSource((root, input, original) =>
        {
            var output = Path.Combine(root, "export");
            Assert.Equal(0, GbcAudioStreamsCommand.Execute(input, 6, output, auditionWav: true));
            var file = Assert.Single(Directory.GetFiles(output, "*.wav", SearchOption.AllDirectories));
            Assert.Equal(Path.Combine(output, "stream_06", "wave-memory-audition.wav"), file);
            var wav = File.ReadAllBytes(file);
            const int blocks = 253;
            const int sourceOffset = 0x3E * 0x4000 + (0x5EC4 - 0x4000);
            const int dataOffset = 44;
            Assert.True(wav.AsSpan(0, 4).SequenceEqual("RIFF"u8));
            Assert.True(wav.AsSpan(8, 4).SequenceEqual("WAVE"u8));
            Assert.Equal(1, BinaryPrimitives.ReadUInt16LittleEndian(wav.AsSpan(20)));
            Assert.Equal(1, BinaryPrimitives.ReadUInt16LittleEndian(wav.AsSpan(22)));
            Assert.Equal(8192, BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(24)));
            Assert.Equal(16, BinaryPrimitives.ReadUInt16LittleEndian(wav.AsSpan(34)));
            Assert.Equal(blocks * 32 * 2, BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(40)));
            Assert.Equal(dataOffset + blocks * 32 * 2, wav.Length);
            for (var index = 0; index < blocks * 16; index++)
            {
                var packed = original[sourceOffset + index];
                var first = dataOffset + index * 4;
                Assert.Equal((packed >> 4) * 4369 - 32768, BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(first)));
                Assert.Equal((packed & 15) * 4369 - 32768, BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(first + 2)));
            }

            using var manifest = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(output, "gbc-audio-streams-manifest.json")));
            Assert.Contains("nominal 8192 Hz", manifest.RootElement.GetProperty("schedulePolicy").GetString());
        });
    }

    [Fact]
    public void OrdinaryAudioExportsOnlyTheSelectedAuditionAndRejectsUnknownIndices()
    {
        WithSource((root, input, original) =>
        {
            var output = Path.Combine(root, "audio");
            var command = AudioCommand.Create();
            Assert.Equal(1, command.Parse([input, "--entry", "8", "-o", output]).Invoke());
            Assert.False(Directory.Exists(output));
            Assert.Equal(0, command.Parse([input, "--entry", "6", "-o", output]).Invoke());
            var wav = Assert.Single(Directory.GetFiles(output, "*", SearchOption.AllDirectories));
            Assert.Equal("thps3-gbc_wave_06_audition.wav", Path.GetFileName(wav));
            var diagnostics = Path.Combine(root, "streams");
            Assert.Equal(0, GbcAudioStreamsCommand.Execute(input, 6, diagnostics, auditionWav: true));
            Assert.Equal(File.ReadAllBytes(Path.Combine(diagnostics, "stream_06", "wave-memory-audition.wav")),
                File.ReadAllBytes(wav));
            Assert.Equal(original, File.ReadAllBytes(input));
        });
    }

    [Fact]
    public void InvalidSlotsAndUnknownCartridgeCreateNoOutput()
    {
        WithSource((root, input, original) =>
        {
            var output = Path.Combine(root, "export");
            foreach (var slot in new[] { -1, 8 })
            {
                Assert.Equal(1, GbcAudioStreamsCommand.Execute(input, slot, output));
                Assert.False(Directory.Exists(output));
            }

            original[^1] ^= 1;
            File.WriteAllBytes(input, original);
            Assert.Equal(1, GbcAudioStreamsCommand.Execute(input, 0, output));
            Assert.False(Directory.Exists(output));
            Assert.Equal(original, File.ReadAllBytes(input));
        });
    }

    [Fact]
    public void LastDestinationConflictAndAdjacentOriginalPreventAllPublication()
    {
        WithSource((root, input, original) =>
        {
            var output = Path.Combine(root, "export");
            Directory.CreateDirectory(Path.Combine(output, "gbc-audio-streams-manifest.json"));
            Assert.Equal(1, GbcAudioStreamsCommand.Execute(input, null, output));
            Assert.Empty(Directory.GetFiles(output, "*", SearchOption.AllDirectories));
            var adjacent = Path.Combine(root, "gbc-audio-streams-manifest.json");
            File.WriteAllBytes(adjacent, [3, 1, 4, 1]);
            Assert.Equal(1, GbcAudioStreamsCommand.Execute(input, 0, root));
            Assert.Equal(new byte[] { 3, 1, 4, 1 }, File.ReadAllBytes(adjacent));
            Assert.Equal(2, Directory.GetFiles(root, "*", SearchOption.AllDirectories).Length);
            Assert.Equal(original, File.ReadAllBytes(input));
        });
    }

    [Fact]
    public void SerializationIsBoundedBeforePartialJsonCanBePublished()
    {
        var state = new GbcAudioStreamsCommand.StateMetadata(8, "0000000000000000", "sha", 0);
        var trace = new GbcAudioStreamsCommand.Trace(1, new string('a', 8192), 0, "untimed", 0xFF, 0x3D,
            true, state, true, state, [], [], state);
        Assert.Throws<InvalidDataException>(() => GbcAudioStreamsCommand.SerializeBounded(trace,
            GbcAudioStreamsJsonContext.Default.Trace, 64));
        using var parsed = JsonDocument.Parse(GbcAudioStreamsCommand.SerializeBounded(trace,
            GbcAudioStreamsJsonContext.Default.Trace, 16384));
        Assert.Equal(8192, parsed.RootElement.GetProperty("sourceSha256").GetString()!.Length);
    }

    [Fact]
    public void OptionalSelectionAndCancellationAreHonored()
    {
        Assert.Empty(GbcAudioStreamsCommand.Create().Parse("source.gbc").Errors);
        Assert.Empty(GbcAudioStreamsCommand.Create().Parse("source.gbc --stream 7 --audition-wav -o output").Errors);
        Assert.NotEmpty(GbcAudioStreamsCommand.Create().Parse("source.gbc --stream").Errors);
        Assert.Throws<OperationCanceledException>(() =>
            GbcAudioStreamsCommand.Execute("absent.gbc", null, null, new CancellationToken(true)));
    }

    private static void CheckInputs(JsonElement value)
    {
        Assert.Equal(0xFF, value.GetProperty("preSetupNr51").GetInt32());
        Assert.Equal(0x3D, value.GetProperty("interruptedBank").GetInt32());
        Assert.True(value.GetProperty("streamingModeEnabled").GetBoolean());
    }

    private static void CheckState(string hex, JsonElement value)
    {
        Assert.Equal(8, value.GetProperty("bytes").GetInt32());
        Assert.Equal(hex, value.GetProperty("hex").GetString());
        Assert.Equal(Hash(Convert.FromHexString(hex)), value.GetProperty("sha256").GetString());
    }

    private static string WriteHash(JsonElement writes)
    {
        var bytes = new byte[writes.GetArrayLength() * 3];
        for (var i = 0; i < writes.GetArrayLength(); i++)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(i * 3, 2),
                writes[i].GetProperty("register").GetUInt16());
            bytes[i * 3 + 2] = writes[i].GetProperty("value").GetByte();
        }

        return Hash(bytes);
    }

    private void WithSource([JetBrains.Annotations.InstantHandle] Action<string, string, byte[]> action)
    {
        var source = paths.FindGbcRom("Tony Hawk's Pro Skater 3 (2001-11, GBC - Final)");
        Assert.SkipWhen(source == null, "THPS3 GBC cartridge not available");
        var original = File.ReadAllBytes(source);
        var parent = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(paths.SampleBuildsDir!)!)!, "TestOutput");
        var root = Path.Combine(parent, "gbc-audio-streams-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var input = Path.Combine(root, "source.gbc");
            File.WriteAllBytes(input, original);
            action(root, input, original);
        }
        finally
        {
            TestDirectoryCleanup.Delete(root, parent, "gbc-audio-streams-test-");
        }
    }

    private static string Hash(byte[] bytes)
    {
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }
}
