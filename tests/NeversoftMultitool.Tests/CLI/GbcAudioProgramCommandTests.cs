using System.CommandLine;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Gbc;
using NeversoftMultitool.Tests.Helpers;

namespace NeversoftMultitool.Tests.CLI;

public sealed class GbcAudioProgramCommandTests(TestPaths paths)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NativeForwardSwitchExportsItsExactStateWritesActionsAndSourceTables(bool zipped)
    {
        WithSource((root, romPath, statePath, callsPath, native) =>
        {
            var output = Path.Combine(root, "export");
            var cartridge = romPath;
            if (zipped)
            {
                cartridge = Path.Combine(root, "source.zip");
                using var archive = ZipFile.Open(cartridge, ZipArchiveMode.Create);
                archive.CreateEntryFromFile(romPath, "cartridge/game.GBC", CompressionLevel.Fastest);
            }
            var inputs = new[] { cartridge, romPath, statePath, callsPath }.Distinct().ToArray();
            var protectedInputs = inputs.Select(Identity).ToArray();
            Assert.Equal(0, GbcAudioProgramCommand.Execute(cartridge, statePath, "0x3f", callsPath, 70, output));
            Assert.Equal(11, Directory.GetFiles(output, "*", SearchOption.AllDirectories).Length);
            using var events = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(output, "gbc-audio-program.json")));
            using var manifest = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(output, "gbc-audio-program-manifest.json")));
            var row = Assert.Single(events.RootElement.GetProperty("operations").EnumerateArray());
            var writes = row.GetProperty("writes").EnumerateArray().ToArray();
            Assert.Equal(38, writes.Length);
            Assert.Equal(Convert.FromHexString(native.GetProperty("afterHex").GetString()!), File.ReadAllBytes(Path.Combine(output, "final-state.bin")));
            Assert.Equal(File.ReadAllBytes(statePath), File.ReadAllBytes(Path.Combine(output, "initial-state.bin")));
            Assert.Equal(File.ReadAllBytes(callsPath), File.ReadAllBytes(Path.Combine(output, "operations-input.json")));
            var expectedWrites = native.GetProperty("writes").EnumerateArray().Select(item =>
                (item[0].GetInt32(), item[1].GetInt32(), item[2].GetInt32()));
            Assert.Equal(expectedWrites, writes.Select(item => (item.GetProperty("instructionAddress").GetInt32(),
                item.GetProperty("register").GetInt32(), item.GetProperty("value").GetInt32())));
            Assert.Equal(Enumerable.Range(71, 38).Select(value => (ulong)value), writes.Select(item => item.GetProperty("ordinal").GetUInt64()));
            Assert.Equal(108ul, row.GetProperty("after").GetProperty("writeOrdinal").GetUInt64());
            Assert.Equal(61, row.GetProperty("after").GetProperty("mappedBank").GetInt32());
            Assert.Equal(4, row.GetProperty("driverCalls").GetArrayLength());
            Assert.False(row.TryGetProperty("sourceReads", out _));
            var m = manifest.RootElement;
            Assert.Equal("thps3-gbc", m.GetProperty("titleId").GetString());
            Assert.Equal(1, m.GetProperty("operations").GetInt32());
            Assert.Equal(38, m.GetProperty("eventCount").GetInt32());
            Assert.Equal(10, m.GetProperty("artifacts").GetArrayLength());
            Assert.Equal(2, m.GetProperty("stateSegments").GetArrayLength());
            Assert.Equal(0xC974, m.GetProperty("stateSegments")[1].GetProperty("address").GetInt32());
            Assert.Contains("no implicit initialization", m.GetProperty("executionPolicy").GetString());
            Assert.Contains("untimed actions", m.GetProperty("executionPolicy").GetString());
            foreach (var artifact in m.GetProperty("artifacts").EnumerateArray())
            {
                var bytes = File.ReadAllBytes(Path.Combine(output, artifact.GetProperty("path").GetString()!));
                Assert.Equal(bytes.Length, artifact.GetProperty("bytes").GetInt32());
                Assert.Equal(Hash(bytes), artifact.GetProperty("sha256").GetString());
            }
            var rom = File.ReadAllBytes(romPath);
            foreach (var source in m.GetProperty("catalog").GetProperty("sourceArtifacts").EnumerateArray())
            {
                var range = source.GetProperty("source");
                var raw = File.ReadAllBytes(Path.Combine(output, source.GetProperty("artifact").GetProperty("path").GetString()!));
                Assert.Equal(rom.AsSpan(range.GetProperty("romOffset").GetInt32(), range.GetProperty("bytes").GetInt32()).ToArray(), raw);
            }
            Assert.Equal(protectedInputs, inputs.Select(Identity));
        });
    }

    [Fact]
    public void SelectOnlyOperationsRetainTheirQueueAndRequireEachHardwareInput()
    {
        WithSource((root, rom, state, calls, _) =>
        {
            var bytes = File.ReadAllBytes(state);
            bytes[111] = bytes[112] = 1;
            bytes[113] = 255;
            bytes[118] = 1;
            bytes[119] = 0;
            bytes[120] = 0x7F;
            bytes[121] = 0xC9;
            File.WriteAllBytes(state, bytes);
            File.WriteAllText(calls, """
                {"schemaVersion":1,"operations":[
                  {"operation":"select","selector":0,"hardware":{"nr51":187,"interruptEnable":1,"interruptFlags":224}},
                  {"operation":"select","selector":0,"hardware":{"nr51":0,"interruptEnable":0,"interruptFlags":0}}
                ]}
                """);
            var output = Path.Combine(root, "export");
            Assert.Equal(0, GbcAudioProgramCommand.Execute(rom, state, "2", calls, 50, output));
            using var events = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(output, "gbc-audio-program.json")));
            var rows = events.RootElement.GetProperty("operations");
            Assert.Equal("Queued", rows[0].GetProperty("selection").GetString());
            Assert.Equal("SameSelection", rows[1].GetProperty("selection").GetString());
            Assert.Equal(0, rows[1].GetProperty("hardwareAfter").GetProperty("interruptEnable").GetInt32());
            Assert.All(rows.EnumerateArray(), row =>
            {
                Assert.Empty(row.GetProperty("writes").EnumerateArray());
                Assert.Empty(row.GetProperty("driverCalls").EnumerateArray());
                Assert.Equal(2, row.GetProperty("after").GetProperty("mappedBank").GetInt32());
                Assert.Equal(50ul, row.GetProperty("after").GetProperty("writeOrdinal").GetUInt64());
            });
            var final = File.ReadAllBytes(Path.Combine(output, "final-state.bin"));
            Assert.Equal(1, final[119]);
            Assert.Equal(bytes.Take(111), final.Take(111));
        });
    }

    [Fact]
    public void StrictJsonAndInputBoundsRejectBeforePublication()
    {
        WithSource((root, rom, state, calls, _) =>
        {
            var output = Path.Combine(root, "export");
            const string hardware = "\"hardware\":{\"nr51\":187,\"interruptEnable\":1,\"interruptFlags\":224}";
            var invalidRows = new[]
            {
                "{\"operation\":\"drain\"}",
                "{\"operation\":\"timer\"," + hardware + "}",
                "{\"operation\":\"drain\",\"selector\":0," + hardware + "}",
                "{\"operation\":\"select\",\"selector\":43," + hardware + "}",
                "{\"operation\":\"select\",\"selector\":true," + hardware + "}",
                "{\"operation\":\"append\",\"command\":256,\"value\":0," + hardware + "}",
                "{\"operation\":\"switch\",\"mode\":\"3D\"," + hardware + "}",
                "{\"operation\":\"drain\",\"operation\":\"pause\"," + hardware + "}",
                "{\"operation\":\"drain\",\"hardware\":{\"nr51\":0,\"nr51\":1,\"interruptEnable\":1,\"interruptFlags\":0}}",
                "{\"operation\":\"drain\",\"hardware\":{\"nr51\":0,\"interruptEnable\":1}}",
                "{\"operation\":\"drain\",\"hardware\":{\"nr51\":0,\"interruptEnable\":1,\"interruptFlags\":-1}}",
                "{\"operation\":\"drain\",\"hardware\":{\"nr51\":0,\"interruptEnable\":1,\"interruptFlags\":0,\"extra\":0}}"
            };
            var documents = invalidRows.Select(row => "{\"schemaVersion\":1,\"operations\":[" + row + "]}").Concat(
                ["{}", "[]", "{\"schemaVersion\":1,\"operations\":[]}", "{\"schemaVersion\":1,\"schemaVersion\":1,\"operations\":[]}",
                 "{\"schemaVersion\":2,\"operations\":[]}", "{\"schemaVersion\":1,\"operations\":[],\"extra\":1}"]);
            foreach (var document in documents)
            {
                File.WriteAllText(calls, document);
                Assert.Equal(1, GbcAudioProgramCommand.Execute(rom, state, "63", calls, outputDirectory: output));
                Assert.False(Directory.Exists(output));
            }
            File.WriteAllText(calls, "{\"schemaVersion\":1,\"operations\":[" + string.Join(',', Enumerable.Repeat(
                "{\"operation\":\"pause\"," + hardware + "}", 3601)) + "]}");
            Assert.Equal(1, GbcAudioProgramCommand.Execute(rom, state, "63", calls, outputDirectory: output));
            File.WriteAllBytes(calls, new byte[GbcAudioProgramCommand.InputByteLimit + 1]);
            Assert.Equal(1, GbcAudioProgramCommand.Execute(rom, state, "63", calls, outputDirectory: output));
            Assert.False(Directory.Exists(output));
        });
    }

    [Fact]
    public void LateInvalidOperationsUnownedPointersAndOrdinalFailureLeaveNoPartialExport()
    {
        WithSource((root, rom, state, calls, native) =>
        {
            var output = Path.Combine(root, "export");
            var originalCalls = File.ReadAllBytes(calls);
            var originalState = File.ReadAllBytes(state);
            Assert.Equal(1, GbcAudioProgramCommand.Execute(rom, state, "0x40", calls, outputDirectory: output));
            Assert.Equal(1, GbcAudioProgramCommand.Execute(rom, state, "63", calls, ulong.MaxValue, output));
            File.WriteAllText(calls, """
                {"schemaVersion":1,"operations":[
                  {"operation":"resetQueue","hardware":{"nr51":187,"interruptEnable":1,"interruptFlags":224}},
                  {"operation":"append","command":5,"value":0,"hardware":{"nr51":187,"interruptEnable":1,"interruptFlags":224}},
                  {"operation":"drain","hardware":{"nr51":187,"interruptEnable":1,"interruptFlags":224}}
                ]}
                """);
            Assert.Equal(1, GbcAudioProgramCommand.Execute(rom, state, "63", calls, outputDirectory: output));
            Assert.Equal(originalState, File.ReadAllBytes(state));
            using var golden = Golden();
            var rejected = golden.RootElement.GetProperty("rejectedNativeBoundaries")[0];
            var unowned = Convert.FromHexString(rejected.GetProperty("beforeHex").GetString()!);
            unowned[0x5F] = 1;
            File.WriteAllBytes(state, unowned);
            File.WriteAllText(calls, "{\"schemaVersion\":1,\"operations\":[{\"operation\":\"drain\",\"hardware\":{\"nr51\":187,\"interruptEnable\":1,\"interruptFlags\":224}}]}");
            Assert.Equal(1, GbcAudioProgramCommand.Execute(rom, state, "61", calls, outputDirectory: output));
            Assert.False(Directory.Exists(output));
            File.WriteAllBytes(state, originalState[..153]);
            File.WriteAllBytes(calls, originalCalls);
            Assert.Equal(1, GbcAudioProgramCommand.Execute(rom, state, "63", calls, outputDirectory: output));
            Assert.Throws<OperationCanceledException>(() => GbcAudioProgramCommand.Execute(rom, state, "63", calls,
                outputDirectory: output, token: new CancellationToken(true)));
            Assert.False(Directory.Exists(output));
        });
    }

    [Fact]
    public void WholeDestinationPlanProtectsAllInputDirectoriesAndExistingSources()
    {
        WithSource((root, rom, state, calls, _) =>
        {
            var output = Path.Combine(root, "blocked");
            Directory.CreateDirectory(Path.Combine(output, "gbc-audio-program-manifest.json"));
            Assert.Equal(1, GbcAudioProgramCommand.Execute(rom, state, "63", calls, outputDirectory: output));
            Assert.Empty(Directory.GetFiles(output, "*", SearchOption.AllDirectories));
            var requestsDirectory = Path.Combine(root, "separate-requests");
            Directory.CreateDirectory(requestsDirectory);
            var separateCalls = Path.Combine(requestsDirectory, "calls.json");
            File.Copy(calls, separateCalls);
            var adjacent = Path.Combine(requestsDirectory, "final-state.bin");
            File.WriteAllBytes(adjacent, [7, 8, 9]);
            var before = Identity(adjacent);
            Assert.Equal(1, GbcAudioProgramCommand.Execute(rom, state, "63", separateCalls, outputDirectory: requestsDirectory));
            Assert.Equal(before, Identity(adjacent));
            Assert.Equal(2, Directory.GetFiles(requestsDirectory).Length);
            var identical = Path.Combine(root, "identical-output");
            Directory.CreateDirectory(identical);
            File.Copy(state, Path.Combine(identical, "final-state.bin"));
            Assert.Equal(1, GbcAudioProgramCommand.Execute(rom, state, "63", calls, outputDirectory: identical));
            Assert.Single(Directory.GetFiles(identical));
        });
    }

    [Fact]
    public void PublicOptionsRequireStateMappingOperationsAndSerializationRemainsBounded()
    {
        var command = GbcAudioProgramCommand.Create();
        Assert.NotEmpty(command.Parse("game.gbc").Errors);
        Assert.Empty(command.Parse("game.gbc --state input.bin --mapped-bank 0x3d --operations calls.json").Errors);
        Assert.NotEmpty(command.Parse("game.gbc --state input.bin --mapped-bank 61 --operations calls.json --music 1").Errors);
        var ordinal = command.Options.OfType<Option<ulong>>().Single();
        Assert.Equal(0ul, command.Parse("game.gbc --state input.bin --mapped-bank 61 --operations calls.json").GetValue(ordinal));
        var events = new GbcAudioProgramCommand.Events(1, new string('x', 4096), "explicit", []);
        Assert.Throws<InvalidDataException>(() => GbcAudioEventsCommand.SerializeBounded(events,
            GbcAudioProgramJsonContext.Default.Events, 64));
    }

    [Fact]
    public void NativeStartupSwitchWithExplicitObservedReadHardwareCountsEveryBusWrite()
    {
        WithSource((root, rom, state, calls, _) =>
        {
            using var startup = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, "GbcThps3AudioStartup.json")));
            var native = startup.RootElement.GetProperty("nativeCases").EnumerateArray()
                .Single(row => row.GetProperty("phase").GetString() == "Switch");
            File.WriteAllBytes(state, Convert.FromHexString(native.GetProperty("beforeHex").GetString()!));
            var hardware = native.GetProperty("hardware");
            File.WriteAllText(calls, "{\"schemaVersion\":1,\"operations\":[{\"operation\":\"switch\",\"mode\":\"3f\",\"hardware\":{\"nr51\":"
                + hardware[0].GetInt32() + ",\"interruptEnable\":" + hardware[1].GetInt32()
                + ",\"interruptFlags\":" + hardware[2].GetInt32() + "}}]}");
            var inputIdentity = new[] { Identity(rom), Identity(state), Identity(calls) };
            var output = Path.Combine(root, "startup-export");
            Assert.Equal(0, GbcAudioProgramCommand.Execute(rom, state, "61", calls, 100, output));
            Assert.Equal(11, Directory.GetFiles(output, "*", SearchOption.AllDirectories).Length);
            Assert.Equal(Convert.FromHexString(native.GetProperty("afterHex").GetString()!),
                File.ReadAllBytes(Path.Combine(output, "final-state.bin")));
            using var events = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(output, "gbc-audio-program.json")));
            var row = Assert.Single(events.RootElement.GetProperty("operations").EnumerateArray());
            var control = Assert.Single(row.GetProperty("cartridgeControlWrites").EnumerateArray());
            Assert.Equal(108ul, control.GetProperty("ordinal").GetUInt64());
            Assert.Equal(0, control.GetProperty("address").GetInt32());
            Assert.Equal(0xE0, control.GetProperty("value").GetInt32());
            Assert.Equal(0x4541, control.GetProperty("instructionAddress").GetInt32());
            Assert.Equal(0x3D, control.GetProperty("mappedBank").GetInt32());
            Assert.Equal(1, control.GetProperty("driverCallIndex").GetInt32());
            var registers = row.GetProperty("writes").EnumerateArray().ToArray();
            Assert.Equal(38, registers.Length);
            Assert.Equal(Enumerable.Range(101, 39).Where(value => value != 108).Select(value => (ulong)value),
                registers.Select(write => write.GetProperty("ordinal").GetUInt64()));
            Assert.DoesNotContain(registers, write => write.GetProperty("register").GetInt32() == 0);
            Assert.Equal(139ul, row.GetProperty("after").GetProperty("writeOrdinal").GetUInt64());
            using var manifest = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(output, "gbc-audio-program-manifest.json")));
            Assert.Equal(39, manifest.RootElement.GetProperty("eventCount").GetInt32());
            var exhausted = Path.Combine(root, "exhausted-startup");
            Assert.Equal(1, GbcAudioProgramCommand.Execute(rom, state, "61", calls, ulong.MaxValue - 38, exhausted));
            Assert.False(Directory.Exists(exhausted));
            Assert.Equal(inputIdentity, new[] { Identity(rom), Identity(state), Identity(calls) });
        });
    }

    private void WithSource(Action<string, string, string, string, JsonElement> action)
    {
        var samplePath = paths.FindGbcRom("Tony Hawk's Pro Skater 3 (2001-11, GBC - Final)");
        Assert.SkipWhen(samplePath is null, "GBC cartridge unavailable");
        var parent = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(paths.SampleBuildsDir!)!)!, "TestOutput");
        var root = Path.Combine(parent, "gbc-audio-program-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var rom = Path.Combine(root, "game.gbc");
            var state = Path.Combine(root, "state-input.bin");
            var calls = Path.Combine(root, "calls.json");
            File.Copy(samplePath, rom);
            using var golden = Golden();
            var native = golden.RootElement.GetProperty("nativeCases").EnumerateArray().Single(row =>
                row.GetProperty("phase").GetString() == "Switch" && row.GetProperty("frame").GetInt32() == 2494);
            File.WriteAllBytes(state, Convert.FromHexString(native.GetProperty("beforeHex").GetString()!));
            var hardware = native.GetProperty("hardware");
            File.WriteAllText(calls, "{\"schemaVersion\":1,\"operations\":[{\"operation\":\"switch\",\"mode\":\"3d\",\"hardware\":{\"nr51\":"
                + hardware[0].GetInt32() + ",\"interruptEnable\":" + hardware[1].GetInt32()
                + ",\"interruptFlags\":" + hardware[2].GetInt32() + "}}]}", new UTF8Encoding(false));
            action(root, rom, state, calls, native);
        }
        finally
        {
            TestDirectoryCleanup.Delete(root, parent, "gbc-audio-program-test-");
        }
    }

    private JsonDocument Golden() => JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, "GbcThps3AudioProgram.json")));
    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    private static (string Path, long Bytes, DateTime Modified, string Hash) Identity(string path)
    {
        var info = new FileInfo(path);
        return (path, info.Length, info.LastWriteTimeUtc, Hash(File.ReadAllBytes(path)));
    }
}
