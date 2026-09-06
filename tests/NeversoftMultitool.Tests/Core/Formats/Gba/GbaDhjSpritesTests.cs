using System.Security.Cryptography;
using NeversoftMultitool.Core.Formats.Texture.Gba;

namespace NeversoftMultitool.Tests.Core.Formats.Gba;

/// <summary>
///     Pins Downhill Jam's destructible street props: the binding read out of the
///     engine's own object dispatcher, and the frames it resolves to.
/// </summary>
public sealed class GbaDhjSpritesTests(TestPaths paths)
{
    private const string DhjBuild = "Tony Hawk's Downhill Jam (2006-11-7, GBA - Final)";

    private byte[]? Load(string build)
    {
        var path = paths.FindSampleFiles(build, "*.gba").FirstOrDefault();
        return path == null ? null : File.ReadAllBytes(path);
    }

    [Fact]
    public void TheDispatcherBindsFiveObjectTypesToFiveSpriteSheets()
    {
        var rom = Load(DhjBuild);
        Assert.SkipWhen(rom == null, "Downhill Jam GBA ROM sample not available");

        var sprites = GbaDhjSprites.Read(rom!);
        Assert.Equal(20, sprites.Count);
        Assert.Equal([50, 51, 52, 53, 54], sprites.Select(static s => s.ObjectType).Distinct());
        Assert.Equal([0x13, 0x14, 0x15, 0x16, 0x17], sprites.Select(static s => s.ResourceIndex).Distinct());
        Assert.All(sprites, sprite =>
        {
            // The handler states 32, and the frame stride states one byte per pixel.
            Assert.Equal(32, sprite.Size);
            Assert.Equal(32 * 32 * 4, sprite.Rgba.Length);
            Assert.InRange(sprite.Frame, 0, GbaDhjSprites.FrameCount - 1);
        });

        // Each sheet is one prop being destroyed, so its drawn area only ever
        // shrinks - a property no mis-framed or mis-strided reading would have.
        foreach (var sheet in sprites.GroupBy(static s => s.ObjectType))
        {
            var opaque = sheet.OrderBy(static s => s.Frame).Select(Opaque).ToList();
            Assert.Equal(GbaDhjSprites.FrameCount, opaque.Count);
            for (var i = 1; i < opaque.Count; i++)
                Assert.True(opaque[i] < opaque[i - 1], $"type {sheet.Key} frame {i} did not shrink");
            // ...and the last frame is debris, clearly less than the standing prop
            // (the trash can, the bulkiest, still keeps just over half its area).
            Assert.True(opaque[^1] * 4 < opaque[0] * 3, $"type {sheet.Key} barely changes");
        }

        var digest = SHA256.Create();
        foreach (var sprite in sprites)
            digest.TransformBlock(sprite.Rgba, 0, sprite.Rgba.Length, null, 0);
        digest.TransformFinalBlock([], 0, 0);
        Assert.Equal(
            "1a0f20ad6ff6b2ba5af00c53ec0fae0e35a7d89d30cec5b8bfdcaca5fb50b5e6",
            Convert.ToHexStringLower(digest.Hash!));
    }

    /// <summary>
    ///     Only this cartridge has this dispatcher, and the reader says so rather
    ///     than reading whatever lies at that address in another ROM.
    /// </summary>
    [CorpusTheory]
    [InlineData("Tony Hawk's Pro Skater 2 (2001-6-11, GBA - Final)")]
    [InlineData("Tony Hawk's Pro Skater 4 (2002-10-23, GBA - Final)")]
    [InlineData("Tony Hawk's American Sk8land (2005-10-18, GBA - Final)")]
    public void NoOtherCartOffersProps(string build)
    {
        var rom = Load(build);
        Assert.SkipWhen(rom == null, $"{build} ROM sample not available");
        Assert.Empty(GbaDhjSprites.Read(rom!));
    }

    private static int Opaque(GbaDhjSprites.Sprite sprite)
    {
        var count = 0;
        for (var i = 3; i < sprite.Rgba.Length; i += 4)
        {
            if (sprite.Rgba[i] != 0)
                count++;
        }

        return count;
    }
}
