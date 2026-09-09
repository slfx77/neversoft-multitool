using System.Text.Json;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class DhjAnimationTimelineTests(TestPaths paths)
{
    [Fact]
    public void EveryIndependentNativeClockStateMatchesIncludingOriginAndActiveFlag()
    {
        using var golden =
            JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, "DhjAnimationClock.json")));
        var count = 0;
        foreach (var row in golden.RootElement.GetProperty("fixtures").EnumerateArray())
        {
            var expected = row.GetProperty("updates").EnumerateArray().ToArray();
            var actual = DhjAnimationTimeline.Trace(row.GetProperty("sourceFrameCount").GetInt32(), expected.Select(e => e.GetProperty("sourceClock").GetInt64()).ToArray(), row.GetProperty("first").GetInt32(), row.GetProperty("last").GetInt32(), row.GetProperty("mode").GetInt32(), TestContext.Current.CancellationToken);
            Assert.Equal(expected.Length, actual.Count);
            for (var i = 0; i < expected.Length; i++)
            {
                Assert.Equal(expected[i].GetProperty("sourceClock").GetInt64(), actual[i].SourceClock);
                Assert.Equal(expected[i].GetProperty("frame").GetInt32(), actual[i].Frame);
                Assert.Equal(expected[i].GetProperty("origin").GetInt64(), actual[i].ClockOrigin);
                Assert.Equal(expected[i].GetProperty("active").GetBoolean(), actual[i].Active);
                count++;
            }
        }

        Assert.Equal(36, count);
    }

    [Fact]
    public void CallerTicksRetainDifferentQuantizationAndRepeatedUpdates()
    {
        var ticks = new long[] { 3, 3, 4, 5, 6, 7, 8, 9, 10 };
        var prop = DhjAnimationTimeline.Create(6, "prop", ticks, token: TestContext.Current.CancellationToken);
        var rider = DhjAnimationTimeline.Create(6, "rider", ticks, token: TestContext.Current.CancellationToken);
        Assert.Equal([0, 0, 0, 1, 2, 3, 4, 5, 6], prop.Updates.Select(u => u.Frame));
        Assert.Equal([0, 0, 2, 5, 0, 2, 5, 0, 2], rider.Updates.Select(u => u.Frame));
        Assert.Equal([4, 7], rider.Updates.Where(u => u.LoopReset).Select(u => u.Order));
        Assert.Equal(ticks, rider.Updates.Select(u => u.Tick));
        Assert.Equal(ticks.Select(tick => tick * 80), rider.Updates.Select(u => u.SourceClock));
        Assert.Equal(32, prop.SourceFrameDivisor);
    }

    [Theory]
    [InlineData("negative")]
    [InlineData("unordered")]
    [InlineData("huge")]
    [InlineData("empty")]
    [InlineData("too-many")]
    public void UnsupportedTickHistoriesFailBeforeEvaluation(string kind)
    {
        var ticks = kind switch
        {
            "negative" => [-1],
            "unordered" => [2, 1],
            "huge" => [1000001],
            "empty" => [],
            _ => new long[4097]
        };
        Assert.Throws<InvalidDataException>(() => DhjAnimationTimeline.Create(6, "prop", ticks, token: TestContext.Current.CancellationToken));
    }

    [Fact]
    public void BadRangesModesCallerAndCancellationFail()
    {
        Assert.Throws<InvalidDataException>(() => DhjAnimationTimeline.Create(6, "unknown", [0], token: TestContext.Current.CancellationToken));
        Assert.Throws<InvalidDataException>(() => DhjAnimationTimeline.Create(6, "prop", [0], 7, token: TestContext.Current.CancellationToken));
        Assert.Throws<InvalidDataException>(() => DhjAnimationTimeline.Create(6, "prop", [0], last: 7, token: TestContext.Current.CancellationToken));
        Assert.Throws<InvalidDataException>(() => DhjAnimationTimeline.Create(6, "prop", [0], 5, 4, token: TestContext.Current.CancellationToken));
        Assert.Throws<InvalidDataException>(() => DhjAnimationTimeline.Create(6, "prop", [0], mode: 0, token: TestContext.Current.CancellationToken));
        Assert.Throws<OperationCanceledException>(() =>
            DhjAnimationTimeline.Create(6, "prop", [0], token: new CancellationToken(true)));
    }

    [Fact]
    public void MaximumAcceptedTickAndOneFrameLoopDoNotOverflow()
    {
        var timeline = DhjAnimationTimeline.Create(65535, "rider", [0, 1000000], 65535, 65535, token: TestContext.Current.CancellationToken);
        Assert.Equal(80000000, timeline.Updates[1].SourceClock);
        Assert.Equal(65535, timeline.Updates[1].Frame);
        Assert.True(timeline.Updates[1].LoopReset);
    }
}