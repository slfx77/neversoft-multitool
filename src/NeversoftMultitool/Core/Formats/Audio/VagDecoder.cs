using System.Buffers.Binary;
using System.Text;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Archives;
using Slfx77.Multitool.Core.IO;
using Slfx77.Multitool.Media.Files;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>
///     Converts standalone VAG audio files and headerless SPU-ADPCM streams to WAV.
///     Handles two variants:
///     1. Standard VAG with "VAGp" header (sample rate + data size from header)
///     2. Headerless raw SPU-ADPCM blocks (defaults to specified sample rate)
///     Used for PS2 .vag files and extensionless voice/music streams from STREAMS WADs.
/// </summary>
public static class VagDecoder
{
    private const uint VagpMagic = 0x56414770; // "VAGp" big-endian
    private const int VagHeaderSize = 48;
    private const int DefaultSampleRate = 22050;

    /// <summary>Converts a complete VAG, raw SPU, stereo or KVAG file through bounded sample windows.</summary>
    /// <param name="inputPath">The original file retained for the full read, conversion and any pending input cleanup.</param>
    /// <param name="outputDir">The existing destination; output that aliases the source is rejected.</param>
    /// <param name="overrideSampleRate">A positive effective rate, otherwise the selected format's original rate.</param>
    /// <returns>The existing ordinary format or file-access error result, or one successfully published WAV.</returns>
    /// <exception cref="Exception">Marked input or output retirement remains observable with its retained retry owner.</exception>
    /// <remarks>Drains the complete encoded extent within Array.MaxLength before decoding, preserving read failures
    /// after an early audio end marker. Reuses the retained file range rather than an immutable encoded array;
    /// external mutations or later read failures remain observable. Public decoded-byte APIs are unchanged.</remarks>
    public static AudioConvertResult ConvertToWav(string inputPath, string outputDir, int overrideSampleRate = 0)
    {
        try
        {
            return ConvertCompleteSourceToWav(
                new FileSystemAssetSource(inputPath),
                Path.GetFileNameWithoutExtension(inputPath),
                outputDir,
                overrideSampleRate);
        }
        catch (Exception ex) when (!AudioProcessRetirement.HasRetirement(ex) &&
                                   AudioSourceInput.GetRetirement(ex) is null)
        {
            return new AudioConvertResult { ErrorMessage = ex.Message };
        }
    }

    /// <summary>Converts complete encoded bytes through the existing bounded WAV writer without cancellation.</summary>
    /// <param name="data">The borrowed encoded bytes, unchanged and retained until conversion or failed cleanup completes.</param>
    /// <param name="stem">The existing output basename.</param>
    /// <param name="outputDir">The destination retaining any prior output until complete WAV publication.</param>
    /// <param name="overrideSampleRate">A positive effective rate, otherwise the selected format's original rate.</param>
    /// <returns>The unchanged ordinary format/output result, counting one published WAV as one sample.</returns>
    /// <exception cref="Exception">Marked output retirement retains its backing input instead of becoming an ordinary result.</exception>
    public static AudioConvertResult ConvertToWav(byte[] data, string stem, string outputDir,
        int overrideSampleRate = 0)
    {
        return ConvertToWav(data, stem, outputDir, overrideSampleRate, CancellationToken.None);
    }

    /// <summary>Converts prepared bytes through one cancellation-bound borrowed cursor and bounded sample windows.</summary>
    /// <param name="data">The original prepared array, borrowed without copying or modifying its contents.</param>
    /// <param name="stem">The existing planned output basename.</param>
    /// <param name="outputDir">The destination whose prior output remains until complete WAV publication.</param>
    /// <param name="overrideSampleRate">The existing positive rate override, otherwise the source-specific rate.</param>
    /// <param name="cancellationToken">The original request token for format reads, sample counting, decoding and publication.</param>
    /// <returns>The unchanged ordinary format/output result.</returns>
    /// <exception cref="OperationCanceledException">The original request is canceled.</exception>
    /// <exception cref="Exception">Marked output retirement retains the range and backing cursor in source-last order.</exception>
    /// <remarks>Preserves KVAG, valid VAGp, stereo and raw precedence, malformed-header raw fallback, declared payloads,
    /// first-end and partial-tail handling. Ordinary failures retain their existing error-message result; failed cleanup
    /// remains observable. The caller retains array ownership and must not mutate it during conversion or retirement.</remarks>
    internal static AudioConvertResult ConvertToWav(byte[] data, string stem, string outputDir,
        int overrideSampleRate, CancellationToken cancellationToken)
    {
        MemoryStream? stream = null;
        Exception? failure = null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            stream = new MemoryStream(data, 0, data.Length, writable: false, publiclyVisible: false);
            return WithTokenBoundInput(stream, input =>
                ConvertPreparedToWav(input, null, stem, outputDir, overrideSampleRate, cancellationToken),
                cancellationToken);
        }
        catch (Exception error)
        {
            failure = error;
            if (error is OperationCanceledException || AudioProcessRetirement.HasRetirement(error))
            {
                throw;
            }
            cancellationToken.ThrowIfCancellationRequested();
            return new AudioConvertResult { ErrorMessage = error.Message };
        }
        finally
        {
            if (stream is not null)
            {
                if (failure is not null && AudioProcessRetirement.HasRetirement(failure))
                {
                    AudioProcessRetirement.RetainPrerequisite(failure, new ExploreArchiveOwner(stream));
                }
                else
                {
                    stream.Dispose();
                }
            }
        }
    }

    /// <summary>Converts one original VAG, raw SPU, stereo stream or KVAG source through bounded sample windows.</summary>
    /// <param name="source">The borrowed asset whose source and archive leases remain owned by its caller.</param>
    /// <param name="stem">The existing planned output basename.</param>
    /// <param name="outputDir">The destination whose prior output remains until complete WAV publication.</param>
    /// <param name="overrideSampleRate">The existing positive rate override, otherwise the source-specific rate.</param>
    /// <param name="cancellationToken">Cancels preparation, format selection, sample counting, decoding and publication.</param>
    /// <returns>The unchanged format/output result, counting one completed WAV as one sample.</returns>
    /// <exception cref="ArgumentNullException">The source is null.</exception>
    /// <exception cref="OperationCanceledException">The request is canceled with its original token.</exception>
    /// <exception cref="IOException">Original source access or retained input/output retirement fails.</exception>
    /// <remarks>Retains the byte API's KVAG, VAGp, stereo and raw precedence, including malformed-header raw fallback.
    /// A long readable encoded extent is supported when its actual layout and decoded PCM fit the existing writer cap.
    /// The extensionless admission gate remains separate. Forward inputs use the existing bounded Shared snapshot.</remarks>
    internal static AudioConvertResult ConvertSourceToWav(AssetSource source, string stem, string outputDir,
        int overrideSampleRate = 0, CancellationToken cancellationToken = default)
    {
        return AudioSourceInput.Execute(source, stream => WithTokenBoundInput(stream, input =>
            ConvertPreparedToWav(input, source.FileSystemPath, stem, outputDir, overrideSampleRate, cancellationToken),
            cancellationToken), cancellationToken);
    }

    /// <summary>Retains the complete encoded-array input boundary while decoding an original source in bounded windows.</summary>
    /// <param name="source">The borrowed original asset; only its request cursor and prepared snapshot are owned here.</param>
    /// <param name="stem">The existing planned output basename.</param>
    /// <param name="outputDir">The destination retaining any prior output until complete WAV publication.</param>
    /// <param name="overrideSampleRate">The existing positive override, otherwise the selected format's original rate.</param>
    /// <param name="cancellationToken">Cancels opening, the complete input read, decoding and transactional publication.</param>
    /// <returns>The unchanged VAG, raw SPU, stereo or KVAG conversion result.</returns>
    /// <exception cref="ArgumentNullException">The original source is null.</exception>
    /// <exception cref="OperationCanceledException">The caller canceled with its original token.</exception>
    /// <exception cref="IOException">A seekable input exceeds Array.MaxLength, ends early, fails access or cannot retire.</exception>
    /// <exception cref="NotSupportedException">Forward-only preparation exceeds the existing Shared snapshot's input limit.</exception>
    /// <remarks>Reads the complete retained extent before codec handling or output creation, including bytes after an
    /// early SPU end marker, then reuses that same cursor. The separate extensionless alignment gate is not applied.
    /// The cursor remains retained through decoding and publication; this read boundary does not create an immutable
    /// byte snapshot of a mutable seekable source. Forward-only inputs retain the existing Shared seekable snapshot;
    /// no complete encoded or PCM array is added.</remarks>
    internal static AudioConvertResult ConvertCompleteSourceToWav(AssetSource source, string stem, string outputDir,
        int overrideSampleRate = 0, CancellationToken cancellationToken = default)
    {
        return AudioSourceInput.Execute(source, stream => WithTokenBoundInput(stream, input =>
        {
            DrainCompleteInput(input, cancellationToken);
            input.Position = 0;
            return ConvertPreparedToWav(input, source.FileSystemPath, stem, outputDir, overrideSampleRate,
                cancellationToken);
        }, cancellationToken), maximumInputBytes: Array.MaxLength, cancellationToken: cancellationToken);
    }

    /// <summary>Applies existing format precedence to a retained cursor and delegates exact samples to one owned WAV stage.</summary>
    /// <param name="input">The borrowed zero-based cursor whose reads carry the original request token.</param>
    /// <param name="protectedSourcePath">The original physical path when present, never a reconstructed archive path.</param>
    /// <param name="stem">The existing planned output basename.</param>
    /// <param name="outputDir">The output directory used by the existing job.</param>
    /// <param name="overrideSampleRate">The original positive override or source-default selection.</param>
    /// <param name="cancellationToken">The caller's original request token.</param>
    /// <returns>The same first codec error or successful one-sample output result.</returns>
    /// <exception cref="OperationCanceledException">The original request is canceled.</exception>
    /// <exception cref="Exception">Marked input/output retirement remains pending instead of becoming an ordinary error result.</exception>
    private static AudioConvertResult ConvertPreparedToWav(Stream input, string? protectedSourcePath, string stem,
        string outputDir, int overrideSampleRate, CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var length = input.Length;
            var prefix = new byte[(int)Math.Min(VagHeaderSize, length)];
            input.Position = 0;
            ReadProbePrefix(input, prefix, cancellationToken);
            if (KvagAudio.HasMagic(prefix))
            {
                input.Position = 0;
                return KvagAudio.ConvertPreparedInputToWav(input, protectedSourcePath, stem, outputDir,
                    overrideSampleRate, cancellationToken);
            }
            if (length < SpuAdpcm.BlockSize)
            {
                return new AudioConvertResult { ErrorMessage = "File too small to contain audio data" };
            }

            long offset = 0;
            var byteCount = length;
            var sampleRate = overrideSampleRate > 0 ? overrideSampleRate : DefaultSampleRate;
            var channels = 1;
            var stereo = false;
            long frames;
            if (TryParseVagHeader(prefix, out var header))
            {
                if (!HasCompleteVagPayload(length, header.DataSize))
                {
                    return new AudioConvertResult
                    {
                        ErrorMessage = $"VAG payload is truncated: header declares {header.DataSize} bytes, but only {length - VagHeaderSize} bytes are available."
                    };
                }
                sampleRate = overrideSampleRate > 0 ? overrideSampleRate : header.SampleRate;
                offset = VagHeaderSize;
                byteCount = header.DataSize;
                frames = CountDecodedSamples(input, offset, byteCount);
            }
            else if (SpuStereoMusicStream.IsStereoMusic(input, cancellationToken))
            {
                stereo = true;
                channels = 2;
                sampleRate = overrideSampleRate > 0 ? overrideSampleRate : SpuStereoMusicStream.SampleRate;
                frames = SpuStereoMusicStream.GetDecodedFrameCount(input, cancellationToken);
            }
            else
            {
                frames = CountDecodedSamples(input, offset, byteCount);
            }
            if (frames == 0)
            {
                return new AudioConvertResult { ErrorMessage = "No audio samples decoded" };
            }
            ValidateOutputSampleCount(frames * channels);
            var destination = Path.Combine(outputDir, $"{stem}.wav");
            TransactionalOutputFile.WriteTransactionallyOwned(destination, [protectedSourcePath], stage =>
                MediaOutputFileWriter.Write(stage, output =>
                {
                    WavWriter.WritePcm16Header(output, sampleRate, channels, frames);
                    if (stereo)
                    {
                        SpuStereoMusicStream.WriteInterleaved(input, output, frames, cancellationToken);
                    }
                    else
                    {
                        WriteMonoSamples(input, offset, frames, output, cancellationToken);
                    }
                }, cleanupFailureDataKey: "VagDecoder.OutputCleanupFailure", cancellationToken: cancellationToken),
                ".wav", cancellationToken);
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

    /// <summary>Preserves the existing exact-PCM writer limit before any streamed output stage is created.</summary>
    /// <param name="samples">The admitted nonnegative interleaved sample count.</param>
    /// <exception cref="ArgumentException">The decoded PCM16 extent exceeds the original runtime byte-array limit.</exception>
    private static void ValidateOutputSampleCount(long samples)
    {
        var dataSize = samples * sizeof(short);
        if (dataSize > Array.MaxLength)
        {
            throw new ArgumentException(
                $"PCM16 payload requires {dataSize} bytes, exceeding the runtime byte-array limit.", nameof(samples));
        }
    }

    /// <summary>Writes complete mono SPU blocks with retained predictors and exact little-endian sample bits.</summary>
    /// <param name="input">The borrowed token-bound prepared input.</param>
    /// <param name="offset">The raw or VAGp payload's original zero-based offset.</param>
    /// <param name="frames">The existing count through the first end-marked block, excluding a partial trailing block.</param>
    /// <param name="output">The Shared-owned stage receiving sample bytes after its existing WAV header.</param>
    /// <param name="cancellationToken">Checked around every bounded input, decoding and output window.</param>
    /// <exception cref="IOException">Original input or output access fails.</exception>
    /// <exception cref="OperationCanceledException">The request is canceled.</exception>
    private static void WriteMonoSamples(Stream input, long offset, long frames, Stream output,
        CancellationToken cancellationToken)
    {
        const int blocksPerWindow = 64 * 1024 / (SpuAdpcm.SamplesPerBlock * sizeof(short));
        var windowBlocks = (int)Math.Min(frames / SpuAdpcm.SamplesPerBlock, blocksPerWindow);
        var encoded = new byte[windowBlocks * SpuAdpcm.BlockSize];
        var samples = new short[windowBlocks * SpuAdpcm.SamplesPerBlock];
        var pcmBytes = new byte[samples.Length * sizeof(short)];
        input.Position = offset;
        var remainingBlocks = frames / SpuAdpcm.SamplesPerBlock;
        var prev1 = 0;
        var prev2 = 0;
        while (remainingBlocks > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var blocks = (int)Math.Min(remainingBlocks, windowBlocks);
            input.ReadExactly(encoded.AsSpan(0, blocks * SpuAdpcm.BlockSize));
            cancellationToken.ThrowIfCancellationRequested();
            for (var block = 0; block < blocks; block++)
            {
                SpuAdpcm.DecodeBlock(encoded.AsSpan(block * SpuAdpcm.BlockSize, SpuAdpcm.BlockSize),
                    ref prev1, ref prev2, samples.AsSpan(block * SpuAdpcm.SamplesPerBlock, SpuAdpcm.SamplesPerBlock));
            }
            var count = blocks * SpuAdpcm.SamplesPerBlock;
            for (var sample = 0; sample < count; sample++)
            {
                BinaryPrimitives.WriteInt16LittleEndian(pcmBytes.AsSpan(sample * sizeof(short), sizeof(short)), samples[sample]);
            }
            cancellationToken.ThrowIfCancellationRequested();
            output.Write(pcmBytes.AsSpan(0, count * sizeof(short)));
            cancellationToken.ThrowIfCancellationRequested();
            remainingBlocks -= blocks;
        }
    }

    /// <summary>Supplies the original read token to a completed snapshot without creating another source owner.</summary>
    /// <typeparam name="TResult">The existing probe or conversion result.</typeparam>
    /// <param name="stream">The source owner's normalized range or completed seekable snapshot.</param>
    /// <param name="operation">The operation borrowing that exact retained input.</param>
    /// <param name="cancellationToken">The original request token used at every range read boundary.</param>
    /// <returns>The unchanged operation result.</returns>
    /// <exception cref="Exception">The original operation failure is preserved, with a range retained behind pending retirement.</exception>
    private static TResult WithTokenBoundInput<TResult>(Stream stream, Func<Stream, TResult> operation,
        CancellationToken cancellationToken)
    {
        if (stream is BorrowedReadOnlyRangeStream)
        {
            return operation(stream);
        }
        var input = new BorrowedReadOnlyRangeStream(stream, 0, stream.Length, cancellationToken);
        Exception? failure = null;
        try
        {
            return operation(input);
        }
        catch (Exception error)
        {
            failure = error;
            throw;
        }
        finally
        {
            if (failure is not null && AudioProcessRetirement.HasRetirement(failure))
            {
                AudioProcessRetirement.RetainPrerequisite(failure, new ExploreArchiveOwner(input));
            }
            else
            {
                input.Dispose();
            }
        }
    }

    /// <summary>In-memory variant of <see cref="Probe(string)" />.</summary>
    public static VagProbeResult? Probe(byte[] data)
    {
        try
        {
            if (KvagAudio.HasMagic(data))
            {
                return KvagAudio.Probe(data) is { } kvag
                    ? new VagProbeResult(kvag.SampleRate, kvag.DurationSeconds, true, null, kvag.Channels)
                    : null;
            }

            if (data.Length < SpuAdpcm.BlockSize)
            {
                return null;
            }

            if (TryParseVagHeader(data, out var header))
            {
                if (!HasCompleteVagPayload(data.Length, header.DataSize))
                {
                    return null;
                }

                var totalSamples = SpuAdpcm.CountDecodedSamples(
                    data.AsSpan(VagHeaderSize, header.DataSize));
                return new VagProbeResult(
                    header.SampleRate,
                    totalSamples / (double)header.SampleRate,
                    true,
                    header.Name);
            }

            if (SpuStereoMusicStream.IsStereoMusic(data))
            {
                return new VagProbeResult(
                    SpuStereoMusicStream.SampleRate,
                    SpuStereoMusicStream.EstimateDuration(data.Length),
                    false,
                    null,
                    2);
            }

            var samples = SpuAdpcm.CountDecodedSamples(data);
            var duration = samples / (double)DefaultSampleRate;
            return new VagProbeResult(DefaultSampleRate, duration, false, null);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    ///     Probes a file to determine if it's a valid VAG/SPU-ADPCM audio file.
    ///     Returns the sample rate and estimated duration, or null if not audio.
    /// </summary>
    /// <param name="filePath">The original physical file, opened and closed by this bounded metadata call.</param>
    /// <returns>The existing rate, duration, carrier name and channel metadata, or null after any failure.</returns>
    public static VagProbeResult? Probe(string filePath)
    {
        try
        {
            using var stream = File.OpenRead(filePath);
            return ProbeSeekableInput(stream, ProbeKvagHeader, default);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Probes an ordinary VAG, raw SPU, stereo or KVAG occurrence without the extensionless alignment gate.</summary>
    /// <param name="source">The borrowed original asset whose source and archive leases remain retained by the caller.</param>
    /// <param name="cancellationToken">Cancels opening, bounded snapshot preparation and metadata reads.</param>
    /// <returns>The same rate, duration, header/name and channel fields as ordinary byte probing, otherwise null.</returns>
    /// <exception cref="ArgumentNullException">The source is null.</exception>
    /// <exception cref="OperationCanceledException">The original request is canceled.</exception>
    /// <exception cref="IOException">Original source access or owned-cursor retirement fails.</exception>
    /// <remarks>Readable long input extents remain usable when the actual format permits them. This method does not
    /// impose the separate extensionless gate's alignment, complete-read or encoded-array limit.</remarks>
    public static VagProbeResult? ProbeSource(AssetSource source, CancellationToken cancellationToken = default)
    {
        return AudioSourceInput.Execute(source, stream => WithTokenBoundInput(stream, input =>
        {
            try
            {
                return ProbeSeekableInput(input, ProbeKvagHeader, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception error) when (error is not IOException and not UnauthorizedAccessException &&
                                          !AudioProcessRetirement.HasRetirement(error))
            {
                cancellationToken.ThrowIfCancellationRequested();
                return null;
            }
        }, cancellationToken), cancellationToken);
    }

    /// <summary>Projects the existing bounded KVAG header metadata into VAG's unchanged probe result shape.</summary>
    /// <param name="header">The existing bounded original input prefix.</param>
    /// <param name="extent">The complete actual input extent.</param>
    /// <returns>The existing KVAG rate, duration and channel fields with a present carrier header, otherwise null.</returns>
    private static VagProbeResult? ProbeKvagHeader(byte[] header, long extent) =>
        KvagAudio.ProbeHeader(header, extent) is { } kvag
            ? new VagProbeResult(kvag.SampleRate, kvag.DurationSeconds, true, null, kvag.Channels)
            : null;

    /// <summary>Probes the VAG branch of the existing extensionless-file admission gate without a payload array.</summary>
    /// <param name="source">The original borrowed source; its asset or archive owner remains retained by the caller.</param>
    /// <param name="cancellationToken">Cancels preparation, bounded complete-input reads and metadata reads.</param>
    /// <returns>Unchanged VAG, raw SPU, stereo or KVAG metadata when the complete input has a positive 16-byte-aligned
    /// extent within the original Array.MaxLength limit; otherwise null.</returns>
    /// <exception cref="ArgumentNullException">The source is null.</exception>
    /// <exception cref="OperationCanceledException">The caller cancels opening, preparation or a bounded read.</exception>
    /// <exception cref="IOException">Source access, an extent beyond the original Array.MaxLength limit, temporary storage or
    /// owned-cursor retirement fails.</exception>
    /// <remarks>
    /// This is the VAG branch only: callers retain their preceding Wii DSP probe and existing I/O rejection policy.
    /// One source cursor is owned by AudioSourceInput; forward-only sources use its existing Shared snapshot.
    /// Every admitted-size input is read completely before its alignment or codec is classified, including bytes
    /// after the first SPU end marker. The later metadata reads reuse that cursor and the existing codec helpers.
    /// Memory is bounded by a 64 KiB drain buffer and the existing 24-pair stereo detection prefix and its
    /// existing detector arrays. No input-sized encoded payload or PCM materialization is added. Original source
    /// failures and independent cleanup diagnostics propagate.
    /// Cancellation during bounded reads is an intentional improvement over the original synchronous full read.
    /// </remarks>
    public static VagProbeResult? ProbeHeaderlessSource(AssetSource source,
        CancellationToken cancellationToken = default)
    {
        return AudioSourceInput.Execute(source, stream =>
        {
            // Seekable sources already carry the caller token in the adapter's Shared range.
            // Only its forward-only snapshot needs a token-bound borrowed range during metadata reads.
            if (stream is BorrowedReadOnlyRangeStream)
            {
                return ProbeHeaderlessInput(stream, cancellationToken);
            }

            using var input = new BorrowedReadOnlyRangeStream(stream, 0, stream.Length, cancellationToken);
            return ProbeHeaderlessInput(input, cancellationToken);
        }, cancellationToken);
    }

    /// <summary>Preserves the complete-read boundary before the original extensionless VAG admission rules.</summary>
    /// <param name="input">The prepared cursor whose bounded reads carry the original caller token.</param>
    /// <param name="cancellationToken">Cancels the complete read and existing metadata operation.</param>
    /// <returns>Unchanged codec metadata for the original positive, aligned, array-bounded candidate extent.</returns>
    /// <exception cref="IOException">The source exceeds the original Array.MaxLength byte-array admission limit.</exception>
    private static VagProbeResult? ProbeHeaderlessInput(Stream input, CancellationToken cancellationToken)
    {
        var length = input.Length;
        DrainCompleteInput(input, cancellationToken);
        if (length <= 0 || length % SpuAdpcm.BlockSize != 0)
        {
            return null;
        }

        // Keep codec-only normalization inside the callback, after the complete source-read boundary.
        // Input/storage I/O and cancellation remain failures; AudioSourceInput additionally restores any
        // observed original source exception even when a codec-only failure was normalized here.
        try
        {
            input.Position = 0;
            return ProbeSeekableInput(input, static (header, extent) =>
                KvagAudio.ProbeHeader(header, extent) is { } kvag
                    ? new VagProbeResult(kvag.SampleRate, kvag.DurationSeconds, true, null, kvag.Channels)
                    : null, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception error) when (error is not IOException and not UnauthorizedAccessException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return null;
        }
    }

    /// <summary>Applies the original encoded-array size limit and consumes the complete retained extent before codec handling.</summary>
    /// <param name="stream">The same independently owned operation cursor, initially at zero.</param>
    /// <param name="cancellationToken">Checked before and after each bounded read, including completion.</param>
    /// <exception cref="IOException">The extent exceeds Array.MaxLength, ends before its retained length or fails a read.</exception>
    /// <exception cref="OperationCanceledException">The caller canceled during a bounded read.</exception>
    private static void DrainCompleteInput(Stream stream, CancellationToken cancellationToken)
    {
        var remaining = stream.Length;
        if (remaining > Array.MaxLength)
        {
            throw new IOException("The audio input exceeds the original Array.MaxLength byte-array admission limit.");
        }
        var buffer = new byte[64 * 1024];
        while (remaining > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var count = (int)Math.Min(remaining, buffer.Length);
            var read = stream.Read(buffer.AsSpan(0, count));
            cancellationToken.ThrowIfCancellationRequested();
            if (read == 0)
            {
                throw new EndOfStreamException("The audio input ended before its retained extent was completely read.");
            }

            remaining -= read;
        }

        cancellationToken.ThrowIfCancellationRequested();
    }

    /// <summary>Runs the existing VAG, stereo and SPU metadata rules over one prepared seekable cursor.</summary>
    /// <param name="stream">The borrowed cursor positioned at zero.</param>
    /// <param name="probeKvag">The existing bounded KVAG header-to-result projection.</param>
    /// <param name="cancellationToken">Checked around bounded prefix reads; source admission also carries it in its range.</param>
    /// <returns>Unchanged codec metadata, or null for a malformed declared payload.</returns>
    private static VagProbeResult? ProbeSeekableInput(Stream stream,
        Func<byte[], long, VagProbeResult?> probeKvag, CancellationToken cancellationToken)
    {
        if (stream.Length < 4)
        {
            return null;
        }

        var headerBytes = new byte[Math.Min(VagHeaderSize, stream.Length)];
        ReadProbePrefix(stream, headerBytes, cancellationToken);
        if (KvagAudio.HasMagic(headerBytes))
        {
            return probeKvag(headerBytes, stream.Length);
        }

        if (stream.Length < SpuAdpcm.BlockSize)
        {
            return null;
        }

        if (TryParseVagHeader(headerBytes, out var header))
        {
            if (!HasCompleteVagPayload(stream.Length, header.DataSize))
            {
                return null;
            }

            var totalSamples = CountDecodedSamples(stream, VagHeaderSize, header.DataSize);
            return new VagProbeResult(header.SampleRate, totalSamples / (double)header.SampleRate, true, header.Name);
        }

        if (SpuStereoMusicStream.IsStereoMusic(stream, cancellationToken))
        {
            return new VagProbeResult(SpuStereoMusicStream.SampleRate,
                SpuStereoMusicStream.EstimateDuration(stream.Length), false, null, 2);
        }

        var samples = CountDecodedSamples(stream, 0, stream.Length);
        return new VagProbeResult(DefaultSampleRate, samples / (double)DefaultSampleRate, false, null);
    }

    /// <summary>Reads the existing bounded header or stereo prefix with cancellation between bounded chunks.</summary>
    /// <param name="stream">The same borrowed metadata cursor.</param>
    /// <param name="destination">The header or at most 24 stereo pairs.</param>
    /// <param name="cancellationToken">Checked before and after each at most 64 KiB read.</param>
    private static void ReadProbePrefix(Stream stream, Span<byte> destination, CancellationToken cancellationToken)
    {
        while (!destination.IsEmpty)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var count = Math.Min(destination.Length, 64 * 1024);
            stream.ReadExactly(destination[..count]);
            cancellationToken.ThrowIfCancellationRequested();
            destination = destination[count..];
        }
    }

    private static bool HasCompleteVagPayload(long fileLength, int dataSize)
    {
        return fileLength >= VagHeaderSize && dataSize <= fileLength - VagHeaderSize;
    }

    private static long CountDecodedSamples(Stream stream, long offset, long byteCount)
    {
        stream.Position = offset;
        return SpuAdpcm.CountDecodedSamples(stream, byteCount);
    }

    /// <summary>Shares the exact legacy VAGp header interpretation without reading or counting encoded blocks.</summary>
    /// <param name="data">The borrowed original prefix, including at least the existing forty-eight-byte header.</param>
    /// <param name="dataSize">The positive declared payload size on success, otherwise zero.</param>
    /// <param name="sampleRate">The original one-through-96000 Hz rate on success, otherwise zero.</param>
    /// <returns>Whether the unchanged legacy parser accepts the header; no channel or version fidelity is inferred.</returns>
    internal static bool TryReadPlaybackHeader(ReadOnlySpan<byte> data, out int dataSize, out int sampleRate)
    {
        dataSize = 0;
        sampleRate = 0;
        if (!TryParseVagHeader(data, out var header))
        {
            return false;
        }
        dataSize = header.DataSize;
        sampleRate = header.SampleRate;
        return true;
    }

    private static bool TryParseVagHeader(ReadOnlySpan<byte> data, out VagHeader header)
    {
        header = default;
        if (data.Length < VagHeaderSize)
        {
            return false;
        }

        // "VAGp" is stored big-endian in the file
        var magic = BinaryPrimitives.ReadUInt32BigEndian(data);
        if (magic != VagpMagic)
        {
            return false;
        }

        var dataSize = BinaryPrimitives.ReadInt32BigEndian(data[12..]);
        var sampleRate = BinaryPrimitives.ReadInt32BigEndian(data[16..]);

        // Sanity check
        if (sampleRate <= 0 || sampleRate > 96000 || dataSize <= 0)
        {
            return false;
        }

        // Name is at offset 32, 16 bytes, null-terminated ASCII
        var nameSpan = data.Slice(32, 16);
        var nameEnd = nameSpan.IndexOf((byte)0);
        var name = nameEnd > 0
            ? Encoding.ASCII.GetString(nameSpan[..nameEnd])
            : Encoding.ASCII.GetString(nameSpan).TrimEnd('\0');

        header = new VagHeader(dataSize, sampleRate, name.Length > 0 ? name : null);
        return true;
    }

    private readonly record struct VagHeader(int DataSize, int SampleRate, string? Name);

    public sealed record VagProbeResult(
        int SampleRate,
        double DurationSeconds,
        bool HasHeader,
        string? Name,
        int Channels = 1);
}
