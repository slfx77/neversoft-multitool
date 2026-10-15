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
    private static List<KatSampleInfo> EnumerateSamplesFromStream(Stream stream,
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

    /// <summary>
    ///     Extracts a single KAT sample by index to a WAV file.
    ///     Returns the output path on success, or null on failure.
    /// </summary>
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

    /// <summary>In-memory variant.</summary>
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
    /// <remarks>The complete selected-entry and PCM arrays remain; only whole-bank buffering is removed.</remarks>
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
    private static string? ExtractSingleFromStream(Stream stream, string stem, int sampleIndex, string outputDir,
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

        stream.Position = entry.Offset;
        var rawData = reader.ReadBytes((int)entry.Size);
        cancellationToken.ThrowIfCancellationRequested();
        if (IsAllZeros(rawData))
        {
            return null;
        }

        var pcm = entry.Bits switch
        {
            4 => DecodeAicaAdpcm(rawData, cancellationToken),
            8 => DecodePcm8(rawData, cancellationToken),
            0 or 16 => DecodePcm16(rawData, cancellationToken),
            _ => []
        };

        if (pcm.Length == 0)
        {
            return null;
        }

        var wavPath = Path.Combine(outputDir, $"{stem}_{sampleIndex:D3}.wav");
        cancellationToken.ThrowIfCancellationRequested();
        WavWriter.WritePcm16(wavPath, (int)entry.SampleRate, 1, pcm);
        cancellationToken.ThrowIfCancellationRequested();
        return wavPath;
    }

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

    /// <summary>In-memory variant.</summary>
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
    /// any WAV is created. Existing per-entry encoded and decoded arrays remain; base OpenRead fallbacks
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

            stream.Position = entry.Offset;
            var rawData = reader.ReadBytes((int)entry.Size);
            cancellationToken.ThrowIfCancellationRequested();

            if (IsAllZeros(rawData))
            {
                continue;
            }

            short[] pcm;
            switch (entry.Bits)
            {
                case 4:
                    pcm = DecodeAicaAdpcm(rawData, cancellationToken);
                    break;
                case 8:
                    pcm = DecodePcm8(rawData, cancellationToken);
                    break;
                case 0:
                case 16:
                    pcm = DecodePcm16(rawData, cancellationToken);
                    break;
                default:
                    continue;
            }

            if (pcm.Length > 0)
            {
                var wavPath = Path.Combine(outDir, $"{i:D3}.wav");
                cancellationToken.ThrowIfCancellationRequested();
                WavWriter.WritePcm16(wavPath, (int)entry.SampleRate, 1, pcm);
                filesWritten++;
            }
        }

        return new AudioConvertResult { Success = true, SamplesWritten = filesWritten };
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
    private static short[] DecodeAicaAdpcm(byte[] data, CancellationToken cancellationToken = default)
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
    private static short[] DecodePcm8(byte[] data, CancellationToken cancellationToken = default)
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
    private static short[] DecodePcm16(byte[] data, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var sampleCount = data.Length / 2;
        var samples = new short[sampleCount];
        Buffer.BlockCopy(data, 0, samples, 0, sampleCount * 2);
        cancellationToken.ThrowIfCancellationRequested();
        return samples;
    }

    private static bool IsAllZeros(byte[] data)
    {
        return data.AsSpan().IndexOfAnyExcept((byte)0) < 0;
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
