using System.Buffers.Binary;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Gba;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class ZodiacAnimationTimelineTests(TestPaths paths)
{
    [CorpusFact]
    public void EveryStoredClipAndNativeStateBranchMatchesIndependentOriginalReference()
    {
        var token = TestContext.Current.CancellationToken;
        var prc = ZodiacCorpus.ReadPrc(paths);
        var models = ZodiacModelBank.Parse(ZodiacCorpus.ReadMember(paths, "modldata.lvc"));
        var clocks = models.Select(model => ZodiacAnimationTimeline.Load(prc, model.Model.Data, token)).ToArray();
        Assert.NotNull(paths.GoldenFilesDir);
        using var golden =
            JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir, "ZodiacAnimationTimeline.json")));
        var states = 0;
        foreach (var row in golden.RootElement.GetProperty("cases").EnumerateArray())
        {
            var selected = row.GetProperty("selection");
            var expected = row.GetProperty("samples").EnumerateArray().ToArray();
            var mode = selected.GetProperty("mode").GetByte();
            var counters = mode == 4
                ? expected.Select(sample => sample.GetProperty("counter").GetInt32()).ToArray()
                : null;
            var updates = mode == 4
                ? Enumerable.Range(1, expected.Length).ToArray()
                : expected.Select(sample => sample.GetProperty("update").GetInt32()).ToArray();
            var transition = mode == 4
                ? new ZodiacAnimationTimeline.CounterTransition(
                    selected.GetProperty("counterEnd").GetInt32(), selected.GetProperty("counterOrigin").GetInt32())
                : null;
            var selection = new ZodiacAnimationTimeline.Selection(row.GetProperty("clip").GetInt32(),
                mode == 4 ? (byte)1 : mode,
                selected.GetProperty("start").GetInt32(), selected.GetProperty("end").GetInt32(),
                selected.GetProperty("turn").GetInt32(), selected.GetProperty("step").GetInt32(), transition);
            var clock = clocks[row.GetProperty("model").GetInt32()];
            if (expected.Any(sample => sample.TryGetProperty("error", out _)))
            {
                Assert.Throws<ArgumentOutOfRangeException>(() => clock.Evaluate(selection, updates, counters, token));
                continue;
            }

            var result = clock.Evaluate(selection, updates, counters, token);
            Assert.Equal(ZodiacNativeData.SupportedArmSha256, result.ArmSha256);
            Assert.Equal(expected.Length, result.Samples.Length);
            for (var index = 0; index < expected.Length; index++)
            {
                var sample = expected[index];
                var actual = result.Samples[index];
                Assert.Equal(updates[index], actual.Update);
                Assert.Equal(counters?[index], actual.GlobalCounter);
                Assert.Equal(sample.GetProperty("tick").GetInt32(), actual.Tick);
                Assert.Equal(sample.GetProperty("absoluteTick").GetInt32(), actual.AbsoluteTick);
                Assert.Equal(
                    sample.GetProperty("frame").ValueKind == JsonValueKind.Null
                        ? null
                        : sample.GetProperty("frame").GetInt32(), actual.PhysicalFrame);
                Assert.Equal((uint)actual.Tick < actual.State.Count, actual.WithinSelectedClip);
                Assert.Equal(actual.PhysicalFrame == null ? "unavailable-native-frame" : "selected", actual.Status);
                Assert.Equal(sample.GetProperty("mode").GetByte(), actual.State.Mode);
                foreach (var (name, value) in new[]
                         {
                             ("cursor", actual.State.Cursor), ("step", actual.State.Step),
                             ("count", actual.State.Count), ("start", actual.State.Start), ("end", actual.State.End),
                             ("turn", actual.State.Turn), ("direction", actual.State.Direction)
                         })
                {
                    Assert.Equal(sample.GetProperty(name).GetInt32(), value);
                }

                if (mode == 4)
                {
                    foreach (var (name, value) in new[]
                             {
                                 ("counterStart", actual.State.CounterStart), ("counterEnd", actual.State.CounterEnd),
                                 ("counterOrigin", actual.State.CounterOrigin),
                                 ("counterDivisor", actual.State.CounterDivisor)
                             })
                    {
                        Assert.Equal(sample.GetProperty(name).GetInt32(), value);
                    }
                }

                states++;
            }

            var model = models[row.GetProperty("model").GetInt32()].Model;
            Assert.Equal(model.Data.AsSpan(result.ClipOffset, 4).ToArray(), result.ClipBytes);
            Assert.Equal(model.Data.AsSpan(model.RemapOffset, model.TickCount * 2).ToArray(), result.RemapBytes);
        }

        Assert.True(states > 9000);
        var initial = clocks[0]
            .Evaluate(new ZodiacAnimationTimeline.Selection(146), [0, 1, 2, 73, 74, 75], token: token);
        Assert.Equal(4128, initial.Samples[0].PhysicalFrame);
        Assert.Equal([0, 0, 1, 36, 37, 37], initial.Samples.Select(sample => sample.Tick));
    }

    [CorpusFact]
    public void EveryIntegerUpdateMatchesIndependentClampingFormulaForAllFiveRates()
    {
        var token = TestContext.Current.CancellationToken;
        var prc = ZodiacCorpus.ReadPrc(paths);
        var models = ZodiacModelBank.Parse(ZodiacCorpus.ReadMember(paths, "modldata.lvc"));
        var count = 0;
        foreach (var entry in models)
        {
            var clock = ZodiacAnimationTimeline.Load(prc, entry.Model.Data, token);
            var remap = Enumerable.Range(0, entry.Model.TickCount).Select(tick =>
                    BinaryPrimitives.ReadInt16LittleEndian(entry.Model.Data.AsSpan(entry.Model.RemapOffset + tick * 2,
                        2)))
                .ToArray();
            foreach (var clip in GbaThps4RiderModel.ReadClips(entry.Model))
            {
                foreach (var step in new[] { 64, 128, 157, 256, 513 })
                {
                    var limit = (clip.TickCount * 256 + step - 1) / step + 3;
                    var updates = Enumerable.Range(0, limit + 1).ToArray();
                    var samples = clock.Evaluate(new ZodiacAnimationTimeline.Selection(clip.Index, Step: step), updates,
                        token: token).Samples;
                    foreach (var sample in samples)
                    {
                        var cursor = Math.Min(sample.Update * step, (clip.TickCount - 1) * 256);
                        Assert.Equal(cursor, sample.State.Cursor);
                        Assert.Equal(remap[clip.TickStart + (cursor >> 8)], sample.PhysicalFrame);
                        count++;
                    }
                }
            }
        }

        Assert.Equal(60474, count);
    }

    [CorpusFact]
    public void InvalidClockRequestsAndChangedSourcesRejectBeforeReturningAnySamples()
    {
        var token = TestContext.Current.CancellationToken;
        var prc = ZodiacCorpus.ReadPrc(paths);
        var data = ZodiacModelBank.Parse(ZodiacCorpus.ReadMember(paths, "modldata.lvc"))[0].Model.Data;
        var clock = ZodiacAnimationTimeline.Load(prc, data, token);
        foreach (var selection in new[]
                 {
                     new ZodiacAnimationTimeline.Selection(202), new(0, 4), new(0, Step: 65537),
                     new(0, StartTick: 9999), new(0, TurnTick: -2),
                     new(0, Counter: new ZodiacAnimationTimeline.CounterTransition(0, 0)),
                     new(0, Step: 257, Counter: new ZodiacAnimationTimeline.CounterTransition(10, 0))
                 })
        {
            Assert.Throws<ArgumentOutOfRangeException>(() =>
                clock.Evaluate(selection, [0], selection.Counter == null ? null : [0], token));
        }

        Assert.Throws<ArgumentException>(() =>
            clock.Evaluate(new ZodiacAnimationTimeline.Selection(0), [1, 0], token: token));
        Assert.Throws<ArgumentException>(() =>
            clock.Evaluate(new ZodiacAnimationTimeline.Selection(0), [65537], token: token));
        Assert.Throws<ArgumentException>(() =>
            clock.Evaluate(new ZodiacAnimationTimeline.Selection(0), [0], [0], token));
        Assert.Throws<ArgumentException>(() =>
            clock.Evaluate(
                new ZodiacAnimationTimeline.Selection(146,
                    Counter: new ZodiacAnimationTimeline.CounterTransition(10, 0)), [1, 1], [2, 3], token));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            clock.Evaluate(new ZodiacAnimationTimeline.Selection(0), new int[4097], token: token));
        var held = clock.Evaluate(
            new ZodiacAnimationTimeline.Selection(146, StartTick: 10,
                Counter: new ZodiacAnimationTimeline.CounterTransition(0, 100)), [0, 1], [100, 100], token);
        Assert.Equal(10, held.Samples[0].Tick);
        Assert.Equal(0, held.Samples[1].Tick);
        var before = clock.Evaluate(new ZodiacAnimationTimeline.Selection(146), [0], token: token);
        data[0] ^= 1;
        Assert.Throws<NotSupportedException>(() => ZodiacAnimationTimeline.Load(prc, data, token));
        Assert.Equal(before.Samples,
            clock.Evaluate(new ZodiacAnimationTimeline.Selection(146), [0], token: token).Samples);
    }

    [Fact]
    public void NullAndCancellationChecksRunBeforeSourceWork()
    {
        Assert.Throws<ArgumentNullException>(() => ZodiacAnimationTimeline.Load(null!, [], TestContext.Current.CancellationToken));
        Assert.Throws<ArgumentNullException>(() => ZodiacAnimationTimeline.Load([], null!, TestContext.Current.CancellationToken));
        using var source = new CancellationTokenSource();
        source.Cancel();
        Assert.Throws<OperationCanceledException>(() => ZodiacAnimationTimeline.Load([], [], source.Token));
    }
}
