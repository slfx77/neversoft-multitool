using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mobile;
using NeversoftMultitool.Core.Rendering.Level2d;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Browsing;
using Slfx77.Multitool.Core.Maps;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class ZodiacLevel2DSourceTests(TestPaths paths)
{
    [Fact]
    public void RegionsAndOverviewFollowOriginalTileDepthFlipsAndTransparentPadding()
    {
        var token = TestContext.Current.CancellationToken;
        var data = ZodiacCorpus.MinimalScene();
        var source = LoadFixture(data);
        var expected = ZodiacScene.Render(ZodiacScene.Parse(data, token), token: token);
        Assert.Equal([Level2DLayer.Art], source.Layers);
        Assert.Null(source.RailLayer);
        Assert.True(source.TryGetLayerSize(Level2DLayer.Art, out var width, out var height));
        Assert.Equal((16, 16), (width, height));
        foreach (var (left, top) in new[] { (0, 0), (3, 5), (13, 14), (18, 21) })
            CheckRegion(source, expected, left, top, 11, 10, token);
        CheckOverview(source, expected, 7, 10, token);
        Assert.False(source.TryGetLayerSize(Level2DLayer.CollisionDiagnostic, out width, out height));
        Assert.Equal((0, 0), (width, height));
        Assert.Null(source.Render(Level2DLayer.CollisionDiagnostic));
    }

    [Fact]
    public void InvalidBoundsTruncatedBanksAndCancellationAreRejected()
    {
        var source = LoadFixture(ZodiacCorpus.MinimalScene());
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        var bytes = new byte[4];
        Assert.Throws<OperationCanceledException>(() => source.RenderRegion(Level2DLayer.Art, 0, 0, 1, 1, bytes, stop.Token));
        Assert.Throws<OperationCanceledException>(() => source.RenderOverview(2, 2, stop.Token));
        Assert.Throws<ArgumentOutOfRangeException>(() => source.RenderRegion(Level2DLayer.Art, int.MaxValue, 0, 1, 1, bytes));
        Assert.Throws<ArgumentOutOfRangeException>(() => source.RenderRegion(Level2DLayer.Art, -1, 0, 1, 1, bytes));
        Assert.Throws<ArgumentException>(() => source.RenderRegion(Level2DLayer.Art, 0, 0, 1, 2, bytes));
        Assert.Throws<ArgumentException>(() => source.RenderRegion(Level2DLayer.CollisionDiagnostic, 0, 0, 1, 1, bytes));
        Assert.Throws<ArgumentOutOfRangeException>(() => source.RenderOverview(0, 2));
        Assert.Throws<InvalidDataException>(() => LoadFixture([0x70, 0, 0, 0xfe]));
        Assert.Throws<InvalidDataException>(() => LoadFixture([0x2c, 0, 0, 0]));
        Assert.Throws<InvalidDataException>(() => ZodiacLevel2DSource.Load(
            new BufferedAssetSource("tnylogo.lvc", "tnylogo.lvc", ZodiacCorpus.MinimalScene())));
    }

    [CorpusFact]
    public async Task FolderAndArchiveExposeTheSameEightOriginalParksAndRetainedLayerPixels()
    {
        var dat = paths.FindSampleFile("Tony Hawk's Pro Skater 4 (2005-4-5, Zodiac - Final)", "THSL.dat");
        Assert.SkipWhen(dat == null, "Retail THPS4 Zodiac archive unavailable.");
        var token = TestContext.Current.CancellationToken;
        await using var session = new BrowserSession();
        await session.ReplaceAsync(new FolderAssetSource(Path.GetDirectoryName(dat)!), token);
        await using var folder = new ExploreSourceLifetime(session.Current!);
        var folderArchive = ZodiacLevelCatalog.OpenFolderArchive(dat, folder, token);
        Assert.NotNull(folderArchive);
        var rows = ZodiacLevelCatalog.ReadArchive(folderArchive, token).ToArray();
        string[] parks = ["alcatraz", "cal_coll", "cellblock", "kona", "london", "shipyard", "zone", "zoo"];
        Assert.Equal(parks.Select(p => p + ".lvc"), rows.Select(r => r.EntryName).Order(StringComparer.Ordinal));
        var references = rows.Select(folder.GetReference).ToArray();
        Assert.Equal(8, references.Distinct().Count());
        folder.CompleteScan();
        await using var retained = folder.AcquireLease();
        await session.ReplaceAsync(new ExploreArchiveSource(dat), token);
        await folder.DisposeAsync();
        await using var direct = new ExploreSourceLifetime(session.Current!);
        var archive = direct.BorrowArchive();
        Assert.NotNull(archive);
        Assert.Equal(references, ZodiacLevelCatalog.ReadArchive(archive, token).Select(direct.GetReference).ToArray());
        var original = Assert.Single(rows, r => r.EntryName == "cellblock.lvc");
        var source = ZodiacLevel2DSource.Load(original, token);
        var expected = ZodiacScene.Render(ZodiacScene.Parse(ZodiacLvc.Decompress(original.ReadBytes(), token), token),
            token: token);
        Assert.Equal((1664, 1760), (source.Width, source.Height));
        CheckRegion(source, expected, 733, 875, 143, 95, token);
        CheckOverview(source, expected, 96, 96, token);

        var withRails = ZodiacLevel2DSource.Load(original, token, includeRails: true);
        var layer = Assert.IsType<MapLayer>(withRails.RailLayer);
        Assert.False(layer.Visible);
        Assert.Null(layer.ExclusiveGroupId);
        Assert.Equal("Authored rails", layer.Label);
        Assert.Null(layer.LabelResourceKey);
        using var golden = ZodiacProjectionTests.ReadGolden(paths);
        var cellblock = golden.RootElement.GetProperty("levels")[8];
        var lines = cellblock.GetProperty("line_count").GetInt32();
        var endpointMarkers = (cellblock.GetProperty("rail_count").GetInt32() - lines) * 2;
        Assert.Equal(lines, layer.Shapes.Count(shape => shape.Kind == MapShapeKind.Polyline));
        Assert.Equal(endpointMarkers, layer.Shapes.Count(shape => shape.Kind == MapShapeKind.Ellipse));
        var native = ZodiacNativeData.Parse(ZodiacCorpus.ReadPrc(paths), token);
        var profile = ZodiacProjection.ReadProfiles(native.ArmImage, token)[8];
        var rail = native.Levels[8].Rails.First(value => value.Kind == "line");
        var left = profile.ProjectRaw(rail.P0);
        var right = profile.ProjectRaw(rail.P1);
        Assert.Equal([new MapPoint(left.ImageX, left.ImageY), new MapPoint(right.ImageX, right.ImageY)],
            layer.Shapes.First(shape => shape.Kind == MapShapeKind.Polyline).Points);
        CheckRegion(withRails, expected, 733, 875, 143, 95, token);
    }

    private static ZodiacLevel2DSource LoadFixture(byte[] bytes) =>
        ZodiacLevel2DSource.Load(new BufferedAssetSource("kona.lvc", "kona.lvc", bytes));

    private static void CheckRegion(ZodiacLevel2DSource source, ZodiacScene.RenderedImage expected, int left, int top,
        int width, int height, CancellationToken token)
    {
        var bytes = new byte[width * height * 4];
        Array.Fill(bytes, (byte)0xfe);
        source.RenderRegion(Level2DLayer.Art, left, top, width, height, bytes, token);
        var copy = new byte[bytes.Length];
        var count = Math.Min(width, expected.Width - left);
        for (var y = 0; count > 0 && y < height && top + y < expected.Height; y++)
            expected.Rgba.AsSpan(((top + y) * expected.Width + left) * 4, count * 4).CopyTo(copy.AsSpan(y * width * 4));
        Assert.Equal(copy, bytes);
    }

    private static void CheckOverview(ZodiacLevel2DSource source, ZodiacScene.RenderedImage expected,
        int maxWidth, int maxHeight, CancellationToken token)
    {
        var overview = source.RenderOverview(maxWidth, maxHeight, token);
        Assert.InRange(overview.Width, 1, maxWidth);
        Assert.InRange(overview.Height, 1, maxHeight);
        var copy = new byte[overview.Width * overview.Height * 4];
        for (var y = 0; y < overview.Height; y++)
        for (var x = 0; x < overview.Width; x++)
        {
            var sy = (int)((y + .5d) * expected.Height / overview.Height);
            var sx = (int)((x + .5d) * expected.Width / overview.Width);
            expected.Rgba.AsSpan((sy * expected.Width + sx) * 4, 4).CopyTo(copy.AsSpan((y * overview.Width + x) * 4));
        }
        Assert.Equal(copy, overview.Rgba);
    }
}
