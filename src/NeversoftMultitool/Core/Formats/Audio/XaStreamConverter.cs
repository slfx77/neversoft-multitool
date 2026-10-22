using System.Buffers.Binary;
using NeversoftMultitool.Core.BinaryIO;
using Slfx77.Multitool.Media.Files;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Streams XA conversion and selected-channel preparation through the existing complete-input discriminator.</summary>
internal static class XaStreamConverter
{
    /// <summary>Admits the complete borrowed range and publishes ascending XA channels or the original raw fallback.</summary>
    /// <param name="input">The borrowed readable, seekable zero-based input supplied by AudioSourceInput.</param>
    /// <param name="protectedSourcePath">The original physical input protected by the existing output transaction.</param>
    /// <param name="stem">The existing planned output stem.</param>
    /// <param name="outputDir">The destination directory for the legacy output layout.</param>
    /// <param name="cancellationToken">Checked at each bounded read, decode, write and publication boundary.</param>
    /// <returns>The legacy conversion result, including a zero partial count on an ordinary failure.</returns>
    /// <exception cref="OperationCanceledException">The request is canceled with its original token.</exception>
    /// <exception cref="Exception">An owned writer or stage cannot retire and retains its existing retirement marker.</exception>
    /// <remarks>AudioSourceInput restores original source failures outside ordinary codec/output normalization.
    /// Earlier committed channels remain installed after a later failure; only the current stage is discarded.</remarks>
    internal static AudioConvertResult ConvertToWav(Stream input, string? protectedSourcePath, string stem,
        string outputDir, CancellationToken cancellationToken)
        => ConvertCore(input, stem, outputDir,
            (destination, rate, channels, samples, writeSamples, token) =>
                WriteWave(destination, protectedSourcePath, rate, channels, samples, writeSamples, token), cancellationToken);

    /// <summary>Runs the original physical WAV policy over a completed capture without collecting encoded or PCM arrays.</summary>
    /// <param name="input">The completed zero-based Shared snapshot, borrowed after its original input has closed.</param>
    /// <param name="stem">The original physical basename.</param><param name="outputDir">The legacy output directory.</param>
    /// <returns>The same ordinary error result or completed ascending-channel WAV count.</returns>
    /// <remarks>Each WAV is directly overwritten after its complete sample-size admission. Earlier channels remain
    /// after a later failure, and the current file may be partial. No source-alias rejection or transaction is added.
    /// Metadata is bounded to 256 channel identities; source access is at most one header scan plus one pass per channel.</remarks>
    internal static AudioConvertResult ConvertPhysicalToWav(Stream input, string stem, string outputDir)
        => ConvertCore(input, stem, outputDir, WriteDirectWave, CancellationToken.None);

    /// <summary>Shares original XA interpretation, channel ordering and decoding across the two existing output policies.</summary>
    /// <param name="input">The completely admitted borrowed seekable coordinates.</param>
    /// <param name="stem">The existing output stem.</param><param name="outputDir">The existing output directory.</param>
    /// <param name="writeWave">The route's synchronous writer, receiving the original per-channel metadata and sample producer.</param>
    /// <param name="cancellationToken">The original source request token or none for physical compatibility.</param>
    /// <returns>The legacy conversion result, preserving ordinary first-error normalization and completed-channel behavior.</returns>
    /// <remarks>Only output ownership differs between callers. Discrimination, first coding bytes, histories,
    /// ascending channel filenames, sample counts and raw fallback reuse the same implementation.</remarks>
    private static AudioConvertResult ConvertCore(Stream input, string stem, string outputDir,
        Action<string, int, int, long, Action<Stream>, CancellationToken> writeWave,
        CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var length = input.Length;
            var channels = ReadChannels(input, length, cancellationToken);
            if (channels is not null)
            {
                var multiple = channels.Count > 1;
                var directory = multiple ? Path.Combine(outputDir, stem) : outputDir;
                foreach (var (channel, description) in channels.OrderBy(pair => pair.Key))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var stereo = (description.Coding & 0x01) != 0;
                    var rate = (description.Coding & 0x04) != 0 ? 18900 : 37800;
                    var samples = checked(description.Sectors * XaDecoder.SamplesPerSector);
                    var name = multiple ? $"ch{channel:D2}.wav" : $"{stem}.wav";
                    writeWave(Path.Combine(directory, name), rate, stereo ? 2 : 1,
                        samples, output => WriteChannel(input, length, output, channel, stereo, cancellationToken),
                        cancellationToken);
                }

                return new AudioConvertResult { Success = true, SamplesWritten = channels.Count };
            }

            if (length < XaDecoder.SoundGroupSize || length % XaDecoder.SoundGroupSize != 0)
            {
                return new AudioConvertResult { ErrorMessage = "Unrecognized XA format" };
            }

            var rawSamples = checked(length / XaDecoder.SoundGroupSize * XaDecoder.SamplesPerSoundGroup);
            writeWave(Path.Combine(outputDir, stem + ".wav"), 37800, 2, rawSamples,
                output => WriteRaw(input, length, output, cancellationToken), cancellationToken);
            return new AudioConvertResult { Success = true, SamplesWritten = 1 };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception failure) when (!AudioProcessRetirement.HasRetirement(failure))
        {
            cancellationToken.ThrowIfCancellationRequested();
            return new AudioConvertResult { ErrorMessage = failure.Message };
        }
    }

    /// <summary>Publishes one selected sectored-XA channel using the existing bounded decoder and stage owner.</summary>
    /// <param name="input">The borrowed readable, seekable zero-based input supplied by AudioSourceInput.</param>
    /// <param name="protectedSourcePath">The original physical input protected from output replacement.</param>
    /// <param name="stem">The existing selected-channel output stem.</param>
    /// <param name="channelNumber">The exact integer channel identity; values outside a byte cannot match.</param>
    /// <param name="outputDir">The caller-owned preview directory.</param>
    /// <param name="cancellationToken">Cancels header admission, bounded decoding and final publication.</param>
    /// <returns>The completed WAV path, or null for raw, malformed or absent-channel input.</returns>
    /// <exception cref="OperationCanceledException">The original request is canceled.</exception>
    /// <exception cref="ArgumentException">The existing PCM16 payload limit is exceeded.</exception>
    /// <exception cref="Exception">Source access, output publication or retained retirement fails.</exception>
    /// <remarks>Unlike whole-file conversion, the legacy channel extractor does not normalize output failures.
    /// The completed WAV remains owned by the caller's preview directory and must outlive playback.</remarks>
    internal static string? ExtractChannelToWav(Stream input, string? protectedSourcePath, string stem,
        int channelNumber, string outputDir, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var length = input.Length;
        var channels = ReadChannels(input, length, cancellationToken);
        if (channels is null || channelNumber is < byte.MinValue or > byte.MaxValue
            || !channels.TryGetValue((byte)channelNumber, out var description))
        {
            return null;
        }

        var channel = (byte)channelNumber;
        var stereo = (description.Coding & 0x01) != 0;
        var rate = (description.Coding & 0x04) != 0 ? 18900 : 37800;
        var samples = checked(description.Sectors * XaDecoder.SamplesPerSector);
        var destination = Path.Combine(outputDir, $"{stem}_ch{channelNumber:D2}.wav");
        WriteWave(destination, protectedSourcePath, rate, stereo ? 2 : 1, samples,
            output => WriteChannel(input, length, output, channel, stereo, cancellationToken), cancellationToken);
        return destination;
    }

    /// <summary>Reads every repeated subheader before accepting the original sectored-XA interpretation.</summary>
    /// <param name="input">The borrowed zero-based seekable input.</param>
    /// <param name="length">Its complete admitted extent.</param>
    /// <param name="cancellationToken">Cancels before or after each bounded header read.</param>
    /// <returns>Per-channel counts and first coding bytes, or null for the existing raw/unrecognized fallback.</returns>
    /// <exception cref="IOException">An original header cannot be read.</exception>
    /// <exception cref="OperationCanceledException">The request is canceled.</exception>
    internal static Dictionary<byte, (long Sectors, byte Coding)>? ReadChannels(Stream input, long length,
        CancellationToken cancellationToken)
    {
        if (length < XaDecoder.SubheaderSize || length % XaDecoder.SectorSize != 0)
        {
            return null;
        }

        var channels = new Dictionary<byte, (long Sectors, byte Coding)>();
        Span<byte> header = stackalloc byte[XaDecoder.SubheaderSize];
        for (long offset = 0; offset < length; offset += XaDecoder.SectorSize)
        {
            cancellationToken.ThrowIfCancellationRequested();
            input.Position = offset;
            input.ReadExactly(header);
            cancellationToken.ThrowIfCancellationRequested();
            var audio = (header[2] & XaDecoder.SubmodeAudio) != 0;
            if ((offset == 0 && !audio) || !header[..4].SequenceEqual(header[4..]))
            {
                return null;
            }

            if (audio)
            {
                var channel = header[1];
                channels[channel] = channels.TryGetValue(channel, out var existing)
                    ? (existing.Sectors + 1, existing.Coding)
                    : (1, header[3]);
            }
        }

        return channels;
    }

    /// <summary>Writes one channel through the existing staged output owner and exact PCM16 header writer.</summary>
    /// <param name="destination">The final legacy channel or raw filename.</param>
    /// <param name="protectedSourcePath">The physical source protected from output replacement.</param>
    /// <param name="sampleRate">The first coding byte's rate, or the legacy raw rate.</param>
    /// <param name="channels">One or two interleaved PCM channels.</param>
    /// <param name="samples">The complete interleaved sample count.</param>
    /// <param name="writeSamples">Synchronous decoder borrowing the stage after its WAV header.</param>
    /// <param name="cancellationToken">Cancels writing and final publication.</param>
    /// <exception cref="ArgumentException">The existing PCM16 byte-payload limit is exceeded.</exception>
    /// <exception cref="Exception">Reading, writing, publication or owned retirement fails.</exception>
    private static void WriteWave(string destination, string? protectedSourcePath, int sampleRate, int channels,
        long samples, Action<Stream> writeSamples, CancellationToken cancellationToken)
    {
        ValidateSampleCount(samples);

        TransactionalOutputFile.WriteTransactionallyOwned(destination, [protectedSourcePath], stage =>
            MediaOutputFileWriter.Write(stage, output =>
            {
                WavWriter.WritePcm16Header(output, sampleRate, channels, samples / channels);
                writeSamples(output);
            }, "XaStreamConverter.OutputCleanupFailure", cancellationToken), ".wav", cancellationToken);
    }

    /// <summary>Retains the existing exact PCM writer's complete byte limit before a WAV opens.</summary>
    /// <param name="samples">The admitted nonnegative interleaved sample count.</param>
    /// <exception cref="ArgumentException">The original runtime byte-payload limit is exceeded.</exception>
    private static void ValidateSampleCount(long samples)
    {
        var dataSize = checked(samples * sizeof(short));
        if (dataSize > Array.MaxLength)
        {
            throw new ArgumentException(
                $"PCM16 payload requires {dataSize} bytes, exceeding the runtime byte-array limit.", nameof(samples));
        }
    }

    /// <summary>Writes one physical compatibility WAV with the original direct overwrite and partial-file policy.</summary>
    /// <param name="destination">The same flat or per-channel output path selected by the shared orchestration.</param>
    /// <param name="sampleRate">The original raw rate or first matching sector's coding rate.</param>
    /// <param name="channels">The first coding byte's mono or stereo layout.</param>
    /// <param name="samples">The complete interleaved sample count, admitted before directory creation.</param>
    /// <param name="writeSamples">The existing bounded decoder borrowing this writer after its WAV header.</param>
    /// <param name="cancellationToken">None for public physical conversion; forwarded through bounded reads and writes.</param>
    /// <remarks>The fully captured original input has already closed, allowing output to replace that path.
    /// This writer does not introduce publication stages, source aliases or another decoder implementation.</remarks>
    private static void WriteDirectWave(string destination, int sampleRate, int channels, long samples,
        Action<Stream> writeSamples, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(destination);
        // Preserve format admission before the separate sample-byte limit and direct output creation.
        WavWriter.WritePcm16Header(Stream.Null, sampleRate, channels, 0);
        ValidateSampleCount(samples);
        var directory = Path.GetDirectoryName(destination);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }
        using var output = File.Create(destination);
        WavWriter.WritePcm16Header(output, sampleRate, channels, samples / channels);
        writeSamples(output);
    }

    /// <summary>Decodes matching sectors in source order with one retained predictor history and one sector buffer.</summary>
    /// <param name="input">The borrowed admitted source range.</param>
    /// <param name="length">The complete sectored extent.</param>
    /// <param name="output">The borrowed output stage following its WAV header.</param>
    /// <param name="channel">The original XA channel byte.</param>
    /// <param name="stereo">The first matching coding byte's channel layout.</param>
    /// <param name="cancellationToken">Cancels bounded reads, existing group decoding and PCM writes.</param>
    /// <exception cref="IOException">Source or output access fails.</exception>
    /// <exception cref="OperationCanceledException">The request is canceled.</exception>
    private static void WriteChannel(Stream input, long length, Stream output, byte channel, bool stereo,
        CancellationToken cancellationToken)
    {
        var sector = new byte[XaDecoder.SectorSize];
        var pcm = new byte[XaDecoder.SamplesPerSector * sizeof(short)];
        var samples = new List<short>(XaDecoder.SamplesPerSector);
        var history = new double[stereo ? 2 : 1, 2];
        for (long offset = 0; offset < length; offset += XaDecoder.SectorSize)
        {
            cancellationToken.ThrowIfCancellationRequested();
            input.Position = offset;
            input.ReadExactly(sector.AsSpan(0, XaDecoder.SubheaderSize));
            cancellationToken.ThrowIfCancellationRequested();
            if (sector[1] != channel || (sector[2] & XaDecoder.SubmodeAudio) == 0)
            {
                continue;
            }

            input.ReadExactly(sector.AsSpan(XaDecoder.SubheaderSize));
            cancellationToken.ThrowIfCancellationRequested();
            XaDecoder.DecodeSector(sector, history, stereo, samples, cancellationToken);
            WriteSamples(output, samples, pcm, cancellationToken);
        }
    }

    /// <summary>Streams the original raw stereo 37800 Hz interpretation through the unchanged sound-group kernel.</summary>
    /// <param name="input">The borrowed source, reset to the beginning of its complete range.</param>
    /// <param name="length">The admitted integral sound-group extent.</param>
    /// <param name="output">The borrowed WAV stage following its header.</param>
    /// <param name="cancellationToken">Cancels between group reads, decoding and writes.</param>
    /// <exception cref="IOException">Source or output access fails.</exception>
    /// <exception cref="OperationCanceledException">The request is canceled.</exception>
    private static void WriteRaw(Stream input, long length, Stream output, CancellationToken cancellationToken)
    {
        var group = new byte[XaDecoder.SoundGroupSize];
        var pcm = new byte[XaDecoder.SamplesPerSoundGroup * sizeof(short)];
        var samples = new List<short>(XaDecoder.SamplesPerSoundGroup);
        var history = new double[2, 2];
        input.Position = 0;
        for (long offset = 0; offset < length; offset += XaDecoder.SoundGroupSize)
        {
            cancellationToken.ThrowIfCancellationRequested();
            input.ReadExactly(group);
            cancellationToken.ThrowIfCancellationRequested();
            XaDecoder.DecodeSoundGroup(group, 0, history, true, samples);
            WriteSamples(output, samples, pcm, cancellationToken);
        }
    }

    /// <summary>Serializes one decoded window exactly and clears its reusable sample buffer.</summary>
    /// <param name="output">The caller-owned stage, left open.</param>
    /// <param name="samples">One decoded group or sector, cleared after its complete write.</param>
    /// <param name="pcm">The fixed buffer large enough for that window's signed samples.</param>
    /// <param name="cancellationToken">Cancels before and after the bounded PCM write.</param>
    /// <exception cref="IOException">The output rejects the sample write.</exception>
    /// <exception cref="OperationCanceledException">The request is canceled.</exception>
    private static void WriteSamples(Stream output, List<short> samples, byte[] pcm,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        for (var index = 0; index < samples.Count; index++)
        {
            BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(index * sizeof(short), sizeof(short)), samples[index]);
        }

        output.Write(pcm.AsSpan(0, samples.Count * sizeof(short)));
        cancellationToken.ThrowIfCancellationRequested();
        samples.Clear();
    }
}
