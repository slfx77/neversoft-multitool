using System.Text.Json;
using NeversoftMultitool.Core.Formats.Gbc;

namespace NeversoftMultitool.Tests.Core.Formats.Gbc;

/// <summary>Expected state and register values are sampled from BizHawk, not the portable driver.</summary>
public sealed class GbcThps12AudioNativeDrainTests(TestPaths paths)
{
    [Theory]
    [InlineData("thps1", "Tony Hawk's Pro Skater (GBC - Variants)")]
    [InlineData("thps2", "Tony Hawk's Pro Skater 2 (GBC - Variants)")]
    public void EveryRecordedDrainMatchesNativeStateAndOrderedRegisterWrites(string profile, string build)
    {
        var source = paths.FindSampleFile(build, "game.gbc");
        Assert.SkipWhen(source == null, "GBC cartridge not available");
        var catalog = GbcThps12AudioCatalog.Load(File.ReadAllBytes(source), TestContext.Current.CancellationToken);
        using var golden = JsonDocument.Parse(File.ReadAllBytes(
            Path.Combine(paths.GoldenFilesDir!, "GbcThps12AudioDrains.json")));
        var comparisons = 0;
        foreach (var capture in golden.RootElement.GetProperty("captures").EnumerateArray()
                     .Where(capture => capture.GetProperty("profile").GetString() == profile))
        {
            Assert.Equal(catalog.RomSha256, capture.GetProperty("romSha256").GetString());
            Assert.Equal(catalog.AudioStateAddress, capture.GetProperty("stateBase").GetInt32());
            foreach (var sample in capture.GetProperty("cases").EnumerateArray())
            {
                var before = Convert.FromHexString(sample.GetProperty("beforeHex").GetString()!);
                var expected = Convert.FromHexString(sample.GetProperty("afterHex").GetString()!);
                var sequencer = GbcThps12AudioSequencer.Restore(catalog, sample.GetProperty("bank").GetInt32(),
                    before, sample.GetProperty("selectedBank").GetInt32());
                var result = sequencer.DrainPendingWork(cancellationToken: TestContext.Current.CancellationToken);
                var actual = sequencer.CaptureState().NativeBytes.ToArray();
                var context = $"{profile}, {capture.GetProperty("sourceDirectory").GetString()}, "
                              + $"drain {sample.GetProperty("drain").GetInt32()}, frame {sample.GetProperty("frame").GetInt32()}";
                Assert.Equal(288, actual.Length);
                var difference = Enumerable.Range(0, 288).FirstOrDefault(index => actual[index] != expected[index], -1);
                Assert.True(difference < 0, difference < 0
                    ? context
                    : $"{context}: state +{difference:X2}, native {expected[difference]:X2}, portable {actual[difference]:X2}");
                var expectedWrites = sample.GetProperty("writes").EnumerateArray()
                    .Select(write => ((ushort)write[0].GetInt32(), (byte)write[1].GetInt32())).ToArray();
                var actualWrites = result.Writes.Select(write => (write.Register, write.Value)).ToArray();
                Assert.True(expectedWrites.SequenceEqual(actualWrites),
                    $"{context}: ordered register writes differ; native {expectedWrites.Length}, portable {actualWrites.Length}");
                comparisons++;
            }
        }

        Assert.True(comparisons >= 500,
            $"Expected complete retained native coverage for {profile}, got {comparisons} cases");
    }
}