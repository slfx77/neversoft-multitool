using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class P8AnimationTimelineTests
{
    [Fact]
    public void ClockQuantizationUsesTwoShiftsAndKeepsRepeatedRequests()
    {
        var data = Fixture();
        var result = P8AnimationTimeline.Create(data, 0, 0, 0, [0, 0, 1, 3, 4, 999, 1000], TestContext.Current.CancellationToken);
        Assert.Equal([0, 0, 0, 0, 256, 65280, 65536], result.Samples.Select(s => s.RequestedPhase));
        Assert.Equal([0, 0, 0, 0, 256, 65280, 65535], result.Samples.Select(s => s.NormalizedPhase));
        Assert.Equal([400, 400, 401, 403, 404, 1399, 1400], result.Samples.Select(s => s.PathMilliseconds));
        Assert.Equal(Enumerable.Range(0, 7), result.Samples.Select(s => s.Order));
    }

    [Fact]
    public void RepeatsMirrorAndReplacementDurationPreserveAuthoredPlacement()
    {
        var original = Fixture(repetitions: 4, mirror: true, durationOverride: 7);
        var result = P8AnimationTimeline.Create(original, 0, 0, 0, [0, 1, 175, 350], TestContext.Current.CancellationToken);
        Assert.Equal([0, 512, 131072, 262144], result.Samples.Select(s => s.UnwrappedPhase));
        Assert.Equal([0, 512, 0, 0], result.Samples.Select(s => s.RequestedPhase));
        Assert.All(result.Samples, sample => Assert.True(sample.Mirror));
        Assert.Equal((75, -125), (result.Samples[2].PlayerX, result.Samples[2].PlayerY));
        Assert.Equal((130, -170), (result.Samples[3].PlayerX, result.Samples[3].PlayerY));
    }

    [Fact]
    public void PlacementPreservesSignedTruncationAndNativeMultiplicationOverflow()
    {
        var data = Fixture();
        var sample = Assert.Single(P8AnimationTimeline.Create(data, 0, 0, 0, [3], TestContext.Current.CancellationToken).Samples);
        Assert.Equal((20, -80), (sample.PlayerX, sample.PlayerY));
        data = Fixture(250, repetitions: 4);
        var path = data.Levels[0].Strips[0].Segments[0] with { StartX = 0, EndX = 100000, StartY = 0, EndY = -100000 };
        data = WithSegment(data, path);
        sample = Assert.Single(P8AnimationTimeline.Create(data, 0, 0, 0, [25000], TestContext.Current.CancellationToken).Samples);
        Assert.Equal((-35899, 35899), (sample.PlayerX, sample.PlayerY));
    }

    [Fact]
    public void SingleLoopWrapsWhereSingleClampedClipKeepsItsEndpoint()
    {
        Assert.Equal(0,
            Assert.Single(P8AnimationTimeline.Create(Fixture(mode: 0), 0, 0, 0, [1000], TestContext.Current.CancellationToken).Samples).NormalizedPhase);
        Assert.Equal(65535,
            Assert.Single(P8AnimationTimeline.Create(Fixture(), 0, 0, 0, [1000], TestContext.Current.CancellationToken).Samples).NormalizedPhase);
    }

    [Theory]
    [InlineData("hidden")]
    [InlineData("skip")]
    [InlineData("ragdoll")]
    [InlineData("mode")]
    [InlineData("range")]
    [InlineData("empty")]
    [InlineData("many")]
    [InlineData("unordered")]
    [InlineData("binding")]
    [InlineData("flags")]
    [InlineData("duration")]
    public void UnsupportedSourceStateAndBoundsReject(string kind)
    {
        var data = Fixture();
        int[] times = [0];
        var segment = data.Levels[0].Strips[0].Segments[0];
        if (kind is "hidden" or "skip" or "ragdoll")
        {
            segment = segment with
            {
                Kind = kind switch { "hidden" => 0, "skip" => 1, _ => 2 }
            };
        }

        if (kind == "mode")
        {
            data = data with { Clips = [data.Clips[0] with { Mode = 1 }] };
        }

        if (kind == "binding")
        {
            segment = segment with { ClipOffset = 99 };
        }

        if (kind == "flags")
        {
            segment = segment with { Flags = 4 };
        }

        if (kind == "duration")
        {
            segment = segment with { DurationMilliseconds = 950, EndMilliseconds = 1350 };
        }

        if (kind == "range")
        {
            times = [1001];
        }

        if (kind == "empty")
        {
            times = [];
        }

        if (kind == "many")
        {
            times = new int[4097];
        }

        if (kind == "unordered")
        {
            times = [2, 1];
        }

        data = WithSegment(data, segment);
        Assert.Throws<InvalidDataException>(() => P8AnimationTimeline.Create(data, 0, 0, 0, times, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void MissingSelectionAndCancellationRejectBeforeSampling()
    {
        var data = Fixture();
        Assert.Throws<InvalidDataException>(() => P8AnimationTimeline.Create(data, 2, 0, 0, [0], TestContext.Current.CancellationToken));
        Assert.Throws<InvalidDataException>(() => P8AnimationTimeline.Create(data, 0, 2, 0, [0], TestContext.Current.CancellationToken));
        Assert.Throws<InvalidDataException>(() => P8AnimationTimeline.Create(data, 0, 0, -1, [0], TestContext.Current.CancellationToken));
        Assert.Throws<OperationCanceledException>(() =>
            P8AnimationTimeline.Create(data, 0, 0, 0, [0], new CancellationToken(true)));
    }

    private static P8PoseData WithSegment(P8PoseData data, P8PosePathSegment segment)
    {
        return data with
        {
            Levels = [data.Levels[0] with { Strips = [data.Levels[0].Strips[0] with { Segments = [segment] }] }]
        };
    }

    private static P8PoseData Fixture(int units = 20, int mode = 2, int repetitions = 1, bool mirror = false,
        int? durationOverride = null)
    {
        var clip = new P8PoseClip(0, 0, "fixture", mode, mode, 0, units, units * 50, 0, 0, 0, 0, 3, "", false,
            mode == 1, []);
        var duration = durationOverride * 50 ?? units * 50 * repetitions;
        var flags = ((repetitions - 1) << 6) | (mirror ? 4 : 0) | (durationOverride.HasValue ? 32 : 0);
        var segment = new P8PosePathSegment(0, 0, 3, 0, flags, repetitions, mirror, durationOverride,
            null, null, null, null, null, duration, 400, 400 + duration, 20, -80, 130, -170, null, null, "");
        var strip = new P8PosePathStrip(0, [0, 0, 0, 0], [segment], [], []);
        return new P8PoseData(100, 8, 36, [], [], [], [new P8PoseClipReference(3, 0, 0)], [clip],
            [new P8PoseLevel(0, 100, 100000, 0, [strip])]);
    }
}