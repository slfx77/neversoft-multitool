using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using NeversoftMultitool.Core.BinaryIO;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>
///     Extracts audio samples from Dreamcast KAT soundbank files.
///     Supports 4-bit Yamaha AICA ADPCM, 8-bit PCM, and 16-bit PCM encodings.
///     Produces one WAV file per sample in a subdirectory.
/// </summary>
public static class KatExtractor
{
    private const int EntrySize = 44;

    // Yamaha AICA ADPCM tables
    private static readonly int[] DiffLookup =
        [1, 3, 5, 7, 9, 11, 13, 15, -1, -3, -5, -7, -9, -11, -13, -15];

    private static readonly int[] IndexScale =
        [0x0E6, 0x0E6, 0x0E6, 0x0E6, 0x133, 0x199, 0x200, 0x266];

    /// <summary>
    ///     Enumerates samples in a KAT file without decoding audio data.
    ///     Returns the index, data size, sample rate, channels, and encoding of each valid entry.
    /// </summary>
    public static List<KatSampleInfo> EnumerateSamples(string inputPath)
    {
        using var stream = File.OpenRead(inputPath);
        return EnumerateSamplesFromStream(stream);
    }

    /// <summary>In-memory variant.</summary>
    public static List<KatSampleInfo> EnumerateSamples(byte[] data)
    {
        using var stream = new MemoryStream(data, false);
        return EnumerateSamplesFromStream(stream);
    }

    /// <summary>Reads original sample metadata after bounded complete capture and original-cursor retirement.</summary>
    /// <param name="source">The borrowed bank; its source or archive lease remains owned by the caller.</param>
    /// <param name="cancellationToken">Cancels capture, table validation and sample projection.</param>
    /// <returns>The original zero-based sample identities, rates, encodings and nullable frame counts.</returns>
    /// <exception cref="ArgumentNullException">The source is null.</exception>
    /// <exception cref="OperationCanceledException">The caller's request is canceled.</exception>
    /// <exception cref="IOException">Source capture, metadata access or owned-input retirement fails.</exception>
    /// <remarks>The Shared snapshot bounds capture memory; existing entry-table allocation and base OpenRead fallbacks remain.</remarks>
    public static List<KatSampleInfo> EnumerateSamples(AssetSource source,
        CancellationToken cancellationToken = default) =>
        ReadCapturedSource(source, stream => EnumerateSamplesFromStream(stream, cancellationToken), cancellationToken);

    /// <summary>Projects the unchanged fully validated KAT table without decoding its sample payloads.</summary>
    /// <param name="stream">The caller-owned seekable bank positioned at its header.</param>
    /// <param name="cancellationToken">Cancels table validation and sample projection.</param>
    /// <returns>The original supported metadata rows, or an empty list for invalid input.</returns>
    /// <exception cref="IOException">Metadata access fails.</exception>
    /// <exception cref="OperationCanceledException">The request is canceled.</exception>
    internal static List<KatSampleInfo> EnumerateSamplesFromStream(Stream stream,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var reader = new BinaryReader(stream, Encoding.ASCII, true);

        if (stream.Length < 4)
        {
            return [];
        }

        var entryCount = reader.ReadUInt32();
        if (!TryReadEntries(stream, reader, entryCount, out var entries, out _, cancellationToken))
        {
            return [];
        }

        var results = new List<KatSampleInfo>(entries.Length);
        for (var i = 0; i < entries.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var entry = entries[i];

            if (entry.Size == 0 || entry.SampleRate == 0)
            {
                continue;
            }

            var encoding = entry.Bits switch
            {
                4 => "AICA ADPCM",
                8 => "PCM 8-bit",
                0 or 16 => "PCM 16-bit",
                _ => $"{entry.Bits}-bit"
            };

            results.Add(new KatSampleInfo(
                i,
                (int)entry.Size,
                (int)entry.SampleRate,
                1,
                encoding)
            {
                DecodedFrameCount = GetDecodedFrameCount(entry.Size, entry.Bits)
            });
        }

        return results;
    }

    /// <summary>Exports one original entry from a physical KAT bank as a mono PCM16 WAV.</summary>
    /// <param name="inputPath">The bank opened read-only; its filename without extension supplies the output stem.</param>
    /// <param name="sampleIndex">The original zero-based table index, before any entries are skipped.</param>
    /// <param name="outputDir">The directory containing the resulting <c>fileStem_NNN.wav</c>.</param>
    /// <returns>The WAV path, or null for invalid or skipped input and any caught read, decode, output or close failure.</returns>
    /// <remarks>A complete table and the selected entry's declared range are required; other payload ranges are not checked.
    /// Zero size or rate skips payload reads. Otherwise the selected extent is observed through its declared end or first EOF
    /// before all-zero, unsupported-encoding and empty-frame decisions, then reread with bounded windows.
    /// The WAV is created or truncated directly; a failed write can leave a partial file. This overload accepts no
    /// cancellation token and normalizes caught failures to null.</remarks>
    public static string? ExtractSingleToWav(string inputPath, int sampleIndex, string outputDir)
    {
        try
        {
            using var stream = File.OpenRead(inputPath);
            return ExtractSingleFromStream(stream, Path.GetFileNameWithoutExtension(inputPath), sampleIndex, outputDir);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Exports one original KAT entry from caller-owned bytes as a mono PCM16 WAV.</summary>
    /// <param name="data">The bank bytes, viewed read-only without copying or freezing the caller's array.</param>
    /// <param name="stem">The supplied basename in <c>stem_NNN.wav</c>.</param>
    /// <param name="sampleIndex">The original zero-based table index, before any entries are skipped.</param>
    /// <param name="outputDir">The directory containing the indexed WAV.</param>
    /// <returns>The WAV path, or null for invalid or skipped input and any caught read, decode, output or close failure.</returns>
    /// <remarks>A complete table and only the selected declared payload range are checked. Zero size or rate skips reads;
    /// otherwise the actual prefix through the declared end or first EOF is fully observed before all-zero, unsupported
    /// encoding or empty-frame skips, then reread with bounded windows. Caller mutations can change that reread.
    /// The WAV is created or truncated directly and may remain partial after failure. This overload accepts no
    /// cancellation token and normalizes caught failures to null.</remarks>
    public static string? ExtractSingleToWav(byte[] data, string stem, int sampleIndex, string outputDir)
    {
        try
        {
            using var stream = new MemoryStream(data, false);
            return ExtractSingleFromStream(stream, stem, sampleIndex, outputDir);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Captures an original bank before extracting one raw sample through its existing decoder.</summary>
    /// <param name="source">The borrowed bank; its source or archive lease remains owned by the caller.</param>
    /// <param name="stem">The unchanged basename for the stem_index.wav output.</param>
    /// <param name="sampleIndex">The original zero-based sample index.</param>
    /// <param name="outputDir">The caller's existing preview destination.</param>
    /// <param name="cancellationToken">Cancels capture, metadata and supported sample decoding boundaries.</param>
    /// <returns>The original WAV path, or null for invalid, empty or unsupported samples and decoder/output failures.</returns>
    /// <exception cref="ArgumentNullException">The source is null.</exception>
    /// <exception cref="OperationCanceledException">The caller's request is canceled.</exception>
    /// <exception cref="IOException">Source capture or owned-input retirement fails outside decoder normalization.</exception>
    /// <remarks>Selected entries now use bounded observation and PCM windows over the existing bank capture.</remarks>
    public static string? ExtractSingleSourceToWav(AssetSource source, string stem, int sampleIndex,
        string outputDir, CancellationToken cancellationToken = default) =>
        ReadCapturedSource(source, stream =>
        {
            try
            {
                return ExtractSingleFromStream(stream, stem, sampleIndex, outputDir, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch
            {
                cancellationToken.ThrowIfCancellationRequested();
                return null;
            }
        }, cancellationToken);

    /// <summary>Owns complete capture and retirement around metadata or the existing selected-sample policy.</summary>
    /// <typeparam name="TResult">The unchanged metadata or path result.</typeparam>
    /// <param name="source">The borrowed original bank, never disposed by this method.</param>
    /// <param name="operation">The existing operation on a completed seekable snapshot positioned at zero.</param>
    /// <param name="cancellationToken">Cancels capture and the operation's supported boundaries.</param>
    /// <returns>The operation result after owned snapshot retirement.</returns>
    /// <exception cref="ArgumentNullException">The source is null.</exception>
    /// <exception cref="OperationCanceledException">The caller's request is canceled.</exception>
    /// <exception cref="IOException">Capture, cursor closure, metadata or snapshot retirement fails.</exception>
    /// <remarks>The original source cursor closes before operation admission. Existing retirement markers retain
    /// active failures and completed results; the caller keeps its source lease until marked cleanup completes.</remarks>
    private static TResult ReadCapturedSource<TResult>(AssetSource source, Func<Stream, TResult> operation,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        cancellationToken.ThrowIfCancellationRequested();
        if (source is ArchiveAssetSource { Entry.Size: > int.MaxValue } archived)
        {
            throw new InvalidDataException(
                $"{archived.Backend.DisplayPath}::{archived.Entry.FullName}: entry size {archived.Entry.Size} exceeds the 2 GB per-entry limit.");
        }

        var snapshot = AudioSourceInput.PrepareSnapshot(source, cancellationToken);
        TResult result = default!;
        Exception? failure = null;
        try
        {
            result = operation(snapshot.Stream);
            cancellationToken.ThrowIfCancellationRequested();
            return result;
        }
        catch (Exception error)
        {
            failure = error;
            throw;
        }
        finally { AudioSourceInput.RetireSnapshot(snapshot, failure, result); }
    }

    /// <summary>Decodes only the original selected entry and retains the existing raw sample output policy.</summary>
    /// <param name="stream">The caller-owned seekable bank positioned at its header.</param>
    /// <param name="stem">The original output basename.</param>
    /// <param name="sampleIndex">The original zero-based sample index.</param>
    /// <param name="outputDir">The caller's output destination.</param>
    /// <param name="cancellationToken">Cancels metadata and the existing token-aware decoder loops.</param>
    /// <returns>The original WAV path, or null for an invalid range, zero data, unsupported encoding or empty PCM.</returns>
    /// <exception cref="IOException">Metadata access or WAV output fails.</exception>
    /// <exception cref="OperationCanceledException">The request is canceled.</exception>
    internal static string? ExtractSingleFromStream(Stream stream, string stem, int sampleIndex, string outputDir,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var reader = new BinaryReader(stream, Encoding.ASCII, true);

        if (stream.Length < 4)
        {
            return null;
        }

        var entryCount = reader.ReadUInt32();
        if (sampleIndex < 0 ||
            entryCount > int.MaxValue ||
            sampleIndex >= (int)entryCount ||
            !HasCompleteTable(stream, entryCount))
        {
            return null;
        }

        stream.Position = 4 + (long)sampleIndex * EntrySize;
        var entry = ReadEntry(reader);
        cancellationToken.ThrowIfCancellationRequested();

        if (entry.Size == 0 || entry.SampleRate == 0)
        {
            return null;
        }

        var dataOffset = (long)entry.Offset;
        var dataSize = (long)entry.Size;
        if (dataOffset > stream.Length || dataSize > stream.Length - dataOffset)
        {
            return null;
        }

        var observed = ObserveSelectedEntry(stream, entry.Offset, (int)entry.Size, cancellationToken);
        if (observed.AllZeros)
        {
            return null;
        }

        var frames = GetDecodedFrameCount((uint)observed.Bytes, entry.Bits).GetValueOrDefault();
        if (frames == 0)
        {
            return null;
        }

        var wavPath = Path.Combine(outputDir, $"{stem}_{sampleIndex:D3}.wav");
        cancellationToken.ThrowIfCancellationRequested();
        WriteEntryWav(stream, entry, observed.Bytes, frames, wavPath, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        return wavPath;
    }

    /// <summary>Exports supported entries from a physical KAT bank as indexed mono PCM16 WAV files.</summary>
    /// <param name="inputPath">The bank opened read-only; its filename without extension names the output subdirectory.</param>
    /// <param name="outputDir">The directory containing that bank subdirectory and its <c>NNN.wav</c> files.</param>
    /// <returns>Success with the written count, including zero when every entry skips, or failure with an error message
    /// and a zero count. Earlier output files can remain even when the returned count is zero.</returns>
    /// <remarks>The complete table and every nonempty declared range are validated before any WAV is created.
    /// Original indices and sample rates are retained. Zero size or rate skips reads; other selected extents are fully
    /// observed through the declared end or first EOF before all-zero, unsupported-encoding and empty-frame skips,
    /// then reread with bounded windows. Files are created or truncated directly; earlier files and a partial current
    /// file can survive a later error. This overload accepts no cancellation token; caught failures become error results.</remarks>
    public static AudioConvertResult ExtractToWav(string inputPath, string outputDir)
    {
        try
        {
            using var stream = File.OpenRead(inputPath);
            return ExtractToWavFromStream(stream, Path.GetFileNameWithoutExtension(inputPath), outputDir);
        }
        catch (Exception ex)
        {
            return new AudioConvertResult { ErrorMessage = ex.Message };
        }
    }

    /// <summary>Exports supported entries from caller-owned KAT bytes as indexed mono PCM16 WAV files.</summary>
    /// <param name="data">The bank bytes, viewed read-only without copying or freezing the caller's array.</param>
    /// <param name="stem">The supplied bank subdirectory name beneath <paramref name="outputDir"/>.</param>
    /// <param name="outputDir">The directory containing the bank subdirectory and its <c>NNN.wav</c> files.</param>
    /// <returns>Success with the written count, including zero when every entry skips, or failure with an error message
    /// and a zero count. Earlier output files can remain even when the returned count is zero.</returns>
    /// <remarks>The complete table and every nonempty declared range are validated before output. Original indices and
    /// sample rates are retained. Zero size or rate skips reads; other actual selected prefixes through the declared end
    /// or first EOF are fully observed before all-zero, unsupported-encoding and empty-frame skips, then reread in fixed
    /// windows. Caller mutations can change that reread. Direct creation or truncation can leave earlier files and a
    /// partial current file after error. This overload accepts no cancellation token; caught failures become error results.</remarks>
    public static AudioConvertResult ExtractToWav(byte[] data, string stem, string outputDir)
    {
        try
        {
            using var stream = new MemoryStream(data, false);
            return ExtractToWavFromStream(stream, stem, outputDir);
        }
        catch (Exception ex)
        {
            return new AudioConvertResult { ErrorMessage = ex.Message };
        }
    }

    /// <summary>Extracts an unprepared bank after complete capture and original-cursor retirement.</summary>
    /// <param name="source">The borrowed original asset; its source or archive lease remains caller-owned.</param>
    /// <param name="stem">The caller's planned bank output-directory name.</param>
    /// <param name="outputDir">The existing destination directory.</param>
    /// <param name="cancellationToken">Cancels encoded capture and KAT parsing before sample publication.</param>
    /// <returns>The existing bank result and written-sample count.</returns>
    /// <exception cref="OperationCanceledException">The original job token cancels capture or extraction.</exception>
    /// <exception cref="IOException">Original input access or owned-input retirement fails.</exception>
    /// <remarks>Source errors propagate outside codec normalization. The original cursor closes before
    /// any WAV is created. Per-entry decoding uses fixed windows; base OpenRead fallbacks
    /// may still materialize ReadBytes. Completed sample files survive later failure or cancellation.</remarks>
    internal static AudioConvertResult ExtractSourceToWav(AssetSource source, string stem, string outputDir,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        cancellationToken.ThrowIfCancellationRequested();
        if (source is ArchiveAssetSource { Entry.Size: > int.MaxValue } archived)
        {
            throw new InvalidDataException(
                $"{archived.Backend.DisplayPath}::{archived.Entry.FullName}: entry size {archived.Entry.Size} exceeds the 2 GB per-entry limit.");
        }

        var snapshot = AudioSourceInput.PrepareSnapshot(source, cancellationToken);
        AudioConvertResult? result = null;
        Exception? failure = null;
        try
        {
            result = ExtractPreparedToWav(snapshot.Stream, stem, outputDir, cancellationToken);
            return result;
        }
        catch (Exception error)
        {
            failure = error;
            throw;
        }
        finally
        {
            AudioSourceInput.RetireSnapshot(snapshot, failure, result);
        }
    }

    /// <summary>Runs the existing bank extractor over borrowed prepared input with cancellable decoder work.</summary>
    /// <param name="stream">The completed seekable encoded bank, retained and serialized by its caller.</param>
    /// <param name="stem">The caller's planned bank output-directory name.</param>
    /// <param name="outputDir">The existing destination directory.</param>
    /// <param name="cancellationToken">Cancels parsing or decoding before the next WAV publication.</param>
    /// <returns>The unchanged parser or output result, retaining successful files after a later error.</returns>
    /// <exception cref="OperationCanceledException">The original job token cancels extraction.</exception>
    internal static AudioConvertResult ExtractPreparedToWav(Stream stream, string stem, string outputDir,
        CancellationToken cancellationToken)
    {
        try
        {
            return ExtractToWavFromStream(stream, stem, outputDir, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception error)
        {
            return new AudioConvertResult { ErrorMessage = error.Message };
        }
    }

    /// <summary>Validates every bank entry before decoding and publishing supported nonempty samples.</summary>
    /// <param name="stream">The borrowed seekable bank positioned at its header.</param>
    /// <param name="stem">The unchanged bank subdirectory name.</param>
    /// <param name="outputDir">The destination containing the bank subdirectory.</param>
    /// <param name="cancellationToken">Cancels header, table, entry and decoder work before publication.</param>
    /// <returns>The existing validation failure or success with the number of WAV files written.</returns>
    /// <exception cref="OperationCanceledException">Extraction is canceled; earlier sample files remain.</exception>
    /// <exception cref="IOException">Prepared input or WAV output access fails.</exception>
    private static AudioConvertResult ExtractToWavFromStream(Stream stream, string stem, string outputDir,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var reader = new BinaryReader(stream, Encoding.ASCII, true);

        if (stream.Length < 4)
        {
            return new AudioConvertResult { ErrorMessage = "File too small for KAT header" };
        }

        var entryCount = reader.ReadUInt32();
        cancellationToken.ThrowIfCancellationRequested();
        if (!TryReadEntries(stream, reader, entryCount, out var entries, out var error, cancellationToken))
        {
            return new AudioConvertResult { ErrorMessage = error };
        }

        var outDir = Path.Combine(outputDir, stem);
        var filesWritten = 0;

        for (var i = 0; i < entries.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var entry = entries[i];
            if (entry.Size == 0 || entry.SampleRate == 0)
            {
                continue;
            }

            var observed = ObserveSelectedEntry(stream, entry.Offset, (int)entry.Size, cancellationToken);
            if (observed.AllZeros)
            {
                continue;
            }

            var frames = GetDecodedFrameCount((uint)observed.Bytes, entry.Bits).GetValueOrDefault();
            if (frames > 0)
            {
                var wavPath = Path.Combine(outDir, $"{i:D3}.wav");
                cancellationToken.ThrowIfCancellationRequested();
                WriteEntryWav(stream, entry, observed.Bytes, frames, wavPath, cancellationToken);
                filesWritten++;
            }
        }

        return new AudioConvertResult { Success = true, SamplesWritten = filesWritten };
    }

    /// <summary>Observes the complete selected prefix before zero-data, encoding or output decisions.</summary>
    /// <param name="stream">The borrowed seekable bank, retained by the caller.</param>
    /// <param name="offset">The selected entry's original offset.</param>
    /// <param name="count">The original uint-to-int ReadBytes count, retaining negative-count rejection.</param>
    /// <param name="cancellationToken">Checked around each bounded original read.</param>
    /// <returns>The actual bytes before the first EOF and whether that entire prefix is zero-filled.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The original ReadBytes count is negative.</exception>
    /// <exception cref="IOException">Original input access fails, including after zero or unsupported data.</exception>
    /// <exception cref="OperationCanceledException">The original request is canceled.</exception>
    /// <remarks>Positive short reads accumulate; no read passes the declared selected end. Later decoding
    /// rereads only the observed prefix, not a frozen payload. Mutable cursor content/failures can change
    /// between passes. Source entry points retain their existing complete-bank snapshot and ownership.</remarks>
    private static (int Bytes, bool AllZeros) ObserveSelectedEntry(Stream stream, uint offset, int count,
        CancellationToken cancellationToken)
    {
        stream.Position = offset;
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        var buffer = new byte[Math.Min(count, 64 * 1024)];
        var remaining = count;
        var allZeros = true;
        while (remaining > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var read = stream.Read(buffer.AsSpan(0, Math.Min(remaining, buffer.Length)));
            cancellationToken.ThrowIfCancellationRequested();
            if (read == 0)
            {
                break;
            }
            allZeros &= IsAllZeros(buffer.AsSpan(0, read));
            remaining -= read;
        }
        return (count - remaining, allZeros);
    }

    /// <summary>Retains the exact writer's admission cap and direct overwrite policy before streaming samples.</summary>
    /// <param name="input">The borrowed selected bank cursor.</param>
    /// <param name="entry">The original mono encoding, offset and unsigned sample rate.</param>
    /// <param name="bytes">The actual observed prefix length.</param>
    /// <param name="frames">Its supported, nonempty decoded frame count.</param>
    /// <param name="path">The unchanged index-based WAV destination.</param>
    /// <param name="cancellationToken">Used by the bounded decoder; caller retains its existing final checks.</param>
    /// <exception cref="ArgumentOutOfRangeException">The original signed sample rate is not positive.</exception>
    /// <exception cref="ArgumentException">PCM exceeds the existing exact writer's runtime byte-array limit.</exception>
    /// <exception cref="IOException">Input, directory creation, direct output or output closure fails.</exception>
    /// <exception cref="OperationCanceledException">Decoding is canceled; the direct current output may remain partial.</exception>
    [SuppressMessage("Usage", "S3928",
        Justification = "Retains the legacy exact WAV writer's samples parameter name, message and pre-output validation order.")]
    [SuppressMessage("Usage", "CA2208:Instantiate argument exceptions correctly",
        Justification = "This internal helper preserves the public writer error contract; renaming samples would change that contract.")]
    private static void WriteEntryWav(Stream input, KatEntry entry, int bytes, long frames, string path,
        CancellationToken cancellationToken)
    {
        var sampleRate = (int)entry.SampleRate;
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRate);
        var dataSize = frames * sizeof(short);
        if (dataSize > Array.MaxLength)
        {
            throw new ArgumentException(
                $"PCM16 payload requires {dataSize} bytes, exceeding the runtime byte-array limit.", "samples");
        }
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }
        using var output = File.Create(path);
        WavWriter.WritePcm16Header(output, sampleRate, 1, frames);
        WriteDecodedWindows(input, entry.Offset, bytes, entry.Bits, output, cancellationToken);
    }

    /// <summary>Streams the original mono AICA/PCM interpretation with fixed windows and persistent per-entry history.</summary>
    /// <param name="input">The borrowed seekable original or already captured whole-bank input.</param>
    /// <param name="offset">The original selected offset, revisited after complete observation.</param>
    /// <param name="bytes">The actual observed extent; PCM16 ignores its final odd byte.</param>
    /// <param name="bits">The already admitted4,8,0 or16 encoding.</param>
    /// <param name="output">The caller-owned direct WAV after its existing header.</param>
    /// <param name="cancellationToken">Checked around reads, per original decoded byte and before output writes.</param>
    /// <exception cref="IOException">A reread or output write fails.</exception>
    /// <exception cref="OperationCanceledException">Decoding is canceled.</exception>
    private static void WriteDecodedWindows(Stream input, uint offset, int bytes, uint bits, Stream output,
        CancellationToken cancellationToken)
    {
        var remaining = bits is 0 or 16 ? bytes / 2 * 2 : bytes;
        var encoded = new byte[Math.Min(remaining, 16 * 1024)];
        var pcmExpansion = 1;
        if (bits == 4)
        {
            pcmExpansion = 4;
        }
        else if (bits == 8)
        {
            pcmExpansion = 2;
        }
        var pcm = new byte[encoded.Length * pcmExpansion];
        input.Position = offset;
        var stepSize = 127;
        var history = 0;
        while (remaining > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var count = Math.Min(remaining, encoded.Length);
            input.ReadExactly(encoded.AsSpan(0, count));
            cancellationToken.ThrowIfCancellationRequested();
            var written = DecodeWindow(encoded.AsSpan(0, count), bits, pcm, ref stepSize, ref history,
                cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            output.Write(pcm.AsSpan(0, written));
            remaining -= count;
        }
    }

    /// <summary>Uses the unchanged AICA nibble transition and legacy PCM integer interpretation within one output window.</summary>
    /// <param name="encoded">Only complete observed source bytes; PCM16 windows contain complete pairs.</param>
    /// <param name="bits">The existing supported encoding.</param>
    /// <param name="pcm">The bounded destination sized for the encoding's exact expansion.</param>
    /// <param name="stepSize">The original step state, retained across windows.</param>
    /// <param name="history">The original clamped history, retained across windows.</param>
    /// <param name="cancellationToken">Retains the original per-byte AICA/PCM8 cancellation checks.</param>
    /// <returns>The exact little-endian PCM16 byte count written.</returns>
    /// <exception cref="OperationCanceledException">The original request is canceled.</exception>
    private static int DecodeWindow(ReadOnlySpan<byte> encoded, uint bits, Span<byte> pcm,
        ref int stepSize, ref int history, CancellationToken cancellationToken)
    {
        var written = 0;
        if (bits == 4)
        {
            foreach (var value in encoded)
            {
                cancellationToken.ThrowIfCancellationRequested();
                DecodeAdpcmNibble(value & 0x0F, ref stepSize, ref history);
                BinaryPrimitives.WriteInt16LittleEndian(pcm.Slice(written, sizeof(short)), (short)history);
                written += sizeof(short);
                DecodeAdpcmNibble((value >> 4) & 0x0F, ref stepSize, ref history);
                BinaryPrimitives.WriteInt16LittleEndian(pcm.Slice(written, sizeof(short)), (short)history);
                written += sizeof(short);
            }
        }
        else if (bits == 8)
        {
            foreach (var value in encoded)
            {
                cancellationToken.ThrowIfCancellationRequested();
                BinaryPrimitives.WriteInt16LittleEndian(pcm.Slice(written, sizeof(short)), (short)((sbyte)value << 8));
                written += sizeof(short);
            }
        }
        else
        {
            for (var index = 0; index < encoded.Length; index += sizeof(short))
            {
                // Buffer.BlockCopy formerly interpreted each pair in native short order before WAV serialization.
                var sample = BitConverter.IsLittleEndian
                    ? BinaryPrimitives.ReadInt16LittleEndian(encoded[index..])
                    : BinaryPrimitives.ReadInt16BigEndian(encoded[index..]);
                BinaryPrimitives.WriteInt16LittleEndian(pcm.Slice(written, sizeof(short)), sample);
                written += sizeof(short);
            }
        }
        return written;
    }

    /// <summary>Reads the full authored table and validates every nonempty range before output admission.</summary>
    /// <param name="stream">The borrowed seekable bank containing the table and payloads.</param>
    /// <param name="reader">The borrowed reader positioned immediately after the entry count.</param>
    /// <param name="entryCount">The authored number of fixed-size table entries.</param>
    /// <param name="entries">The complete entries on success, otherwise an empty array.</param>
    /// <param name="error">The unchanged validation message on failure, otherwise an empty string.</param>
    /// <param name="cancellationToken">Cancels table reads and range checks.</param>
    /// <returns>Whether the entire table and all nonempty payload ranges are valid.</returns>
    /// <exception cref="OperationCanceledException">Table preparation is canceled.</exception>
    /// <exception cref="IOException">Prepared input access fails.</exception>
    private static bool TryReadEntries(
        Stream stream,
        BinaryReader reader,
        uint entryCount,
        out KatEntry[] entries,
        out string error,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (entryCount > int.MaxValue || !HasCompleteTable(stream, entryCount))
        {
            entries = [];
            error = $"File too small for {entryCount} entries";
            return false;
        }

        var parsed = new KatEntry[(int)entryCount];
        for (var i = 0; i < parsed.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            parsed[i] = ReadEntry(reader);
        }

        for (var i = 0; i < parsed.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var entry = parsed[i];
            if (entry.Size == 0)
            {
                continue;
            }

            var dataOffset = (long)entry.Offset;
            var dataSize = (long)entry.Size;
            if (dataOffset > stream.Length || dataSize > stream.Length - dataOffset)
            {
                entries = [];
                error =
                    $"KAT entry {i} data range ({entry.Offset}, {entry.Size}) extends past end of file ({stream.Length} bytes)";
                return false;
            }
        }

        entries = parsed;
        error = "";
        return true;
    }

    private static bool HasCompleteTable(Stream stream, uint entryCount)
    {
        var tableEnd = 4L + (long)entryCount * EntrySize;
        return tableEnd <= stream.Length;
    }

    private static KatEntry ReadEntry(BinaryReader reader)
    {
        _ = reader.ReadUInt32(); // channel metadata; the bank's payload decoder is mono
        var offset = reader.ReadUInt32();
        var size = reader.ReadUInt32();
        var sampleRate = reader.ReadUInt32();
        _ = reader.ReadUInt32(); // loop metadata
        var bits = reader.ReadUInt32();
        _ = reader.ReadUInt32(); // unknown word
        _ = reader.ReadBytes(16); // authored name; export naming uses the sample index
        return new KatEntry
        {
            Offset = offset,
            Size = size,
            SampleRate = sampleRate,
            Bits = bits
        };
    }

    /// <summary>
    ///     Decodes Yamaha AICA 4-bit ADPCM to 16-bit PCM.
    ///     Low nibble first, then high nibble (AICA ordering).
    /// </summary>
    /// <param name="data">The existing independently owned encoded sample bytes.</param>
    /// <param name="cancellationToken">Cancels nibble decoding while preserving its history algorithm.</param>
    /// <returns>The unchanged decoded PCM16 samples.</returns>
    /// <exception cref="OperationCanceledException">Sample decoding is canceled.</exception>
    internal static short[] DecodeAicaAdpcm(byte[] data, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var samples = new short[data.Length * 2];
        var stepSize = 127;
        var history = 0;
        var outIdx = 0;

        foreach (var b in data)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // Low nibble first (AICA ordering)
            DecodeAdpcmNibble(b & 0x0F, ref stepSize, ref history);
            samples[outIdx++] = (short)history;

            // High nibble
            DecodeAdpcmNibble((b >> 4) & 0x0F, ref stepSize, ref history);
            samples[outIdx++] = (short)history;
        }

        return samples;
    }

    private static void DecodeAdpcmNibble(int nibble, ref int stepSize, ref int history)
    {
        // MAME-accurate AICA ADPCM: magnitude from lower 3 bits, sign from bit 3
        var diff = stepSize * DiffLookup[nibble & 0x07] / 8;
        if (diff > 0x7FFF)
        {
            diff = 0x7FFF;
        }

        if ((nibble & 8) != 0)
        {
            diff = -diff;
        }

        history = Math.Clamp(history + diff, short.MinValue, short.MaxValue);

        stepSize = (stepSize * IndexScale[nibble & 0x07]) >> 8;
        stepSize = Math.Clamp(stepSize, 0x7F, 0x6000);
    }

    /// <summary>
    ///     Converts signed 8-bit PCM to 16-bit PCM by left-shifting.
    /// </summary>
    /// <param name="data">The original signed PCM8 sample bytes.</param>
    /// <param name="cancellationToken">Cancels sample expansion.</param>
    /// <returns>The unchanged left-shifted PCM16 samples.</returns>
    /// <exception cref="OperationCanceledException">Sample expansion is canceled.</exception>
    internal static short[] DecodePcm8(byte[] data, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var samples = new short[data.Length];
        for (var i = 0; i < data.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // Interpret as signed byte, scale to 16-bit range
            samples[i] = (short)((sbyte)data[i] << 8);
        }

        return samples;
    }

    /// <summary>
    ///     Reads 16-bit little-endian signed PCM directly.
    /// </summary>
    /// <param name="data">The original little-endian PCM16 bytes, retaining the existing odd-byte truncation.</param>
    /// <param name="cancellationToken">Cancels before allocation and after the existing block copy.</param>
    /// <returns>The unchanged complete PCM16 samples.</returns>
    /// <exception cref="OperationCanceledException">Sample copying is canceled.</exception>
    internal static short[] DecodePcm16(byte[] data, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var sampleCount = data.Length / 2;
        var samples = new short[sampleCount];
        Buffer.BlockCopy(data, 0, samples, 0, sampleCount * 2);
        cancellationToken.ThrowIfCancellationRequested();
        return samples;
    }

    private static bool IsAllZeros(ReadOnlySpan<byte> data)
    {
        return data.IndexOfAnyExcept((byte)0) < 0;
    }

    private static long? GetDecodedFrameCount(uint dataSize, uint bits)
    {
        return bits switch
        {
            4 => (long)dataSize * 2,
            8 => dataSize,
            0 or 16 => dataSize / 2,
            _ => null
        };
    }

    public sealed record KatSampleInfo(
        int Index,
        int DataSize,
        int SampleRate,
        int Channels,
        string Encoding)
    {
        public long? DecodedFrameCount { get; init; }
    }

    private sealed class KatEntry
    {
        public uint Offset { get; init; }
        public uint Size { get; init; }
        public uint SampleRate { get; init; }
        public uint Bits { get; init; }
    }
}
