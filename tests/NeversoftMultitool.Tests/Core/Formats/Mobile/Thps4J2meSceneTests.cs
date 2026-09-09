using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class Thps4J2MeSceneTests(TestPaths paths)
{
    [Fact]
    public void SignedBoxOffsetsClipAtSceneEdgesWithoutMovingTheAuthoredAnchor()
    {
        var rgba = new byte[] { 10, 0, 0, 255, 20, 0, 0, 255, 30, 0, 0, 255, 40, 0, 0, 255 };
        var bank = SyntheticBank(-38, -85, 2, 2, rgba);
        var background = new byte[176 * 208 * 4];
        var preview = Thps4J2MeSceneFile.Compose(background, bank, 1, 0, TestContext.Current.CancellationToken);
        Assert.Equal((-1, -1), (preview.DrawX, preview.DrawY));
        Assert.Equal(new byte[] { 40, 0, 0, 255 }, preview.Rider[..4]);
        Assert.Equal(preview.Rider, preview.Composite);
        Assert.Equal(2, preview.Rider.Count(value => value != 0));
        Assert.All(background, value => Assert.Equal(0, value));
    }

    [Fact]
    public void CompositeUsesSourceAlphaWhileSeparateLayerPreservesTransparentSourceRgb()
    {
        var bank = SyntheticBank(0, 0, 2, 1, [200, 0, 0, 128, 17, 19, 23, 0]);
        var background = new byte[176 * 208 * 4];
        for (var at = 0; at < background.Length; at += 4)
        {
            background[at + 2] = 100;
            background[at + 3] = 255;
        }

        var preview = Thps4J2MeSceneFile.Compose(background, bank, 0, 0, TestContext.Current.CancellationToken);
        var atPixel = (84 * 176 + 37) * 4;
        Assert.Equal(new byte[] { 100, 0, 50, 255 }, preview.Composite[atPixel..(atPixel + 4)]);
        Assert.Equal(new byte[] { 17, 19, 23, 0 }, preview.Rider[(atPixel + 4)..(atPixel + 8)]);
        Assert.Equal(background[(atPixel + 4)..(atPixel + 8)], preview.Composite[(atPixel + 4)..(atPixel + 8)]);
        Assert.Equal(new byte[] { 0, 0, 100, 255 }, background[atPixel..(atPixel + 4)]);
    }

    [Fact]
    public void InvalidSelectionImageExtentAndCancellationDoNotProducePartialLayers()
    {
        var bank = SyntheticBank(0, 0, 1, 1, [1, 2, 3, 255]);
        var background = new byte[176 * 208 * 4];
        Assert.Throws<ArgumentOutOfRangeException>(() => Thps4J2MeSceneFile.Compose(background, bank, -1, 0, TestContext.Current.CancellationToken));
        Assert.Throws<ArgumentOutOfRangeException>(() => Thps4J2MeSceneFile.Compose(background, bank, 0, 1, TestContext.Current.CancellationToken));
        Assert.Throws<InvalidDataException>(() =>
            Thps4J2MeSceneFile.DecodeBackground(ImageWriter.WritePngToMemory(1, 1, [1, 2, 3, 255])));
        Assert.Throws<OperationCanceledException>(() =>
            Thps4J2MeSceneFile.Compose(background, bank, 0, 0, new CancellationToken(true)));
    }

    [Fact]
    public void ConstructorSlotsKeepHudExpressionsAndInvertedScVisibility()
    {
        var slots = Thps4J2MeSceneFile.DrawSlots;
        Assert.Equal(Enumerable.Range(0, 10), slots.Select(slot => slot.Index));
        Assert.Equal(["tl", "tr", "hl", "hr", "uib", "hb", "vb", "sc", "ss<selected+1>l", "ss<selected+1>r"],
            slots.Select(slot => slot.Asset));
        Assert.Equal(("W-88", "H-33", "true"),
            (slots[3].ConstructorX, slots[3].ConstructorY, slots[3].InitialVisibility));
        Assert.Equal("42+17*menuSelection", slots[4].ConstructorY);
        Assert.Equal(("!THPS4.B", "aY"), (slots[7].InitialVisibility, slots[7].ConstructorFrame));
    }

    [CorpusFact]
    public void BothBackgroundsDefaultAndAlternatePosesMatchIndependentPillowReferences()
    {
        var file = Thps4J2MeSceneFile.Read(CorpusDirectory(paths), TestContext.Current.CancellationToken);
        Assert.Equal(15, file.Sources.Count);
        Assert.Equal("c0acaceefa370e3d23801f03f77c3cf0602341f653e2b976d7944ffd14f4523e",
            Hash(file.Render(0).Composite));
        Assert.Equal("fc92ebfefc314ca6245a590ee14f113b5805bb6a3f1e308543d1f1a89ce3ee6d",
            Hash(file.Render(1).Composite));
        Assert.Equal("ef10fd1e722904f67bb5dfe3e0f3ba47f93b4ba0795cd233ba7aa9e1bc5cb545", Hash(file.Render(0).Rider));
        Assert.Equal((7, 47, 94), (file.Render(0).SpriteIndex, file.Render(0).DrawX, file.Render(0).DrawY));
        Assert.Equal("5aea1abac0d354fea5b9331d54dbcddebb015820b709c7876d23095f2c7f3434",
            Hash(file.Render(0, 0).Composite));
        Assert.Equal("60802430329cf57d7fb5d9e6161037721466109bfdf740a6fc60010652ee96a1",
            Hash(file.Render(1, 0).Composite));
        Assert.Equal("1e66a0e4a6c3a82140685905234b30e22fd33b6360c0296c77684179ab42b3ac",
            Hash(file.Render(0, 1, 0, 6).Composite));
        Assert.Equal("1600f2fe682e724eb08c4ce712de623c1229383d5dd7238f41ee0052cb56f28d",
            Hash(file.Render(1, 1, 0, 6).Composite));
        Assert.Throws<ArgumentOutOfRangeException>(() => file.Render(2));
        Assert.Throws<ArgumentOutOfRangeException>(() => file.Render(0, 2));
    }

    internal static string CorpusDirectory(TestPaths paths)
    {
        var root = paths.SampleBuildsDir;
        Assert.SkipWhen(root == null || !File.Exists(Path.Combine(root, "mobile-catalog.json")),
            "Imported THPS4 J2ME corpus unavailable.");
        using var catalog = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "mobile-catalog.json")));
        var variant = Assert.Single(catalog.RootElement.GetProperty("variants").EnumerateArray(), item =>
            item.GetProperty("status").GetString() == "imported" &&
            item.GetProperty("title").GetProperty("id").GetString() == "thps4-j2me");
        return Path.Combine(root, variant.GetProperty("outputPath").GetString()!, "Contents");
    }

    private static Thps4J2MeSpriteFile SyntheticBank(sbyte x, sbyte y, byte width, byte height, byte[] pixels)
    {
        return Thps4J2MeSpriteFile.Parse([1, unchecked((byte)x), unchecked((byte)y), width, height],
            [2, 3, 4, 0, 0], ImageWriter.WritePngToMemory(width, height, pixels), width, height);
    }

    private static string Hash(byte[] pixels)
    {
        return Convert.ToHexStringLower(SHA256.HashData(pixels));
    }
}