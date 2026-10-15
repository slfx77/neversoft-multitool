namespace NeversoftMultitool.Core.Formats.Audio.Gba;

/// <summary>
///     Presents a GAX Sound Engine GBA ROM as a flat list of playable items, and
///     renders any one of them to PCM.
///     <para>
///         The seven Tony Hawk GBA cartridges all run Shin'en's GAX engine, whose
///         samples and sequenced songs are decoded by <see cref="GbaGaxAudio" />,
///         <see cref="GbaGaxMusic" /> and <see cref="GaxRenderer" />. Those are reached
///         today only through the <c>gba-audio</c> and <c>gba-music</c> CLI verbs; this
///         type is the shared seam that also lets the desktop Audio tab browse a ROM,
///         so both routes enumerate and decode through exactly the same code rather
///         than through two implementations that can drift.
///     </para>
///     <para>
///         <b>What is deliberately not claimed.</b> A stored sample's rate is not
///         recorded per sample — GAX resamples every instrument against one engine-global
///         mixing rate — so <see cref="GbaGaxAudio.DefaultSampleRate" /> is an explicit
///         inspection rate, exactly as the CLI treats it, and a sample's duration follows
///         from that choice rather than from the cartridge. A song's rate is the hardware
///         timer's, resolved by the synthesiser from the song's own requested rate; it is
///         reported here only because it can be resolved without rendering.
///     </para>
/// </summary>
public static class GbaGaxCatalog
{
    /// <summary>True when this ROM carries the GAX engine and something to play.</summary>
    public static bool IsSupported(ReadOnlySpan<byte> rom)
    {
        return rom.Length >= 0xC0 && GbaGaxAudio.IsGaxRom(rom);
    }

    /// <summary>Recognizes the existing GAX banner without buffering the complete ROM.</summary>
    /// <param name="rom">The readable borrowed input, consumed from its current position.</param>
    /// <param name="cancellationToken">Cancels before and after each bounded synchronous read.</param>
    /// <returns>True when a complete banner and at least 192 input bytes have been observed.</returns>
    /// <remarks>
    ///     Reads at most 4 KiB at once, retains only banner overlap, and stops once recognition succeeds.
    ///     Does not inspect length, seek, restore the cursor or close the input. This is a content gate;
    ///     catalog enumeration and rendering still validate their original complete ROM bytes.
    /// </remarks>
    /// <exception cref="ArgumentNullException">The input is null.</exception>
    /// <exception cref="ArgumentException">The input is not readable.</exception>
    /// <exception cref="OperationCanceledException">The caller canceled recognition.</exception>
    /// <exception cref="IOException">The input cannot be read.</exception>
    public static bool IsSupported(Stream rom, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(rom);
        if (!rom.CanRead)
        {
            throw new ArgumentException("GAX recognition requires a readable input.", nameof(rom));
        }

        Span<byte> buffer = stackalloc byte[4096];
        var retained = 0;
        var observed = 0;
        var found = false;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var read = rom.Read(buffer[retained..]);
            cancellationToken.ThrowIfCancellationRequested();
            if (read == 0)
            {
                return false;
            }

            observed = Math.Min(0xC0, observed + read);
            var available = retained + read;
            found |= GbaGaxAudio.IsGaxRom(buffer[..available]);
            if (found && observed >= 0xC0)
            {
                return true;
            }

            retained = Math.Min(GbaGaxAudio.EngineSignature.Length - 1, available);
            buffer[(available - retained)..available].CopyTo(buffer);
        }
    }

    /// <summary>
    ///     Every song and stored sample in the ROM, songs first. Returns an empty
    ///     list rather than throwing when the ROM is not a GAX image, so a scan can
    ///     pass any <c>.gba</c> through without a content gate of its own.
    /// </summary>
    public static IReadOnlyList<GbaGaxEntry> Enumerate(byte[] rom)
    {
        if (!IsSupported(rom))
        {
            return [];
        }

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
        {
            return [];
        }

        if (entry.Kind == GbaGaxEntryKind.Song)
        {
            var songs = SafeFindSongs(rom);
            if (entry.SongIndex < 0 || entry.SongIndex >= songs.Count)
            {
                return [];
            }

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
            {
                continue;
            }

            foreach (var sample in waveSet.Samples)
            {
                if (sample.Index != entry.SampleIndex)
                {
                    continue;
                }

                sampleRate = GbaGaxAudio.DefaultSampleRate;
                return GbaGaxAudio.DecodeToPcm16(GbaGaxAudio.GetSampleBytes(rom, sample), waveSet.Encoding);
            }
        }

        return [];
    }

    /// <summary>
    ///     The stem <c>gba-music</c> writes, so a browsed row and an extracted
    ///     file carry the same name.
    /// </summary>
    public static string SongName(int songIndex)
    {
        return $"song_{songIndex:D2}";
    }

    /// <summary>The stem <c>gba-audio</c> writes for a stored wave.</summary>
    public static string SampleName(int bankIndex, int sampleIndex)
    {
        return $"bank_{bankIndex:D2}_sample_{sampleIndex:D3}";
    }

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
        {
            return header.MixingRate;
        }

        return songIndex == 0 ? GaxRenderer.TitleRateHz : GaxRenderer.DefaultRateHz;
    }

    private static string LayoutName(GbaGaxMusic.GaxSongLayout layout)
    {
        return layout switch
        {
            GbaGaxMusic.GaxSongLayout.Version1 => "1",
            GbaGaxMusic.GaxSongLayout.Version2 => "2",
            _ => "3"
        };
    }

    private static string EncodingName(GbaGaxAudio.GaxPcmEncoding encoding)
    {
        return encoding == GbaGaxAudio.GaxPcmEncoding.Signed8 ? "PCM8 signed" : "PCM8 unsigned";
    }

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
