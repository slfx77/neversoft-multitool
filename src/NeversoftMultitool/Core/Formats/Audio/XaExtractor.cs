using NeversoftMultitool.Core.BinaryIO;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>
///     Enumerates and extracts the interleaved channels of a sectored XA file.
///     A sectored stream multiplexes independent audio channels by the
///     sub-header channel byte; decoding reuses <see cref="XaDecoder" />.
/// </summary>
public static class XaExtractor
{
    private const int SectorSize = 2336;
    private const byte SubmodeAudio = 0x04;
    private const int AudioBytesPerSector = 18 * 128; // sound groups × group size

    // 18 sound groups × 8 units × 28 samples; stereo interleaves L/R, halving frames.
    private const int SamplesPerSector = 18 * 8 * 28;

    /// <summary>
    ///     Lists the channels present in a sectored XA file, with per-channel
    ///     format (from each channel's first sector coding byte) and a duration
    ///     estimated from its sector count. Returns an empty list for
    ///     non-sectored (raw) XA data, which is single-stream by definition.
    /// </summary>
    public static List<XaChannelInfo> EnumerateChannels(byte[] data)
    {
        var results = new List<XaChannelInfo>();
        if (!XaDecoder.IsSectored(data))
        {
            return results;
        }

        var sectorCount = data.Length / SectorSize;
        var sectorsByChannel = new Dictionary<int, int>();
        var codingByChannel = new Dictionary<int, byte>();

        for (var s = 0; s < sectorCount; s++)
        {
            var offset = s * SectorSize;
            if ((data[offset + 2] & SubmodeAudio) == 0)
            {
                continue;
            }

            var channel = data[offset + 1];
            if (sectorsByChannel.TryAdd(channel, 1))
            {
                codingByChannel[channel] = data[offset + 3];
            }
            else
            {
                sectorsByChannel[channel]++;
            }
        }

        foreach (var channel in sectorsByChannel.Keys.OrderBy(c => c))
        {
            var coding = codingByChannel[channel];
            var isStereo = (coding & 0x01) != 0;
            var sampleRate = (coding & 0x04) != 0 ? 18900 : 37800;
            var sectors = sectorsByChannel[channel];
            var frames = (long)sectors * SamplesPerSector / (isStereo ? 2 : 1);

            results.Add(new XaChannelInfo(
                channel,
                sectors,
                sampleRate,
                isStereo,
                (double)frames / sampleRate,
                sectors * AudioBytesPerSector));
        }

        return results;
    }

    /// <summary>Reads channel rows and the parent duration together without buffering the encoded XA payload.</summary>
    /// <param name="source">The borrowed original asset; its source and archive lease remain owned by the caller.</param>
    /// <param name="cancellationToken">Cancels opening, bounded preparation and complete repeated-subheader admission.</param>
    /// <returns>Copied ascending channel metadata and the existing longest-channel or raw duration.</returns>
    /// <exception cref="ArgumentNullException">The source is null.</exception>
    /// <exception cref="OperationCanceledException">The original request is canceled.</exception>
    /// <exception cref="IOException">Original source access, snapshot storage or owned-cursor retirement fails.</exception>
    /// <exception cref="OverflowException">Channel counts or encoded audio sizes cannot fit the existing metadata fields.</exception>
    /// <remarks>Seekable inputs read only sector subheaders. Forward-only inputs use the existing bounded Shared
    /// snapshot to establish complete length and permit seeking. Raw or malformed sectored data has no channel rows;
    /// an integral raw sound-group extent retains the original stereo 37800 Hz duration fallback.</remarks>
    public static XaSourceMetadata ProbeSource(AssetSource source, CancellationToken cancellationToken = default)
    {
        return AudioSourceInput.Execute(source, input =>
        {
            var length = input.Length;
            var descriptions = XaStreamConverter.ReadChannels(input, length, cancellationToken);
            XaChannelInfo[] channels = descriptions is null
                ? []
                : descriptions.OrderBy(pair => pair.Key)
                    .Select(static pair => DescribeChannel(pair.Key, pair.Value.Sectors, pair.Value.Coding))
                    .ToArray();
            return new XaSourceMetadata(channels, AudioDurationProbe.FromXaChannels(channels, length));
        }, cancellationToken);
    }

    /// <summary>Projects one admitted channel into the existing fixed-width metadata fields without narrowing overflow.</summary>
    /// <param name="channel">The original channel byte, retained as the row's integer identity.</param>
    /// <param name="sectorCount">The number of matching audio sectors.</param>
    /// <param name="coding">The first matching sector's coding byte.</param>
    /// <returns>The unchanged rate, interleaving, encoded size and decoded duration interpretation.</returns>
    /// <exception cref="OverflowException">The existing sector-count or encoded-size fields cannot represent the source.</exception>
    private static XaChannelInfo DescribeChannel(byte channel, long sectorCount, byte coding)
    {
        var sectors = checked((int)sectorCount);
        var dataSize = checked(sectors * AudioBytesPerSector);
        var stereo = (coding & 0x01) != 0;
        var sampleRate = (coding & 0x04) != 0 ? 18900 : 37800;
        var frames = (long)sectors * SamplesPerSector / (stereo ? 2 : 1);
        return new XaChannelInfo(channel, sectors, sampleRate, stereo, frames / (double)sampleRate, dataSize);
    }

    /// <summary>
    ///     Decodes a single channel to <c>{stem}_chNN.wav</c> in
    ///     <paramref name="outputDir" />. Returns the output path, or null when
    ///     the data is not sectored XA or the channel is absent.
    /// </summary>
    public static string? ExtractChannelToWav(byte[] data, string stem, int channelNumber, string outputDir)
    {
        var decoded = XaDecoder.DecodeToSamples(data, channelNumber);
        if (decoded == null || decoded.Value.Samples.Length == 0)
        {
            return null;
        }

        var (samples, sampleRate, channels) = decoded.Value;
        var wavPath = Path.Combine(outputDir, $"{stem}_ch{channelNumber:D2}.wav");
        WavWriter.WritePcm16(wavPath, sampleRate, channels, samples);
        return wavPath;
    }

    /// <summary>Prepares one selected XA channel as a completed WAV without whole encoded or decoded arrays.</summary>
    /// <param name="source">The original borrowed asset; the caller retains its source and archive lease.</param>
    /// <param name="stem">The existing basename for the selected channel's WAV.</param>
    /// <param name="channelNumber">The exact channel identity, without byte wrapping or fallback selection.</param>
    /// <param name="outputDir">The preview-owned directory receiving <c>{stem}_chNN.wav</c>.</param>
    /// <param name="cancellationToken">Cancels source preparation, header validation, bounded decoding and publication.</param>
    /// <returns>The completed path after cursor retirement, or null for raw, malformed or absent-channel input.</returns>
    /// <exception cref="ArgumentNullException">The source is null.</exception>
    /// <exception cref="OperationCanceledException">The original request is canceled.</exception>
    /// <exception cref="ArgumentException">The existing PCM16 payload limit is exceeded.</exception>
    /// <exception cref="IOException">Original source, output or owned-resource retirement fails.</exception>
    /// <exception cref="UnauthorizedAccessException">The destination cannot be accessed.</exception>
    /// <remarks>Owns only its input cursor, optional Shared snapshot and output stage. The caller owns the completed
    /// WAV and must retain its directory until playback and independent waveform reads retire. Preparation still
    /// finishes decoding before playback begins; cancellation preserves any previously installed destination.</remarks>
    public static string? ExtractChannelToWav(AssetSource source, string stem, int channelNumber, string outputDir,
        CancellationToken cancellationToken = default)
    {
        return AudioSourceInput.Execute(source, input =>
            XaStreamConverter.ExtractChannelToWav(input, source.FileSystemPath, stem, channelNumber, outputDir,
                cancellationToken), cancellationToken);
    }

    public sealed record XaChannelInfo(
        int ChannelNumber,
        int SectorCount,
        int SampleRate,
        bool IsStereo,
        double DurationSeconds,
        int DataSize);
}
