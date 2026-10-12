using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.ExceptionServices;
using Slfx77.Multitool.Core.IO;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Processes;
using NeversoftMultitool.Core.Formats.Video;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Content-based mobile stream routing, including misleading DAT and VAG names.</summary>
internal static class MobileAudioFormatSupport
{
    public static bool NeedsContentProbe(string path)
    {
        return Path.GetExtension(path).ToLowerInvariant()
                   is ".dat" or ".vag" or ".kvag" or ".ogg" or ".amr" or ".mp3" or ".ott" or ".mid" or ".midi" or ".mmf"
                   or ".smaf"
               || ZodiacSoundBank.HasSupportedFileName(path);
    }

    /// <summary>Reads only a bounded discriminator for KVAG and ordinary VAG candidates, retaining competing mobile classification.</summary>
    /// <param name="path">The original physical candidate whose filename and magic determine routing.</param>
    /// <param name="isCompletePayload">True for the original complete-byte fallback; false when only a discriminator was read.</param>
    /// <param name="cancellationToken">Cancels prefix access and admission to the legacy full read.</param>
    /// <returns>At most six discriminator bytes for streamed candidates, otherwise the existing complete payload.</returns>
    /// <exception cref="IOException">Original file access or owned prefix-cursor retirement fails.</exception>
    /// <exception cref="OperationCanceledException">The caller cancels inspection.</exception>
    /// <remarks>KVAG magic keeps its original precedence except for filename-selected Zodiac banks.
    /// VAG candidates with competing mobile signatures retain their original full classification; no prefix is
    /// passed to a decoder as a complete payload. Other mobile formats keep the existing byte-read boundary.</remarks>
    internal static byte[] ReadContentProbeData(string path, out bool isCompletePayload,
        CancellationToken cancellationToken = default)
    {
        return ReadContentProbeData(new FileSystemAssetSource(path), out isCompletePayload, cancellationToken);
    }

    /// <summary>Reads a bounded discriminator from one original occurrence while preserving complete mobile-format admission.</summary>
    /// <param name="source">The borrowed physical or archived occurrence retained by its caller.</param>
    /// <param name="isCompletePayload">Whether the returned bytes contain the complete original payload.</param>
    /// <param name="cancellationToken">Cancels owned preparation, prefix reads and admission to the existing fallback.</param>
    /// <returns>At most six discriminator bytes for ordinary VAG/KVAG, otherwise the existing complete original bytes.</returns>
    /// <exception cref="ArgumentNullException">The source is null.</exception>
    /// <exception cref="IOException">Original access or retained input retirement fails.</exception>
    /// <exception cref="OperationCanceledException">The caller cancels inspection.</exception>
    /// <remarks>Forward-only prefix inputs use the existing bounded snapshot; sources with only ReadBytes retain their
    /// compatibility buffering. The caller retains the archive or source lease until any failed retirement drains.</remarks>
    internal static byte[] ReadContentProbeData(AssetSource source, out bool isCompletePayload,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        cancellationToken.ThrowIfCancellationRequested();
        var path = source.FileSystemPath ?? source.EntryName;
        if (!ZodiacSoundBank.HasSupportedFileName(path))
        {
            var prefix = AudioSourceInput.Execute(source, input =>
            {
                var bytes = new byte[(int)Math.Min(input.Length, 6)];
                input.ReadExactly(bytes);
                cancellationToken.ThrowIfCancellationRequested();
                return bytes;
            }, cancellationToken);
            var extension = Path.GetExtension(path);
            if (KvagAudio.HasMagic(prefix) ||
                (extension.Equals(".vag", StringComparison.OrdinalIgnoreCase) ||
                 extension.Equals(".kvag", StringComparison.OrdinalIgnoreCase)) && !HasCompetingMobilePrefix(prefix))
            {
                isCompletePayload = false;
                return prefix;
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
        isCompletePayload = true;
        var data = source.ReadBytes();
        cancellationToken.ThrowIfCancellationRequested();
        return data;
    }

    /// <summary>Retains the original full parser for mobile signatures that can compete with raw VAG bytes.</summary>
    /// <param name="prefix">At most the first six bytes, enough for the existing mobile magic checks.</param>
    /// <returns>Whether classification still requires one of the original mobile routes.</returns>
    private static bool HasCompetingMobilePrefix(ReadOnlySpan<byte> prefix)
    {
        return NokiaOtaAudio.HasMagic(prefix) || StandardMidiFile.HasMagic(prefix) || SmafFile.HasMagic(prefix) ||
            prefix.StartsWith("OggS"u8) || prefix.StartsWith("#!AMR"u8) ||
            prefix.Length > 1 && prefix[0] == 0xff && (prefix[1] & 0xe0) == 0xe0;
    }

    public static Info? Probe(string path)
    {
        try
        {
            if (!File.Exists(path) || new FileInfo(path).Length > 64 * 1024 * 1024)
            {
                return null;
            }

            var source = new FileSystemAssetSource(path);
            var data = ReadContentProbeData(source, out var completePayload);
            if (completePayload)
            {
                return Probe(data);
            }
            return KvagAudio.ProbeSource(source) is { } kvag
                ? new Info("KVAG", kvag.SampleRate, kvag.Channels, kvag.SampleFrames)
                : null;
        }
        catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException)
                                   && AudioSourceInput.GetRetirement(ex) is null)
        {
            return null;
        }
    }

    public static Info? Probe(ReadOnlySpan<byte> data)
    {
        if (data.Length > 64 * 1024 * 1024)
        {
            return null;
        }

        if (SmafFile.HasMagic(data))
        {
            try
            {
                var score = SmafFile.Parse(data);
                SmafPortableFmRenderer.Validate(score);
                return new Info("SMAF", SmafPortableFmRenderer.SampleRate, 2, score.DurationMilliseconds * 48L);
            }
            catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or ArgumentException
                                           or OverflowException)
            {
                return null;
            }
        }

        if (StandardMidiFile.HasMagic(data))
        {
            try
            {
                var midi = StandardMidiFile.Parse(data);
                var sequence = FluidSynthMidiRenderer.Validate(midi, null);
                return new Info("MIDI", FluidSynthMidiRenderer.SampleRate, 2,
                    midi.Timelines[sequence].Duration.FloorFrames(FluidSynthMidiRenderer.SampleRate));
            }
            catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or ArgumentException
                                           or OverflowException)
            {
                return null;
            }
        }

        if (NokiaOtaAudio.HasMagic(data))
        {
            return NokiaOtaAudio.Probe(data) is { } ota
                ? new Info("OTA", NokiaOtaAudio.SampleRate, 1, ota.FrameCount)
                : null;
        }

        if (KvagAudio.Probe(data) is { } kvag)
        {
            return new Info("KVAG", kvag.SampleRate, kvag.Channels, kvag.SampleFrames);
        }

        if (data.StartsWith("OggS"u8))
        {
            return ProbeVorbis(data);
        }

        if (data.StartsWith("#!AMR"u8))
        {
            return ProbeAmr(data);
        }

        if (data.Length > 1 && data[0] == 0xff && (data[1] & 0xe0) == 0xe0)
        {
            return ProbeMp3(data);
        }

        return null;
    }

    private static Info? ProbeMp3(ReadOnlySpan<byte> data)
    {
        if (LatePlatformAudio.ProbeMpegLayer3(data) is { } complete)
        {
            return Mp3Info(complete, 0, data.Length, 0);
        }

        // One THDJ carrier begins with a fragment shorter than its first declared
        // MPEG frame, followed by a complete stream and zero padding. Search only
        // inside that first frame; never skip an entire frame or an interior error.
        // The shared strict MPEG parser remains the final content gate.
        var firstLength = MpegFrameLength(data, true);
        if (firstLength == 0 || firstLength > data.Length)
        {
            return null;
        }

        for (var start = 0; start < Math.Min(firstLength, data.Length - 2); start++)
        {
            if (start > 0 && !data.Slice(start, 3).SequenceEqual(data[..3]))
            {
                continue;
            }

            var end = start;
            while (end < data.Length)
            {
                var size = MpegFrameLength(data[end..]);
                if (size == 0 || size > data.Length - end)
                {
                    break;
                }

                end += size;
            }

            var padding = data.Length - end;
            if (padding is < 1 or > 4096 || data[end..].IndexOfAnyExcept((byte)0) >= 0)
            {
                continue;
            }

            if (LatePlatformAudio.ProbeMpegLayer3(data[start..end]) is { } stream)
            {
                return Mp3Info(stream, start, end - start, padding);
            }
        }

        return null;
    }

    private static Info Mp3Info(LatePlatformAudioProbeResult stream, int offset, int length, int padding)
    {
        return new Info("MP3", stream.SampleRate!.Value, stream.Channels!.Value, stream.TimelineSampleCount!.Value,
            offset, length, padding);
    }

    // Framing cursor only: the shared parser validates stream-wide consistency.
    private static int MpegFrameLength(ReadOnlySpan<byte> data, bool leadingFragment = false)
    {
        if (data.Length < 4)
        {
            return 0;
        }

        var header = BinaryPrimitives.ReadUInt32BigEndian(data);
        var version = (int)((header >> 19) & 3);
        var bitrate = (int)((header >> 12) & 15);
        var rate = (int)((header >> 10) & 3);
        if ((header & 0xffe00000) != 0xffe00000 || version == 1 || ((header >> 17) & 3) != 1
            || bitrate is 0 or 15 || rate == 3 || (!leadingFragment && (header & 3) == 2))
        {
            return 0;
        }

        ReadOnlySpan<int> rates = [44100, 48000, 32000];
        ReadOnlySpan<int> mpeg1 = [0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320];
        ReadOnlySpan<int> mpeg2 = [0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160];
        var sampleRate = rates[rate] / version switch
        {
            3 => 1,
            2 => 2,
            _ => 4
        };
        return (version == 3 ? 144 * mpeg1[bitrate] : 72 * mpeg2[bitrate]) * 1000 / sampleRate
               + (int)((header >> 9) & 1);
    }

    private static Info? ProbeAmr(ReadOnlySpan<byte> data)
    {
        var wide = data.StartsWith("#!AMR-WB\n"u8);
        if (!wide && !data.StartsWith("#!AMR\n"u8))
        {
            return null;
        }

        ReadOnlySpan<int> sizes = wide
            ? [18, 24, 33, 37, 41, 47, 51, 59, 61, 6, 0, 0, 0, 0, 1, 1]
            : [13, 14, 16, 18, 20, 21, 27, 32, 6, 0, 0, 0, 0, 0, 0, 1];
        var offset = wide ? 9 : 6;
        var frames = 0;
        while (offset < data.Length)
        {
            var header = data[offset];
            var size = sizes[(header >> 3) & 15];
            if ((header & 0x83) != 0 || size == 0 || size > data.Length - offset)
            {
                return null;
            }

            offset += size;
            frames++;
        }

        if (frames == 0)
        {
            return null;
        }

        return new Info("AMR", wide ? 16000 : 8000, 1, frames * (wide ? 320L : 160L));
    }

    // Complete single logical stream only. The reader checks framing/CRC and
    // Vorbis header identity; the codec validates the setup and audio packets.
    private static Info? ProbeVorbis(ReadOnlySpan<byte> data)
    {
        var offset = 0;
        uint serial = 0, sequence = 0;
        var packets = 0;
        var packetLength = 0;
        Span<byte> prefix = stackalloc byte[30];
        var rate = 0;
        var channels = 0;
        long granule = -1;
        var ended = false;
        var continued = false;
        while (offset < data.Length)
        {
            var page = data[offset..];
            if (ended || page.Length < 27 || !page.StartsWith("OggS"u8) || page[4] != 0 || (page[5] & 0xf8) != 0)
            {
                return null;
            }

            var flags = page[5];
            if ((flags & 1) != 0 != continued || (flags & 2) != 0 != (offset == 0))
            {
                return null;
            }

            var pageSerial = BinaryPrimitives.ReadUInt32LittleEndian(page[14..]);
            if (offset == 0)
            {
                serial = pageSerial;
            }

            if (pageSerial != serial || BinaryPrimitives.ReadUInt32LittleEndian(page[18..]) != sequence++)
            {
                return null;
            }

            var count = page[26];
            var headerSize = 27 + count;
            if (page.Length < headerSize)
            {
                return null;
            }

            var pageSize = headerSize;
            for (var i = 0; i < count; i++)
            {
                pageSize += page[27 + i];
            }

            if (pageSize > page.Length ||
                PageCrc(page[..pageSize]) != BinaryPrimitives.ReadUInt32LittleEndian(page[22..]))
            {
                return null;
            }

            var payloadOffset = headerSize;
            for (var i = 0; i < count; i++)
            {
                var length = page[27 + i];
                if (packetLength < prefix.Length)
                {
                    page.Slice(payloadOffset, Math.Min(length, prefix.Length - packetLength))
                        .CopyTo(prefix[packetLength..]);
                }

                packetLength += length;
                payloadOffset += length;
                continued = length == 255;
                if (continued)
                {
                    continue;
                }

                if (packets < 3)
                {
                    if (packetLength < 7 || prefix[0] != packets * 2 + 1 ||
                        !prefix.Slice(1, 6).SequenceEqual("vorbis"u8))
                    {
                        return null;
                    }

                    if (packets == 0)
                    {
                        if (packetLength != 30 || BinaryPrimitives.ReadUInt32LittleEndian(prefix[7..]) != 0 ||
                            prefix[29] != 1)
                        {
                            return null;
                        }

                        channels = prefix[11];
                        rate = BinaryPrimitives.ReadInt32LittleEndian(prefix[12..]);
                        var small = prefix[28] & 15;
                        var large = prefix[28] >> 4;
                        if (channels is < 1 or > 8 || rate is < 1 or > 384000 || small < 6 || large < small ||
                            large > 13)
                        {
                            return null;
                        }
                    }
                }

                packets++;
                packetLength = 0;
            }

            var pageGranule = BinaryPrimitives.ReadInt64LittleEndian(page[6..]);
            if (pageGranule < -1 || (pageGranule >= 0 && pageGranule < granule))
            {
                return null;
            }

            if (pageGranule >= 0)
            {
                granule = pageGranule;
            }

            ended = (flags & 4) != 0;
            if (ended && (continued || pageGranule < 0))
            {
                return null;
            }

            offset += pageSize;
        }

        return ended && packets > 3 && granule > 0 ? new Info("OGG", rate, channels, granule) : null;
    }

    internal static uint PageCrc(ReadOnlySpan<byte> page)
    {
        uint crc = 0;
        for (var i = 0; i < page.Length; i++)
        {
            crc ^= (uint)(i is >= 22 and < 26 ? 0 : page[i]) << 24;
            for (var bit = 0; bit < 8; bit++)
            {
                crc = (crc & 0x80000000) != 0 ? (crc << 1) ^ 0x04c11db7 : crc << 1;
            }
        }

        return crc;
    }

    /// <summary>Converts supported mobile audio through its existing probes and shared-backed staged processing.</summary>
    /// <param name="format">The caller's original resolved format identifier.</param>
    /// <param name="data">The retained encoded bytes; MP3 recovery keeps its exact admitted subrange.</param>
    /// <param name="stem">The original planned output filename stem.</param>
    /// <param name="outputDirectory">The original destination directory.</param>
    /// <param name="cancellationToken">Cancels preparation, child decoding and publication.</param>
    /// <returns>The original format result, or null when this mobile adapter does not handle the format.</returns>
    /// <exception cref="OperationCanceledException">The caller cancels, retaining its original token.</exception>
    public static AudioConvertResult? ConvertToWav(string format, byte[] data, string stem, string outputDirectory,
        CancellationToken cancellationToken = default)
    {
        return ConvertToWav(format, data, stem, outputDirectory, null, cancellationToken);
    }

    /// <summary>Runs the production mobile conversion with the existing optional PCM decoder seam.</summary>
    /// <param name="format">The original resolved mobile format.</param>
    /// <param name="data">The borrowed encoded carrier, unchanged by conversion.</param>
    /// <param name="stem">The original planned stem.</param>
    /// <param name="outputDirectory">The original destination.</param>
    /// <param name="transcoder">An existing prepared-path decoder; null selects strict FFmpeg with its 120-second deadline.</param>
    /// <param name="cancellationToken">The original job token.</param>
    /// <returns>The original mismatch, ordinary failure or successful result, or null for other formats.</returns>
    /// <exception cref="OperationCanceledException">Cancellation propagates after the runner finishes bounded shutdown and prepared-input retirement.</exception>
    /// <exception cref="IOException">A private input cannot retire; its owner, path and completed result remain in exception data.</exception>
    internal static AudioConvertResult? ConvertToWav(string format, byte[] data, string stem, string outputDirectory,
        AudioPcmTranscoder? transcoder, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (format == "KVAG")
        {
            return KvagAudio.ConvertToWav(data, stem, outputDirectory);
        }
        if (format == "OTA")
        {
            return NokiaOtaAudio.ConvertToWav(data, stem, outputDirectory);
        }
        if (format is not ("OGG" or "AMR" or "MP3"))
        {
            return null;
        }
        var info = Probe(data);
        if (info is null || info.Format != format)
        {
            return new AudioConvertResult { ErrorMessage = $"Invalid or truncated {format} audio" };
        }
        return ConvertCompressedToWav(data, info, stem, outputDirectory, transcoder, cancellationToken);
    }

    /// <summary>Stages exactly the admitted carrier range and publishes matching PCM16 without buffering the output WAV.</summary>
    /// <param name="data">The borrowed original carrier.</param>
    /// <param name="info">The existing probe's exact range, layout and recovery notice.</param>
    /// <param name="stem">The original output stem.</param>
    /// <param name="outputDirectory">The destination used by existing transactional publication.</param>
    /// <param name="transcoder">The optional prepared-path decoder, retaining the child input until it completes.</param>
    /// <param name="cancellationToken">The original preparation/decoder/publication token.</param>
    /// <returns>The original result after input retirement; successful output retains the exact recovery notice.</returns>
    /// <exception cref="OperationCanceledException">Cancellation escapes with its original token after cleanup.</exception>
    /// <exception cref="IOException">Private input retirement fails with the retained owner and completed result.</exception>
    private static AudioConvertResult ConvertCompressedToWav(byte[] data, Info info, string stem,
        string outputDirectory, AudioPcmTranscoder? transcoder, CancellationToken cancellationToken)
    {
        MediaProcessInputFile? prepared = null;
        AudioConvertResult? result = null;
        Exception? failure = null;
        try
        {
            // Preserve codec discovery before destination creation, and reuse the resolved executable.
            var ffmpeg = transcoder is null ? SfdConverter.FindFfmpeg(cancellationToken) : null;
            if (transcoder is null && ffmpeg is null)
            {
                return new AudioConvertResult { ErrorMessage = "ffmpeg not found on PATH" };
            }
            PrepareOutputPath(stem, outputDirectory);
            using (var range = new BorrowedMemoryReadStream(data.AsMemory(info.PayloadOffset,
                       info.PayloadLength ?? data.Length)))
            {
                prepared = MediaProcessInputFile.CreateAsync(range, Array.MaxLength, cancellationToken)
                    .AsTask().GetAwaiter().GetResult();
            }
            AudioPcmTranscoder decoder = transcoder ?? ((string input, string output, out string error,
                CancellationToken token) => StrictFfmpegAudioConverter.RunMobileFfmpeg(input, output, info.Format,
                    out error, findFfmpeg: _ => ffmpeg, cancellationToken: token));
            result = StrictFfmpegAudioConverter.ConvertValidatedInput(prepared.Path, stem, outputDirectory,
                info.SampleRate, info.Channels, decoder, "Decoder produced no matching PCM WAV audio",
                cancellationToken);
            if (result.Success)
            {
                result = new AudioConvertResult
                {
                    Success = true, SamplesWritten = result.SamplesWritten, Notice = info.RecoveryNote
                };
            }
        }
        catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException or ArgumentException or Win32Exception)
                                   && ex.Data["MediaProcessInputFile.CleanupFailure"] is null
                                   && ex.Data[StrictFfmpegAudioConverter.PublicationCleanupDataKey] is null
                                   && !AudioProcessRetirement.HasRetirement(ex))
        {
            if (cancellationToken.IsCancellationRequested)
            {
                failure = new OperationCanceledException(cancellationToken);
            }
            else
            {
                result = new AudioConvertResult { ErrorMessage = ex.Message };
            }
        }
        catch (Exception ex)
        {
            failure = ex;
        }
        failure = RetirePreparedInput(prepared, failure, result);
        if (failure is not null)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
        return result!;
    }

    /// <summary>Retires the prepared input once while preserving a primary failure and any completed output result.</summary>
    /// <param name="prepared">The owned private child input, or null when preparation did not complete.</param>
    /// <param name="failure">The primary exception that must retain priority.</param>
    /// <param name="result">Any completed result retained when cleanup fails after publication.</param>
    /// <returns>The primary or cleanup exception with its ordered owner, path and independent cleanup error.</returns>
    private static Exception? RetirePreparedInput(MediaProcessInputFile? prepared, Exception? failure,
        AudioConvertResult? result)
    {
        if (prepared is null)
        {
            return failure;
        }
        if (failure is not null && AudioProcessRetirement.RetainPrerequisite(failure, prepared))
        {
            failure.Data["MobileAudioFormatSupport.PreparedInputPath"] = prepared.Path;
            if (result is not null)
            {
                failure.Data["MobileAudioFormatSupport.Result"] = result;
            }
            return failure;
        }
        try
        {
            prepared.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
        catch (Exception cleanup)
        {
            failure ??= cleanup;
            if (!ReferenceEquals(failure, cleanup))
            {
                var earlier = failure.Data["MediaProcessInputFile.CleanupFailure"] as Exception;
                failure.Data["MediaProcessInputFile.CleanupFailure"] = earlier is null
                    ? cleanup : new AggregateException(earlier, cleanup);
            }
            var previous = failure.Data["SeekableInputSnapshot.InputRetirement"] as IAsyncDisposable;
            var owner = new MediaInputOwner(prepared);
            failure.Data["SeekableInputSnapshot.InputRetirement"] = previous is null
                ? owner : new MediaInputOwner(previous, owner);
            failure.Data["MobileAudioFormatSupport.PreparedInputPath"] = prepared.Path;
            if (result is not null)
            {
                failure.Data["MobileAudioFormatSupport.Result"] = result;
            }
        }
        return failure;
    }

    internal static string PrepareOutputPath(string stem, string directory)
    {
        if (string.IsNullOrWhiteSpace(stem) || stem is "." or ".." || stem.IndexOfAny(['/', '\\', ':']) >= 0
            || stem.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            throw new ArgumentException("Output stem must be a file name without path components.", nameof(stem));
        }

        Directory.CreateDirectory(directory);
        return Path.Combine(directory, stem + ".wav");
    }

    internal static void TryDelete(string? path)
    {
        if (path == null)
        {
            return;
        }

        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
            // Best-effort cleanup of a scratch file; a locked or denied path is not an error here.
        }
        catch (UnauthorizedAccessException)
        {
            // Same best-effort cleanup: a denied path is not an error here either.
        }
    }

    internal sealed record Info(
        string Format,
        int SampleRate,
        int Channels,
        long SampleFrames,
        int PayloadOffset = 0,
        int? PayloadLength = null,
        int TrailingPadding = 0)
    {
        public double DurationSeconds => SampleFrames / (double)SampleRate;

        public string? RecoveryNote => Format switch
        {
            "OTA" => NokiaOtaAudio.SynthesisNotice,
            "MIDI" => MidiAudio.AuditionNotice,
            "SMAF" => SmafPortableFmRenderer.Notice,
            _ when PayloadOffset == 0 && TrailingPadding == 0 => null,
            _ => $"Recovered complete MP3 frames; omitted {PayloadOffset} leading bytes and {TrailingPadding} trailing zero bytes."
        };
    }
}
