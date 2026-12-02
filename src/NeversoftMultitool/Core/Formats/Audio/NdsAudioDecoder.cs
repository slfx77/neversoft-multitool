using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Nds;
using Slfx77.Multitool.Media.Files;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>
///     Converts the DS carts' wave formats to WAV: the two Nintendo Nitro SDK ones,
///     <see cref="SwavFile" /> (1,405 sound effects inside the GOB container) and
///     <see cref="StrmFile" /> (American Sk8land's 30-track, 62-minute soundtrack
///     inside <c>sound_stream.sdat</c>) — plus the studio's own
///     <see cref="HwasStream" />, which carries the Downhill Jam and Proving Ground
///     soundtracks, 86 minutes across 35 files. The Nitro pair are wave type 2,
///     Nintendo IMA-ADPCM (<see cref="NitroAdpcm" />), across the whole corpus; PCM8
///     and PCM16 are implemented because the formats allow them, not because a
///     shipped file uses them.
/// </summary>
public static class NdsAudioDecoder
{
    /// <summary>Converts a fully captured physical DS wave without complete encoded or decoded arrays.</summary>
    /// <param name="inputPath">The original input, fully read and closed before decoder or output admission.</param>
    /// <param name="outputDir">The existing direct-overwrite destination, including the original input path.</param>
    /// <returns>The existing success, empty/foreign skip or ordinary codec/output failure result.</returns>
    /// <remarks>Existing bounded decoders validate the complete captured wave into Stream.Null before output opens.
    /// Temporary disk grows with encoded input, and decoding runs twice to preserve pre-output codec failures.
    /// The path API's ordinary input error filter remains distinct from the byte decoder's error filter.</remarks>
    public static AudioConvertResult ConvertToWav(string inputPath, string outputDir)
        => PhysicalWaveConversion.Execute(inputPath,
            input => ConvertCapturedToWav(input, Path.GetFileNameWithoutExtension(inputPath), outputDir),
            static failure => failure is IOException or UnauthorizedAccessException);

    public static AudioConvertResult ConvertToWav(byte[] data, string stem, string outputDir)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(stem) || stem.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                return new AudioConvertResult { ErrorMessage = "Output stem must be a plain file-name stem." };
            }

            short[] samples;
            int sampleRate;
            int channels;

            if (StrmFile.IsStrm(data))
            {
                var strm = StrmFile.Parse(data);
                samples = strm.Decode();
                sampleRate = strm.SampleRate;
                channels = strm.Channels;
            }
            else if (SwavFile.IsSwav(data))
            {
                var swav = SwavFile.Parse(data);
                samples = swav.Decode();
                sampleRate = swav.SampleRate;
                channels = 1;
            }
            else if (HwasStream.IsHwas(data))
            {
                var hwas = HwasStream.Parse(data);
                samples = hwas.Decode();
                sampleRate = hwas.SampleRate;
                channels = hwas.Channels;
            }
            else
            {
                return new AudioConvertResult
                {
                    Skipped = true,
                    ErrorMessage = "Not a Nitro SWAV or STRM wave, or a .hwas stream"
                };
            }

            if (samples.Length == 0)
            {
                return new AudioConvertResult { Skipped = true, ErrorMessage = "Wave carries no samples" };
            }

            Directory.CreateDirectory(outputDir);
            WavWriter.WritePcm16(Path.Combine(outputDir, stem + ".wav"), sampleRate, channels, samples);
            return new AudioConvertResult { Success = true, SamplesWritten = 1 };
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or ArgumentException
                                       or OverflowException or UnauthorizedAccessException)
        {
            return new AudioConvertResult { ErrorMessage = ex.Message };
        }
    }

    /// <summary>Runs the original DS format selection and direct output policy over a complete physical snapshot.</summary>
    /// <param name="input">The completed zero-based snapshot, borrowed after its original input has closed.</param>
    /// <param name="stem">The original filename-derived output stem.</param>
    /// <param name="outputDir">The original direct WAV destination.</param>
    /// <returns>The byte API's existing format, empty, error or one-file success result.</returns>
    /// <remarks>The first bounded pass validates every codec block before an existing destination can be truncated.
    /// A later temporary-read or output failure may leave the current direct WAV partial. Existing source-based
    /// conversion remains transactional and prepared byte conversion remains unchanged.</remarks>
    private static AudioConvertResult ConvertCapturedToWav(Stream input, string stem, string outputDir)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(stem) || stem.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                return new AudioConvertResult { ErrorMessage = "Output stem must be a plain file-name stem." };
            }

            Span<byte> prefix = stackalloc byte[512];
            var prefixLength = (int)Math.Min(input.Length, prefix.Length);
            input.ReadExactly(prefix[..prefixLength]);
            var media = ReadNdsSource(input, prefix[..prefixLength], CancellationToken.None);
            if (media is null)
            {
                return new AudioConvertResult
                {
                    Skipped = true,
                    ErrorMessage = "Not a Nitro SWAV or STRM wave, or a .hwas stream"
                };
            }

            var descriptor = media.Value;
            ValidatePcm16SampleCount(descriptor.Frames * descriptor.Channels);
            descriptor.WritePcm(Stream.Null);
            if (descriptor.Frames == 0)
            {
                return new AudioConvertResult { Skipped = true, ErrorMessage = "Wave carries no samples" };
            }
            Directory.CreateDirectory(outputDir);
            using var output = File.Create(Path.Combine(outputDir, stem + ".wav"));
            WavWriter.WritePcm16Header(output, descriptor.SampleRate, descriptor.Channels, descriptor.Frames);
            descriptor.WritePcm(output);
            return new AudioConvertResult { Success = true, SamplesWritten = 1 };
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or ArgumentException
                                       or OverflowException or UnauthorizedAccessException)
        {
            return new AudioConvertResult { ErrorMessage = ex.Message };
        }
    }

    /// <summary>Converts an unprepared NDS wave source without retaining its complete encoded or decoded soundtrack.</summary>
    /// <param name="source">Borrowed original asset whose source and archive leases remain owned by the caller.</param>
    /// <param name="stem">The unchanged planned output stem.</param>
    /// <param name="outputDir">The existing destination directory.</param>
    /// <param name="cancellationToken">The original preparation, decoding and publication token.</param>
    /// <returns>The existing success, empty/foreign skip or codec/output failure result.</returns>
    /// <exception cref="OperationCanceledException">The original job is canceled.</exception>
    /// <exception cref="IOException">Original source access or retained output/input retirement fails.</exception>
    /// <remarks>Uses the existing bounded seekable snapshot for forward-only inputs and retains content-based
    /// STRM/SWAV/HWAS dispatch. Prepared bytes retain their existing route. Complete PCM is published transactionally;
    /// looping metadata does not synthesize repetitions or add a WAV sampler loop.</remarks>
    internal static AudioConvertResult ConvertNdsSourceToWav(AssetSource source, string stem, string outputDir,
        CancellationToken cancellationToken = default)
    {
        return AudioSourceInput.Execute(source, input =>
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (string.IsNullOrWhiteSpace(stem) || stem.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                {
                    return new AudioConvertResult { ErrorMessage = "Output stem must be a plain file-name stem." };
                }

                Span<byte> prefix = stackalloc byte[512];
                var prefixLength = (int)Math.Min(input.Length, prefix.Length);
                input.ReadExactly(prefix[..prefixLength]);
                cancellationToken.ThrowIfCancellationRequested();
                var media = ReadNdsSource(input, prefix[..prefixLength], cancellationToken);
                if (media is null)
                {
                    return new AudioConvertResult
                    {
                        Skipped = true,
                        ErrorMessage = "Not a Nitro SWAV or STRM wave, or a .hwas stream"
                    };
                }
                var descriptor = media.Value;
                if (descriptor.Frames == 0)
                {
                    return new AudioConvertResult { Skipped = true, ErrorMessage = "Wave carries no samples" };
                }
                ValidatePcm16SampleCount(descriptor.Frames * descriptor.Channels);

                var destination = Path.Combine(outputDir, stem + ".wav");
                var sourcePath = (source as ArchiveAssetSource)?.Backend.ArchivePath ?? source.FileSystemPath;
                TransactionalOutputFile.WriteTransactionallyOwned(destination, [sourcePath], stage =>
                    MediaOutputFileWriter.Write(stage, writer =>
                    {
                        WavWriter.WritePcm16Header(writer, descriptor.SampleRate, descriptor.Channels, descriptor.Frames);
                        descriptor.WritePcm(writer);
                    }, "NdsAudioDecoder.OutputCleanupFailure", cancellationToken), ".wav", cancellationToken);
                return new AudioConvertResult { Success = true, SamplesWritten = 1 };
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception failure) when ((failure is InvalidDataException or IOException or ArgumentException
                                                 or OverflowException or UnauthorizedAccessException)
                                                && !AudioProcessRetirement.HasRetirement(failure))
            {
                cancellationToken.ThrowIfCancellationRequested();
                return new AudioConvertResult { ErrorMessage = failure.Message };
            }
        }, cancellationToken);
    }

    /// <summary>Prepares the original content-based interpretation and a bounded PCM producer over the borrowed input.</summary>
    /// <param name="input">The retained seekable original or snapshot, currently after the bounded detection prefix.</param>
    /// <param name="prefix">At most 512 original bytes used only for the existing content gates.</param>
    /// <param name="cancellationToken">The original metadata and later PCM-production token.</param>
    /// <returns>Source rate, channels, frame count and producer; null preserves the existing foreign-content skip.</returns>
    /// <exception cref="InvalidDataException">The original container geometry or decoded extent is invalid.</exception>
    /// <exception cref="ArgumentException">An accepted zero-frame STRM still has an invalid later block start.</exception>
    /// <exception cref="IOException">Metadata access fails.</exception>
    /// <exception cref="OperationCanceledException">The original request is canceled.</exception>
    private static (int SampleRate, int Channels, long Frames, Action<Stream> WritePcm)? ReadNdsSource(
        Stream input, ReadOnlySpan<byte> prefix, CancellationToken cancellationToken)
    {
        if (StrmFile.IsStrm(prefix))
        {
            input.Position = 0;
            var header = StrmFile.ReadHeader(input, cancellationToken);
            if ((long)header.SampleCount * header.Channels > int.MaxValue)
            {
                throw new InvalidDataException("STRM is too long to decode into a single buffer.");
            }
            if (header.SampleCount == 0)
            {
                StrmFile.WritePcm16(input, Stream.Null, header, cancellationToken);
            }
            return (header.SampleRate, header.Channels, header.SampleCount,
                writer => StrmFile.WritePcm16(input, writer, header, cancellationToken));
        }
        if (SwavFile.IsSwav(prefix))
        {
            input.Position = 0;
            var header = SwavFile.ReadHeader(input, cancellationToken);
            return (header.SampleRate, 1, header.SampleCount,
                writer => SwavFile.WritePcm16(input, writer, header, cancellationToken));
        }
        if (HwasStream.IsHwas(prefix))
        {
            var header = HwasStream.ParseHeader(prefix, input.Length);
            var dataOffset = prefix.Length;
            return (header.SampleRate, header.Channels, (long)header.DataBytes * 2 / header.Channels,
                writer =>
                {
                    input.Position = dataOffset;
                    HwasStream.WritePcm16(input, writer, header.BlockSize, header.DataBytes, cancellationToken);
                });
        }
        return null;
    }

    /// <summary>Retains the existing exact-PCM writer's byte-payload limit without allocating that payload.</summary>
    /// <param name="samples">The admitted nonnegative interleaved sample count derived from the selected NDS container.</param>
    /// <exception cref="ArgumentException">The PCM16 payload exceeds the writer's existing runtime byte-array limit.</exception>
    private static void ValidatePcm16SampleCount(long samples)
    {
        var pcmBytes = samples * sizeof(short);
        if (pcmBytes > Array.MaxLength)
        {
            throw new ArgumentException(
                $"PCM16 payload requires {pcmBytes} bytes, exceeding the runtime byte-array limit.", nameof(samples));
        }
    }

    /// <summary>Reads the existing NDS duration metadata without retaining a complete encoded or decoded wave.</summary>
    /// <param name="source">Borrowed asset whose source and archive leases remain owned by the caller.</param>
    /// <param name="cancellationToken">Cancels opening, snapshot preparation and bounded header reads.</param>
    /// <returns>The byte probe's content-based STRM, HWAS or SWAV metadata, or null for foreign or invalid content.</returns>
    /// <exception cref="ArgumentNullException">The source is null.</exception>
    /// <exception cref="OperationCanceledException">The original request is canceled.</exception>
    /// <exception cref="IOException">Original source access, snapshot preparation or owned-input retirement fails.</exception>
    /// <remarks>Seekable inputs expose their remaining range without a payload copy. Forward-only inputs use the
    /// existing owning seekable snapshot. Only header validation is performed: PCM output limits and decode-only
    /// block checks do not restrict metadata. Original source failures retain their identity even when their type
    /// would ordinarily be normalized by the byte probe; failed retirement retains the existing retryable owner.</remarks>
    internal static NdsAudioProbeResult? ProbeSource(AssetSource source, CancellationToken cancellationToken = default)
    {
        return AudioSourceInput.Execute<NdsAudioProbeResult?>(source, input =>
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                Span<byte> prefix = stackalloc byte[512];
                var prefixLength = (int)Math.Min(input.Length, prefix.Length);
                input.ReadExactly(prefix[..prefixLength]);
                cancellationToken.ThrowIfCancellationRequested();

                if (StrmFile.IsStrm(prefix[..prefixLength]))
                {
                    var header = StrmFile.ReadHeader(input, cancellationToken);
                    return new NdsAudioProbeResult(header.SampleRate, header.Channels,
                        header.SampleRate > 0 ? (double)header.SampleCount / header.SampleRate : 0, "STRM");
                }

                if (HwasStream.IsHwas(prefix[..prefixLength]))
                {
                    var header = HwasStream.ParseHeader(prefix[..prefixLength], input.Length);
                    // Preserve the byte probe's original signed sample-count arithmetic.
                    var samples = unchecked(header.DataBytes * 2);
                    return new NdsAudioProbeResult(header.SampleRate, header.Channels,
                        header.SampleRate > 0 && header.Channels > 0
                            ? (double)samples / header.Channels / header.SampleRate : 0, "HWAS");
                }

                if (SwavFile.IsSwav(prefix[..prefixLength]))
                {
                    var header = SwavFile.ReadHeader(input, cancellationToken);
                    var samples = header.WaveType switch
                    {
                        NitroWaveType.Pcm8 => header.PayloadBytes,
                        NitroWaveType.Pcm16 => header.PayloadBytes / 2,
                        _ => NitroAdpcm.SampleCount(header.PayloadBytes)
                    };
                    return new NdsAudioProbeResult(header.SampleRate, 1,
                        header.SampleRate > 0 ? (double)samples / header.SampleRate : 0, "SWAV");
                }
            }
            catch (Exception failure) when (failure is InvalidDataException or OverflowException)
            {
                return null;
            }

            return null;
        }, cancellationToken);
    }

    /// <summary>Header-only probe for the tab's duration column, with no decode.</summary>
    public static NdsAudioProbeResult? Probe(byte[] data)
    {
        try
        {
            if (StrmFile.IsStrm(data))
            {
                var strm = StrmFile.Parse(data);
                return new NdsAudioProbeResult(strm.SampleRate, strm.Channels, strm.DurationSeconds, "STRM");
            }

            if (HwasStream.IsHwas(data))
            {
                var hwas = HwasStream.Parse(data);
                return new NdsAudioProbeResult(
                    hwas.SampleRate, hwas.Channels, hwas.DurationSeconds, "HWAS");
            }

            if (SwavFile.IsSwav(data))
            {
                var swav = SwavFile.Parse(data);
                var samples = swav.WaveType switch
                {
                    NitroWaveType.Pcm8 => swav.Payload.Length,
                    NitroWaveType.Pcm16 => swav.Payload.Length / 2,
                    _ => NitroAdpcm.SampleCount(swav.Payload.Length)
                };
                return new NdsAudioProbeResult(
                    swav.SampleRate, 1, swav.SampleRate > 0 ? (double)samples / swav.SampleRate : 0, "SWAV");
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or OverflowException)
        {
            return null;
        }

        return null;
    }
}
