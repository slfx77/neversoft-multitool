using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class PgPoseRendererTests
{
    [Theory]
    [InlineData(0, false, "abcdef")]
    [InlineData(0, true, "badcfe")]
    [InlineData(1, false, "ecafdb")]
    [InlineData(1, true, "acebdf")]
    [InlineData(2, false, "fedcba")]
    [InlineData(2, true, "efcdab")]
    [InlineData(3, false, "bdface")]
    [InlineData(3, true, "fdbeca")]
    public void NonSquareCellRotationsApplyFinalHorizontalMirror(int turn, bool mirror, string expected)
    {
        var bytes = "abcdef".SelectMany(value => new byte[] { (byte)value, 0, 0, 255 }).ToArray();
        var cell = new PgBodyCell(0, 2, 3, "", bytes);
        var width = turn % 2 == 0 ? 2 : 3;
        var height = turn % 2 == 0 ? 3 : 2;
        var view = new PgPoseView(0, 0, width, height);
        var template = Template();
        var plan = new PgPoseRenderPlan(template.Profile, template.Pose, template.State, view, view,
            template.WorldBounds,
            [], [new PgPoseDraw(0, 0, width, height, cell, turn, mirror, 0, true)]);
        var pixels = PgPoseRenderer.Render(plan, TestContext.Current.CancellationToken);
        Assert.Equal(expected,
            new string(Enumerable.Range(0, width * height).Select(i => (char)pixels[i * 4]).ToArray()));
    }

    [Fact]
    public void SheetPaddingUsesOriginalPaletteZeroAndDrawOrderRespectsTransparency()
    {
        byte[] bytes = [1, 2, 3, 255, 255, 0, 255, 0];
        var cell = new PgBodyCell(0, 2, 1, "", bytes);
        var view = new PgPoseView(0, 0, 2, 2);
        var template = Template();
        var under = new PgBodyCell(0, 2, 2, "",
            Enumerable.Repeat(new byte[] { 9, 8, 7, 255 }, 4).SelectMany(row => row).ToArray());

        PgPoseRenderPlan Plan(bool transparent)
        {
            return new PgPoseRenderPlan(template.Profile, template.Pose, template.State, view, view,
                template.WorldBounds, [],
                [
                    new PgPoseDraw(0, 0, 2, 2, under, 0, false, 0, true),
                    new PgPoseDraw(0, 0, 2, 2, cell, 0, false, 0x445566, transparent)
                ]);
        }

        Assert.Equal(new byte[] { 1, 2, 3, 255, 9, 8, 7, 255, 0x44, 0x55, 0x66, 255, 0x44, 0x55, 0x66, 255 },
            PgPoseRenderer.Render(Plan(false), token: TestContext.Current.CancellationToken));
        Assert.Equal(new byte[] { 1, 2, 3, 255, 9, 8, 7, 255, 9, 8, 7, 255, 9, 8, 7, 255 },
            PgPoseRenderer.Render(Plan(true), token: TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(300, -400, -50, 100, 134, -20, 141, 140)]
    [InlineData(-300, 400, 50, -100, 107, 20, 180, 179)]
    public void SourceWorldCameraFeetAndSpecialJointAnchorPreserveSignedProjection(int x, int y, int cx, int cy,
        int centerX, int centerY, int footY, int boardY)
    {
        var data = PgPoseEvaluatorTests.Fixture(0);
        var profile = Profile();
        var plan = PgPoseRenderer.Plan(data, profile, new PgPoseState(0, 0, false, x, y, cx, cy), true, TestContext.Current.CancellationToken);
        var ordinary = plan.Components.Single(c => c.Component == 0);
        Assert.Equal([x, 3990 - y], ordinary.World);
        Assert.Equal([centerX, centerY], ordinary.Center);
        Assert.Equal(footY, plan.Components.Single(c => c.Component == 8).Center[1]);
        Assert.Equal(boardY, plan.Components.Single(c => c.Component == 14).Center[1]);
        var reduced = PgPoseRenderer.Plan(data, profile with { FootCenterOffset = 0, Component10Y = 2, OtherY = 1 }, new PgPoseState(0, 0, false, x, y, cx, cy), true, TestContext.Current.CancellationToken);
        Assert.Equal(centerY + 2, reduced.Components.Single(c => c.Component == 10).Center[1]);
        Assert.Equal(centerY + 1, reduced.Components.Single(c => c.Component == 0).Center[1]);
        Assert.Equal(boardY + 1, reduced.Components.Single(c => c.Component == 8).Center[1]);
    }

    [Fact]
    public void PlansRetainValidatedCellSnapshotsAndExposeCompleteBounds()
    {
        var data = PgPoseEvaluatorTests.Fixture(0);
        var plan = PgPoseRenderer.Plan(data, Profile(), new PgPoseState(0), token: TestContext.Current.CancellationToken);
        Assert.Equal(plan.Bounds, plan.View);
        Assert.Equal(18, plan.Components.Count);
        var cells = plan.Draws.Select(draw => draw.Cell).Distinct(ReferenceEqualityComparer.Instance).Cast<PgBodyCell>()
            .ToArray();
        Assert.Equal(cells.Sum(cell => (long)cell.Width * cell.Height), plan.RetainedCellPixels);
        Assert.Equal(plan.RetainedCellPixels * 4, plan.RetainedCellBytes);
        Assert.True(plan.Draws.Count > cells.Length); // Repeated components share one owned cell snapshot.
        var before = PgPoseRenderer.Render(plan, TestContext.Current.CancellationToken);
        foreach (var atlas in data.Atlases)
        {
            foreach (var cell in atlas.Cells)
            {
                Array.Clear(cell.Pixels);
            }

            foreach (var rectangle in atlas.Rectangles)
            {
                Array.Clear(rectangle);
            }
        }

        foreach (var resource in data.Resources)
        {
            Array.Clear(resource.Bytes);
        }

        Assert.Equal(before, PgPoseRenderer.Render(plan, token: TestContext.Current.CancellationToken));
        Assert.Throws<OperationCanceledException>(() => PgPoseRenderer.Render(plan, new CancellationToken(true)));
    }

    [Fact]
    public void RetainedCellsStayCountedOutsideTinyViewportAndUnselectedCellsAreNotCopied()
    {
        var data = PgPoseEvaluatorTests.Fixture(0);
        var plan = PgPoseRenderer.Plan(data, Profile() with { NativeWidth = 1, NativeHeight = 1, CenterX = 0, CenterY = 0 }, new PgPoseState(0, X: 1000, Y: 1000), true, TestContext.Current.CancellationToken);
        Assert.Equal(4, PgPoseRenderer.Render(plan, TestContext.Current.CancellationToken).Length);
        Assert.True(plan.RetainedCellPixels > 1);
        Assert.All(plan.Draws, draw => Assert.DoesNotContain(data.Atlases.SelectMany(atlas => atlas.Cells),
            cell => ReferenceEquals(cell.Pixels, draw.Cell.Pixels)));
        Assert.Equal(plan.Draws.Select(draw => draw.Cell).Distinct(ReferenceEqualityComparer.Instance)
            .Cast<PgBodyCell>()
            .Sum(cell => (long)cell.Width * cell.Height), plan.RetainedCellPixels);
        Assert.True(plan.RetainedCellPixels <
                    data.Atlases.Sum(atlas => atlas.Cells.Sum(cell => (long)cell.Width * cell.Height)));
    }

    [Fact]
    public void StateAtlasAlphaReferenceAndViewportGuardsRejectBeforeRendering()
    {
        var data = PgPoseEvaluatorTests.Fixture(0);
        Assert.Throws<InvalidDataException>(() =>
            PgPoseRenderer.Plan(data, Profile(), new PgPoseState(0, X: 1_000_001), token: TestContext.Current.CancellationToken));
        Assert.Throws<InvalidDataException>(() =>
            PgPoseRenderer.Plan(data, Profile() with { Scale = 207 }, new PgPoseState(0), token: TestContext.Current.CancellationToken));
        Assert.Throws<InvalidDataException>(() =>
            PgPoseRenderer.Plan(data, Profile() with { Mode = (PgBodyDrawMode)100 }, new PgPoseState(0), token: TestContext.Current.CancellationToken));
        Assert.Throws<InvalidDataException>(() =>
            PgPoseRenderer.Plan(data with { Atlases = [] }, Profile(), new PgPoseState(0), token: TestContext.Current.CancellationToken));
        var duplicate = data.Atlases.Concat(data.Atlases).ToArray();
        Assert.Throws<InvalidDataException>(() =>
            PgPoseRenderer.Plan(data with { Atlases = duplicate }, Profile(), new PgPoseState(0), token: TestContext.Current.CancellationToken));
        var atlas = data.Atlases[0];
        atlas.Cells[0].Pixels[3] = 127;
        var alpha = Assert.Throws<InvalidDataException>(() => PgPoseRenderer.Plan(data, Profile(), new PgPoseState(0), token: TestContext.Current.CancellationToken));
        Assert.Contains("transparency", alpha.Message);
        data = PgPoseEvaluatorTests.Fixture(0);
        var joints = data.Joints.ToArray();
        joints[0] = joints[0] with { Maximum = 65535 };
        var bounds = Assert.Throws<InvalidDataException>(() =>
            PgPoseRenderer.Plan(data with { Joints = joints }, Profile(), new PgPoseState(0), token: TestContext.Current.CancellationToken));
        Assert.Contains("image exceeds", bounds.Message);
        Assert.Throws<OperationCanceledException>(() =>
            PgPoseRenderer.Plan(data, Profile(), new PgPoseState(0), token: new CancellationToken(true)));
        var standalone = PgBodyFile.Parse(PgBodyFileTests.Fixture(), 95, 8, 36, TestContext.Current.CancellationToken);
        Assert.Contains("audited",
            Assert.Throws<InvalidDataException>(() => PgPoseRenderer.Plan(standalone, new PgPoseState(0), token: TestContext.Current.CancellationToken)).Message);
    }

    internal static PgPoseRenderProfile Profile()
    {
        return new PgPoseRenderProfile("synthetic", 240, 320, 120, 160, 240, 3000, 6000, -25, 0, 0,
            PgBodyDrawMode.MidpRegions, []);
    }

    private static PgPoseRenderPlan Template()
    {
        return PgPoseRenderer.Plan(PgPoseEvaluatorTests.Fixture(0), Profile(), new PgPoseState(0));
    }
}