using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Gba;
using NeversoftMultitool.Core.Formats.Mobile;
using NeversoftMultitool.Tests.Helpers;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class ZodiacTextureBankTests(TestPaths paths)
{
    [Fact]
    public void Corpus_AllPairsCloseAndEveryCompatiblePageOccursVerbatimInGbaRom()
    {
        var data = ZodiacCorpus.ReadMember(paths, "textures.lvc");
        var textures = ZodiacTextureBank.Parse(data);
        var rom = ZodiacCorpus.ReadGbaRom(paths);
        Assert.Equal(369, textures.Count);
        Assert.Equal(346, textures.Count(entry => entry.IsGbaPage));
        Assert.Equal(23, textures.Count(entry => entry.Codec == 0x50 && entry.DecodedSize == 32768));
        foreach (var entry in textures.Where(entry => entry.IsGbaPage))
        {
            var page = ZodiacTextureBank.DecodePage(entry);
            Assert.Equal(4096, page.Indices.Length);
            Assert.Equal(16384, page.ToRgba().Length);
            var pair = data.AsSpan(entry.PaletteOffset, entry.Palette.Length + entry.Art.Length);
            Assert.True(rom.AsSpan().IndexOf(pair) >= 0, $"GBA ROM is missing exact palette/art pair {entry.Name}");
        }
        var overlay = textures.First(entry => entry.Codec == 0x50);
        Assert.Throws<NotSupportedException>(() => ZodiacTextureBank.DecodePage(overlay));
    }

    [Fact]
    public void Corpus_ExplicitHawkCompositeMatchesExistingGbaOutfitAndDeckPixels()
    {
        var textures = ZodiacTextureBank.Parse(ZodiacCorpus.ReadMember(paths, "textures.lvc"));
        var actual = ZodiacTextureBank.BuildPage(textures, ZodiacModelCommand.HawkParts);
        var expected = GbaThps4RiderTexturePage.TryBuildRider(ZodiacCorpus.ReadGbaRom(paths), 0, 0);
        Assert.NotNull(expected);
        Assert.Equal(expected.Value.Indices, actual.Indices);
        Assert.Equal(expected.Value.ToRgba(), actual.ToRgba());
    }

    [Fact]
    public void Corpus_RejectsIncorrectLabelsOffsetsAndSentinel()
    {
        var data = ZodiacCorpus.ReadMember(paths, "textures.lvc");
        var invalid = data.ToArray(); ZodiacCorpus.Word(invalid, 0, 47);
        Assert.Throws<InvalidDataException>(() => ZodiacTextureBank.Parse(invalid));
        invalid = data.ToArray(); ZodiacCorpus.Word(invalid, 104, 0x9620);
        Assert.Throws<InvalidDataException>(() => ZodiacTextureBank.Parse(invalid));
        invalid = data.ToArray(); invalid[4] = (byte)'/';
        Assert.Throws<InvalidDataException>(() => ZodiacTextureBank.Parse(invalid));
        Assert.Throws<InvalidDataException>(() => ZodiacTextureBank.Parse(data[..^4]));
    }
}
