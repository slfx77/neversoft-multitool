using System.Text.Json;
using System.Text.Json.Nodes;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Tests.Helpers;

namespace NeversoftMultitool.Tests.CLI;

public sealed class GbcAudioProgramTimerCommandTests(TestPaths paths)
{
    [Fact]
    public void NativeFinalTimerExportsEveryBusWriteStatReadAndUntimedAction()
    {
        WithSource((root, rom, state, calls, golden) =>
        {
            var sample = golden.GetProperty("cases").EnumerateArray().First(row =>
                row.GetProperty("kind").GetString() == "native"
                && row.GetProperty("expected").GetProperty("timer").GetProperty("disposition").GetString() == "FinalTransfer");
            Prepare(state, calls, sample);
            var initial = File.ReadAllBytes(state);
            var input = File.ReadAllBytes(calls);
            var output = Path.Combine(root, "native-final");
            Assert.Equal(0, GbcAudioProgramCommand.Execute(rom, state, sample.GetProperty("mappedBank").GetInt32().ToString(),
                calls, sample.GetProperty("writeOrdinal").GetUInt64(), output));
            Assert.Equal(11, Directory.GetFiles(output, "*", SearchOption.AllDirectories).Length);
            using var events = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(output, "gbc-audio-program.json")));
            var result = Assert.Single(events.RootElement.GetProperty("operations").EnumerateArray());
            EqualJson(sample.GetProperty("expected"), result);
            Assert.Equal(28, result.GetProperty("writes").GetArrayLength());
            Assert.Equal(-1, Assert.Single(result.GetProperty("interruptActions").EnumerateArray())
                .GetProperty("driverCallIndex").GetInt32());
            Assert.Equal(0x0A0C, result.GetProperty("timer").GetProperty("sourceReturn").GetProperty("instructionAddress").GetInt32());
            using var manifest = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(output, "gbc-audio-program-manifest.json")));
            Assert.Equal(28, manifest.RootElement.GetProperty("eventCount").GetInt32());
            Assert.Equal(new[] { 0, 0x3D, 0x3E, 0x3F }, manifest.RootElement.GetProperty("catalog")
                .GetProperty("allowedImmutableRanges").EnumerateArray().Select(row => row.GetProperty("bank").GetInt32()));
            Assert.Contains("separate from", manifest.RootElement.GetProperty("statePolicy").GetString());
            Assert.Equal(initial, File.ReadAllBytes(state));
            Assert.Equal(input, File.ReadAllBytes(calls));
        });
    }

    [Fact]
    public void ContinuousExportCountsCartridgeMapperTimerAndLaterDriverActions()
    {
        WithSource((root, rom, state, calls, golden) =>
        {
            var sequence = golden.GetProperty("continuousProgram");
            File.WriteAllBytes(state, Convert.FromHexString(sequence.GetProperty("initialStateHex").GetString()!));
            File.WriteAllText(calls, "{\"schemaVersion\":1,\"operations\":" + sequence.GetProperty("operations").GetRawText() + "}");
            var output = Path.Combine(root, "continuous");
            Assert.Equal(0, GbcAudioProgramCommand.Execute(rom, state, "61", calls, 200, output));
            using var events = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(output, "gbc-audio-program.json")));
            var results = events.RootElement.GetProperty("operations");
            EqualJson(sequence.GetProperty("expected"), results);
            Assert.Equal(263ul, results[3].GetProperty("after").GetProperty("writeOrdinal").GetUInt64());
            Assert.All(results[5].GetProperty("interruptActions").EnumerateArray(), row =>
                Assert.Equal(271ul, row.GetProperty("afterWriteOrdinal").GetUInt64()));
            Assert.False(results[0].TryGetProperty("timer", out _));
            Assert.False(results[0].GetProperty("input").TryGetProperty("bankShadow", out _));
            using var manifest = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(output, "gbc-audio-program-manifest.json")));
            Assert.Equal(81, manifest.RootElement.GetProperty("eventCount").GetInt32());
            Assert.Equal(281ul, manifest.RootElement.GetProperty("finalState").GetProperty("writeOrdinal").GetUInt64());
        });
    }

    [Fact]
    public void TimerJsonRequiresOnlyItsExactShadowAndBoundedStatOperands()
    {
        const string hardware = "\"hardware\":{\"nr51\":0,\"interruptEnable\":0,\"interruptFlags\":0}";
        var invalid = new[]
        {
            "\"bankShadow\":0",
            "\"statReadValues\":[1,0]",
            "\"bankShadow\":true,\"statReadValues\":[1,0]",
            "\"bankShadow\":-1,\"statReadValues\":[1,0]",
            "\"bankShadow\":256,\"statReadValues\":[1,0]",
            "\"bankShadow\":0,\"statReadValues\":null",
            "\"bankShadow\":0,\"statReadValues\":[]",
            "\"bankShadow\":0,\"statReadValues\":[1]",
            "\"bankShadow\":0,\"statReadValues\":[true,0]",
            "\"bankShadow\":0,\"statReadValues\":[256,0]",
            "\"bankShadow\":0,\"statReadValues\":[1.5,0]",
            "\"bankShadow\":0,\"statReadValues\":[1,0],\"bankShadow\":1",
            "\"bankShadow\":0,\"statReadValues\":[1,0],\"mode\":\"3d\"",
            "\"bankShadow\":0,\"statReadValues\":[" + string.Join(',', Enumerable.Repeat("0", 257)) + "]"
        };
        foreach (var operands in invalid)
        {
            var raw = System.Text.Encoding.UTF8.GetBytes("{\"schemaVersion\":1,\"operations\":[{\"operation\":\"timer\"," + hardware + "," + operands + "}]}");
            Assert.Throws<InvalidDataException>(() => GbcAudioProgramCommand.ParseOperations(raw));
        }
        var unrelated = System.Text.Encoding.UTF8.GetBytes("{\"schemaVersion\":1,\"operations\":[{\"operation\":\"drain\"," + hardware
            + ",\"bankShadow\":0,\"statReadValues\":[1,0]}]}");
        Assert.Throws<InvalidDataException>(() => GbcAudioProgramCommand.ParseOperations(unrelated));
        var valid = System.Text.Encoding.UTF8.GetBytes("{\"schemaVersion\":1,\"operations\":[{\"operation\":\"timer\"," + hardware
            + ",\"bankShadow\":255,\"statReadValues\":[1,0]}]}");
        var request = Assert.Single(GbcAudioProgramCommand.ParseOperations(valid));
        Assert.Equal((byte?)255, request.BankShadow);
        Assert.Equal(new byte[] { 1, 0 }, request.StatReadValues);
    }

    [Fact]
    public void LatePollingAndOrdinalFailuresPublishNoPartialArtifacts()
    {
        WithSource((root, rom, state, calls, golden) =>
        {
            var sample = golden.GetProperty("cases").EnumerateArray().Single(row => row.GetProperty("name").GetString() == "stream-0-block-0");
            Prepare(state, calls, sample);
            var request = JsonNode.Parse(sample.GetProperty("request").GetRawText())!.AsObject();
            request["statReadValues"] = new JsonArray(JsonValue.Create(3), JsonValue.Create(2));
            File.WriteAllText(calls, "{\"schemaVersion\":1,\"operations\":[{\"operation\":\"resetQueue\",\"hardware\":{\"nr51\":0,\"interruptEnable\":0,\"interruptFlags\":0}},"
                + request.ToJsonString() + "]}");
            var before = File.ReadAllBytes(state);
            var output = Path.Combine(root, "polling-failure");
            Assert.Equal(1, GbcAudioProgramCommand.Execute(rom, state, "2", calls, 100, output));
            Assert.False(Directory.Exists(output));
            Assert.Equal(before, File.ReadAllBytes(state));
            Prepare(state, calls, sample);
            output = Path.Combine(root, "ordinal-failure");
            Assert.Equal(1, GbcAudioProgramCommand.Execute(rom, state, "2", calls, ulong.MaxValue - 27, output));
            Assert.False(Directory.Exists(output));
            Assert.Equal(before, File.ReadAllBytes(state));
        });
    }

    private static void EqualJson(JsonElement expected, JsonElement actual)
    {
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(expected.GetRawText()), JsonNode.Parse(actual.GetRawText())),
            "Actual timer JSON differs from the portable original-instruction expectation");
    }

    private static void Prepare(string state, string calls, JsonElement sample)
    {
        File.WriteAllBytes(state, Convert.FromHexString(sample.GetProperty("initialStateHex").GetString()!));
        File.WriteAllText(calls, "{\"schemaVersion\":1,\"operations\":[" + sample.GetProperty("request").GetRawText() + "]}");
    }

    private void WithSource(Action<string, string, string, string, JsonElement> action)
    {
        var sample = paths.FindSampleFile("Tony Hawk's Pro Skater 3 (GBC - Variants)", "game.gbc");
        Assert.SkipWhen(sample is null, "GBC cartridge unavailable");
        var parent = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(paths.SampleBuildsDir!)!)!, "TestOutput");
        var root = Path.Combine(parent, "gbc-audio-timer-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var rom = Path.Combine(root, "game.gbc");
            File.Copy(sample, rom);
            using var golden = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, "GbcThps3AudioTimer.json")));
            action(root, rom, Path.Combine(root, "state.bin"), Path.Combine(root, "operations.json"), golden.RootElement);
        }
        finally
        {
            TestDirectoryCleanup.Delete(root, parent, "gbc-audio-timer-test-");
        }
    }
}
