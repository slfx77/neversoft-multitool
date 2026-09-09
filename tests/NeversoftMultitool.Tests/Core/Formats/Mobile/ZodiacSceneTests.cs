using System.Buffers.Binary;
using System.Security.Cryptography;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class ZodiacSceneTests(TestPaths paths)
{
    [Fact]
    public void Render_DecodesMixedDepthTilesAndBothStoredFlipBits()
    {
        var scene = ZodiacScene.Parse(ZodiacCorpus.MinimalScene(), TestContext.Current.CancellationToken);
        Assert.Equal(8, scene.TileSize);
        Assert.Equal(3, scene.TileCount);
        Assert.Equal(2, scene.FourBppTileCount);
        var image = ZodiacScene.Render(scene, token: TestContext.Current.CancellationToken);
        Assert.Equal(16, image.Width);
        Assert.Equal(16, image.Height);
        Assert.Equal(new byte[] { 255, 0, 0, 255 }, Pixel(image, 0, 0));
        Assert.Equal(new byte[] { 0, 255, 0, 255 }, Pixel(image, 7, 0));
        Assert.Equal(new byte[] { 0, 255, 0, 255 }, Pixel(image, 8, 0));
        Assert.Equal(new byte[] { 255, 0, 0, 255 }, Pixel(image, 15, 0));
        Assert.Equal(new byte[] { 0, 0, 255, 255 }, Pixel(image, 0, 8));
        Assert.Equal(new byte[] { 255, 255, 0, 255 }, Pixel(image, 15, 15));
        Assert.Equal(new byte[] { 0, 0, 0, 0 }, Pixel(image, 3, 3));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(0x8001)]
    [InlineData(0xC001)]
    public void Parse_AllMapCommandKindsYieldTheSameCell(int opcode)
    {
        var scene = ZodiacScene.Parse(ZodiacCorpus.MinimalScene((ushort)opcode), TestContext.Current.CancellationToken);
        Assert.Equal(new ushort[] { 1 }, Assert.Single(scene.Planes).Metatiles);
    }

    [Fact]
    public void Parse_RejectsInvalidSectionAndMapBounds()
    {
        var source = ZodiacCorpus.MinimalScene();
        foreach (var offset in new[] { 0, 4, 8, 24, 28, 32, 36, 40, 208, 228 })
        {
            var malformed = source.ToArray();
            ZodiacCorpus.Word(malformed, offset, uint.MaxValue);
            Assert.Throws<InvalidDataException>(() => ZodiacScene.Parse(malformed, TestContext.Current.CancellationToken));
        }

        Assert.Throws<InvalidDataException>(() => ZodiacScene.Parse(source.AsSpan(..^4), TestContext.Current.CancellationToken));
        Assert.Throws<InvalidDataException>(() => ZodiacScene.Parse(ZodiacCorpus.MinimalScene(0x8000), TestContext.Current.CancellationToken));
        Assert.Throws<InvalidDataException>(() => ZodiacScene.Parse(ZodiacCorpus.MinimalScene(0x8002), TestContext.Current.CancellationToken));
        Assert.Throws<InvalidDataException>(() => ZodiacScene.Parse(ZodiacCorpus.MinimalScene(2), TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Render_BlankMetatileIsTransparentAndCancellationPropagates()
    {
        var source = ZodiacCorpus.MinimalScene(0);
        ZodiacCorpus.Word(source, 192, 2); // backing data for semantic blank need not be blank
        var scene = ZodiacScene.Parse(source, TestContext.Current.CancellationToken);
        Assert.All(ZodiacScene.Render(scene, token: TestContext.Current.CancellationToken).Rgba, value => Assert.Equal((byte)0, value));
        Assert.Throws<ArgumentOutOfRangeException>(() => ZodiacScene.Render(scene, 1, TestContext.Current.CancellationToken));
        Assert.Throws<OperationCanceledException>(() => ZodiacScene.Parse([], new CancellationToken(true)));
        Assert.Throws<OperationCanceledException>(() => ZodiacScene.Render(scene, token: new CancellationToken(true)));
    }

    [Fact]
    public void Corpus_AllTwelveScenesMatchIndependentMapAggregateAndTileFamilies()
    {
        string[] names =
        [
            "activio", "alcatraz", "cal_coll", "cellblock", "gregland", "kona", "london", "shipyard", "skatshop",
            "tnylogo", "zone", "zoo"
        ];
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var largeTiles = 0;
        var cells = 0;
        foreach (var name in names)
        {
            var scene = ZodiacScene.Parse(ZodiacCorpus.ReadMember(paths, name + ".lvc"),
                TestContext.Current.CancellationToken);
            if (scene.TileSize == 16)
            {
                largeTiles++;
            }

            foreach (var plane in scene.Planes)
            {
                var decoded = new byte[plane.Metatiles.Length * 2];
                for (var i = 0; i < plane.Metatiles.Length; i++)
                {
                    BinaryPrimitives.WriteUInt16LittleEndian(decoded.AsSpan(i * 2, 2), plane.Metatiles[i]);
                }

                digest.AppendData(decoded);
                cells += plane.Metatiles.Length;
            }
        }

        Assert.Equal(4, largeTiles);
        Assert.Equal(814070, cells);
        Assert.Equal("b2b92c9e51956f6d9092ee195669b642626a49e5bf3fbb3896f5185d6c6f638f",
            Convert.ToHexStringLower(digest.GetHashAndReset()));
    }

    [Theory]
    [InlineData("activio", 480, 320, "f39f1c1855f703035091f0a5fe4b358bc1a801a306fdd286368c818cb98e9b55")]
    [InlineData("cal_coll", 3840, 2960, "06c06e2a3b667c2fe3f4830c2b8aa32bcd6c5f682b215983a713fc80a29fe199")]
    public void Corpus_RenderMatchesIndependentPythonPixels(string name, int width, int height, string hash)
    {
        var scene = ZodiacScene.Parse(ZodiacCorpus.ReadMember(paths, name + ".lvc"), TestContext.Current.CancellationToken);
        var image = ZodiacScene.Render(scene, token: TestContext.Current.CancellationToken);
        Assert.Equal(width, image.Width);
        Assert.Equal(height, image.Height);
        Assert.Equal(hash, Convert.ToHexStringLower(SHA256.HashData(image.Rgba)));
    }

    private static byte[] Pixel(ZodiacScene.RenderedImage image, int x, int y)
    {
        return image.Rgba.AsSpan((y * image.Width + x) * 4, 4).ToArray();
    }
}