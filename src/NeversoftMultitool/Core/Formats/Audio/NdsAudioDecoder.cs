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
    public static AudioConvertResult ConvertToWav(string inputPath, string outputDir)
    {
        try
        {
            return ConvertToWav(
                File.ReadAllBytes(inputPath),
                Path.GetFileNameWithoutExtension(inputPath),
                outputDir);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new AudioConvertResult { ErrorMessage = ex.Message };
        }
    }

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

    /// <summary>Converts an unprepared HWAS source without retaining its complete encoded or decoded soundtrack.</summary>
    /// <param name="source">Borrowed original asset whose source and archive leases remain owned by the caller.</param>
    /// <param name="stem">The unchanged planned output stem.</param>
    /// <param name="outputDir">The existing destination directory.</param>
    /// <param name="cancellationToken">The original preparation, decoding and publication token.</param>
    /// <returns>The existing success, empty/foreign skip or codec/output failure result.</returns>
    /// <exception cref="OperationCanceledException">The original job is canceled.</exception>
    /// <exception cref="IOException">Original source access or retained output/input retirement fails.</exception>
    /// <remarks>Uses the existing bounded seekable snapshot for forward-only inputs. Positive STRM/SWAV content keeps
    /// its legacy compatibility decoder, including its whole-payload allocation; this path qualifies HWAS bounds only.
    /// Prepared bytes retain their existing route. Successful HWAS output is published only after all PCM is written.</remarks>
    internal static AudioConvertResult ConvertHwasSourceToWav(AssetSource source, string stem, string outputDir,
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
                if (StrmFile.IsStrm(prefix[..prefixLength]) || SwavFile.IsSwav(prefix[..prefixLength]))
                {
                    input.Position = 0;
                    var compatible = new byte[checked((int)input.Length)];
                    input.ReadExactly(compatible);
                    cancellationToken.ThrowIfCancellationRequested();
                    return ConvertToWav(compatible, stem, outputDir);
                }
                if (!HwasStream.IsHwas(prefix[..prefixLength]))
                {
                    return new AudioConvertResult
                    {
                        Skipped = true,
                        ErrorMessage = "Not a Nitro SWAV or STRM wave, or a .hwas stream"
                    };
                }

                var header = HwasStream.ParseHeader(prefix, input.Length);
                if (header.DataBytes == 0)
                {
                    return new AudioConvertResult { Skipped = true, ErrorMessage = "Wave carries no samples" };
                }
                ValidatePcm16SampleCount((long)header.DataBytes * 2);

                var destination = Path.Combine(outputDir, stem + ".wav");
                TransactionalOutputFile.WriteTransactionallyOwned(destination, [source.FileSystemPath], stage =>
                    MediaOutputFileWriter.Write(stage, writer =>
                    {
                        WavWriter.WritePcm16Header(writer, header.SampleRate, header.Channels,
                            (long)header.DataBytes * 2 / header.Channels);
                        HwasStream.WritePcm16(input, writer, header.BlockSize, header.DataBytes, cancellationToken);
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

    /// <summary>Retains the existing exact-PCM writer's byte-payload limit without allocating that payload.</summary>
    /// <param name="samples">The admitted nonnegative interleaved sample count, twice the HWAS audio-bearing bytes.</param>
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
