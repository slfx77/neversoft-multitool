using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class P8PoseAssemblyRendererTests
{
    [Theory]
    [InlineData(0, 10, 2, 3, "RGGBBR")]
    [InlineData(10, 0, 3, 2, "BGRRBG")]
    [InlineData(0, -10, 2, 3, "RBBGGR")]
    [InlineData(-10, 0, 3, 2, "GBRRGB")]
    public void NativeQuarterTurnsUseSourceCellOrderAndContentBounds(int x, int y, int width, int height, string colors)
    {
        var (body, pose, profile) = Fixture(x, y);
        var plan = P8PoseAssemblyRenderer.Plan(body, pose, profile, new P8PoseRenderRequest(3), TestContext.Current.CancellationToken);
        Assert.Equal((width, height), (plan.View.Width, plan.View.Height));
        Assert.Equal(plan.Bounds, plan.View);
        Assert.Single(plan.Components, component => component.Orientation != null);
        Assert.Equal(Pixels(colors), P8PoseAssemblyRenderer.Render(plan, token: TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(250, -100, -125, 200, 52, 28)]
    [InlineData(-250, 100, 125, -200, 45, 34)]
    public void NonzeroNegativePlayerAndCameraStatePreservesSignedProjectionBias(
        int playerX, int playerY, int cameraX, int cameraY, int x, int y)
    {
        var (body, pose, profile) = Fixture(0, 10);
        var plan = P8PoseAssemblyRenderer.Plan(body, pose, profile, new P8PoseRenderRequest(3, PlayerX: playerX, PlayerY: playerY, CameraX: cameraX, CameraY: cameraY), TestContext.Current.CancellationToken);
        Assert.Equal([x, y], plan.Components[0].Center);
        Assert.Equal(Pixels("RGGBBR"), P8PoseAssemblyRenderer.Render(plan, token: TestContext.Current.CancellationToken));
    }

    [Fact]
    public void CachedSheetIncludesOpaquePaletteZeroPaddingAndNativeLogicalClip()
    {
        var (body, pose, profile) = Fixture(10, 10);
        body = body with { Atlases = [body.Atlases[0] with { PaletteZeroColor = 0, PaletteZeroTransparent = false }] };
        var plan = P8PoseAssemblyRenderer.Plan(body, pose, profile with { CacheMode = "cached-sheet" }, new P8PoseRenderRequest(3), TestContext.Current.CancellationToken);
        Assert.Equal(1, plan.Components[0].Cell);
        Assert.Equal((1, 3), (plan.View.Width, plan.View.Height));
        Assert.Equal(Pixels("GBK"), P8PoseAssemblyRenderer.Render(plan, token: TestContext.Current.CancellationToken));
        var uncached = P8PoseAssemblyRenderer.Plan(body, pose, profile, new P8PoseRenderRequest(3), TestContext.Current.CancellationToken);
        Assert.Equal((1, 2), (uncached.View.Width, uncached.View.Height));
        Assert.Equal(Pixels("GB"), P8PoseAssemblyRenderer.Render(uncached, token: TestContext.Current.CancellationToken));
    }

    [Fact]
    public void VariantTiesKeepFirstAndSourceComponentOrderDeterminesVisiblePixels()
    {
        var (body, pose, profile) = Fixture(0, 10);
        var first = body.Atlases[0];
        var second = first with
        {
            Variant = 1,
            Cells = first.Cells.Select(cell => cell with
            {
                Pixels = Pixels(new string('K', cell.Width * cell.Height))
            }).ToArray()
        };
        body = body with
        {
            Atlases = [second, first],
            Groups = body.Groups.Select(group => group is { Plane: 0, Part: 0 }
                ? group with { VariantCount = 2 }
                : group).ToArray()
        };
        var plan = P8PoseAssemblyRenderer.Plan(body, pose, profile, new P8PoseRenderRequest(3), TestContext.Current.CancellationToken);
        Assert.Equal(0, plan.Components[0].Variant);
        Assert.Equal(Pixels("RGGBBR"), P8PoseAssemblyRenderer.Render(plan, token: TestContext.Current.CancellationToken));
        var later = second with { Part = 1, Variant = 0 };
        body = body with
        {
            Atlases = [first, later],
            Groups = body.Groups.Select(group => group is { Plane: 0, Part: 0 or 1 }
                ? group with { VariantCount = 1 }
                : group).ToArray()
        };
        plan = P8PoseAssemblyRenderer.Plan(body, pose, profile, new P8PoseRenderRequest(3), TestContext.Current.CancellationToken);
        Assert.Equal(26, plan.Components.Count(component => component.Orientation != null));
        Assert.Equal(Pixels("KKKKKK"), P8PoseAssemblyRenderer.Render(plan, token: TestContext.Current.CancellationToken));
    }

    [Fact]
    public void ViewportClipsAndBoundsMissingPixelsAndCancellationRejectBeforeRendering()
    {
        var (body, pose, profile) = Fixture(0, 10);
        var plan = P8PoseAssemblyRenderer.Plan(body, pose, profile, new P8PoseRenderRequest(3, Viewport: true, PlayerX: 100000), TestContext.Current.CancellationToken);
        Assert.Equal(new P8PoseRenderView(0, 0, 96, 65), plan.View);
        Assert.All(P8PoseAssemblyRenderer.Render(plan, token: TestContext.Current.CancellationToken), value => Assert.Equal(0, value));
        Assert.Throws<InvalidDataException>(() =>
            P8PoseAssemblyRenderer.Plan(body, pose, profile, new P8PoseRenderRequest(3, CameraY: 1000001), TestContext.Current.CancellationToken));
        var atlas = body.Atlases[0];
        Assert.Throws<InvalidDataException>(() =>
            P8PoseAssemblyRenderer.Plan(body with { Atlases = [atlas with { EncodedLength = 0 }] }, pose, profile, new P8PoseRenderRequest(3), TestContext.Current.CancellationToken));
        Assert.Throws<InvalidDataException>(() => P8PoseAssemblyRenderer.Plan(body with
        {
            Atlases = [atlas with { Cells = [atlas.Cells[0] with { Pixels = [] }, atlas.Cells[1]] }]
        }, pose, profile, new P8PoseRenderRequest(3), TestContext.Current.CancellationToken));
        Assert.Throws<OperationCanceledException>(() =>
            P8PoseAssemblyRenderer.Plan(body, pose, profile, new P8PoseRenderRequest(3), new CancellationToken(true)));
        Assert.Throws<OperationCanceledException>(() =>
            P8PoseAssemblyRenderer.Render(plan, new CancellationToken(true)));
    }

    internal static (P8BodyData Body, P8EvaluatedPose Pose, P8PoseAssemblyProfile Profile) Fixture(int dx, int dy)
    {
        var (lookup, metrics, encoded) = P8BodyFileTests.Fixture();
        var body = P8BodyFile.Parse(lookup, metrics, encoded, 57).Data;
        body = body with
        {
            Components = body.Components.Select((component, index) => component with
            {
                Part = index == 0 ? 0 : 1,
                Flags = 0,
                Bend = null,
                Extent = null
            }).ToArray()
        };
        var positions = Enumerable.Range(0, 25)
            .Select(index => new P8JointPosition(index, index == 1 ? dx * 256 : 0, index == 1 ? dy * 256 : 0))
            .ToArray();
        return (body, new P8EvaluatedPose(3, 0, 0, 0, 0, 1, 0, false, positions),
            new P8PoseAssemblyProfile("synthetic", 57, 96, 65, 64, "literal", "runtime-rotations", "component", "front",
                "cache", "draw", "sin", "cos"));
    }

    private static byte[] Pixels(string colors)
    {
        return colors.SelectMany(color => color switch
        {
            'R' => new byte[] { 255, 0, 0, 255 },
            'G' => [0, 255, 0, 255],
            'B' => [0, 0, 255, 255],
            _ => [0, 0, 0, 255]
        }).ToArray();
    }
}