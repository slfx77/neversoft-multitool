using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.ExceptionServices;
using Slfx77.Multitool.Core.IO;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Audio;
using Slfx77.Multitool.Media.Processes;
using NeversoftMultitool.Core.Formats.Video;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Content-based mobile stream routing, including misleading DAT and VAG names.</summary>
internal static class MobileAudioFormatSupport
{
    private const int MaximumOggBytes = 64 * 1024 * 1024;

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
    /// <remarks>Forward-only AMR and Ogg inputs are inspected directly; MP3 uses the existing seekable snapshot. Sources with only ReadBytes retain their
    /// compatibility buffering. The caller retains the archive or source lease until any failed retirement drains.</remarks>
    internal static byte[] ReadContentProbeData(AssetSource source, out bool isCompletePayload,
        CancellationToken cancellationToken = default)
    {
        return ReadContentProbeData(source, out isCompletePayload, out _, false, cancellationToken);
    }

    /// <summary>Inspects AMR, MP3 and Ogg/Vorbis with bounded reads while preserving other mobile content routing.</summary>
    /// <param name="path">The original physical candidate, including its format-bearing filename.</param>
    /// <param name="isCompletePayload">False for bounded AMR/MP3/OGG or existing VAG/KVAG discriminators.</param>
    /// <param name="streamedInfo">Complete AMR, MP3 or Ogg/Vorbis metadata, or null for malformed content and other formats.</param>
    /// <param name="cancellationToken">Cancels opening and bounded inspection.</param>
    /// <returns>The AMR/MP3/OGG discriminator or the unchanged original content-probe bytes.</returns>
    /// <exception cref="IOException">Original source access or cursor retirement fails.</exception>
    /// <exception cref="OperationCanceledException">Inspection is canceled.</exception>
    internal static byte[] ReadContentProbeData(string path, out bool isCompletePayload, out Info? streamedInfo,
        CancellationToken cancellationToken = default)
        => ReadContentProbeData(new FileSystemAssetSource(path), out isCompletePayload, out streamedInfo,
            cancellationToken);

    /// <summary>Classifies the original AMR, MP3 or Ogg/Vorbis occurrence without an encoded heap array.</summary>
    /// <param name="source">The caller-retained loose or archived occurrence.</param>
    /// <param name="isCompletePayload">False when returned bytes are only an AMR/MP3/OGG discriminator.</param>
    /// <param name="streamedInfo">Validated AMR, MP3 or Ogg/Vorbis metadata; null does not make a discriminator a complete payload.</param>
    /// <param name="cancellationToken">Cancels each bounded read and owned cursor retirement.</param>
    /// <returns>The AMR/MP3/OGG prefix, otherwise the existing complete or VAG/KVAG discriminator bytes.</returns>
    /// <remarks>Forward-only MP3 inputs use the existing Shared seekable snapshot; AMR and Ogg scan directly.</remarks>
    /// <exception cref="IOException">Original input or retirement fails, retaining existing owner markers.</exception>
    /// <exception cref="OperationCanceledException">Inspection is canceled.</exception>
    internal static byte[] ReadContentProbeData(AssetSource source, out bool isCompletePayload,
        out Info? streamedInfo, CancellationToken cancellationToken = default)
    {
        return ReadContentProbeData(source, out isCompletePayload, out streamedInfo, true, cancellationToken);
    }

    /// <summary>Shares bounded discriminator ownership while retaining complete-payload compatibility callers.</summary>
    /// <param name="source">The borrowed original candidate.</param>
    /// <param name="isCompletePayload">Whether returned bytes are the complete encoded input.</param>
    /// <param name="streamedInfo">Optional validated AMR, MP3 or Ogg/Vorbis metadata, never a guessed partial-payload result.</param>
    /// <param name="streamMobile">Whether the caller explicitly accepts bounded AMR/MP3/OGG metadata instead of complete bytes.</param>
    /// <param name="cancellationToken">Cancels opening, each bounded read and fallback admission.</param>
    /// <returns>The exact discriminator or unchanged complete-payload fallback.</returns>
    /// <exception cref="IOException">Original access or owned cursor retirement fails.</exception>
    /// <exception cref="OperationCanceledException">The caller cancels inspection.</exception>
    private static byte[] ReadContentProbeData(AssetSource source, out bool isCompletePayload,
        out Info? streamedInfo, bool streamMobile, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        cancellationToken.ThrowIfCancellationRequested();
        streamedInfo = null;
        var path = source.FileSystemPath ?? source.EntryName;
        if (!ZodiacSoundBank.HasSupportedFileName(path))
        {
            var inspected = AudioSourceInput.ExecuteReadable(source, input =>
            {
                var prefix = new byte[6];
                var read = 0;
                while (read < prefix.Length)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var count = input.Read(prefix.AsSpan(read));
                    if (count == 0)
                    {
                        break;
                    }
                    read += count;
                }
                if (read != prefix.Length)
                {
                    prefix = prefix.AsSpan(0, read).ToArray();
                }
                Info? info = null;
                if (streamMobile && prefix.AsSpan().StartsWith("#!AMR"u8))
                {
                    info = AmrStreamProbe.ReadAfterPrefix(input, prefix, cancellationToken);
                }
                else if (streamMobile && prefix.AsSpan().StartsWith("OggS"u8))
                {
                    info = OggInfo(OggVorbisContainerReader.Read(input, prefix, MaximumOggBytes, cancellationToken));
                }
                else if (streamMobile && StreamedContentFormat(prefix) == "MP3")
                {
                    info = ProbeMp3AfterPrefix(input, prefix, cancellationToken);
                }
                return (Prefix: prefix, Metadata: info);
            }, cancellationToken);
            var prefix = inspected.Prefix;
            if (streamMobile && StreamedContentFormat(prefix) is not null)
            {
                isCompletePayload = false;
                streamedInfo = inspected.Metadata;
                return prefix;
            }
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

    /// <summary>Inspects MP3 metadata from the same cursor that supplied its discriminator.</summary>
    /// <param name="input">The borrowed normalized cursor, immediately after its actual prefix bytes.</param>
    /// <param name="prefix">The exact already-read bytes, replayed once for a forward-only snapshot.</param>
    /// <param name="cancellationToken">Cancels bounded replay, remaining input capture and frame inspection.</param>
    /// <returns>The existing strict or recovered metadata, or null for malformed content.</returns>
    /// <exception cref="IOException">Input, temporary storage or ordered snapshot retirement fails.</exception>
    /// <exception cref="OperationCanceledException">The original request is canceled.</exception>
    /// <remarks>The enclosing audio input owner retains the original cursor and source lease. Seekable inputs
    /// need no copy; forward-only capture uses Shared's generated snapshot and the previous byte-array extent
    /// ceiling. The sixty-four MiB format limit is checked after capture, without a payload heap allocation.</remarks>
    private static Info? ProbeMp3AfterPrefix(Stream input, byte[] prefix, CancellationToken cancellationToken)
    {
        if (input.CanSeek)
        {
            input.Position = 0;
            return MobileMp3StreamProbe.Read(input, cancellationToken);
        }

        SeekableInputSnapshot? snapshot = null;
        Info? result = null;
        Exception? failure = null;
        try
        {
            snapshot = SeekableInputSnapshot.CreateGenerated((output, token) =>
                CopyMp3ProbeInputAsync(input, output, prefix, token).GetAwaiter().GetResult(),
                Array.MaxLength, cancellationToken);
            result = MobileMp3StreamProbe.Read(snapshot.Stream, cancellationToken);
            return result;
        }
        catch (Exception error)
        {
            failure = error;
            throw;
        }
        finally
        {
            if (snapshot is not null)
            {
                AudioSourceInput.RetireSnapshot(snapshot, failure, result);
            }
        }
    }

    /// <summary>Completes the bounded prefix replay before Shared publishes its generated snapshot.</summary>
    /// <param name="input">The retained forward-only cursor positioned after the prefix.</param>
    /// <param name="output">Shared's bounded generated-output cursor, borrowed until this task completes.</param>
    /// <param name="prefix">The actual discriminator bytes to write exactly once.</param>
    /// <param name="cancellationToken">Cancels both prefix writing and each remaining copy boundary.</param>
    /// <returns>Completion after the original carrier has been captured without an encoded array.</returns>
    /// <exception cref="IOException">Source reading or snapshot writing fails.</exception>
    /// <exception cref="OperationCanceledException">The original request is canceled.</exception>
    private static async Task CopyMp3ProbeInputAsync(Stream input, Stream output, byte[] prefix,
        CancellationToken cancellationToken)
    {
        await output.WriteAsync(prefix, cancellationToken).ConfigureAwait(false);
        await input.CopyToAsync(output, 64 * 1024, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Identifies formats whose complete metadata can be inspected without an encoded array.</summary>
    /// <param name="prefix">The original at-most-six-byte content discriminator.</param>
    /// <returns>The stable AMR, MP3 or Ogg/Vorbis identifier, or null for other signatures.</returns>
    internal static string? StreamedContentFormat(ReadOnlySpan<byte> prefix)
    {
        if (prefix.StartsWith("#!AMR"u8))
        {
            return "AMR";
        }
        if (prefix.StartsWith("OggS"u8))
        {
            return "OGG";
        }
        return prefix.Length > 1 && prefix[0] == 0xff && (prefix[1] & 0xe0) == 0xe0 ? "MP3" : null;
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
            var data = ReadContentProbeData(source, out var completePayload, out var streamedInfo);
            if (completePayload)
            {
                return Probe(data);
            }
            if (StreamedContentFormat(data) is not null)
            {
                return streamedInfo;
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

    /// <summary>Reads one MPEG framing length while leaving complete-stream admission to the strict parser.</summary>
    /// <param name="data">At least one complete four-byte MPEG header.</param>
    /// <param name="leadingFragment">Allows the existing leading fragment's reserved-emphasis header.</param>
    /// <returns>The declared frame length, or zero for unsupported header fields.</returns>
    internal static int MpegFrameLength(ReadOnlySpan<byte> data, bool leadingFragment = false)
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

        var offset = wide ? 9 : 6;
        var frames = 0;
        while (offset < data.Length)
        {
            var header = data[offset];
            var size = AmrStreamProbe.FrameSize(wide, (header >> 3) & 15);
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

    /// <summary>Uses Shared's single-stream Ogg/Vorbis structural gate without narrowing this borrowed-span helper.</summary>
    /// <param name="data">The complete borrowed carrier, including its original page checksums.</param>
    /// <returns>The original mobile rate, channels and final granule, or null for unsupported content.</returns>
    /// <remarks>Comment and setup packet contents remain opaque beyond their existing header identity checks.</remarks>
    private static Info? ProbeVorbis(ReadOnlySpan<byte> data)
        => OggInfo(OggVorbisContainerReader.Read(data));

    /// <summary>Preserves the mobile metadata shape when adapting Shared's literal Ogg/Vorbis fields.</summary>
    /// <param name="info">The completed Shared structural metadata, or null for refused content.</param>
    /// <returns>The same declared timeline with the existing OGG format identifier.</returns>
    private static Info? OggInfo(OggVorbisContainerInfo? info)
        => info is null ? null : new Info("OGG", info.SampleRate, info.Channels, info.SampleFrames);

    /// <summary>Uses Shared's unchanged page checksum without altering the borrowed source bytes.</summary>
    /// <param name="page">Original page bytes; checksum-field positions are logically zeroed.</param>
    /// <returns>The existing non-reflected polynomial checksum.</returns>
    internal static uint PageCrc(ReadOnlySpan<byte> page)
        => OggVorbisContainerReader.ComputePageChecksum(page);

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
            return KvagAudio.ConvertToWav(data, stem, outputDirectory, sampleRateOverride: 0, cancellationToken);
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

    /// <summary>Stages one AMR occurrence through Shared without materializing its encoded payload.</summary>
    /// <param name="source">The borrowed source; its lease remains with the caller.</param>
    /// <param name="stem">The existing planned output stem.</param>
    /// <param name="outputDirectory">The destination used by transactional PCM publication.</param>
    /// <param name="cancellationToken">Cancels capture, frame validation, decoding and publication.</param>
    /// <returns>The existing mobile conversion result after private input retirement.</returns>
    /// <exception cref="IOException">Original source access or owned input retirement fails.</exception>
    /// <exception cref="OperationCanceledException">The request is canceled.</exception>
    internal static AudioConvertResult ConvertAmrSourceToWav(AssetSource source, string stem,
        string outputDirectory, CancellationToken cancellationToken = default)
        => ConvertAmrSourceToWav(source, stem, outputDirectory, null, cancellationToken);

    /// <summary>Uses the existing optional PCM decoder seam after AMR source capture and closure.</summary>
    /// <param name="source">The retained original occurrence, opened once without owning its archive.</param>
    /// <param name="stem">The original output stem.</param>
    /// <param name="outputDirectory">The original destination.</param>
    /// <param name="transcoder">The existing decoder seam; null retains the mobile FFmpeg runner and deadline.</param>
    /// <param name="cancellationToken">The original conversion token.</param>
    /// <returns>The original malformed-content, codec, output or success result.</returns>
    /// <exception cref="ArgumentNullException">The source is null.</exception>
    /// <exception cref="IOException">Original source access or retirement fails; the exact source exception is preserved.</exception>
    /// <exception cref="OperationCanceledException">The request is canceled after owned cleanup.</exception>
    internal static AudioConvertResult ConvertAmrSourceToWav(AssetSource source, string stem,
        string outputDirectory, AudioPcmTranscoder? transcoder, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        cancellationToken.ThrowIfCancellationRequested();
        return ConvertCompressedToWav(null, null, stem, outputDirectory, transcoder, cancellationToken, source, "AMR");
    }

    /// <summary>Converts one MP3 occurrence through bounded source preparation and the existing mobile decoder.</summary>
    /// <param name="source">The borrowed occurrence whose lease remains with the caller.</param>
    /// <param name="stem">The original planned output stem.</param>
    /// <param name="outputDirectory">The existing transactional output destination.</param>
    /// <param name="cancellationToken">Cancels inspection, staging, decoding and publication.</param>
    /// <returns>The existing malformed, codec, output or successful mobile conversion result.</returns>
    /// <exception cref="IOException">Source access or owned-input retirement fails.</exception>
    /// <exception cref="OperationCanceledException">The original request is canceled.</exception>
    internal static AudioConvertResult ConvertMp3SourceToWav(AssetSource source, string stem,
        string outputDirectory, CancellationToken cancellationToken = default)
        => ConvertMp3SourceToWav(source, stem, outputDirectory, null, cancellationToken);

    /// <summary>Stages only the original strict or recovered MP3 range before closing its source and decoding.</summary>
    /// <param name="source">The original occurrence, retained by the caller until marked retirement finishes.</param>
    /// <param name="stem">The unchanged planned stem.</param>
    /// <param name="outputDirectory">The original destination.</param>
    /// <param name="transcoder">The existing optional prepared-path decoder; null uses strict mobile FFmpeg.</param>
    /// <param name="cancellationToken">The original preparation and conversion token.</param>
    /// <returns>The existing result, including the exact recovered-prefix and padding notice.</returns>
    /// <exception cref="ArgumentNullException">The source is null.</exception>
    /// <exception cref="IOException">Original access, staging or retirement fails.</exception>
    /// <exception cref="OperationCanceledException">The request is canceled after owned cleanup.</exception>
    internal static AudioConvertResult ConvertMp3SourceToWav(AssetSource source, string stem,
        string outputDirectory, AudioPcmTranscoder? transcoder, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        cancellationToken.ThrowIfCancellationRequested();
        return ConvertCompressedToWav(null, null, stem, outputDirectory, transcoder, cancellationToken, source, "MP3");
    }

    /// <summary>Stages one Ogg/Vorbis occurrence without materializing its encoded payload.</summary>
    /// <param name="source">The borrowed occurrence, retained by its caller until input retirement finishes.</param>
    /// <param name="stem">The original planned output stem.</param>
    /// <param name="outputDirectory">The destination used by existing transactional PCM publication.</param>
    /// <param name="cancellationToken">Cancels capture, structural validation, decoding and publication.</param>
    /// <returns>The existing mobile conversion result after private input retirement.</returns>
    /// <exception cref="ArgumentNullException">The source is null.</exception>
    /// <exception cref="IOException">Original source access or owned-input retirement fails.</exception>
    /// <exception cref="OperationCanceledException">The original request is canceled.</exception>
    internal static AudioConvertResult ConvertOggSourceToWav(AssetSource source, string stem,
        string outputDirectory, CancellationToken cancellationToken = default)
        => ConvertOggSourceToWav(source, stem, outputDirectory, null, cancellationToken);

    /// <summary>Validates a privately staged Ogg carrier after source closure, then uses the existing decoder seam.</summary>
    /// <param name="source">The original loose or archived occurrence, opened once without owning its archive.</param>
    /// <param name="stem">The unchanged output stem.</param>
    /// <param name="outputDirectory">The original transactional destination.</param>
    /// <param name="transcoder">The existing optional prepared-path decoder; null retains strict mobile FFmpeg.</param>
    /// <param name="cancellationToken">The original preparation, decoder and publication token.</param>
    /// <returns>The original malformed, codec, output or successful mobile result.</returns>
    /// <exception cref="ArgumentNullException">The source is null.</exception>
    /// <exception cref="IOException">Original access, cursor closure or private input retirement fails.</exception>
    /// <exception cref="OperationCanceledException">The request is canceled after owned cleanup.</exception>
    /// <remarks>The complete single-stream gate retains the sixty-four MiB limit without decoding setup packets.</remarks>
    internal static AudioConvertResult ConvertOggSourceToWav(AssetSource source, string stem,
        string outputDirectory, AudioPcmTranscoder? transcoder, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        cancellationToken.ThrowIfCancellationRequested();
        return ConvertCompressedToWav(null, null, stem, outputDirectory, transcoder, cancellationToken, source, "OGG");
    }

    /// <summary>Stages exactly the admitted carrier range and publishes matching PCM16 without buffering the output WAV.</summary>
    /// <param name="data">The borrowed byte carrier, or null when an AMR, MP3 or Ogg/Vorbis source is supplied.</param>
    /// <param name="info">The byte probe metadata, or null until the source is inspected.</param>
    /// <param name="stem">The original output stem.</param>
    /// <param name="outputDirectory">The destination used by existing transactional publication.</param>
    /// <param name="transcoder">The optional prepared-path decoder, retaining the child input until it completes.</param>
    /// <param name="cancellationToken">The original preparation/decoder/publication token.</param>
    /// <param name="source">The optional occurrence, captured and closed before decoding; byte callers leave null.</param>
    /// <param name="sourceFormat">The AMR, MP3 or Ogg/Vorbis source interpretation; byte callers leave null.</param>
    /// <returns>The original result after input retirement; successful output retains the exact recovery notice.</returns>
    /// <exception cref="OperationCanceledException">Cancellation escapes with its original token after cleanup.</exception>
    /// <exception cref="IOException">Private input retirement fails with the retained owner and completed result.</exception>
    private static AudioConvertResult ConvertCompressedToWav(byte[]? data, Info? info, string stem,
        string outputDirectory, AudioPcmTranscoder? transcoder, CancellationToken cancellationToken,
        AssetSource? source = null, string? sourceFormat = null)
    {
        MediaProcessInputFile? prepared = null;
        AudioConvertResult? result = null;
        Exception? failure = null;
        var sourcePrepared = source is null;
        try
        {
            if (source is not null && sourceFormat == "MP3")
            {
                AudioSourceInput.Execute(source, input =>
                {
                    info = MobileMp3StreamProbe.Read(input, cancellationToken);
                    if (info is not null)
                    {
                        using var range = new BorrowedReadOnlyRangeStream(input, info.PayloadOffset,
                            info.PayloadLength ?? input.Length, cancellationToken);
                        prepared = PrepareCompressedSourceInputAsync(range, cancellationToken).GetAwaiter().GetResult();
                    }
                    return prepared?.Length ?? 0;
                }, cancellationToken);
                sourcePrepared = true;
            }
            else if (source is not null)
            {
                AudioSourceInput.ExecuteReadable(source, input =>
                {
                    // Publish the owner before source closure, including a failed closure.
                    prepared = sourceFormat == "OGG"
                        ? PrepareOggSourceInputAsync(input, cancellationToken).GetAwaiter().GetResult()
                        : PrepareCompressedSourceInputAsync(input, cancellationToken).GetAwaiter().GetResult();
                    return prepared?.Length ?? 0;
                }, cancellationToken);
                sourcePrepared = true;
                if (prepared is not null)
                {
                    using var inspected = File.OpenRead(prepared.Path);
                    if (sourceFormat == "OGG")
                    {
                        info = OggInfo(OggVorbisContainerReader.Read(inspected, MaximumOggBytes, cancellationToken));
                    }
                    else
                    {
                        info = inspected.Length > AmrStreamProbe.MaximumBytes
                            ? null : AmrStreamProbe.Read(inspected, cancellationToken);
                    }
                }
            }
            if (info is null)
            {
                result = new AudioConvertResult { ErrorMessage = $"Invalid or truncated {sourceFormat ?? "AMR"} audio" };
            }
            else
            {
                // Both routes retain codec discovery before destination creation.
                var ffmpeg = transcoder is null ? SfdConverter.FindFfmpeg(cancellationToken) : null;
                if (transcoder is null && ffmpeg is null)
                {
                    result = new AudioConvertResult { ErrorMessage = "ffmpeg not found on PATH" };
                }
                else
                {
                    PrepareOutputPath(stem, outputDirectory);
                    if (prepared is null)
                    {
                        var payload = data ?? throw new InvalidOperationException("Compressed audio input was not supplied.");
                        using var range = new BorrowedMemoryReadStream(payload.AsMemory(info.PayloadOffset,
                            info.PayloadLength ?? payload.Length));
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
            }
        }
        catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException or ArgumentException or Win32Exception)
                                   && sourcePrepared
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

    /// <summary>Awaits Shared input capture without a UI context before the synchronous source callback returns.</summary>
    /// <param name="input">The borrowed original cursor, retained until this task completes.</param>
    /// <param name="cancellationToken">Cancels each bounded input-copy boundary.</param>
    /// <returns>The owning private decoder input, whose retirement belongs to the mobile conversion scope.</returns>
    /// <exception cref="IOException">Source reading or private input preparation fails.</exception>
    /// <exception cref="OperationCanceledException">Capture is canceled.</exception>
    private static async Task<MediaProcessInputFile> PrepareCompressedSourceInputAsync(Stream input,
        CancellationToken cancellationToken)
    {
        return await MediaProcessInputFile.CreateAsync(input, Array.MaxLength, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Bounds Ogg capture to the mobile limit without normalizing original source or cleanup failures.</summary>
    /// <param name="input">The observed cursor borrowed inside AudioSourceInput's readable operation.</param>
    /// <param name="cancellationToken">The original capture token, checked through the overflow sentinel.</param>
    /// <returns>The owning private input, or null after a cleanly retired oversized capture.</returns>
    /// <exception cref="IOException">Original source, temporary storage or marked capture retirement fails.</exception>
    /// <exception cref="OperationCanceledException">The original request is canceled.</exception>
    /// <remarks>Call only inside AudioSourceInput: its observer rethrows an original source InvalidDataException
    /// even if this helper returns null. At the retained Shared pin, the copier's own InvalidDataException means
    /// its configured byte limit was exceeded. Other temporary-file I/O and marked cleanup failures escape.</remarks>
    private static async Task<MediaProcessInputFile?> PrepareOggSourceInputAsync(Stream input,
        CancellationToken cancellationToken)
    {
        try
        {
            return await MediaProcessInputFile.CreateAsync(input, MaximumOggBytes, cancellationToken).ConfigureAwait(false);
        }
        catch (InvalidDataException error) when (error.Data["MediaProcessInputFile.CleanupFailure"] is null &&
            !AudioProcessRetirement.HasRetirement(error))
        {
            return null;
        }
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
