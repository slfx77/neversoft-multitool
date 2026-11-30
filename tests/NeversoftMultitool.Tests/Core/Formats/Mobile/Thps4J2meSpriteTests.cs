using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class Thps4J2MeSpriteTests(TestPaths paths)
{
    [Fact]
    public void SignedStartArithmeticWrapsAndFrameDataIsReadSequentially()
    {
        var file = SmallFile([2, 127, 129, 0, 1, 1, 0]);
        Assert.Equal([127, 129], file.RawStarts);
        Assert.Equal([0, 1], file.Animations[0].Frames);
        Assert.Equal([1, 0], file.Animations[1].Frames);
        Assert.Equal((-2, 3, 1, 2, 0),
            (file.Sprites[0].X, file.Sprites[0].Y, file.Sprites[0].Width, file.Sprites[0].Height,
                file.Sprites[0].SourceX));
        Assert.Equal(new byte[] { 1, 0, 0, 255, 5, 0, 0, 255 }, file.Sprites[0].Pixels);
        Assert.Equal(new byte[] { 3, 0, 0, 255, 4, 0, 0, 255 }, file.Sprites[1].Pixels);
    }

    [Fact]
    public void CanvasUsesSignedDrawOffsetsWhileCropsUseFixedCellStride()
    {
        var file = SmallFile([2, 3, 5, 0, 1, 1, 0]);
        var canvas = file.GetCanvas(file.Animations[0]);
        Assert.Equal(new Thps4J2MeCanvas(-2, -1, 5, 6), canvas);
        var pixels = file.RenderFrame(1, canvas);
        Assert.Equal(3, pixels[12]);
        Assert.Equal(4, pixels[16]);
        Assert.Equal(255, pixels[15]);
        Assert.Equal(0, pixels[3]);
        Assert.Throws<ArgumentOutOfRangeException>(() => file.RenderFrame(2, canvas));
        Assert.Throws<ArgumentException>(() => file.RenderFrame(0, new Thps4J2MeCanvas(0, 0, 1, 1)));
    }

    [Theory]
    [InlineData(new byte[] { 1, 2, 0 })]
    [InlineData(new byte[] { 2, 3, 131, 0, 0 })]
    [InlineData(new byte[] { 2, 3, 5, 0 })]
    [InlineData(new byte[] { 2, 3, 5, 0, 1, 1, 0, 0 })]
    [InlineData(new byte[] { 2, 3, 5, 0, 128, 1, 0 })]
    public void RejectsInvalidSequenceLengthsAndReferences(byte[] seq)
    {
        Assert.Throws<InvalidDataException>(() => SmallFile(seq));
    }

    [Fact]
    public void RejectsDamagedBoxWithoutNewlineRepairAndOutOfSheetBounds()
    {
        var box = SmallBox();
        var seq = new byte[] { 2, 3, 5, 0, 1, 1, 0 };
        Assert.Throws<InvalidDataException>(() => Thps4J2MeSpriteFile.Parse(box[..^1], seq, SmallPng(), 2, 2));
        Assert.Throws<InvalidDataException>(() => Thps4J2MeSpriteFile.Parse([.. box, 13, 10], seq, SmallPng(), 2, 2));
        box[7] = 3; // Last frame now extends one pixel past the PNG.
        Assert.Throws<InvalidDataException>(() => Thps4J2MeSpriteFile.Parse(box, seq, SmallPng(), 2, 2));
        box[7] = 255;
        Assert.Throws<InvalidDataException>(() => Thps4J2MeSpriteFile.Parse(box, seq, SmallPng(), 2, 2));
        Assert.Throws<NotSupportedException>(() => Thps4J2MeSpriteFile.GetCellSize("unrelated"));
    }

    [Fact]
    public void CommandExportsValidSetAndReportsDamagedSetWithoutChangingSources()
    {
        var root = Path.Combine(Path.GetTempPath(), "NsMultitool_Thps4J2me_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var png = ImageWriter.WritePngToMemory(50, 29, new byte[50 * 29 * 4]);
            File.WriteAllBytes(Path.Combine(root, "tl.box"), SmallBox());
            File.WriteAllBytes(Path.Combine(root, "TL.SEQ"), [2, 3, 5, 0, 1, 1, 0]);
            File.WriteAllBytes(Path.Combine(root, "TL.PNG"), png);
            File.WriteAllBytes(Path.Combine(root, "tr.box"), [2, 0]);
            var output = Path.Combine(root, "export");
            Assert.Equal(1, Thps4J2MeSpriteCommand.Execute(root, output, TestContext.Current.CancellationToken));
            Assert.Equal(6, Directory.GetFiles(output, "*.png", SearchOption.AllDirectories).Length);
            using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "tl", "sprites.json")));
            Assert.Equal(25, manifest.RootElement.GetProperty("cellWidth").GetInt32());
            Assert.False(manifest.RootElement.GetProperty("sprites")[0].TryGetProperty("pixels", out _));
            using var report = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "export.json")));
            Assert.Equal("invalid", report.RootElement[1].GetProperty("status").GetString());
            Assert.Equal(SmallBox(), File.ReadAllBytes(Path.Combine(root, "tl.box")));
            Assert.Equal(png, File.ReadAllBytes(Path.Combine(root, "TL.PNG")));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [CorpusFact]
    public void AllFourteenRetailSetsFollowTheOriginalBoxReaderAndDrawBounds()
    {
        var root = paths.SampleBuildsDir;
        Assert.SkipWhen(root == null || !File.Exists(Path.Combine(root, "mobile-catalog.json")),
            "Imported THPS4 J2ME corpus unavailable.");
        using var catalog = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "mobile-catalog.json")));
        var variant = Assert.Single(catalog.RootElement.GetProperty("variants").EnumerateArray(), item =>
            item.GetProperty("status").GetString() == "imported" &&
            item.GetProperty("title").GetProperty("id").GetString() == "thps4-j2me");
        var directory = Path.Combine(root, variant.GetProperty("outputPath").GetString()!, "Contents");
        Assert.NotNull(paths.GoldenFilesDir);
        using var reference =
            JsonDocument.Parse(File.ReadAllText(Path.Combine(paths.GoldenFilesDir, "Thps4J2meSprites.json")));
        var good = 0;
        var irregular = 0;
        foreach (var set in reference.RootElement.EnumerateArray())
        {
            var stem = set.GetProperty("stem").GetString()!;
            var source = new FileSystemAssetSource(Path.Combine(directory, stem + ".box"));
            var file = Thps4J2MeSpriteFile.Read(source);
            using var spriteHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            foreach (var sprite in file.Sprites)
            {
                spriteHash.AppendData(sprite.Pixels);
            }
            Assert.Equal(set.GetProperty("spriteRgbaSha256").GetString(),
                Convert.ToHexStringLower(spriteHash.GetHashAndReset()));
            using var animationHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            foreach (var animation in file.Animations)
            {
                var canvas = file.GetCanvas(animation);
                foreach (var frame in animation.Frames)
                {
                    animationHash.AppendData(file.RenderFrame(frame, canvas));
                }
            }
            Assert.Equal(set.GetProperty("animationRgbaSha256").GetString(),
                Convert.ToHexStringLower(animationHash.GetHashAndReset()));
            if (set.GetProperty("status").GetString() != "valid")
            {
                Assert.Equal(set.GetProperty("actualBytes").GetInt32(), file.BoxBytes);
                Assert.Equal(set.GetProperty("expectedBytes").GetInt32(), 1 + 4 * file.Sprites.Count);
                if (stem is "ss5l" or "ss5r")
                {
                    var last = file.Sprites[^1];
                    Assert.Equal((-1, -1), (last.Width, last.Height));
                    Assert.Empty(last.Pixels);
                    var sequence = file.Animations[0];
                    Assert.Equal(last.Index, sequence.Frames[^1]);
                    Assert.All(file.RenderFrame(last.Index, file.GetCanvas(sequence)), value => Assert.Equal(0, value));
                }
                else
                {
                    Assert.All(file.Sprites, sprite => Assert.NotEmpty(sprite.Pixels));
                }
                irregular++;
                continue;
            }

            Assert.Equal(set.GetProperty("frames").GetArrayLength(), file.Sprites.Count);
            foreach (var animation in file.Animations)
            {
                var expected = set.GetProperty("animations")[animation.Index];
                Assert.Equal(expected.GetProperty("frames").EnumerateArray().Select(frame => frame.GetInt32()),
                    animation.Frames);
                var bounds = expected.GetProperty("bounds").EnumerateArray().Select(value => value.GetInt32())
                    .ToArray();
                var canvas = file.GetCanvas(animation);
                Assert.Equal(new Thps4J2MeCanvas(bounds[0], bounds[1], bounds[2] - bounds[0], bounds[3] - bounds[1]),
                    canvas);
            }
            good++;
        }

        Assert.Equal((7, 7), (good, irregular));
    }

    private static Thps4J2MeSpriteFile SmallFile(byte[] seq)
    {
        return Thps4J2MeSpriteFile.Parse(SmallBox(), seq, SmallPng(), 2, 2);
    }

    private static byte[] SmallBox()
    {
        return [2, 254, 3, 1, 2, 1, 255, 2, 1];
    }

    private static byte[] SmallPng()
    {
        var rgba = new byte[4 * 2 * 4];
        for (var index = 0; index < 8; index++)
        {
            rgba[index * 4] = (byte)(index + 1);
            rgba[index * 4 + 3] = 255;
        }

        return ImageWriter.WritePngToMemory(4, 2, rgba);
    }
}
