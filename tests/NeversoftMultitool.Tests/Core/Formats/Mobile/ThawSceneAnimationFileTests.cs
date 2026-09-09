using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class ThawSceneAnimationFileTests
{
    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(10, 1, 10)]
    [InlineData(20, 0, 0)]
    [InlineData(-1, 1, 19)]
    public void SourceClockSamplesAbsoluteFramesWithoutChangingOriginalPlacements(int time, int frame, int position)
    {
        var graphs = Fixture();
        var originalFields = graphs[0].Nodes[1].NativeFields.ToArray();
        var originalTable = graphs[0].Nodes[6].IntegerValues!.ToArray();
        var file = ThawSceneAnimationFile.Parse(graphs, [0], token: TestContext.Current.CancellationToken);
        var clock = Assert.Single(file.Clocks);
        Assert.Equal(new ThawGraphNodeBinding(0, 4), clock.Clock);
        Assert.Equal(0, clock.InitialMilliseconds);
        Assert.Equal(0, clock.RawPaused);
        Assert.Equal(65536, clock.SpeedFixedPoint);
        var timed = file.Render(0, time, TestContext.Current.CancellationToken);
        var action = Assert.Single(timed.Timing.Actions);
        Assert.Equal(time, timed.Timing.ClockMilliseconds);
        Assert.Equal(position, action.Sample.PeriodMillisecondsPosition);
        Assert.Equal(frame, action.Frame.Index);
        Assert.Equal(new ThawGraphNodeBinding(1, 0), clock.Actions[0].Image);
        var expected = frame == 0 ? new byte[] { 255, 0, 0, 255 } : [0, 255, 0, 255];
        Assert.Equal(expected, timed.View.Pixels.AsSpan(0, 4).ToArray());
        Assert.Equal(new ThawSceneRectangle(frame, 0, 1, 1), Assert.Single(timed.View.Draws).SourceRectangle);
        Assert.Equal(new ThawSceneRectangle(0, 0, 100, 100), timed.View.Placements[1].Rectangle);
        Assert.Equal(originalFields, graphs[0].Nodes[1].NativeFields);
        Assert.Equal(originalTable, graphs[0].Nodes[6].IntegerValues);
        Assert.Equal(0, clock.Actions[0].InitialFrameIndex);
    }

    [Fact]
    public void TwoActionsOnOneTarget_KeepClockOrderAndLastFrameWins()
    {
        var file = ThawSceneAnimationFile.Parse(Fixture(true), [0], token: TestContext.Current.CancellationToken);
        var timed = file.Render(0, 0, TestContext.Current.CancellationToken);
        Assert.Equal([0, 1], timed.Timing.Actions.Select(item => item.Order));
        Assert.Equal([0, 1], timed.Timing.Actions.Select(item => item.Frame.Index));
        Assert.Single(file.Tables);
        Assert.Equal(new byte[] { 0, 255, 0, 255 }, timed.View.Pixels.AsSpan(0, 4).ToArray());
    }

    [Fact]
    public void MissingAuthoredClock_IsExplicitAndLeavesStaticFramesUnchanged()
    {
        var graphs =
            ThawSceneRendererTests.Scene(1, 1, stream => ThawSceneRendererTests.Fill(stream, 0, 0, 1, 1, 1, 2, 3));
        var file = ThawSceneAnimationFile.Parse(graphs, [0], token: TestContext.Current.CancellationToken);
        var timed = file.Render(0, int.MinValue, TestContext.Current.CancellationToken);
        Assert.Null(Assert.Single(file.Clocks).Clock);
        Assert.Empty(file.Tables);
        Assert.Null(timed.Timing.ClockMilliseconds);
        Assert.Empty(timed.Timing.Actions);
        Assert.Equal(new byte[] { 1, 2, 3, 255 }, timed.View.Pixels);
    }

    [Theory]
    [InlineData("k.e", 1)]
    [InlineData("k.d", 1)]
    [InlineData("k.f", 32768)]
    public void UnverifiedClockConfigurations_AreExplicitlyRejected(string name, int value)
    {
        var graphs = Fixture();
        ThawSceneRendererTests.Replace(graphs[0].Nodes[4], name, value);
        Assert.Throws<NotSupportedException>(() => ThawSceneAnimationFile.Parse(graphs, [0], token: TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("e.f", 1)]
    [InlineData("e.enabled", 0)]
    public void RelativeOrOtherPropertyActions_AreExplicitlyRejected(string name, int value)
    {
        var graphs = Fixture();
        ThawSceneRendererTests.Replace(graphs[0].Nodes[5], name, value);
        Assert.Throws<NotSupportedException>(() => ThawSceneAnimationFile.Parse(graphs, [0], token: TestContext.Current.CancellationToken));
    }

    [Fact]
    public void InvalidChannelTargetAndNegativeNativeFrame_Fail()
    {
        var graphs = Fixture();
        ThawSceneRendererTests.Replace(graphs[0].Nodes[5], "a.e", 1);
        Assert.Throws<InvalidDataException>(() => ThawSceneAnimationFile.Parse(graphs, [0], token: TestContext.Current.CancellationToken));
        graphs = Fixture();
        graphs[0].Nodes[5].NativeFields = graphs[0].Nodes[5].NativeFields
            .Select(field => field.Name == "e.b" ? field with { NodeIndex = 0 } : field).ToArray();
        Assert.Throws<InvalidDataException>(() => ThawSceneAnimationFile.Parse(graphs, [0], token: TestContext.Current.CancellationToken));
        graphs = Fixture();
        graphs[0].Nodes[6].IntegerValues![9] = -1;
        Assert.Throws<InvalidDataException>(() => ThawSceneAnimationFile.Parse(graphs, [0], token: TestContext.Current.CancellationToken).Sample(0, 0, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void TinyAggregateActionLimit_RejectsBeforeActionRetention()
    {
        var graphs = Fixture(true);
        Assert.Throws<InvalidDataException>(() => ThawSceneAnimationFile.Parse(graphs, [0], maximumActions: 1, token: TestContext.Current.CancellationToken));
        Assert.Equal(2,
            Assert.Single(ThawSceneAnimationFile.Parse(graphs, [0], maximumActions: 2, token: TestContext.Current.CancellationToken).Clocks).Actions.Count);
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            ThawSceneAnimationFile.Parse(graphs, [0], maximumActions: 10_001, token: TestContext.Current.CancellationToken));
    }

    [Fact]
    public void CancellationAndUnknownMember_DoNotBecomeSuccessfulViews()
    {
        Assert.Throws<OperationCanceledException>(() =>
            ThawSceneAnimationFile.Parse([], [0], token: new CancellationToken(true)));
        var file = ThawSceneAnimationFile.Parse(Fixture(), [0], token: TestContext.Current.CancellationToken);
        Assert.Throws<OperationCanceledException>(() => file.Sample(0, 0, new CancellationToken(true)));
        Assert.Throws<OperationCanceledException>(() => file.Render(0, 0, new CancellationToken(true)));
        Assert.Throws<ArgumentOutOfRangeException>(() => file.Render(1, 0, TestContext.Current.CancellationToken));
    }

    private static ThawGraphFile[] Fixture(bool twoActions = false)
    {
        return ThawSceneRendererTests.Pair(ThawGraphFixture.Graph(2, twoActions ? 8 : 7, stream =>
        {
            ThawSceneRendererTests.Container(stream, 0, 0, 2, 1, 1);
            ThawGraphFixture.Node(stream, 14);
            ThawSceneRendererTests.Base(stream, 0, 0, 100, 100);
            C(1);
            stream.Write([1, 1, 0, 0]);
            C(0);
            ThawGraphFixture.Node(stream, 10);
            C(0);
            C(2);
            foreach (var value in new short[] { 0, 0, 1, 1, 0, 0, 2, 1, 1, 0, 1, 1, 0, 0, 2, 1 })
            {
                C(value);
            }

            C(2);
            ThawGraphFixture.I32(stream, 0);
            ThawGraphFixture.Node(stream, 19);
            ThawGraphFixture.I32(stream, 0);
            stream.WriteByte(0);
            ThawGraphFixture.I32(stream, 65536);
            C(twoActions ? (short)2 : (short)1);
            Action(0);
            C(0);
            short[] values =
                twoActions ? [2, 2, 1, 2, 0, 0, 20, 0, 10, 0, 1, 1, 0] : [2, 1, 1, 2, 0, 0, 20, 0, 10, 0, 1];
            C((short)values.Length);
            foreach (var value in values)
            {
                C(value);
            }

            if (twoActions)
            {
                Action(1);
                C(10);
            } // External roots2 + local-slot base2 + table node6.

            void C(short value)
            {
                ThawGraphFixture.Compact(stream, value);
            }

            void Action(byte channel)
            {
                ThawGraphFixture.Node(stream, 20);
                C(5); // Existing local sprite node1.
                ThawGraphFixture.I32(stream, 7);
                stream.WriteByte(1);
                stream.WriteByte(channel);
            }
        }, [0]));
    }
}