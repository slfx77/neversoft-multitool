using System.Buffers.Binary;
using System.Runtime.ExceptionServices;
using NeversoftMultitool.Core.BinaryIO;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Processes;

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
    public static AudioConvertResult ConvertToWav(string inputPath, string outputDir)
    {
        try
        {
            return ConvertToWav(
                File.ReadAllBytes(inputPath),
                Path.GetFileNameWithoutExtension(inputPath),
                outputDir);
        }
        catch (Exception ex)
        {
            return new AudioConvertResult { ErrorMessage = ex.Message };
        }
    }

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

            var pcm = XboxImaAdpcm.Decode(data.AsSpan(info.DataOffset, usable), info.Channels);
            if (pcm.Length == 0)
            {
                return new AudioConvertResult { ErrorMessage = "No audio samples decoded" };
            }

            WavWriter.WritePcm16(Path.Combine(outputDir, $"{stem}.wav"), info.SampleRate, info.Channels, pcm);
            return new AudioConvertResult { Success = true, SamplesWritten = 1 };
        }
        catch (Exception ex)
        {
            return new AudioConvertResult { ErrorMessage = ex.Message };
        }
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
        FileStream? writer = null;
        Exception? failure = null;
        var closeAttempted = false;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            writer = new FileStream(stage, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024,
                FileOptions.SequentialScan);
            var frames = (long)(usable / info.BlockAlign) * XboxImaAdpcm.SamplesPerBlock;
            WavWriter.WritePcm16Header(writer, info.SampleRate, info.Channels, frames);
            WriteDecodedBlocks(input, info, usable, writer, cancellationToken);
            writer.Flush();
            cancellationToken.ThrowIfCancellationRequested();
            closeAttempted = true;
            CloseWriterAsync(writer).GetAwaiter().GetResult();
            writer = null;
        }
        catch (Exception error)
        {
            failure = error;
        }

        if (writer is not null)
        {
            if (closeAttempted || failure is not null && AudioProcessRetirement.HasRetirement(failure))
            {
                RetainWriter(failure!, writer);
            }
            else
            {
                try
                {
                    CloseWriterAsync(writer).GetAwaiter().GetResult();
                }
                catch (Exception cleanup)
                {
                    if (failure is null)
                    {
                        failure = cleanup;
                    }
                    else
                    {
                        failure.Data["XboxPcmDecoder.OutputCleanupFailure"] = cleanup;
                    }
                    RetainWriter(failure, writer);
                }
            }
        }

        if (failure is not null)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                failure = AudioProcessRetirement.TranslateCancellation(failure, cancellationToken);
            }
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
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

    /// <summary>Awaits exactly one fresh writer-retirement attempt without consuming its ValueTask repeatedly.</summary>
    /// <param name="writer">The owned stage writer.</param>
    /// <returns>Completion after closure, or the unchanged failure leaving explicit retry ownership.</returns>
    private static async Task CloseWriterAsync(FileStream writer) => await writer.DisposeAsync().ConfigureAwait(false);

    /// <summary>Retains a failed or dependent writer before the transaction appends its stage and input prerequisites.</summary>
    /// <param name="failure">The original failure whose fully published retirement marker is extended.</param>
    /// <param name="writer">The exact owned writer; no immediate second close is attempted.</param>
    private static void RetainWriter(Exception failure, FileStream writer)
    {
        var retirement = new MediaInputOwner(writer);
        if (!AudioProcessRetirement.RetainPrerequisite(failure, retirement))
        {
            failure.Data[StreamingMediaProcess.RetirementDataKey] = retirement;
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
