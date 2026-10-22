using System.Buffers.Binary;
using NeversoftMultitool.Core.BinaryIO;
using Slfx77.Multitool.Media.Audio;
using Slfx77.Multitool.Media.Files;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>
///     THUG2 Xbox <c>.pcm</c> sound effects: a RIFF/WAVE container holding Xbox
///     ADPCM (<see cref="XboxImaAdpcm" />). Both the Xbox and the Windows build
///     ship the same 1,376 files byte-identically — the PC port re-authored only
///     its loose sound tree, not the PRE archives.
///     <para>
///         The engine loads these through <c>Gel/SoundFX/Xbox/p_sfx.cpp</c>, which
///         builds the path as <c>sounds\pcm\&lt;name&gt;.pcm</c>, hardcodes
///         <c>wSamplesPerBlock = 64</c> and truncates the buffer to a whole
///         multiple of nBlockAlign before submitting it.
///     </para>
/// </summary>
public static class XboxPcmDecoder
{
    /// <summary>Converts a completely captured physical Xbox PCM input without a complete encoded array.</summary>
    /// <param name="inputPath">The input fully read and closed before every block header and output are admitted.</param>
    /// <param name="outputDir">The existing direct-overwrite destination, including the original input path.</param>
    /// <returns>The existing ordinary error result or one completed WAV counted as one sample.</returns>
    /// <remarks>Shared's temporary snapshot preserves full input admission and same-path conversion. Temporary disk
    /// and hashing grow with encoded input; failed input/snapshot retirement propagates through existing markers.
    /// All integral block headers still validate before creating directories or truncating an existing output.</remarks>
    public static AudioConvertResult ConvertToWav(string inputPath, string outputDir)
        => PhysicalWaveConversion.Execute(inputPath, input => ConvertPreparedToWav(input,
            Path.GetFileNameWithoutExtension(inputPath), outputDir));

    /// <summary>Converts supplied Xbox ADPCM bytes through bounded decode windows after complete header admission.</summary>
    /// <param name="data">Borrowed complete encoded bytes, left unchanged without opening an original source.</param>
    /// <param name="stem">The planned output basename without directory components.</param>
    /// <param name="outputDir">The destination whose missing parents are created only after input/output admission.</param>
    /// <returns>The existing ordinary error result, or success counting one completed WAV as one sample.</returns>
    /// <remarks>Retains ignored partial blocks, complete block-header validation, exact writer limits and direct
    /// overwrite/truncation/partial-output policy. The existing decoder still allocates one short array per window;
    /// working buffers are bounded, while total managed allocations grow with emitted samples. No cancellation,
    /// transaction, snapshot or caller-array ownership is added.</remarks>
    public static AudioConvertResult ConvertToWav(byte[] data, string stem, string outputDir)
    {
        try
        {
            if (!IsOutputStem(stem))
            {
                return new AudioConvertResult
                {
                    ErrorMessage = "Output stem must be a non-empty file-name stem without path components."
                };
            }

            if (!RiffWaveReader.TryRead(data, out var info))
            {
                return new AudioConvertResult { ErrorMessage = "Not a RIFF/WAVE container" };
            }

            if (!TryGetUsablePayload(info, out var usable, out var error))
            {
                return new AudioConvertResult { ErrorMessage = error };
            }

            XboxImaAdpcm.ValidateHeaders(data.AsSpan(info.DataOffset, usable), info.Channels, 0);
            var frames = (long)(usable / info.BlockAlign) * XboxImaAdpcm.SamplesPerBlock;
            if (frames == 0)
            {
                return new AudioConvertResult { ErrorMessage = "No audio samples decoded" };
            }

            using var input = new MemoryStream(data, writable: false);
            return WriteDirectWave(input, info, usable, stem, outputDir);
        }
        catch (Exception ex)
        {
            return new AudioConvertResult { ErrorMessage = ex.Message };
        }
    }

    /// <summary>Applies the original ordered Xbox admission to a completed physical capture before writing.</summary>
    /// <param name="input">The completed zero-based snapshot, borrowed after its original input has closed.</param>
    /// <param name="stem">The original physical basename.</param><param name="outputDir">The existing WAV destination.</param>
    /// <returns>The unchanged first format error or direct conversion result.</returns>
    private static AudioConvertResult ConvertPreparedToWav(Stream input, string stem, string outputDir)
    {
        if (!IsOutputStem(stem))
        {
            return new AudioConvertResult
            {
                ErrorMessage = "Output stem must be a non-empty file-name stem without path components."
            };
        }
        if (!RiffWaveReader.TryRead(input, out var info))
        {
            return new AudioConvertResult { ErrorMessage = "Not a RIFF/WAVE container" };
        }
        if (!TryGetUsablePayload(info, out var usable, out var error))
        {
            return new AudioConvertResult { ErrorMessage = error };
        }
        ValidateBlockHeaders(input, info, usable);
        var frames = (long)(usable / info.BlockAlign) * XboxImaAdpcm.SamplesPerBlock;
        if (frames == 0)
        {
            return new AudioConvertResult { ErrorMessage = "No audio samples decoded" };
        }
        return WriteDirectWave(input, info, usable, stem, outputDir);
    }

    /// <summary>Validates every complete encoded block through the original header implementation before output.</summary>
    /// <param name="input">The completed captured source, borrowed and left open.</param>
    /// <param name="info">The existing admitted mono or stereo block geometry and payload offset.</param>
    /// <param name="usable">The same integral block extent, excluding the ignored trailing partial block.</param>
    /// <remarks>Encoded workspace is at most 64 KiB. Passing absolute original block indexes preserves the same
    /// first malformed-header diagnostic as whole-span validation, including errors late in the source.</remarks>
    private static void ValidateBlockHeaders(Stream input, in RiffWaveInfo info, int usable)
    {
        const int maximumEncodedBytes = 64 * 1024;
        var buffer = new byte[Math.Min(usable, maximumEncodedBytes / info.BlockAlign * info.BlockAlign)];
        input.Position = info.DataOffset;
        var firstBlock = 0;
        var remaining = usable;
        while (remaining > 0)
        {
            var count = Math.Min(remaining, buffer.Length);
            input.ReadExactly(buffer.AsSpan(0, count));
            XboxImaAdpcm.ValidateHeaders(buffer.AsSpan(0, count), info.Channels, firstBlock);
            firstBlock += count / info.BlockAlign;
            remaining -= count;
        }
    }

    /// <summary>Writes byte and physical compatibility routes with the unchanged direct output policy.</summary>
    /// <param name="input">The fully admitted encoded source with every usable block header validated.</param>
    /// <param name="info">The existing Xbox IMA geometry and payload offset.</param><param name="usable">Complete encoded blocks.</param>
    /// <param name="stem">The admitted basename.</param><param name="outputDir">The existing direct destination.</param>
    /// <returns>Success counting one completely written WAV as one sample.</returns>
    /// <remarks>Preserves writer-format diagnostics before the PCM byte limit and file admission. A later output
    /// failure may leave the same direct partial file; no transaction or source-alias rejection is added.</remarks>
    private static AudioConvertResult WriteDirectWave(Stream input, in RiffWaveInfo info, int usable,
        string stem, string outputDir)
    {
        var frames = (long)(usable / info.BlockAlign) * XboxImaAdpcm.SamplesPerBlock;
        var destination = Path.Combine(outputDir, $"{stem}.wav");
        WaveExporter.WritePcm16(Stream.Null, info.SampleRate, info.Channels, ReadOnlySpan<short>.Empty);
        ValidateSampleCount(frames * info.Channels);
        var directory = Path.GetDirectoryName(destination);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }
        using var output = File.Create(destination);
        WavWriter.WritePcm16Header(output, info.SampleRate, info.Channels, frames);
        WriteDecodedBlocks(input, info, usable, output, CancellationToken.None);
        return new AudioConvertResult { Success = true, SamplesWritten = 1 };
    }

    /// <summary>Converts one borrowed Xbox PCM source through bounded ADPCM windows and an owned WAV transaction.</summary>
    /// <param name="source">The original asset; its source and archive leases remain owned by the caller.</param>
    /// <param name="stem">The existing planned basename without directory components.</param>
    /// <param name="outputDir">The destination whose prior output is preserved until complete WAV publication.</param>
    /// <param name="cancellationToken">Cancels source preparation, header access, decoding and publication.</param>
    /// <returns>The unchanged codec/output result, counting one completed WAV as one sample.</returns>
    /// <exception cref="ArgumentNullException">The source is null.</exception>
    /// <exception cref="OperationCanceledException">The request is canceled with its original token.</exception>
    /// <exception cref="IOException">Original source access or retained writer/input retirement fails.</exception>
    /// <remarks>
    /// Seekable sources retain their existing range; forward-only sources use AudioSourceInput's bounded Shared snapshot.
    /// Encoded reads and exact little-endian PCM writes are at most 64 KiB. Prepared arrays and the public physical API
    /// retain their existing behavior. Source failures are restored outside ordinary codec/output normalization.
    /// Failed output retirement retains its writer, stage and source prerequisites in that order.
    /// </remarks>
    internal static AudioConvertResult ConvertSourceToWav(AssetSource source, string stem, string outputDir,
        CancellationToken cancellationToken = default)
    {
        return AudioSourceInput.Execute(source, input =>
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!IsOutputStem(stem))
                {
                    return new AudioConvertResult
                    {
                        ErrorMessage = "Output stem must be a non-empty file-name stem without path components."
                    };
                }

                if (!RiffWaveReader.TryRead(input, out var info, cancellationToken))
                {
                    return new AudioConvertResult { ErrorMessage = "Not a RIFF/WAVE container" };
                }

                if (!TryGetUsablePayload(info, out var usable, out var error))
                {
                    return new AudioConvertResult { ErrorMessage = error };
                }

                var frames = (long)(usable / info.BlockAlign) * XboxImaAdpcm.SamplesPerBlock;
                ValidateSampleCount(frames * info.Channels);

                var destination = Path.Combine(outputDir, $"{stem}.wav");
                TransactionalOutputFile.WriteTransactionallyOwned(destination, [source.FileSystemPath],
                    stage => WriteWaveStage(input, info, usable, stage, cancellationToken), ".wav", cancellationToken);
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
        }, cancellationToken);
    }

    /// <summary>Preserves the existing exact-PCM writer's decoded byte limit before bounded conversion starts.</summary>
    /// <param name="samples">The nonnegative interleaved sample count derived from the admitted integral block extent.</param>
    /// <exception cref="ArgumentException">The decoded PCM16 byte count exceeds the original runtime byte-array limit.</exception>
    private static void ValidateSampleCount(long samples)
    {
        var dataSize = samples * sizeof(short);
        if (dataSize > Array.MaxLength)
        {
            throw new ArgumentException(
                $"PCM16 payload requires {dataSize} bytes, exceeding the runtime byte-array limit.", nameof(samples));
        }
    }

    /// <summary>Applies the same ordered Xbox format admission and whole-block truncation to both input APIs.</summary>
    /// <param name="info">The existing RIFF format and actual-clamped data extent.</param>
    /// <param name="usable">The complete integral encoded block extent on success.</param>
    /// <param name="error">The unchanged first admission diagnostic on failure.</param>
    /// <returns>True when the payload can contain at least one valid-sized Xbox IMA frame block.</returns>
    private static bool TryGetUsablePayload(in RiffWaveInfo info, out int usable, out string error)
    {
        usable = 0;
        if (info.FormatTag != XboxImaAdpcm.FormatTag)
        {
            error = $"Unexpected wFormatTag 0x{info.FormatTag:X4} (expected 0x0069 Xbox ADPCM)";
            return false;
        }
        if (info.Channels is not (1 or 2))
        {
            error = $"Unsupported channel count {info.Channels}";
            return false;
        }
        var expectedAlign = XboxImaAdpcm.BlockAlignPerChannel * info.Channels;
        if (info.BlockAlign != expectedAlign)
        {
            error = $"Unexpected nBlockAlign {info.BlockAlign} (expected {expectedAlign})";
            return false;
        }
        if (info.SampleRate <= 0)
        {
            error = $"Invalid sample rate {info.SampleRate}";
            return false;
        }
        usable = info.DataLength - info.DataLength % info.BlockAlign;
        if (usable <= 0)
        {
            error = "No complete ADPCM blocks";
            return false;
        }
        error = "";
        return true;
    }

    /// <summary>Writes bounded exact sample windows, closing the writer before the owning transaction can publish.</summary>
    /// <param name="input">The borrowed prepared source cursor.</param>
    /// <param name="info">Admitted Xbox IMA geometry and the source data offset.</param>
    /// <param name="usable">The existing complete-block encoded extent.</param>
    /// <param name="stage">The exact stage owned by TransactionalOutputFile.</param>
    /// <param name="cancellationToken">The original token checked around every bounded operation.</param>
    /// <exception cref="Exception">Reading, decoding, writing or retirement fails; failed closure retains its exact writer.</exception>
    private static void WriteWaveStage(Stream input, in RiffWaveInfo info, int usable, string stage,
        CancellationToken cancellationToken)
    {
        var format = info;
        MediaOutputFileWriter.Write(stage, writer =>
        {
            var frames = (long)(usable / format.BlockAlign) * XboxImaAdpcm.SamplesPerBlock;
            WavWriter.WritePcm16Header(writer, format.SampleRate, format.Channels, frames);
            WriteDecodedBlocks(input, format, usable, writer, cancellationToken);
        }, "XboxPcmDecoder.OutputCleanupFailure", cancellationToken);
    }

    /// <summary>Reuses the same ADPCM implementation on integral chunks and serializes exact PCM16 sample bits.</summary>
    /// <param name="input">The borrowed seekable source; payload access begins at the admitted data offset.</param>
    /// <param name="info">The shared format admission result.</param>
    /// <param name="usable">Complete blocks only, excluding the same ignored trailing partial block.</param>
    /// <param name="output">The caller-owned stage, left open.</param>
    /// <param name="cancellationToken">Checked around each bounded read, decode and write.</param>
    /// <exception cref="IOException">Source or output access fails.</exception>
    /// <exception cref="InvalidDataException">A block header fails with its absolute original block/channel identity.</exception>
    /// <exception cref="OperationCanceledException">The original request is canceled.</exception>
    private static void WriteDecodedBlocks(Stream input, in RiffWaveInfo info, int usable, Stream output,
        CancellationToken cancellationToken)
    {
        const int maximumPcmBytes = 64 * 1024;
        var blocksPerWindow = maximumPcmBytes / (XboxImaAdpcm.SamplesPerBlock * info.Channels * sizeof(short));
        var windowBytes = Math.Min(usable, blocksPerWindow * info.BlockAlign);
        var encoded = new byte[windowBytes];
        var pcmBytes = new byte[Math.Min(maximumPcmBytes,
            windowBytes / info.BlockAlign * XboxImaAdpcm.SamplesPerBlock * info.Channels * sizeof(short))];
        input.Position = info.DataOffset;
        var firstBlock = 0;
        var remaining = usable;
        while (remaining > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var count = Math.Min(remaining, encoded.Length);
            input.ReadExactly(encoded.AsSpan(0, count));
            cancellationToken.ThrowIfCancellationRequested();
            var pcm = XboxImaAdpcm.Decode(encoded.AsSpan(0, count), info.Channels, firstBlock);
            for (var sample = 0; sample < pcm.Length; sample++)
            {
                BinaryPrimitives.WriteInt16LittleEndian(pcmBytes.AsSpan(sample * sizeof(short), sizeof(short)), pcm[sample]);
            }
            cancellationToken.ThrowIfCancellationRequested();
            output.Write(pcmBytes.AsSpan(0, pcm.Length * sizeof(short)));
            cancellationToken.ThrowIfCancellationRequested();
            firstBlock += count / info.BlockAlign;
            remaining -= count;
        }
    }

    private static bool IsOutputStem(string? stem)
    {
        return !string.IsNullOrWhiteSpace(stem)
               && stem is not "." and not ".."
               && !Path.IsPathRooted(stem)
               && !stem.Contains('/')
               && !stem.Contains('\\');
    }

    public static XboxPcmProbeResult? Probe(string filePath)
    {
        return RiffWaveReader.TryReadHeader(filePath, out var info) ? Describe(info) : null;
    }

    public static XboxPcmProbeResult? Probe(byte[] data)
    {
        return RiffWaveReader.TryRead(data, out var info) ? Describe(info) : null;
    }

    /// <summary>Reads Xbox PCM metadata from the original occurrence without encoded arrays or a forward-input snapshot.</summary>
    /// <param name="source">The borrowed asset whose source and archive leases remain retained by the caller.</param>
    /// <param name="cancellationToken">Cancels opening, bounded metadata reads and forward extent verification.</param>
    /// <returns>The same Xbox format and duration derived from the verified clamped data extent, or null for invalid geometry.</returns>
    /// <exception cref="ArgumentNullException">The source is null.</exception>
    /// <exception cref="OperationCanceledException">The original request is canceled.</exception>
    /// <exception cref="IOException">Original source access, input representation or owned-cursor retirement fails.</exception>
    /// <remarks>Seekable sources read only headers and skip the audio payload. Forward-only sources discard at most
    /// the first declared data extent in 64 KiB windows, stopping at actual EOF when it is shorter. Neither mode owns
    /// the asset or queries an unsupported length; the existing retirement and result diagnostics remain unchanged.</remarks>
    internal static XboxPcmProbeResult? ProbeSource(AssetSource source, CancellationToken cancellationToken = default)
    {
        return AudioSourceInput.ExecuteReadable(source, input =>
            RiffWaveReader.TryRead(input, out var info, cancellationToken) ? Describe(info) : null, cancellationToken);
    }

    private static XboxPcmProbeResult? Describe(in RiffWaveInfo info)
    {
        if (info.FormatTag != XboxImaAdpcm.FormatTag || info.SampleRate <= 0 || info.Channels is not (1 or 2))
        {
            return null;
        }

        var blockAlign = XboxImaAdpcm.BlockAlignPerChannel * info.Channels;
        if (info.BlockAlign != blockAlign || info.DataLength < blockAlign)
        {
            return null;
        }

        var blocks = info.DataLength / blockAlign;
        var frames = blocks * XboxImaAdpcm.SamplesPerBlock;
        return new XboxPcmProbeResult(info.SampleRate, info.Channels, (double)frames / info.SampleRate);
    }
}
