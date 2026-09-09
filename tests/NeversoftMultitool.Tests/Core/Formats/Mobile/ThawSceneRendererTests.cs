using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class ThawSceneRendererTests
{
    [Fact]
    public void OrderedChildren_KeepHiddenPlacementButDoNotDrawIt()
    {
        var graphs = Scene(4, 2,
            stream => Fill(stream, 0, 0, 4, 2, 10, 20, 30),
            stream => Fill(stream, 1, 0, 2, 1, 40, 50, 60, false),
            stream => Fill(stream, 2, 1, 2, 1, 70, 80, 90));
        var view = Render(graphs);
        Assert.Equal([0, 1, 2, 3], view.Placements.Select(item => item.Binding.NodeIndex));
        Assert.False(view.Placements[2].Visible);
        Assert.Equal([1, 3], view.Draws.Select(item => item.Placement.NodeIndex));
        Assert.Equal(new byte[] { 10, 20, 30, 255 }, Pixel(view, 1, 0));
        Assert.Equal(new byte[] { 70, 80, 90, 255 }, Pixel(view, 2, 1));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EitherRepeatFlag_PreservesTilePhaseAndPartialRightEdge(bool verticalFlag)
    {
        var graphs = Scene(5, 2, stream => Image(stream, -1, 0, 5, 2, !verticalFlag, verticalFlag));
        var view = Render(graphs);
        Assert.Equal(6, view.Draws.Count);
        Assert.Equal(new ThawSceneRectangle(1, 0, 1, 1), view.Draws[0].SourceRectangle);
        Assert.Equal(new ThawSceneRectangle(3, 0, 1, 1), view.Draws[2].Destination);
        Assert.Equal(new byte[] { 0, 255, 0, 255 }, Pixel(view, 0, 0));
        Assert.Equal(new byte[] { 255, 0, 0, 255 }, Pixel(view, 3, 1));
        Assert.Equal(new byte[4], Pixel(view, 4, 0));
    }

    [Fact]
    public void CulledWholeRepeatColumns_RetainNativeProgressResetAtRightEdge()
    {
        var graphs = Scene(6, 1, stream => Image(stream, -2, 0, 5, 1, true));
        var view = Render(graphs);
        Assert.Equal([new ThawSceneRectangle(0, 0, 2, 1), new ThawSceneRectangle(2, 0, 2, 1)],
            view.Draws.Select(item => item.Destination));
        // Native progress restarts at zero after culling a complete column,
        // so the last tile reaches one pixel past the widget's authored edge.
        Assert.Equal(new byte[] { 0, 255, 0, 255 }, Pixel(view, 3, 0));
    }

    [Fact]
    public void NestedContainer_UsesLocalOriginClipThenRestoresParentState()
    {
        var raw = ThawGraphFixture.Graph(1, 4, stream =>
        {
            Container(stream, 0, 0, 5, 3, 2);
            Container(stream, 2, 1, 2, 1, 1, true, 1, 0);
            Fill(stream, -2, -2, 10, 10, 255, 0, 0);
            Fill(stream, 0, 0, 1, 1, 0, 0, 255);
        }, [0]);
        var graphs = Pair(raw);
        var view = Render(graphs);
        Assert.Equal(new ThawSceneRectangle(2, 1, 2, 1), view.Draws[0].Destination);
        Assert.Equal(new ThawSceneRectangle(0, 0, 1, 1), view.Draws[1].Destination);
        Assert.Equal(new byte[] { 255, 0, 0, 255 }, Pixel(view, 3, 1));
        Assert.Equal(new byte[4], Pixel(view, 1, 1));
    }

    [Fact]
    public void TranslationWrapsAsJavaShort_AndViewportRemainsExplicit()
    {
        var graphs = Scene(2, 1, stream => Fill(stream, 1, 0, 1, 1, 9, 8, 7));
        Replace(graphs[0].Nodes[0], "m.ab", 32767);
        var view = ThawSceneRenderer.Render(graphs, new ThawGraphNodeBinding(0, 0), new ThawSceneRectangle(-32768, 0, 2, 1), token: TestContext.Current.CancellationToken);
        Assert.Equal(new ThawSceneRectangle(0, 0, 1, 1), Assert.Single(view.Draws).Destination);
        Assert.Equal(new byte[] { 9, 8, 7, 255 }, Pixel(view, 0, 0));
    }

    [Fact]
    public void ZeroAreaFill_RemainsAnAuthoredPlacementWithoutInventedPixels()
    {
        var view = Render(Scene(2, 1, stream => Fill(stream, 0, 0, 2, 0, 1, 2, 3)));
        Assert.Equal(2, view.Placements.Count);
        Assert.Empty(view.Draws);
        Assert.Equal(new byte[8], view.Pixels);
    }

    [Fact]
    public void UnsupportedAlpha_IsReportedInsteadOfApproximatingHandsetBlending()
    {
        var graphs = Scene(2, 1, stream => Image(stream, 0, 0, 2, 1));
        graphs[1].Nodes[0].Pixels![7] = 128;
        Assert.Throws<NotSupportedException>(() => Render(graphs));
    }

    [Fact]
    public void RepeatedChildAttachment_IsExplicitlyUnsupported()
    {
        var raw = ThawGraphFixture.Graph(1, 2, stream =>
        {
            Container(stream, 0, 0, 2, 1, 2);
            Fill(stream, 0, 0, 1, 1, 1, 2, 3);
            Compact(stream, 5); // Two external roots, then local child slot 1.
        }, [0]);
        Assert.Throws<NotSupportedException>(() => Render(Pair(raw)));
    }

    [Fact]
    public void UntracedAuthoredWidgetType_IsExplicitlyUnsupported()
    {
        var raw = ThawGraphFixture.Graph(1, 2, stream =>
        {
            Container(stream, 0, 0, 2, 1, 1);
            ThawGraphFixture.Node(stream, 6);
            Base(stream, 0, 0, 1, 1);
            Compact(stream, 0);
            Compact(stream, 0);
            stream.Write([0, 0]);
            Compact(stream, 0);
            Compact(stream, 1);
            stream.Write([0, 0, 0, 0, 0]);
        }, [0]);
        Assert.Throws<NotSupportedException>(() => Render(Pair(raw)));
    }

    [Theory]
    [InlineData(0, 1, 1)]
    [InlineData(1, 0, 1)]
    [InlineData(1, 1, 0)]
    [InlineData(16 * 1024 * 1024 + 1, 1, 1)]
    [InlineData(1, 100_001, 1)]
    [InlineData(1, 1, 64 * 1024 * 1024 + 1)]
    public void TestLimits_CannotDisableOrRaiseProductionBounds(int canvas, int operations, long raster)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            ThawSceneRenderer.Render(Scene(1, 1), new ThawGraphNodeBinding(0, 0), limits: new ThawRenderLimits(canvas, operations, raster), token: TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("canvas")]
    [InlineData("operations")]
    [InlineData("raster")]
    public void TinyLimits_ExerciseSeparateAllocationAndCumulativeWorkBounds(string kind)
    {
        var graphs = Scene(2, 1, stream => Fill(stream, 0, 0, 2, 1, 1, 2, 3),
            stream => Fill(stream, 0, 0, 2, 1, 4, 5, 6));
        var limits = kind switch
        {
            "canvas" => new ThawRenderLimits(1, 100, 100),
            "operations" => new ThawRenderLimits(2, 2, 100),
            _ => new ThawRenderLimits(2, 100, 3)
        };
        Assert.Throws<InvalidDataException>(() =>
            ThawSceneRenderer.Render(graphs, new ThawGraphNodeBinding(0, 0), limits: limits, token: TestContext.Current.CancellationToken));
        Assert.Equal(2,
            ThawSceneRenderer.Render(graphs, new ThawGraphNodeBinding(0, 0), limits: new ThawRenderLimits(2, 100, 4), token: TestContext.Current.CancellationToken).Draws.Count);
    }

    [Fact]
    public void PreCancelledRender_StopsBeforePixelAllocation()
    {
        var graphs = Scene(2, 1);
        Assert.Throws<OperationCanceledException>(() =>
            ThawSceneRenderer.Render(graphs, new ThawGraphNodeBinding(0, 0), token: new CancellationToken(true)));
    }

    [Theory]
    [InlineData(5, 1, 1, 1)]
    [InlineData(-2, 2, 0, 0)]
    public void SpriteWidget_UsesExternalBankImageNativeFrameRemainderAndOffsets(int authoredFrame, int x, int y,
        int sourceX)
    {
        var view = Render(SpriteWidget(authoredFrame));
        var draw = Assert.Single(view.Draws);
        Assert.Equal(new ThawGraphNodeBinding(0, 1), draw.Placement);
        Assert.Equal(new ThawGraphNodeBinding(1, 0), draw.Source);
        Assert.Equal(new ThawSceneRectangle(x, y, 1, 1), draw.Destination);
        Assert.Equal(new ThawSceneRectangle(sourceX, 0, 1, 1), draw.SourceRectangle);
        Assert.Equal(sourceX == 0 ? [255, 0, 0, 255] : [0, 255, 0, 255], Pixel(view, x, y));
        Assert.Equal(new ThawSceneRectangle(2, 0, 100, 100), view.Placements[1].Rectangle);
    }

    [Fact]
    public void SpriteWidget_NegativeNativeFrameRemainderIsRejected()
    {
        Assert.Throws<InvalidDataException>(() => Render(SpriteWidget(-1)));
    }

    private static ThawGraphFile[] SpriteWidget(int authoredFrame)
    {
        return Pair(ThawGraphFixture.Graph(1, 4, stream =>
        {
            Container(stream, 0, 0, 3, 3, 1);
            ThawGraphFixture.Node(stream, 14);
            Base(stream, 2, 0, 100, 100);
            Compact(stream, 1);
            stream.Write([1, 1, 0, 0]);
            Compact(stream, 0);
            ThawGraphFixture.Node(stream, 10);
            Compact(stream, 0);
            Compact(stream, 2);
            foreach (var value in new short[] { 0, 0, 1, 1, 0, 0, 5, 6, 1, 0, 1, 1, -1, 1, 8, 9 })
            {
                Compact(stream, value);
            }

            Compact(stream, 2);
            ThawGraphFixture.I32(stream, authoredFrame);
        }, [0]));
    }

    internal static ThawGraphFile[] Scene(short width, short height, params Action<MemoryStream>[] children)
    {
        return Pair(ThawGraphFixture.Graph(1, children.Length + 1, stream =>
        {
            Container(stream, 0, 0, width, height, (short)children.Length);
            foreach (var child in children)
            {
                child(stream);
            }
        }, [0]));
    }

    internal static ThawGraphFile[] Pair(byte[] raw)
    {
        var images = ThawGraphFile.ParseResolved(ThawGraphFixture.Images(), 1, [], 1000, 10000, 1000);
        images.Nodes[0].Pixels![7] = 255;
        var scene = ThawGraphFile.ParseResolved(raw, 0, [new ThawGraphExternalTable(1, images.RootObjects)], 1000,
            10000, 1000);
        return [scene, images];
    }

    internal static void Container(MemoryStream stream, short x, short y, short width, short height, short children,
        bool clip = false, short originX = 0, short originY = 0)
    {
        ThawGraphFixture.Node(stream, 4);
        Base(stream, x, y, width, height);
        Compact(stream, originX);
        Compact(stream, originY);
        stream.Write([clip ? (byte)1 : (byte)0, 0]);
        Compact(stream, children);
    }

    internal static void Fill(MemoryStream stream, short x, short y, short width, short height, short r, short g,
        short b, bool visible = true)
    {
        ThawGraphFixture.Node(stream, 5);
        Base(stream, x, y, width, height, visible);
        stream.WriteByte(1);
        Compact(stream, r);
        Compact(stream, g);
        Compact(stream, b);
    }

    internal static void Image(MemoryStream stream, short x, short y, short width, short height, bool repeatX = false,
        bool repeatY = false)
    {
        ThawGraphFixture.Node(stream, 1);
        Base(stream, x, y, width, height);
        Compact(stream, 2);
        stream.Write([repeatX ? (byte)1 : (byte)0, repeatY ? (byte)1 : (byte)0, 0, 0]);
        Compact(stream, 0);
    }

    internal static void Base(MemoryStream stream, short x, short y, short width, short height, bool visible = true)
    {
        Compact(stream, x);
        Compact(stream, y);
        Compact(stream, width);
        Compact(stream, height);
        stream.WriteByte(visible ? (byte)1 : (byte)0);
    }

    internal static void Compact(Stream stream, short value)
    {
        ThawGraphFixture.Compact(stream, value);
    }

    internal static void Replace(ThawGraphNode node, string name, int value)
    {
        node.NativeFields = node.NativeFields.Select(field => field.Name == name ? field with { Value = value } : field)
            .ToArray();
    }

    private static ThawSceneView Render(ThawGraphFile[] graphs)
    {
        return ThawSceneRenderer.Render(graphs, new ThawGraphNodeBinding(0, 0));
    }

    private static byte[] Pixel(ThawSceneView view, int x, int y)
    {
        return view.Pixels.AsSpan((y * view.Viewport.Width + x) * 4, 4).ToArray();
    }
}