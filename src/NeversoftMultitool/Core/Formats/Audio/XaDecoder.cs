using NeversoftMultitool.Core.BinaryIO;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>
///     Decodes PS1 CD-ROM XA ADPCM audio files to PCM WAV.
///     Handles both sectored (2336-byte sectors with subheaders) and raw (continuous sound groups) formats.
///     Sectored files with multiple interleaved channels produce one WAV per channel in a subdirectory.
/// </summary>
public static class XaDecoder
{
    /// <summary>The normalized XA sector extent, including its repeated subheader.</summary>
    internal const int SectorSize = 2336;
    /// <summary>The two copies of the four-byte XA subheader.</summary>
    internal const int SubheaderSize = 8;
    /// <summary>The submode flag identifying an audio sector.</summary>
    internal const byte SubmodeAudio = 0x04;
    /// <summary>The encoded extent of one complete XA sound group.</summary>
    internal const int SoundGroupSize = 128;
    private const int SoundGroupParamSize = 16;
    private const int SoundGroupsPerSector = 18;
    private const int SamplesPerUnit = 28;
    private const int UnitsPerGroup = 8;

    /// <summary>The interleaved PCM sample count emitted by one sector under the existing XA decoding rules.</summary>
    internal const int SamplesPerSector = SoundGroupsPerSector * SamplesPerSoundGroup;

    /// <summary>The interleaved PCM sample count emitted by one complete sound group.</summary>
    internal const int SamplesPerSoundGroup = UnitsPerGroup * SamplesPerUnit;

    // XA ADPCM filter coefficients (K0, K1) as doubles, matching jPSXdec
    private static readonly double[] K0 = [0.0, 60.0 / 64.0, 115.0 / 64.0, 98.0 / 64.0];
    private static readonly double[] K1 = [0.0, 0.0, -52.0 / 64.0, -55.0 / 64.0];

    /// <summary>
    ///     Decodes sectored XA audio data (as extracted by
    ///     <see cref="NeversoftMultitool.Core.Formats.Video.StrDemuxer.ExtractAudioSectors(byte[])" />)
    ///     to raw PCM16 samples in memory. Returns null if the data is not valid sectored XA audio.
    /// </summary>
    public static (short[] Samples, int SampleRate, int Channels)? DecodeToSamples(byte[] sectoredData)
    {
        return DecodeToSamples(sectoredData, null);
    }

    /// <summary>
    ///     Channel-filtered variant: decodes only audio sectors whose sub-header
    ///     channel byte matches <paramref name="channelFilter" /> (null = all
    ///     audio sectors, matching the unfiltered overload). The samples are
    ///     stereo when any matching sector is, with mono sectors on both sides
    ///     (<see cref="XaChannelLayout" />). Returns null if the data is not
    ///     sectored XA or no audio sector matches.
    /// </summary>
    /// <exception cref="NotSupportedException">The matching sectors change sample rate.</exception>
    public static (short[] Samples, int SampleRate, int Channels)? DecodeToSamples(
        byte[] sectoredData, int? channelFilter)
    {
        if (!IsSectored(sectoredData))
        {
            return null;
        }

        var sectorCount = sectoredData.Length / SectorSize;
        XaChannelLayout? found = null;
        for (var s = 0; s < sectorCount; s++)
        {
            var sectorOffset = s * SectorSize;
            if (IsAudioSector(sectoredData, sectorOffset) &&
                (!channelFilter.HasValue || sectoredData[sectorOffset + 1] == channelFilter.Value))
            {
                var coding = sectoredData[sectorOffset + 3];
                found = found?.Add(coding) ?? XaChannelLayout.First(coding);
            }
        }

        if (found is not { } layout)
        {
            return null;
        }

        layout.RequireSingleRate(channelFilter is { } channel ? $"XA channel {channel}" : "XA soundtrack");
        var history = new double[2, 2];
        var pcmSamples = new List<short>(checked((int)layout.Samples));
        for (var s = 0; s < sectorCount; s++)
        {
            var sectorOffset = s * SectorSize;
            if (IsAudioSector(sectoredData, sectorOffset) &&
                (!channelFilter.HasValue || sectoredData[sectorOffset + 1] == channelFilter.Value))
            {
                DecodeChannelSector(sectoredData.AsSpan(sectorOffset, SectorSize), history, layout.IsStereo,
                    pcmSamples, CancellationToken.None);
            }
        }

        return (pcmSamples.ToArray(), layout.SampleRate, layout.Channels);
    }

    /// <summary>Converts completely captured physical XA through bounded sound groups and sectors.</summary>
    /// <param name="inputPath">The original input, fully captured and closed before any output opens.</param>
    /// <param name="outputDir">The existing flat or ascending-channel output directory.</param>
    /// <returns>The unchanged ordinary error result or completed WAV count.</returns>
    /// <remarks>Shared's temporary snapshot preserves full input admission and same-input/output conversion.
    /// The direct writer retains overwrite, truncation and partial-output behavior. Encoded temporary disk is
    /// proportional to input; bounded channel metadata contains at most 256 channels and sectored decoding may
    /// reread sector headers once per channel. Pending input/snapshot retirement retains existing diagnostics.</remarks>
    public static AudioConvertResult ConvertToWav(string inputPath, string outputDir)
        => PhysicalWaveConversion.Execute(inputPath, input => XaStreamConverter.ConvertPhysicalToWav(input,
            Path.GetFileNameWithoutExtension(inputPath), outputDir));

    /// <summary>In-memory variant of <see cref="ConvertToWav(string, string)" />.</summary>
    public static AudioConvertResult ConvertToWav(byte[] data, string stem, string outputDir)
    {
        try
        {
            if (IsSectored(data))
            {
                return DecodeSectored(data, stem, outputDir);
            }

            if (data.Length >= SoundGroupSize && data.Length % SoundGroupSize == 0)
            {
                return DecodeRaw(data, stem, outputDir);
            }

            return new AudioConvertResult { ErrorMessage = "Unrecognized XA format" };
        }
        catch (Exception ex)
        {
            return new AudioConvertResult { ErrorMessage = ex.Message };
        }
    }

    /// <summary>Converts a borrowed XA source with bounded encoded and PCM buffers and one transaction per channel.</summary>
    /// <param name="source">The original asset; the caller retains its source and archive lease.</param>
    /// <param name="stem">The existing planned output stem.</param>
    /// <param name="outputDir">The destination for the existing flat or per-channel WAV paths.</param>
    /// <param name="cancellationToken">Cancels source preparation, header admission, decoding and publication.</param>
    /// <returns>The existing result; an ordinary failure retains earlier files but does not report a partial count.</returns>
    /// <exception cref="ArgumentNullException">The source is null.</exception>
    /// <exception cref="OperationCanceledException">The original request is canceled.</exception>
    /// <exception cref="IOException">Original source access or retained output/input retirement fails.</exception>
    /// <remarks>Owns only the opened cursor and any required Shared snapshot. Seekable inputs borrow their remaining
    /// range; forward-only inputs use AudioSourceInput's bounded snapshot. Full repeated-subheader admission precedes
    /// output. Earlier published channels survive later failure or cancellation, while the current destination is
    /// replaced only after its writer closes. Public byte conversion remains the independent legacy reference;
    /// physical conversion uses the same bounded decoder with its separate direct output policy.</remarks>
    internal static AudioConvertResult ConvertSourceToWav(AssetSource source, string stem, string outputDir,
        CancellationToken cancellationToken = default)
    {
        return AudioSourceInput.Execute(source, input =>
            XaStreamConverter.ConvertToWav(input, source.FileSystemPath, stem, outputDir, cancellationToken),
            cancellationToken);
    }

    internal static bool IsSectored(byte[] data)
    {
        if (data.Length < SubheaderSize || data.Length % SectorSize != 0)
        {
            return false;
        }

        // Preserve the established mixed-stream discriminator: the first
        // sector identifies this as sectored XA audio.
        if (!IsAudioSector(data, 0))
        {
            return false;
        }

        for (var offset = 0; offset < data.Length; offset += SectorSize)
        {
            // Every sector carries the same four-byte subheader twice.
            if (data[offset] != data[offset + 4]
                || data[offset + 1] != data[offset + 5]
                || data[offset + 2] != data[offset + 6]
                || data[offset + 3] != data[offset + 7])
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsAudioSector(byte[] data, int offset)
    {
        return (data[offset + 2] & SubmodeAudio) != 0;
    }

    private static AudioConvertResult DecodeSectored(byte[] data, string stem, string outputDir)
    {
        var sectorCount = data.Length / SectorSize;

        // Group sectors by channel and count each channel's codings
        var channelSectors = new Dictionary<byte, List<int>>();
        var channelLayouts = new Dictionary<byte, XaChannelLayout>();

        for (var s = 0; s < sectorCount; s++)
        {
            var offset = s * SectorSize;
            if (!IsAudioSector(data, offset))
            {
                continue;
            }

            var channel = data[offset + 1];
            var coding = data[offset + 3];

            if (!channelSectors.TryGetValue(channel, out var sectors))
            {
                channelSectors[channel] = sectors = [];
                channelLayouts[channel] = XaChannelLayout.First(coding);
            }
            else
            {
                channelLayouts[channel] = channelLayouts[channel].Add(coding);
            }

            sectors.Add(offset);
        }

        var channels = channelSectors.Keys.OrderBy(k => k).ToList();
        var multiChannel = channels.Count > 1;

        // For multi-channel, create subdirectory
        var outPath = multiChannel
            ? Path.Combine(outputDir, stem)
            : outputDir;

        var filesWritten = 0;
        // A channel that changes rate is left out before anything is written; every other one is written.
        var refused = channels.Where(ch => channelLayouts[ch].MixedRate).ToList();

        foreach (var ch in channels.Where(ch => !channelLayouts[ch].MixedRate))
        {
            var layout = channelLayouts[ch];
            var pcmSamples = new List<short>(checked((int)layout.Samples));
            var hist = new double[2, 2]; // [channel, 0=prev1/1=prev2]

            foreach (var sectorOffset in channelSectors[ch])
            {
                DecodeChannelSector(data.AsSpan(sectorOffset, SectorSize), hist, layout.IsStereo, pcmSamples,
                    CancellationToken.None);
            }

            var fileName = multiChannel ? $"ch{ch:D2}.wav" : $"{stem}.wav";
            var wavPath = Path.Combine(outPath, fileName);
            WavWriter.WritePcm16(wavPath, layout.SampleRate, layout.Channels, pcmSamples.ToArray());
            filesWritten++;
        }

        return XaChannelLayout.ChannelsResult(refused, filesWritten);
    }

    private static AudioConvertResult DecodeRaw(byte[] data, string stem, string outputDir)
    {
        // Raw format: continuous sound groups, assume stereo 37800 Hz
        const int sampleRate = 37800;
        const bool isStereo = true;
        const int outputChannels = 2;

        var groupCount = data.Length / SoundGroupSize;
        var pcmSamples = new List<short>();
        var hist = new double[2, 2]; // stereo: [channel, 0=prev1/1=prev2]

        for (var g = 0; g < groupCount; g++)
        {
            var groupOffset = g * SoundGroupSize;
            DecodeSoundGroup(data, groupOffset, hist, isStereo, pcmSamples);
        }

        var wavPath = Path.Combine(outputDir, stem + ".wav");
        WavWriter.WritePcm16(wavPath, sampleRate, outputChannels, pcmSamples.ToArray());

        return new AudioConvertResult { Success = true, SamplesWritten = 1 };
    }

    /// <summary>Decodes one normalized XA audio sector, retaining the caller's per-channel ADPCM history.</summary>
    /// <param name="sector">A complete borrowed 2336-byte sector, including its subheader.</param>
    /// <param name="history">
    ///     The same two-value history matrix across successive matching sectors, with a row per channel; mono
    ///     decoding uses the first row, so a two-row matrix serves a channel that switches between the codings.
    /// </param>
    /// <param name="isStereo">The sector's channel layout.</param>
    /// <param name="output">The reusable sample buffer to append to; the caller clears it after each output write.</param>
    /// <param name="cancellationToken">Cancels between sound groups; interrupted history and samples must be discarded.</param>
    /// <exception cref="ArgumentException">The sector or history dimensions cannot supply the existing decoder.</exception>
    /// <exception cref="OperationCanceledException">Cancellation interrupts this sector before the caller writes its samples.</exception>
    internal static void DecodeSector(ReadOnlySpan<byte> sector, double[,] history, bool isStereo,
        List<short> output, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(history);
        ArgumentNullException.ThrowIfNull(output);
        if (sector.Length != SectorSize)
        {
            throw new ArgumentException("XA decoding requires a complete normalized sector.", nameof(sector));
        }

        if (history.GetLength(0) is not (1 or 2) || history.GetLength(0) < (isStereo ? 2 : 1) ||
            history.GetLength(1) != 2)
        {
            throw new ArgumentException("XA history does not match the selected channel layout.", nameof(history));
        }

        for (var group = 0; group < SoundGroupsPerSector; group++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            DecodeSoundGroup(sector, SubheaderSize + group * SoundGroupSize, history, isStereo, output);
        }

        cancellationToken.ThrowIfCancellationRequested();
    }

    /// <summary>
    ///     Decodes one sector of a channel with the sector's own coding (<see cref="XaChannelLayout" />): a mono sector
    ///     of a channel that plays as stereo goes to both sides.
    /// </summary>
    /// <param name="sector">A complete borrowed 2336-byte sector, including its subheader.</param>
    /// <param name="history">The channel's two-row history, kept across its sectors.</param>
    /// <param name="channelStereo">Whether the channel plays as stereo.</param>
    /// <param name="output">The reusable sample buffer to append to.</param>
    /// <param name="cancellationToken">Cancels between sound groups.</param>
    /// <exception cref="ArgumentException">The sector is incomplete, or stereo in a mono channel.</exception>
    /// <exception cref="OperationCanceledException">Cancellation interrupts the sector.</exception>
    internal static void DecodeChannelSector(ReadOnlySpan<byte> sector, double[,] history, bool channelStereo,
        List<short> output, CancellationToken cancellationToken)
    {
        if (sector.Length != SectorSize)
        {
            throw new ArgumentException("XA decoding requires a complete normalized sector.", nameof(sector));
        }

        var stereo = XaChannelLayout.IsStereoCoding(sector[3]);
        if (stereo && !channelStereo)
        {
            throw new ArgumentException("A stereo XA sector cannot play in a mono channel.", nameof(sector));
        }

        var start = output.Count;
        DecodeSector(sector, history, stereo, output, cancellationToken);
        if (stereo || !channelStereo)
        {
            return;
        }

        // Spread the mono samples over both sides, from the end so nothing is read after it is overwritten.
        var count = output.Count - start;
        for (var index = 0; index < count; index++)
        {
            output.Add(0);
        }

        for (var index = count - 1; index >= 0; index--)
        {
            var sample = output[start + index];
            output[start + 2 * index + 1] = sample;
            output[start + 2 * index] = sample;
        }
    }

    /// <summary>
    ///     Decodes a single 128-byte sound group into interleaved PCM samples.
    ///     Each sound group contains 8 sound units with 28 samples each.
    ///     For stereo: units 0,2,4,6 = left; units 1,3,5,7 = right.
    /// </summary>
    /// <param name="data">Borrowed bytes containing the complete sound group.</param>
    /// <param name="offset">The group's starting offset within the supplied bytes.</param>
    /// <param name="hist">The retained per-channel predictor history across successive groups.</param>
    /// <param name="isStereo">Whether the original coding byte selects stereo sample interleaving.</param>
    /// <param name="output">The caller's sample buffer, appended with exactly one group's samples.</param>
    /// <remarks>Fixed stack scratch avoids per-group arrays. A caller with sufficient output capacity can reuse its
    /// history and output buffer without allocating while decoding successive groups.</remarks>
    internal static void DecodeSoundGroup(ReadOnlySpan<byte> data, int offset, double[,] hist,
        bool isStereo, List<short> output)
    {
        // Read parameter bytes for each sound unit
        // Params layout: bytes 0-3 for units 0-3 (repeated at 4-7), bytes 8-11 for units 4-7 (repeated at 12-15)
        Span<int> ranges = stackalloc int[UnitsPerGroup];
        Span<int> filters = stackalloc int[UnitsPerGroup];

        for (var u = 0; u < 4; u++)
        {
            var paramByte = data[offset + u];
            ranges[u] = paramByte & 0x0F;
            filters[u] = (paramByte >> 4) & 0x03;
        }

        for (var u = 4; u < 8; u++)
        {
            var paramByte = data[offset + 8 + (u - 4)];
            ranges[u] = paramByte & 0x0F;
            filters[u] = (paramByte >> 4) & 0x03;
        }

        // Extract nibbles first, then decode each unit as a complete block.
        // Data layout: for sample s, unit n: byte at offset + 16 + s*4 + (n>>1)
        //   n even -> low nibble (bits 0-3), n odd -> high nibble (bits 4-7)
        Span<int> nibbles = stackalloc int[UnitsPerGroup * SamplesPerUnit];

        for (var s = 0; s < SamplesPerUnit; s++)
        {
            for (var n = 0; n < UnitsPerGroup; n++)
            {
                var byteOffset = offset + SoundGroupParamSize + s * 4 + (n >> 1);
                int nibble;

                if ((n & 1) == 0)
                {
                    nibble = data[byteOffset] & 0x0F;
                }
                else
                {
                    nibble = (data[byteOffset] >> 4) & 0x0F;
                }

                if (nibble >= 8)
                {
                    nibble -= 16;
                }

                nibbles[n * SamplesPerUnit + s] = nibble;
            }
        }

        // Decode each unit's 28 samples as a complete block so ADPCM history
        // carries forward within a channel. Per-channel history is shared:
        // stereo: units 0,2,4,6 share left (ch=0), units 1,3,5,7 share right (ch=1)
        // mono: all 8 units share a single history (ch=0)
        Span<short> unitSamples = stackalloc short[UnitsPerGroup * SamplesPerUnit];

        // Process units in channel-sequential order
        ReadOnlySpan<int> unitOrder = isStereo
            ? [0, 2, 4, 6, 1, 3, 5, 7] // left units first, then right
            : [0, 1, 2, 3, 4, 5, 6, 7]; // all sequential

        foreach (var n in unitOrder)
        {
            var ch = isStereo ? n & 1 : 0;
            var range = ranges[n];
            var filter = filters[n];

            for (var s = 0; s < SamplesPerUnit; s++)
            {
                // Arithmetic right shift handles range > 12 naturally
                var unranged = (nibbles[n * SamplesPerUnit + s] << 12) >> range;
                var decoded = unranged + K0[filter] * hist[ch, 0] + K1[filter] * hist[ch, 1];
                hist[ch, 1] = hist[ch, 0];
                hist[ch, 0] = decoded; // store raw double (unclamped) as history
                unitSamples[n * SamplesPerUnit + s] = (short)Math.Clamp((long)Math.Round(decoded), short.MinValue, short.MaxValue);
            }
        }

        // Interleave output: each unit pair contains 28 sequential stereo frames
        if (isStereo)
        {
            for (var pair = 0; pair < 4; pair++)
            {
                for (var s = 0; s < SamplesPerUnit; s++)
                {
                    output.Add(unitSamples[pair * 2 * SamplesPerUnit + s]); // left
                    output.Add(unitSamples[(pair * 2 + 1) * SamplesPerUnit + s]); // right
                }
            }
        }
        else
        {
            for (var n = 0; n < UnitsPerGroup; n++)
            {
                for (var s = 0; s < SamplesPerUnit; s++)
                {
                    output.Add(unitSamples[n * SamplesPerUnit + s]);
                }
            }
        }
    }
}
