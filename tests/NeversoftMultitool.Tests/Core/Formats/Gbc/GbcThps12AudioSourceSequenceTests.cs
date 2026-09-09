using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Gbc;

namespace NeversoftMultitool.Tests.Core.Formats.Gbc;

/// <summary>Broader instruction-derived coverage supplements the separate observed BizHawk drains.</summary>
public sealed class GbcThps12AudioSourceSequenceTests(TestPaths paths)
{
    [Theory]
    [InlineData("thps1", "Tony Hawk's Pro Skater (GBC - Variants)", 44)]
    [InlineData("thps2", "Tony Hawk's Pro Skater 2 (GBC - Variants)", 47)]
    public void EveryLogicalMusicAndEffectSlotMatchesSourceInitializationAnd120EnqueueDrainSteps(
        string profile, string build, int expectedScenarios)
    {
        var source = paths.FindSampleFile(build, "game.gbc");
        Assert.SkipWhen(source == null, "GBC cartridge not available");
        var catalog = GbcThps12AudioCatalog.Load(File.ReadAllBytes(source), TestContext.Current.CancellationToken);
        using var golden = JsonDocument.Parse(File.ReadAllBytes(
            Path.Combine(paths.GoldenFilesDir!, "GbcThps12AudioSequences.json")));
        var record = golden.RootElement.GetProperty("profiles").EnumerateArray()
            .Single(record => record.GetProperty("profile").GetString() == profile);
        Assert.Equal(catalog.RomSha256, record.GetProperty("romSha256").GetString());
        var scenarios = record.GetProperty("scenarios");
        Assert.Equal(expectedScenarios, scenarios.GetArrayLength());
        foreach (var scenario in scenarios.EnumerateArray())
        {
            var bank = scenario.GetProperty("bank").GetInt32();
            var cold = GbcThps12AudioSequencer.CreateCold(catalog, bank);
            var initialization = scenario.GetProperty("initialization");
            Assert.Equal(initialization.GetProperty("stateSha256").GetString(),
                Hash(cold.CaptureState().NativeBytes.ToArray()));
            var expectedInitialWrites = initialization.GetProperty("writes").EnumerateArray()
                .Select(write => ((ushort)write[0].GetInt32(), (byte)write[1].GetInt32())).ToArray();
            Assert.Equal(expectedInitialWrites,
                cold.InitialRegisterWrites.Select(write => (write.Register, write.Value)).ToArray());
            var sequencer = GbcThps12AudioSequencer.Restore(catalog, bank,
                Convert.FromHexString(scenario.GetProperty("beforeHex").GetString()!));
            var steps = scenario.GetProperty("steps");
            Assert.Equal(120, steps.GetArrayLength());
            foreach (var step in steps.EnumerateArray())
            {
                sequencer.EnqueueVBlank();
                var result = sequencer.DrainPendingWork(cancellationToken: TestContext.Current.CancellationToken);
                var stateHash = Hash(sequencer.CaptureState().NativeBytes.ToArray());
                var context = $"{profile} {scenario.GetProperty("kind").GetString()} "
                              + $"slot {scenario.GetProperty("slot").GetInt32()}, step {step.GetProperty("step").GetInt32()}";
                Assert.True(result.Drained, $"{context}: pending work was not drained");
                Assert.True(step.GetProperty("stateSha256").GetString() == stateHash,
                    $"{context}: driver state differs from original instructions");
                Assert.Equal(step.GetProperty("writeCount").GetInt32(), result.Writes.Count);
                var bytes = new byte[result.Writes.Count * 3];
                for (var index = 0; index < result.Writes.Count; index++)
                {
                    BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(index * 3, 2), result.Writes[index].Register);
                    bytes[index * 3 + 2] = result.Writes[index].Value;
                }

                Assert.True(step.GetProperty("writesSha256").GetString() == Hash(bytes),
                    $"{context}: ordered register writes differ from original instructions");
            }
        }
    }

    private static string Hash(byte[] bytes)
    {
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }
}