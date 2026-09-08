using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class ThawArtCorpusTests(TestPaths paths)
{
    [CorpusTheory]
    [InlineData("1.2.67", 19, 2095)]
    [InlineData("1.0.83", 16, 2078)]
    public void EveryFrameAndLevel_MatchesIndependentPixelsAndOrderedPlacementDrawMetadata(string profile,
        int bankCount, int frameCount)
    {
        var root = paths.SampleBuildsDir;
        Assert.SkipWhen(root == null || !File.Exists(Path.Combine(root, "mobile-catalog.json")),
            "Imported mobile corpus unavailable.");
        using var catalog = JsonDocument.Parse(File.ReadAllText(Path.Combine(root!, "mobile-catalog.json")));
        using var goldens = JsonDocument.Parse(File.ReadAllText(Path.Combine(paths.GoldenFilesDir!, "ThawArt.json")));
        var golden = Assert.Single(goldens.RootElement.EnumerateArray()
            .Where(item => item.GetProperty("profile").GetString() == profile));
        var expectedLoader = golden.GetProperty("loaderSha256").GetString();
        var directory = catalog.RootElement.GetProperty("variants").EnumerateArray()
            .Where(item => item.GetProperty("status").GetString() == "imported" &&
                           item.GetProperty("title").GetProperty("id").GetString() == "thaw-j2me")
            .Select(item => Path.Combine(root!, item.GetProperty("outputPath").GetString()!, "Contents"))
            .First(item => Hash(File.ReadAllBytes(Path.Combine(item, "i.class"))) == expectedLoader);
        var joined = JamdatArchive.ReadData(Path.Combine(directory, "game.0"));
        Assert.Equal(golden.GetProperty("joinedSha256").GetString(), Hash(joined));
        var loader = File.ReadAllBytes(Path.Combine(directory, "i.class"));
        var bundle = ThawGraphBundleFile.Parse(joined, loader);
        var sprites = ThawSpriteFile.Parse(bundle);
        Assert.Equal(bankCount, sprites.Banks.Count);
        Assert.Equal(frameCount, sprites.Banks.Sum(bank => bank.Frames.Count));
        Assert.Equal(4, sprites.Banks.Sum(bank => bank.Frames.Count(frame => frame.Empty)));
        var expectedBanks = golden.GetProperty("banks").EnumerateArray().ToArray();
        for (var index = 0; index < sprites.Banks.Count; index++)
        {
            var bank = sprites.Banks[index];
            var expected = expectedBanks[index];
            Assert.Equal(Binding(expected.GetProperty("binding")), bank.Binding);
            Assert.Equal(Binding(expected.GetProperty("table")), bank.Table);
            Assert.Equal(Binding(expected.GetProperty("image")), bank.Image);
            var expectedFrames = expected.GetProperty("frames").EnumerateArray().ToArray();
            Assert.Equal(expectedFrames.Length, bank.Frames.Count);
            for (var frameIndex = 0; frameIndex < bank.Frames.Count; frameIndex++)
            {
                var frame = bank.Frames[frameIndex];
                var expectedFrame = expectedFrames[frameIndex];
                Assert.Equal(expectedFrame.GetProperty("index").GetInt32(), frame.Index);
                Assert.Equal(expectedFrame.GetProperty("values").EnumerateArray().Select(item => item.GetInt32()),
                    new[]
                    {
                        frame.SourceX, frame.SourceY, frame.Width, frame.Height, frame.OffsetX, frame.OffsetY,
                        frame.LogicalWidth, frame.LogicalHeight
                    });
                Assert.Equal(expectedFrame.GetProperty("rgbaSha256").GetString(),
                    Hash(sprites.RenderFrame(bank.Binding, frameIndex)));
            }
        }

        foreach (var expected in golden.GetProperty("scenes").EnumerateArray())
        {
            var view = ThawSceneRenderer.Render(bundle, expected.GetProperty("memberIndex").GetInt32());
            Assert.Equal(expected.GetProperty("viewport").EnumerateArray().Select(item => item.GetInt32()),
                new[] { view.Viewport.X, view.Viewport.Y, view.Viewport.Width, view.Viewport.Height });
            Assert.Equal(expected.GetProperty("placements").GetInt32(), view.Placements.Count);
            Assert.Equal(expected.GetProperty("draws").GetInt32(), view.Draws.Count);
            Assert.Equal(expected.GetProperty("metadataSha256").GetString(), MetadataDigest(view));
            Assert.Equal(expected.GetProperty("rgbaSha256").GetString(), Hash(view.Pixels));
        }

        Assert.Equal(expectedLoader, Hash(loader));
        Assert.Equal(golden.GetProperty("joinedSha256").GetString(), Hash(joined));
    }

    internal static string MetadataDigest(ThawSceneView view)
    {
        using var stream = new MemoryStream();
        Rectangle(view.Viewport);
        Reference(view.Root);
        Integer(view.Placements.Count);
        foreach (var placement in view.Placements)
        {
            Reference(placement.Binding);
            Reference(placement.Parent);
            Integer(placement.ChildIndex ?? -1);
            Integer(placement.Type);
            Integer(placement.Visible ? 1 : 0);
            Rectangle(placement.Rectangle);
            Integer(placement.TranslationX);
            Integer(placement.TranslationY);
            Rectangle(placement.Clip);
        }

        Integer(view.Draws.Count);
        foreach (var draw in view.Draws)
        {
            Reference(draw.Placement);
            Integer(draw.Kind == "image" ? 0 : 1);
            Rectangle(draw.Destination);
            Reference(draw.Source);
            Rectangle(draw.SourceRectangle);
            for (var index = 0; index < 3; index++) Integer(draw.Color?[index] ?? -1);
        }

        return Hash(stream.ToArray());

        void Integer(int value)
        {
            Span<byte> bytes = stackalloc byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(bytes, value);
            stream.Write(bytes);
        }

        void Reference(ThawGraphNodeBinding? reference)
        {
            Integer(reference?.MemberIndex ?? -1);
            Integer(reference?.NodeIndex ?? -1);
        }

        void Rectangle(ThawSceneRectangle? rectangle)
        {
            Integer(rectangle?.X ?? -1);
            Integer(rectangle?.Y ?? -1);
            Integer(rectangle?.Width ?? -1);
            Integer(rectangle?.Height ?? -1);
        }
    }

    private static ThawGraphNodeBinding Binding(JsonElement value)
    {
        return new ThawGraphNodeBinding(value.GetProperty("memberIndex").GetInt32(),
            value.GetProperty("nodeIndex").GetInt32());
    }

    private static string Hash(byte[] data)
    {
        return Convert.ToHexStringLower(SHA256.HashData(data));
    }
}