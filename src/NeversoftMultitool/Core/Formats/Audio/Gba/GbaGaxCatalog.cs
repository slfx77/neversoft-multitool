namespace NeversoftMultitool.Core.Formats.Audio.Gba;

/// <summary>Which of a GAX ROM's two content kinds a catalog row names.</summary>
public enum GbaGaxEntryKind
{
    /// <summary>A sequenced song, rendered by <see cref="GaxRenderer" />.</summary>
    Song,

    /// <summary>One stored PCM wave from a sample bank.</summary>
    Sample
}

/// <summary>
///     One playable item inside a GAX Sound Engine ROM.
/// </summary>
/// <param name="Kind">Song or stored sample.</param>
/// <param name="Ordinal">Stable position in the catalog, the row's identity.</param>
/// <param name="SongIndex">Index into the song-header list, or -1 for a sample.</param>
/// <param name="BankIndex">The wave set's index, or -1 for a song.</param>
/// <param name="SampleIndex">The wave set's own one-based slot, or -1 for a song.</param>
/// <param name="Name">The stem the CLI writes, so both routes name a thing alike.</param>
/// <param name="Encoding">Human-readable encoding for the row's info column.</param>
/// <param name="SampleRate">Playback rate in Hz, or 0 when it is not known without rendering.</param>
/// <param name="DataSize">Stored bytes for a sample; for a song, the note-data span is not
///     a meaningful size, so this is 0.</param>
/// <param name="DurationSeconds">Known only for stored samples; a song's length is a
///     property of its rendering, not of the ROM.</param>
public readonly record struct GbaGaxEntry(
    GbaGaxEntryKind Kind,
    int Ordinal,
    int SongIndex,
    int BankIndex,
    int SampleIndex,
    string Name,
    string Encoding,
    int SampleRate,
    int DataSize,
    double? DurationSeconds);

/// <summary>
///     Presents a GAX Sound Engine GBA ROM as a flat list of playable items, and
///     renders any one of them to PCM.
///
///     <para>The seven Tony Hawk GBA cartridges all run Shin'en's GAX engine, whose
///     samples and sequenced songs are decoded by <see cref="GbaGaxAudio" />,
///     <see cref="GbaGaxMusic" /> and <see cref="GaxRenderer" />. Those are reached
///     today only through the <c>gba-audio</c> and <c>gba-music</c> CLI verbs; this
///     type is the shared seam that also lets the desktop Audio tab browse a ROM,
///     so both routes enumerate and decode through exactly the same code rather
///     than through two implementations that can drift.</para>
///
///     <para><b>What is deliberately not claimed.</b> A stored sample's rate is not
///     recorded per sample — GAX resamples every instrument against one engine-global
///     mixing rate — so <see cref="GbaGaxAudio.DefaultSampleRate" /> is an explicit
///     inspection rate, exactly as the CLI treats it, and a sample's duration follows
///     from that choice rather than from the cartridge. A song's rate is the hardware
///     timer's, resolved by the synthesiser from the song's own requested rate; it is
///     reported here only because it can be resolved without rendering.</para>
/// </summary>
public static class GbaGaxCatalog
{
    /// <summary>True when this ROM carries the GAX engine and something to play.</summary>
    public static bool IsSupported(ReadOnlySpan<byte> rom) =>
        rom.Length >= 0xC0 && GbaGaxAudio.IsGaxRom(rom);

    /// <summary>
    ///     Every song and stored sample in the ROM, songs first. Returns an empty
    ///     list rather than throwing when the ROM is not a GAX image, so a scan can
    ///     pass any <c>.gba</c> through without a content gate of its own.
    /// </summary>
    public static IReadOnlyList<GbaGaxEntry> Enumerate(byte[] rom)
    {
        if (!IsSupported(rom))
            return [];

        var entries = new List<GbaGaxEntry>();
        var songs = SafeFindSongs(rom);
        for (var i = 0; i < songs.Count; i++)
        {
            entries.Add(new GbaGaxEntry(
                GbaGaxEntryKind.Song,
                entries.Count,
                i,
                -1,
                -1,
                SongName(i),
                $"GAX {LayoutName(songs[i].Layout)} song, {songs[i].ChannelCount} ch",
                ResolveSongRate(rom, songs[i], i),
                0,
                null));
        }

        foreach (var waveSet in SafeFindWaveSets(rom))
        {
            foreach (var sample in waveSet.Samples)
            {
                entries.Add(new GbaGaxEntry(
                    GbaGaxEntryKind.Sample,
                    entries.Count,
                    -1,
                    waveSet.Index,
                    sample.Index,
                    SampleName(waveSet.Index, sample.Index),
                    EncodingName(waveSet.Encoding),
                    GbaGaxAudio.DefaultSampleRate,
                    sample.Size,
                    sample.Size > 0 ? sample.Size / (double)GbaGaxAudio.DefaultSampleRate : null));
            }
        }

        return entries;
    }

    /// <summary>
    ///     Renders one catalog row to mono PCM16. Returns an empty array when the
    ///     row no longer resolves against this ROM, which is what a caller holding a
    ///     stale row should see rather than an exception. <paramref name="maxSeconds" />
    ///     caps a song the way the renderer does; a stored sample is always whole.
    /// </summary>
    public static short[] Render(byte[] rom, GbaGaxEntry entry, out int sampleRate, double maxSeconds = 360)
    {
        sampleRate = entry.SampleRate > 0 ? entry.SampleRate : GbaGaxAudio.DefaultSampleRate;
        if (!IsSupported(rom))
            return [];

        if (entry.Kind == GbaGaxEntryKind.Song)
        {
            var songs = SafeFindSongs(rom);
            if (entry.SongIndex < 0 || entry.SongIndex >= songs.Count)
                return [];

            var header = songs[entry.SongIndex];
            var options = new GaxRenderer.Options
            {
                RequestedRateHz = RequestedRate(header, entry.SongIndex),
                MaxSeconds = maxSeconds
            };
            return GaxRenderer.RenderSong(rom, header, options, out sampleRate);
        }

        foreach (var waveSet in SafeFindWaveSets(rom))
        {
            if (waveSet.Index != entry.BankIndex)
                continue;
            foreach (var sample in waveSet.Samples)
            {
                if (sample.Index != entry.SampleIndex)
                    continue;
                sampleRate = GbaGaxAudio.DefaultSampleRate;
                return GbaGaxAudio.DecodeToPcm16(GbaGaxAudio.GetSampleBytes(rom, sample), waveSet.Encoding);
            }
        }

        return [];
    }

    /// <summary>The stem <c>gba-music</c> writes, so a browsed row and an extracted
    ///     file carry the same name.</summary>
    public static string SongName(int songIndex) => $"song_{songIndex:D2}";

    /// <summary>The stem <c>gba-audio</c> writes for a stored wave.</summary>
    public static string SampleName(int bankIndex, int sampleIndex) =>
        $"bank_{bankIndex:D2}_sample_{sampleIndex:D3}";

    /// <summary>
    ///     The rate the song will actually play at. GAX picks a hardware timer
    ///     period from a small fixed set, so the requested rate only selects an
    ///     entry; resolving it needs the synthesiser and is done without rendering.
    ///     Falls back to the requested rate when the ROM will not carry a synth.
    /// </summary>
    private static int ResolveSongRate(byte[] rom, GbaGaxMusic.GaxSongHeader header, int songIndex)
    {
        var requested = RequestedRate(header, songIndex);
        try
        {
            return GaxRenderer.ResolveOutputRateHz(rom, header, requested);
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentOutOfRangeException
                                       or IndexOutOfRangeException or OverflowException)
        {
            return requested;
        }
    }

    // GAX 2/3 store the requested rate per song. GAX 1.99 does not, so its two
    // THPS2 call-site values remain the generation-specific fallback — the same
    // rule the gba-music command applies.
    private static int RequestedRate(GbaGaxMusic.GaxSongHeader header, int songIndex)
    {
        if (header.MixingRate > 0)
            return header.MixingRate;
        return songIndex == 0 ? GaxRenderer.TitleRateHz : GaxRenderer.DefaultRateHz;
    }

    private static string LayoutName(GbaGaxMusic.GaxSongLayout layout) => layout switch
    {
        GbaGaxMusic.GaxSongLayout.Version1 => "1",
        GbaGaxMusic.GaxSongLayout.Version2 => "2",
        _ => "3"
    };

    private static string EncodingName(GbaGaxAudio.GaxPcmEncoding encoding) =>
        encoding == GbaGaxAudio.GaxPcmEncoding.Signed8 ? "PCM8 signed" : "PCM8 unsigned";

    private static List<GbaGaxMusic.GaxSongHeader> SafeFindSongs(byte[] rom)
    {
        try
        {
            return GbaGaxMusic.FindSongHeaders(rom);
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentOutOfRangeException
                                       or IndexOutOfRangeException)
        {
            return [];
        }
    }

    private static List<GbaGaxAudio.GaxWaveSet> SafeFindWaveSets(byte[] rom)
    {
        try
        {
            return GbaGaxAudio.FindWaveSets(rom);
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentOutOfRangeException
                                       or IndexOutOfRangeException)
        {
            return [];
        }
    }
}
