using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class ThawSkaterRendererTests
{
    [Fact]
    public void CanvasBudget_AccumulatesAcrossPosesBeforeAllocation()
    {
        var budget = new ThawSkaterRenderBudget(maximumPixels: 1);
        budget.AllocateCanvas(1, 1);
        Assert.Throws<InvalidDataException>(() => budget.AllocateCanvas(1, 1));
    }

    [Fact]
    public void InvisibleDraws_StillConsumeOperationsAcrossPoses()
    {
        var budget = new ThawSkaterRenderBudget(maximumOperations: 1);
        budget.Draw(0, 0);
        Assert.Throws<InvalidDataException>(() => budget.Draw(0, 0));
    }

    [Fact]
    public void RasterBudget_AccumulatesAcrossLayersAndPoses()
    {
        var budget = new ThawSkaterRenderBudget(maximumRasterPixels: 1);
        budget.Draw(1, 1);
        Assert.Throws<InvalidDataException>(() => budget.Draw(1, 1));
    }

    [Fact]
    public void RenderBudgets_CannotBeRaisedOrDisabled()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ThawSkaterRenderBudget(maximumPixels: 16 * 1024 * 1024 + 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ThawSkaterRenderBudget(maximumOperations: 100_001));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ThawSkaterRenderBudget(maximumRasterPixels: 64 * 1024 * 1024 + 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ThawSkaterRenderBudget(maximumPixels: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ThawSkaterRenderBudget(maximumOperations: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ThawSkaterRenderBudget(maximumRasterPixels: 0));
    }
}
