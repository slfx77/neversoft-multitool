using NeversoftMultitool.Core.Formats.Audio.Gba;

namespace NeversoftMultitool.Tests.Core.Formats.Audio.Gba;

/// <summary>
///     Pins the seam the Audio tab browses a GAX ROM through: the catalog must
///     list exactly what <c>gba-audio</c> and <c>gba-music</c> write, under the
///     same names, and render byte for byte what they render.
/// </summary>
public sealed class GbaGaxCatalogTests(TestPaths paths)
{
    private const string Thps2 = "Tony Hawk's Pro Skater 2 (2001-6-11, GBA - Final)";

    private byte[]? Load(string build)
    {
        var path = paths.FindSampleFiles(build, "*.gba").FirstOrDefault();
        return path == null ? null : File.ReadAllBytes(path);
    }

    // Song counts are the ones GbaGaxMusicTests already pins; the sample counts
    // were measured by running gba-audio over each cartridge.
    [CorpusTheory]
    [InlineData(Thps2, 11, 160)]
    [InlineData("Tony Hawk's Pro Skater 3 (2002-3-15, GBA - Final)", 14, 101)]
    [InlineData("Tony Hawk's Pro Skater 4 (2002-10-23, GBA - Final)", 10, 113)]
    [InlineData("Tony Hawk's Underground (2003-10-27, GBA - Final)", 7, 79)]
    [InlineData("Tony Hawk's Underground 2 (2004-10-4, GBA - Final)", 6, 81)]
    [InlineData("Tony Hawk's American Sk8land (2005-10-18, GBA - Final)", 9, 109)]
    [InlineData("Tony Hawk's Downhill Jam (2006-11-7, GBA - Final)", 11, 155)]
    public void TheCatalogListsWhatTheCommandsWrite(string build, int songs, int samples)
    {
        var rom = Load(build);
        Assert.SkipWhen(rom == null, $"{build} ROM sample not available");

        Assert.True(GbaGaxCatalog.IsSupported(rom));
        var entries = GbaGaxCatalog.Enumerate(rom);

        Assert.Equal(songs, entries.Count(e => e.Kind == GbaGaxEntryKind.Song));
        Assert.Equal(samples, entries.Count(e => e.Kind == GbaGaxEntryKind.Sample));

        // Songs first, ordinals contiguous: the ordinal is the row's identity.
        Assert.Equal(Enumerable.Range(0, entries.Count), entries.Select(e => e.Ordinal));
        Assert.All(entries.Take(songs), e => Assert.Equal(GbaGaxEntryKind.Song, e.Kind));

        // The names are exactly the stems the two commands write.
        Assert.Equal(
            Enumerable.Range(0, songs).Select(GbaGaxCatalog.SongName),
            entries.Where(e => e.Kind == GbaGaxEntryKind.Song).Select(e => e.Name));
        Assert.Equal(
            GbaGaxAudio.FindWaveSets(rom)
                .SelectMany(set => set.Samples.Select(s => GbaGaxCatalog.SampleName(set.Index, s.Index))),
            entries.Where(e => e.Kind == GbaGaxEntryKind.Sample).Select(e => e.Name));

        // A song's rate is the hardware rate the synthesiser resolves, never 0.
        Assert.All(
            entries.Where(e => e.Kind == GbaGaxEntryKind.Song),
            e => Assert.InRange(e.SampleRate, 5735, 42049));

        // Every stored sample renders to the same PCM the command decodes, at
        // the same stated inspection rate, and states the duration that implies.
        var sets = GbaGaxAudio.FindWaveSets(rom);
        foreach (var entry in entries.Where(e => e.Kind == GbaGaxEntryKind.Sample))
        {
            var set = sets.Single(s => s.Index == entry.BankIndex);
            var sample = set.Samples.Single(s => s.Index == entry.SampleIndex);
            var expected = GbaGaxAudio.DecodeToPcm16(GbaGaxAudio.GetSampleBytes(rom, sample), set.Encoding);

            var pcm = GbaGaxCatalog.Render(rom, entry, out var rate);
            Assert.Equal(GbaGaxAudio.DefaultSampleRate, rate);
            Assert.Equal(expected, pcm);
            Assert.Equal(sample.Size, entry.DataSize);
            Assert.Equal(sample.Size / (double)GbaGaxAudio.DefaultSampleRate, entry.DurationSeconds);
        }
    }

    [CorpusFact]
    public void ASongRendersExactlyAsTheCommandDoes()
    {
        var rom = Load(Thps2);
        Assert.SkipWhen(rom == null, "THPS2 GBA ROM sample not available");

        var entry = GbaGaxCatalog.Enumerate(rom).First(e => e.Kind == GbaGaxEntryKind.Song);
        var header = GbaGaxMusic.FindSongHeaders(rom)[0];

        // gba-music's rule for a GAX 1.99 cart: song 0 at the title rate.
        var expected = GaxRenderer.RenderSong(
            rom, header,
            new GaxRenderer.Options { RequestedRateHz = GaxRenderer.TitleRateHz, MaxSeconds = 2 },
            out var expectedRate);
        var pcm = GbaGaxCatalog.Render(rom, entry, out var rate, 2);

        Assert.Equal(expectedRate, rate);
        Assert.Equal(expectedRate, entry.SampleRate);
        Assert.Equal(expected, pcm);
        Assert.Contains(pcm, s => s != 0);
    }

    [CorpusFact]
    public void AStaleRowRendersNothingRatherThanThrowing()
    {
        var rom = Load(Thps2);
        Assert.SkipWhen(rom == null, "THPS2 GBA ROM sample not available");

        var missingSong = new GbaGaxEntry(GbaGaxEntryKind.Song, 0, 999, -1, -1, "song_999", "?", 0, 0, null);
        var missingSample =
            new GbaGaxEntry(GbaGaxEntryKind.Sample, 0, -1, 99, 1, "bank_99_sample_001", "?", 0, 0, null);

        Assert.Empty(GbaGaxCatalog.Render(rom, missingSong, out _));
        Assert.Empty(GbaGaxCatalog.Render(rom, missingSample, out _));
    }

    /// <summary>
    ///     The gate that lets a scan pass any <c>.gba</c> through: a ROM without
    ///     the engine is not an error, it is nothing to list.
    /// </summary>
    [Fact]
    public void ANonGaxImageIsNotSupportedAndListsNothing()
    {
        var notARom = new byte[1 << 16];
        for (var i = 0; i < notARom.Length; i++)
        {
            notARom[i] = (byte)(i * 31 + 7);
        }

        Assert.False(GbaGaxCatalog.IsSupported(notARom));
        Assert.Empty(GbaGaxCatalog.Enumerate(notARom));
        Assert.Empty(GbaGaxCatalog.Render(
            notARom, new GbaGaxEntry(GbaGaxEntryKind.Song, 0, 0, -1, -1, "song_00", "?", 0, 0, null), out _));
        Assert.False(GbaGaxCatalog.IsSupported([]));
    }
}