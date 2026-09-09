using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class ThawSpriteFileTests
{
    [Fact]
    public void NativeFrameCrop_PreservesOffsetsLogicalSizeAndEmptySpace()
    {
        var graphs = Fixture([1, 0, 1, 1, 5, -3, 9, 8], [2, 1, 0, 0, 3, 4, 7, 6]);
        var sprites = ThawSpriteFile.Parse(graphs, 2, 1, TestContext.Current.CancellationToken);
        var bank = Assert.Single(sprites.Banks);
        Assert.Equal(new ThawGraphNodeBinding(0, 0), bank.Binding);
        Assert.Equal(new ThawGraphNodeBinding(0, 1), bank.Table);
        Assert.Equal(new ThawGraphNodeBinding(1, 0), bank.Image);
        Assert.Equal(new ThawSpriteFrame(0, 1, 0, 1, 1, 5, -3, 9, 8), bank.Frames[0]);
        Assert.Equal(new byte[] { 0, 255, 0, 255 }, sprites.RenderFrame(bank.Binding, 0, token: TestContext.Current.CancellationToken));
        Assert.True(bank.Frames[1].Empty);
        Assert.Empty(sprites.RenderFrame(bank.Binding, 1, token: TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(-1, 0, 1, 1)]
    [InlineData(0, -1, 1, 1)]
    [InlineData(0, 0, -1, 1)]
    [InlineData(0, 0, 1, -1)]
    [InlineData(2, 0, 1, 1)]
    [InlineData(0, 1, 1, 1)]
    public void InvalidSourceRectangle_IsRejected(short x, short y, short width, short height)
    {
        Assert.Throws<InvalidDataException>(() =>
            ThawSpriteFile.Parse(Fixture([x, y, width, height, 0, 0, 1, 1]), 100, 100, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FrameAndPixelBudgets_AccumulateAcrossFrames(bool frames)
    {
        var graph = Fixture([0, 0, 1, 1, 0, 0, 1, 1], [1, 0, 1, 1, 0, 0, 1, 1]);
        Assert.Throws<InvalidDataException>(() => ThawSpriteFile.Parse(graph, frames ? 1 : 2, frames ? 2 : 1, TestContext.Current.CancellationToken));
        Assert.Equal(2, Assert.Single(ThawSpriteFile.Parse(graph, 2, 2, TestContext.Current.CancellationToken).Banks).Frames.Count);
    }

    [Fact]
    public void CancellationAndInvalidFrameIndex_DoNotBecomeAnEmptySuccess()
    {
        var graphs = Fixture([0, 0, 1, 1, 0, 0, 1, 1]);
        Assert.Throws<OperationCanceledException>(() =>
            ThawSpriteFile.Parse(graphs, 1, 1, new CancellationToken(true)));
        var sprites = ThawSpriteFile.Parse(graphs, 1, 1, TestContext.Current.CancellationToken);
        Assert.Throws<ArgumentOutOfRangeException>(() => sprites.RenderFrame(new ThawGraphNodeBinding(0, 0), -1, TestContext.Current.CancellationToken));
        Assert.Throws<ArgumentOutOfRangeException>(() => sprites.RenderFrame(new ThawGraphNodeBinding(0, 0), 1, TestContext.Current.CancellationToken));
        Assert.Throws<OperationCanceledException>(() =>
            sprites.RenderFrame(new ThawGraphNodeBinding(0, 0), 0, new CancellationToken(true)));
    }

    private static ThawGraphFile[] Fixture(params short[][] frames)
    {
        return ThawSceneRendererTests.Pair(ThawGraphFixture.Graph(1, 2, stream =>
        {
            ThawGraphFixture.Node(stream, 10);
            ThawGraphFixture.Compact(stream, 0); // Untyped new type-11 frame table.
            ThawGraphFixture.Compact(stream, (short)frames.Length);
            foreach (var frame in frames)
            {
                foreach (var value in frame)
                {
                    ThawGraphFixture.Compact(stream, value);
                }
            }

            ThawGraphFixture.Compact(stream, 2); // First root of external image table.
        }, [0]));
    }
}