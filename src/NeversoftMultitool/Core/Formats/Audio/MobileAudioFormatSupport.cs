using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using NeversoftMultitool.Core.BinaryIO;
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

    public static Info? Probe(string path)
    {
        try
        {
            if (!File.Exists(path) || new FileInfo(path).Length > 64 * 1024 * 1024)
            {
                return null;
            }

            return Probe(File.ReadAllBytes(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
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

    public static AudioConvertResult? ConvertToWav(string format, byte[] data, string stem, string outputDirectory)
    {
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
        if (info == null || info.Format != format)
        {
            return new AudioConvertResult { ErrorMessage = $"Invalid or truncated {format} audio" };
        }

        string? input = null, staging = null;
        try
        {
            var ffmpeg = SfdConverter.FindFfmpeg();
            if (ffmpeg == null)
            {
                return new AudioConvertResult { ErrorMessage = "ffmpeg not found on PATH" };
            }

            var output = PrepareOutputPath(stem, outputDirectory);
            input = Path.Combine(Path.GetTempPath(), $"nmt-mobile-{Guid.NewGuid():N}.{format.ToLowerInvariant()}");
            staging = Path.Combine(outputDirectory, $".{Guid.NewGuid():N}.wav");
            File.WriteAllBytes(input, data.AsSpan(info.PayloadOffset, info.PayloadLength ?? data.Length));
            using var process = new Process();
            process.StartInfo = new ProcessStartInfo(ffmpeg)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true
            };
            foreach (var arg in new[]
                     {
                         "-nostdin", "-v", "error", "-xerror", "-y", "-i", input,
                         "-map", "0:a:0", "-vn", "-c:a", "pcm_s16le", staging
                     })
            {
                process.StartInfo.ArgumentList.Add(arg);
            }

            process.Start();
            var errorTask = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(120000))
            {
                try
                {
                    process.Kill(true);
                }
                catch (InvalidOperationException)
                {
                    // The process already exited between the timeout and the kill.
                }

                return new AudioConvertResult { ErrorMessage = $"ffmpeg timed out decoding {format}" };
            }

            var error = errorTask.GetAwaiter().GetResult();
            if (process.ExitCode != 0)
            {
                return new AudioConvertResult
                { ErrorMessage = string.IsNullOrWhiteSpace(error) ? "ffmpeg decoding failed" : error.Trim() };
            }

            var wav = File.Exists(staging) ? File.ReadAllBytes(staging) : [];
            if (StandardAudioFormatSupport.ProbeWave(wav) == null || !RiffWaveReader.TryRead(wav, out var wave)
                                                                  || wave.FormatTag != 1 ||
                                                                  wave.SampleRate != info.SampleRate ||
                                                                  wave.Channels != info.Channels)
            {
                return new AudioConvertResult { ErrorMessage = "Decoder produced no matching PCM WAV audio" };
            }

            File.Move(staging, output, true);
            return new AudioConvertResult { Success = true, SamplesWritten = 1, Notice = info.RecoveryNote };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
                                       or Win32Exception)
        {
            return new AudioConvertResult { ErrorMessage = ex.Message };
        }
        finally
        {
            TryDelete(input);
            TryDelete(staging);
        }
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
