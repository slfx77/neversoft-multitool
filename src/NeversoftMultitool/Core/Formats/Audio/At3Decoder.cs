using NeversoftMultitool.Core.BinaryIO;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>
///     Converts Sony ATRAC3 / ATRAC3plus <c>.at3</c> sounds to WAV by handing
///     them to ffmpeg, which carries native <c>atrac3</c> and <c>atrac3p</c>
///     decoders.
/// </summary>
/// <remarks>
///     The PSP builds ship 12,122 of these (1.4 GiB, ~25 hours), as RIFF/WAVE
///     containers whose <c>fmt </c> tag is 0xFFFE (WAVE_FORMAT_EXTENSIBLE); the
///     retained corpus-header gate requires all 12,122 RIFF sizes to be exact
///     and each data chunk to end at EOF. Separate real-conversion regressions
///     cover one mono and one stereo fixture from each of the three builds,
///     including decoded frame counts against their <c>fact</c> chunks. That
///     bounded conversion gate is not an exhaustive 12,122-file decode sweep.
///     Conversion stages its output and validates PCM16 data against the
///     authored rate/channels before replacing an existing destination.
///     This is a shell-out rather than a native decoder because ATRAC3 is a
///     licensed Sony codec with a large decoder; ffmpeg is already a hard
///     dependency of the video path and of VID1 audio.
/// </remarks>
public static class At3Decoder
{
    /// <summary>True when the bytes are a RIFF/WAVE container (the .at3 shape).</summary>
    public static bool IsAt3(ReadOnlySpan<byte> data)
    {
        return data.Length >= 12
               && data[0] == 'R' && data[1] == 'I' && data[2] == 'F' && data[3] == 'F'
               && data[8] == 'W' && data[9] == 'A' && data[10] == 'V' && data[11] == 'E';
    }

    public static AudioConvertResult ConvertToWav(
        string inputPath, string outputDir, CancellationToken cancellationToken = default)
    {
        return ConvertToWav(inputPath, Path.GetFileNameWithoutExtension(inputPath), outputDir, cancellationToken);
    }

    public static AudioConvertResult ConvertToWav(
        string inputPath, string stem, string outputDir, CancellationToken cancellationToken = default)
    {
        return ConvertToWav(inputPath, stem, outputDir, null, cancellationToken);
    }

    internal static AudioConvertResult ConvertToWav(
        string inputPath, string stem, string outputDir, AudioPcmTranscoder? transcoder,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            using var source = File.OpenRead(inputPath);
            var playback = At3RiffPlaybackWindow.Read(source, cancellationToken);
            RiffWaveInfo wave = default;
            if (playback == null)
            {
                // Preserve the existing bounded probe for other codecs. The
                // recognized profile's streaming reader has no 8 KiB limit
                // on well-formed metadata preceding its encoded data.
                var header = ReadHeader(source);
                if (!IsAt3(header))
                {
                    return NotAt3();
                }

                if (!TryReadLayout(header, out wave))
                {
                    return InvalidLayout();
                }
            }

            // The container gate also accepts a RIFF input named .wav. Never
            // publish over that source, including aliases containing '..'.
            var comparison = OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal;
            if (string.Equals(
                    Path.GetFullPath(inputPath),
                    Path.GetFullPath(Path.Combine(outputDir, stem + ".wav")),
                    comparison))
            {
                return new AudioConvertResult
                {
                    ErrorMessage = "Output WAV path must not overwrite the source input"
                };
            }

            return StrictFfmpegAudioConverter.ConvertPath(
                inputPath, stem, outputDir,
                playback?.SampleRate ?? wave.SampleRate, playback?.Channels ?? wave.Channels, "ATRAC",
                playback?.WrapTranscoder(transcoder ?? StrictFfmpegAudioConverter.RunFfmpegWithXError)
                ?? transcoder, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return new AudioConvertResult { ErrorMessage = ex.Message };
        }
    }

    /// <summary>
    ///     Archive-backed variant. ffmpeg needs a seekable input, so the bytes
    ///     are staged to a temp file rather than piped.
    /// </summary>
    public static AudioConvertResult ConvertToWav(
        byte[] data, string stem, string outputDir, CancellationToken cancellationToken = default)
    {
        return ConvertToWav(data, stem, outputDir, null, cancellationToken);
    }

    internal static AudioConvertResult ConvertToWav(
        byte[] data, string stem, string outputDir, AudioPcmTranscoder? transcoder,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsAt3(data))
        {
            return NotAt3();
        }

        try
        {
            using var source = new MemoryStream(data, false);
            var playback = At3RiffPlaybackWindow.Read(source, cancellationToken);
            RiffWaveInfo wave = default;
            if (playback == null && !TryReadLayout(data, out wave))
            {
                return InvalidLayout();
            }

            // SamplesWritten counts WAV files, not per-channel PCM frames.
            return StrictFfmpegAudioConverter.ConvertBytes(
                data, ".at3", stem, outputDir,
                playback?.SampleRate ?? wave.SampleRate, playback?.Channels ?? wave.Channels, "ATRAC",
                playback?.WrapTranscoder(transcoder ?? StrictFfmpegAudioConverter.RunFfmpegWithXError)
                ?? transcoder, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return new AudioConvertResult { ErrorMessage = ex.Message };
        }
    }

    private static bool TryReadLayout(ReadOnlySpan<byte> data, out RiffWaveInfo wave)
    {
        // Use authored layout fields, not a codec/rate/channel allowlist.
        // ffmpeg remains responsible for recognizing and decoding the codec.
        return RiffWaveReader.TryRead(data, out wave)
               && wave.SampleRate > 0 && wave.Channels > 0 && wave.DataLength > 0;
    }

    private static byte[] ReadHeader(Stream stream)
    {
        stream.Position = 0;
        var header = new byte[(int)Math.Min(stream.Length, RiffWaveReader.HeaderProbeBytes)];
        stream.ReadExactly(header);
        return header;
    }

    private static AudioConvertResult NotAt3()
    {
        return new AudioConvertResult
        {
            Skipped = true,
            ErrorMessage = "Not a RIFF/WAVE ATRAC3 container"
        };
    }

    private static AudioConvertResult InvalidLayout()
    {
        return new AudioConvertResult
        {
            ErrorMessage = "RIFF/WAVE ATRAC container has no valid authored sample rate, channel count, or audio data"
        };
    }
}
