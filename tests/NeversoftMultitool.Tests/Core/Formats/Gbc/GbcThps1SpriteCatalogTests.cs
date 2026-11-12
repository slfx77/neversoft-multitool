using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Gbc;

namespace NeversoftMultitool.Tests.Core.Formats.Gbc;

public sealed class GbcThps1SpriteCatalogTests(TestPaths paths)
{
    [Fact]
    public void EveryBoundFrameAndAppearanceMatchesIndependentRastersWithNativeAnchors()
    {
        var catalog = GbcThps1SpriteCatalog.Load(Rom(), TestContext.Current.CancellationToken);
        using var golden = Golden();
        var rasters = 0;
        long pixels = 0;
        Assert.Equal(7, catalog.Contexts.Count);
        Assert.Equal(386, catalog.Contexts.Sum(context => context.FrameCount));
        foreach (var context in catalog.Contexts)
        {
            var expectedContext = golden.RootElement.GetProperty("contexts")[context.Index];
            Assert.Equal(S(expectedContext, "name"), context.Name);
            Assert.Null(context.CharacterIndex);
            Assert.Equal(context.Index < 4 ? context.Index : null, context.ArtMode);
            Assert.Equal(context.Index < 4 ? 10 : 1, context.ClothingCount);
            Assert.Equal(context.FrameCount, context.Frames.Select(frame => frame.Identifier).Distinct().Count());
            foreach (var frame in context.Frames)
            {
                var expected = expectedContext.GetProperty("frames")[frame.Index];
                Assert.Equal(I(expected, "group"), frame.Group);
                Assert.Equal(I(expected, "selector"), frame.SourceFrameIndex);
                Assert.Equal(I(expected, "paletteAdd"), frame.PaletteAdd);
                CheckLayout(expected.GetProperty("layout"), catalog.GetFrameLayout(context.Index, frame.Index));
                Assert.Equal(frame.MinimumOamOffsetX - 8, frame.PixelOriginOffsetX);
                Assert.Equal(frame.MinimumOamOffsetY - 16, frame.PixelOriginOffsetY);
                Assert.Equal(-frame.PixelOriginOffsetX, frame.ObjectAnchorX);
                Assert.Equal(-frame.PixelOriginOffsetY, frame.ObjectAnchorY);
                foreach (var variant in expected.GetProperty("rasters").EnumerateArray())
                {
                    using var image = GbcRasterOracle.Image(catalog.RenderFrame(context.Index, frame.Index, I(variant, "clothing"), TestContext.Current.CancellationToken));
                    Assert.Equal(frame.PixelWidth, image.Width);
                    Assert.Equal(frame.PixelHeight, image.Height);
                    var rgba = new byte[image.Width * image.Height * 4];
                    image.CopyPixelDataTo(rgba);
                    Assert.Equal(S(variant, "rgbaSha256"), Hash(rgba));
                    rasters++;
                    pixels += image.Width * image.Height;
                }

                foreach (var variant in expected.GetProperty("flips").EnumerateArray())
                {
                    var flipX = variant.GetProperty("flipX").GetBoolean();
                    var flipY = variant.GetProperty("flipY").GetBoolean();
                    var layout = catalog.GetFrameLayout(context.Index, frame.Index, flipX, flipY);
                    CheckLayout(variant.GetProperty("layout"), layout);
                    using var image = GbcRasterOracle.Image(catalog.RenderFrameTransformed(context.Index, frame.Index, 0, flipX, flipY, TestContext.Current.CancellationToken));
                    Assert.Equal(layout.PixelWidth, image.Width);
                    Assert.Equal(layout.PixelHeight, image.Height);
                    var rgba = new byte[image.Width * image.Height * 4];
                    image.CopyPixelDataTo(rgba);
                    Assert.Equal(S(variant, "rgbaSha256"), Hash(rgba));
                    rasters++;
                    pixels += image.Width * image.Height;
                }
            }
        }

        Assert.Equal(3776, rasters);
        Assert.Equal(3234816, pixels);
        Assert.Equal(-24, catalog.Contexts[3].Frames[88].PixelOriginOffsetX);
        Assert.Equal(-32, catalog.Contexts[3].Frames[88].PixelOriginOffsetY);
        Assert.Equal(24, catalog.Contexts[3].Frames[88].ObjectAnchorX);
        Assert.Equal(32, catalog.Contexts[3].Frames[88].ObjectAnchorY);
    }

    [Fact]
    public void CompleteSourceGroupsTemplatesAndArtworkRangesRemainBankBoundAndInspectable()
    {
        var rom = Rom();
        var catalog = GbcThps1SpriteCatalog.Load(rom, TestContext.Current.CancellationToken);
        using var golden = Golden();
        var selectors = 0;
        Assert.Equal(156, catalog.Templates.Count);
        Assert.Equal(650, catalog.Templates.Sum(template => template.PieceCount));
        foreach (var group in catalog.Groups)
        {
            var expectedGroup = golden.RootElement.GetProperty("groups")[group.Index];
            CheckSource(catalog, rom, group.RootPointer);
            CheckSource(catalog, rom, group.Source);
            Assert.Equal(I(expectedGroup.GetProperty("source"), "romOffset"), group.Source.RomOffset);
            foreach (var reference in group.Frames)
            {
                var expected = expectedGroup.GetProperty("frames")[reference.Index];
                Assert.Equal(I(expected.GetProperty("framePointer"), "romOffset"), reference.Pointer.RomOffset);
                Assert.Equal(I(expected.GetProperty("source"), "romOffset"), reference.Template.Source.RomOffset);
                Assert.Equal(S(expected, "hex"),
                    Convert.ToHexStringLower(catalog.ReadSource(reference.Template.Source)));
                CheckSource(catalog, rom, reference.Pointer);
                CheckSource(catalog, rom, reference.Template.Source);
                selectors++;
            }
        }

        Assert.Equal(493, selectors);
        Assert.Equal(128, catalog.Groups[3].Frames.Count);
        Assert.Single(catalog.Groups[3].Frames.Select(reference => reference.Template).Distinct());
        Assert.Equal(catalog.Groups[4].Source, catalog.Groups[7].Source);
        Assert.Equal(33, catalog.Groups[2].Frames.Count);
        Assert.DoesNotContain(catalog.Contexts, context => context.SpriteKind == 2);
        foreach (var template in catalog.ObjectTemplates)
        {
            var expected = golden.RootElement.GetProperty("objectTemplates")[template.Index];
            Assert.Equal(S(expected, "hex"), template.Hex);
            Assert.Equal(template.Hex, Convert.ToHexStringLower(catalog.ReadObjectTemplate(template.Index)));
            Assert.Equal(I(expected, "group"), template.Group);
            CheckSource(catalog, rom, template.Pointer);
            CheckSource(catalog, rom, template.Source);
        }

        Assert.Equal(50, catalog.ObjectTemplates.Count);
        foreach (var context in catalog.Contexts)
        {
            foreach (var frame in context.Frames)
            {
                var expected = golden.RootElement.GetProperty("contexts")[context.Index].GetProperty("frames")[frame.Index];
                var art = expected.GetProperty("art").GetProperty("source");
                Assert.Equal(I(art, "romOffset"), frame.Art.StoredSource.RomOffset);
                Assert.Equal(I(art, "bank"), frame.Art.StoredSource.Bank);
                Assert.Equal(I(art, "address"), frame.Art.StoredSource.Address);
                Assert.Equal(I(art, "bytes"), frame.Art.DecodedBytes);
                Assert.Equal(S(art, "sha256"), Hash(catalog.ReadStoredArt(context.Index, frame.Index)));
                Assert.Equal(catalog.ReadStoredArt(context.Index, frame.Index),
                    catalog.ReadDecodedArt(context.Index, frame.Index));
                CheckSource(catalog, rom, frame.Art.StoredSource);
                foreach (var source in new[]
                         {
                         frame.Art.Descriptor, frame.Art.BasePointer, frame.Art.OffsetPointer,
                         frame.Art.DestinationPointer
                     })
                {
                    if (source is not null)
                    {
                        CheckSource(catalog, rom, source);
                    }
                }
            }
        }

        foreach (var mode in new[] { 2, 3 })
        {
            Assert.Equal(mode == 2 ? 0x1D : 0x1F, catalog.Contexts[mode].Frames[63].Art.StoredSource.Bank);
            Assert.Equal(mode == 2 ? 0x1E : 0x20, catalog.Contexts[mode].Frames[64].Art.StoredSource.Bank);
            Assert.Equal(0x7F00, catalog.Contexts[mode].Frames[127].Art.StoredSource.Address);
        }
    }

    [Fact]
    public void RawAndEffectivePaletteVariantsPreserveDistinctNativeCopyPaths()
    {
        var catalog = GbcThps1SpriteCatalog.Load(Rom(), TestContext.Current.CancellationToken);
        using var golden = Golden();
        Assert.Equal(43, catalog.Palettes.Count);
        var changed = 0;
        foreach (var palette in catalog.Palettes)
        {
            var expected =
                golden.RootElement.GetProperty("contexts")[palette.ContextIndex].GetProperty("palettes")[
                    palette.ClothingIndex];
            var raw = catalog.ReadRawPalette(palette.ContextIndex, palette.ClothingIndex);
            var effective = catalog.ReadEffectivePalette(palette.ContextIndex, palette.ClothingIndex);
            Assert.Equal(S(expected, "rawHex"), Convert.ToHexStringLower(raw));
            Assert.Equal(S(expected, "effectiveHex"), Convert.ToHexStringLower(effective));
            Assert.Equal(palette.EffectiveSha256, Hash(effective));
            if (palette.ContextIndex >= 5)
            {
                Assert.Equal(raw, effective);
            }
            else
            {
                changed += raw.Where((value, index) => value != effective[index]).Count();
            }

            Assert.Equal(palette.ContextIndex < 4 ? 8 : 64, raw.Length);
        }

        Assert.True(changed > 0);
        Assert.Contains("verbatim", catalog.Palettes.Single(palette => palette.ContextIndex == 5).Policy);
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.ReadRawPalette(4, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.RenderFrame(6, 0, 1, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void BoundedScriptClipsPreserveRequestsAndObjectUpdateWaitsWithoutInferringDmaClock()
    {
        var catalog = GbcThps1SpriteCatalog.Load(Rom(), TestContext.Current.CancellationToken);
        using var golden = Golden();
        Assert.Equal(5, catalog.ScriptClips.Count);
        foreach (var clip in catalog.ScriptClips)
        {
            var expected = golden.RootElement.GetProperty("scriptClips").EnumerateArray()
                .Single(value => value.GetProperty("rootSelectors")[0].GetInt32() == clip.Index);
            Assert.Equal(I(expected.GetProperty("source"), "romOffset"), clip.Source.RomOffset);
            Assert.Equal(S(expected.GetProperty("source"), "sha256"), Hash(catalog.ReadScript(clip.Index)));
            Assert.Equal(I(expected, "waitUpdateCalls"), clip.WaitUpdateCalls);
            Assert.Equal(expected.GetProperty("commands").GetArrayLength(), clip.Commands.Count);
            for (var index = 0; index < clip.Commands.Count; index++)
            {
                var command = expected.GetProperty("commands")[index];
                Assert.Equal(I(command, "opcode"), clip.Commands[index].Opcode);
                Assert.Equal(command.TryGetProperty("value", out var operand) ? operand.GetByte() : null,
                    clip.Commands[index].Value);
            }
        }

        var observed = catalog.ScriptClips.Single(clip => clip.Index == 28);
        Assert.Equal(54, observed.WaitUpdateCalls);
        Assert.Equal(new byte?[] { 0, 35, 36, 35, 0 },
            observed.Commands.Where(command => command.Opcode == 46).Select(command => command.Value));
        Assert.Contains("asynchronous", observed.ClockPolicy);
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.ReadScript(24));
    }

    [Fact]
    public void CatalogAndCopiesAreImmutableAndInvalidSourceRequestsStayBounded()
    {
        var rom = Rom();
        var catalog = GbcThps1SpriteCatalog.Load(rom, TestContext.Current.CancellationToken);
        var frame = catalog.Contexts[3].Frames[88];
        var palette = catalog.Palettes.Single(value => value is { ContextIndex: 3, ClothingIndex: 9 });
        Array.Fill(rom, (byte)0);
        foreach (var bytes in new[]
                 {
                     catalog.ReadStoredArt(3, 88), catalog.ReadDecodedArt(3, 88), catalog.ReadPieceFrame(3, 88),
                     catalog.ReadRawPalette(3, 9), catalog.ReadEffectivePalette(3, 9), catalog.ReadObjectTemplate(26),
                     catalog.ReadScript(28)
                 })
        {
            Array.Fill(bytes, (byte)0);
        }

        Assert.Equal(frame.Art.StoredSource.Sha256, Hash(catalog.ReadStoredArt(3, 88)));
        Assert.Equal(palette.EffectiveSha256, Hash(catalog.ReadPalette(3, 9)));
        Assert.Equal(frame.Template.Source.Sha256, Hash(catalog.ReadPieceFrame(3, 88)));
        Assert.Throws<NotSupportedException>(() => ((IList<GbcThps1SpriteCatalog.Context>)catalog.Contexts).Clear());
        Assert.Throws<NotSupportedException>(() =>
            ((IList<GbcThps1SpriteCatalog.Frame>)catalog.Contexts[0].Frames).Clear());
        Assert.Throws<NotSupportedException>(() => ((IList<GbcThps1SpriteCatalog.Piece>)frame.Template.Pieces).Clear());
        Assert.Throws<ArgumentException>(() => catalog.ReadSource(frame.Art.StoredSource with { Bytes = 1 }));
        Assert.Throws<ArgumentException>(() =>
            catalog.ReadSource(frame.Art.StoredSource with { Sha256 = new string('0', 64) }));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.RenderFrame(7, 0, token: TestContext.Current.CancellationToken));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.RenderFrame(0, 54, token: TestContext.Current.CancellationToken));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.RenderFrame(2, 128, token: TestContext.Current.CancellationToken));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.GetFrameLayout(0, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.ReadObjectTemplate(50));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.ReadPalette(0, 10));
        Assert.False(GbcThps1SpriteCatalog.IsSupported(rom));
        Assert.Throws<InvalidDataException>(() => GbcThps1SpriteCatalog.Load(rom, TestContext.Current.CancellationToken));
        Assert.Throws<InvalidDataException>(() => GbcThps1SpriteCatalog.Load([], TestContext.Current.CancellationToken));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() => GbcThps1SpriteCatalog.Load([], cancelled.Token));
        Assert.Throws<OperationCanceledException>(() => catalog.RenderFrame(0, 0, 0, cancelled.Token));
        Assert.Throws<OperationCanceledException>(() =>
            catalog.RenderFrameTransformed(3, 88, 0, true, true, cancelled.Token));
    }

    private static void CheckLayout(JsonElement expected, GbcThps1SpriteCatalog.FrameLayout actual)
    {
        Assert.Equal(I(expected, "width"), actual.PixelWidth);
        Assert.Equal(I(expected, "height"), actual.PixelHeight);
        Assert.Equal(I(expected, "minimumOamOffsetX"), actual.MinimumOamOffsetX);
        Assert.Equal(I(expected, "minimumOamOffsetY"), actual.MinimumOamOffsetY);
        Assert.Equal(I(expected, "pixelOriginOffsetX"), actual.PixelOriginOffsetX);
        Assert.Equal(I(expected, "pixelOriginOffsetY"), actual.PixelOriginOffsetY);
        Assert.Equal(I(expected, "objectAnchorX"), actual.ObjectAnchorX);
        Assert.Equal(I(expected, "objectAnchorY"), actual.ObjectAnchorY);
    }

    private static void CheckSource(GbcThps1SpriteCatalog catalog, byte[] rom, GbcThps1SpriteCatalog.Source source)
    {
        Assert.Equal(source.Bank * 16384 + source.Address - (source.Bank == 0 ? 0 : 0x4000), source.RomOffset);
        Assert.InRange(source.Address, source.Bank == 0 ? 0 : 0x4000,
            (source.Bank == 0 ? 0x4000 : 0x8000) - source.Bytes);
        Assert.Equal(rom.AsSpan(source.RomOffset, source.Bytes).ToArray(), catalog.ReadSource(source));
        Assert.Equal(Hash(catalog.ReadSource(source)), source.Sha256);
    }

    private JsonDocument Golden()
    {
        return JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, "GbcThps1Sprites.json")));
    }

    private byte[] Rom()
    {
        var path = paths.FindGbcRom("Tony Hawk's Pro Skater (2000-3, GBC - Final)");
        Assert.SkipWhen(path == null, "THPS1 GBC cartridge not available");
        return File.ReadAllBytes(path);
    }

    private static int I(JsonElement value, string name)
    {
        return value.GetProperty(name).GetInt32();
    }

    private static string S(JsonElement value, string name)
    {
        return value.GetProperty(name).GetString()!;
    }

    private static string Hash(ReadOnlySpan<byte> bytes)
    {
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }
}