using System.Collections;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class PgAnimationTimelineTests
{
    private static readonly int[] ExpectedReadCounts = [1, 1];

    [Fact]
    public void SpeedAdjustsRunningMotionDurationSeparatelyFromStrictClipBoundaries()
    {
        var body = Body(20, -16384, 2);
        var graph = Graph(2);
        var timeline = PgAnimationTimeline.Create(graph, body, 0, 0, 5, [0, 937, 938, 1874], TestContext.Current.CancellationToken);
        Assert.Equal((1815, 1874), (timeline.ActionDuration, timeline.FinalClipEnd));
        Assert.All(timeline.Clips,
            clip => Assert.Equal((1000, -4096, 937), (clip.BaseDuration, clip.AdjustmentFactor, clip.Duration)));
        Assert.Equal([0, 0, 1, 1], timeline.Samples.Select(s => s.ClipOrdinal));
        Assert.Equal([0, 0, 937, 937], timeline.Samples.Select(s => s.ClipStart));
        Assert.Equal([0, 65536, 0, 65536], timeline.Samples.Select(s => s.RequestedPhase));
        Assert.Equal([0, 65535, 0, 65535], timeline.Samples.Select(s => s.NormalizedPhase));
    }

    [Fact]
    public void RepeatedClockValuesStillRunExactlyOneNativeClipAdvancePerCall()
    {
        var timeline = PgAnimationTimeline.Create(Graph(3), Body(2, 0, 0), 0, 0, 1, [0, 250, 250], TestContext.Current.CancellationToken);
        Assert.Equal([0, 1, 2], timeline.Samples.Select(s => s.ClipOrdinal));
        Assert.Equal([0, 100, 200], timeline.Samples.Select(s => s.ClipStart));
        Assert.Equal([0, 98304, 32768], timeline.Samples.Select(s => s.RequestedPhase));
        Assert.Equal([0, 32768, 32768], timeline.Samples.Select(s => s.NormalizedPhase));
    }

    [Fact]
    public void PairedMotionTracksBlendAtSelectedSpeedThenReflectAroundAuthoredNode()
    {
        PgAnimationMotionKey[] keys = [Key(0, 0, 0), Key(65535, 100, -100), Key(0, 0, 0), Key(65535, 300, 100)];
        var timeline = PgAnimationTimeline.Create(Graph(1, 32, keys, true), Body(20, 0, 2), 0, 0, 3, [0, 500, 1000], TestContext.Current.CancellationToken);
        Assert.Equal((32768, 1000, 0, -930, -80),
            (timeline.Samples[1].MotionPhase, timeline.Samples[1].MotionX, timeline.Samples[1].MotionY,
                timeline.Samples[1].PlayerX, timeline.Samples[1].PlayerY));
        Assert.Equal((-1930, -80), (timeline.Samples[2].PlayerX, timeline.Samples[2].PlayerY));
        Assert.All(timeline.Samples, sample => Assert.True(sample.Mirror));
    }

    [Fact]
    public void EqualMotionKeysUseRightCoordinateAndJavaWrappedClockDoesNotBecomeFloatingPhase()
    {
        var graph = Graph(127, 0, [Key(0, 2, 3), Key(0, 4, -5)]);
        var timeline = PgAnimationTimeline.Create(graph, Body(127, 0, 0), 0, 0, 1, [0, 32768], TestContext.Current.CancellationToken);
        Assert.True(timeline.Samples[1].MotionPhase < 0);
        Assert.All(timeline.Samples, sample => Assert.Equal((40, -50, 110, -130),
            (sample.MotionX, sample.MotionY, sample.PlayerX, sample.PlayerY)));
    }

    [Theory]
    [InlineData("speed")]
    [InlineData("negative")]
    [InlineData("order")]
    [InlineData("branch")]
    [InlineData("count")]
    [InlineData("node")]
    [InlineData("duration")]
    [InlineData("mode")]
    [InlineData("track-one")]
    [InlineData("track-odd")]
    [InlineData("mismatched-native")]
    [InlineData("duplicate-clip")]
    public void InvalidSelectedHistoriesAndUnrepresentableSourceStatesFail(string kind)
    {
        var graph = Graph(1);
        var body = Body(20, 0, 2);
        int[] times = [0];
        var speed = 1;
        var node = 0;
        switch (kind)
        {
            case "speed": speed = 6; break;
            case "negative": times = [-1]; break;
            case "order": times = [5, 4]; break;
            case "branch": times = [0, 1001]; break;
            case "count": times = new int[4097]; break;
            case "node": node = 1; break;
            case "duration": body = Body(-1, 0, 2); break;
            case "mode": body = Body(20, 0, 1); break;
            case "track-one": graph = Graph(1, 0, [Key(0, 0, 0)]); break;
            case "track-odd": graph = Graph(1, 32, [Key(0, 0, 0)]); break;
            case "mismatched-native": graph = graph with { Actions = [graph.Actions[0] with { Flags = 32 }] }; break;
            case "duplicate-clip": body = body with { Clips = [body.Clips[0], body.Clips[0]] }; break;
        }

        Assert.Throws<InvalidDataException>(() => PgAnimationTimeline.Create(graph, body, 0, node, speed, times, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void CancelledTimelineFailsBeforeSampling()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() =>
            PgAnimationTimeline.Create(Graph(1), Body(20, 0, 2), 0, 0, 1, [0], cancellation.Token));
    }

    [Fact]
    public void HistoryIsReadExactlyOnceThenValidatedAndSampledFromTheBoundedSnapshot()
    {
        var source = new ChangingHistory();
        var timeline = PgAnimationTimeline.Create(Graph(1), Body(20, 0, 2), 0, 0, 1, source, TestContext.Current.CancellationToken);
        Assert.Equal([0, 500], timeline.Samples.Select(sample => sample.ElapsedMilliseconds));
        Assert.Equal([0, 32768], timeline.Samples.Select(sample => sample.RequestedPhase));
        Assert.Equal(ExpectedReadCounts, source.ReadCounts);
    }

    internal static PgBodyData Body(int units, int coefficient, int mode)
    {
        return new PgBodyData("", 0, [], [], 8, 36, 102, [], [0],
            [new PgBodyClip(0, 5, "", mode, mode, units, coefficient, [], false)], [], [], [], [], []);
    }

    internal static PgAnimationGraphData Graph(int clips, int flags = 0, PgAnimationMotionKey[]? keys = null,
        bool mirror = false)
    {
        keys ??= [];
        return new PgAnimationGraphData(Enumerable.Repeat(0, clips).ToArray(), keys,
            [
                new PgAnimationAction(0, 0, "", 0, flags, 0, flags,
                    [0, unchecked((sbyte)flags), 0, clips, keys.Length, 0, 0, 0], [0, -1], [0, 0, 0, 0], null)
            ],
            [],
            [
                new PgAnimationNode(0, 0, "", 0, 0, [0, 0, 0, 7, -8, mirror ? 1 : 0, 0, 0], 0, 0, 0, 7, -8,
                    mirror ? 1 : 0)
            ],
            [new PgAnimationArea(0, 0, "", 0, 0, 1, 0, [0, 1, 0, 0])], [new PgAnimationRoute(0, 0, "", 0, 0, 1)]);
    }

    private static PgAnimationMotionKey Key(int phase, int x, int y)
    {
        return new PgAnimationMotionKey(0, 6, "", 0, phase, x, y);
    }

    private sealed class ChangingHistory : IReadOnlyList<int>
    {
        public int[] ReadCounts { get; } = new int[2];
        public int Count => 2;
        public int this[int index] => ++ReadCounts[index] == 1 ? index * 500 : 950;

        public IEnumerator<int> GetEnumerator()
        {
            throw new InvalidOperationException("Use the bounded index snapshot.");
        }

        IEnumerator IEnumerable.GetEnumerator()
        {
            return GetEnumerator();
        }
    }
}