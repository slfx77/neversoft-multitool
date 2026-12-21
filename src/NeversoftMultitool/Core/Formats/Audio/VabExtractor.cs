using System.Buffers.Binary;
using System.Text;
using NeversoftMultitool.Core.BinaryIO;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>
///     Extracts audio samples from PS1 VAB (VAG Body) sound bank files.
///     Each VAB contains multiple VAG waveforms encoded as SPU-ADPCM.
///     Produces one WAV file per waveform in a subdirectory.
/// </summary>
public static class VabExtractor
{
    private const int NeutralMidiNote = 60;
    private const int RawSpuBaseRate = 44100;
    private const int HeaderSize = 0x20;
    private const int ProgramTableOffset = 0x20;
    private const int ProgramEntrySize = 16;
    private const int ProgramSlots = 128;
    private const int ToneEntrySize = 32;
    private const int TonesPerProgram = 16;
    private const int VagSizeTableEntries = 256;
    public const int DefaultSampleRate = 11025;

    /// <summary>
    ///     Enumerates samples in a VAB file without decoding audio data.
    ///     Returns the index and data size of each valid (non-zero) VAG waveform.
    /// </summary>
    public static List<VabSampleInfo> EnumerateSamples(string inputPath)
    {
        using var stream = File.OpenRead(inputPath);
        return EnumerateSamplesFromStream(stream);
    }

    /// <summary>In-memory variant.</summary>
    public static List<VabSampleInfo> EnumerateSamples(byte[] data)
    {
        using var stream = new MemoryStream(data, false);
        return EnumerateSamplesFromStream(stream);
    }

    /// <summary>Enumerates an original asset after its complete encoded bank has been captured and its cursor closed.</summary>
    /// <param name="source">The borrowed asset; its source or archive lease remains owned by the caller.</param>
    /// <param name="cancellationToken">Cancels capture, metadata reads and traversal between samples.</param>
    /// <returns>The original nonzero sample identities, suggested rates and nullable decoded frame counts.</returns>
    /// <exception cref="ArgumentNullException">The source is null.</exception>
    /// <exception cref="OperationCanceledException">The caller's request is canceled.</exception>
    /// <exception cref="IOException">Source capture, metadata access or owned-cursor retirement fails.</exception>
    /// <remarks>Shared's seekable snapshot bounds capture memory; it owns temporary disk proportional to the bank.
    /// A source using the base OpenRead implementation can still allocate its existing ReadBytes payload.</remarks>
    public static List<VabSampleInfo> EnumerateSamples(AssetSource source,
        CancellationToken cancellationToken = default) =>
        ReadCapturedSource(source, stream => EnumerateSamplesFromStream(stream, cancellationToken), cancellationToken);

    /// <summary>Projects the unchanged bank layout and per-sample end markers from a borrowed seekable cursor.</summary>
    /// <param name="stream">The input positioned at the VAB header; ownership remains with the caller.</param>
    /// <param name="cancellationToken">Cancels metadata reads and traversal between samples.</param>
    /// <returns>The original ordered sample metadata, or an empty list for an unrecognized header.</returns>
    /// <exception cref="IOException">The borrowed cursor cannot supply the existing metadata grammar.</exception>
    /// <exception cref="OperationCanceledException">The request is canceled.</exception>
    internal static List<VabSampleInfo> EnumerateSamplesFromStream(Stream stream,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var reader = new BinaryReader(stream, Encoding.ASCII, true);

        var layout = ReadLayout(reader, cancellationToken);
        if (layout == null)
        {
            return [];
        }

        var results = new List<VabSampleInfo>();
        var sampleOffset = layout.VagDataOffset + layout.VagSizes[0];
        for (var v = 1; v <= layout.Header.VagCount && v < VagSizeTableEntries; v++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var size = layout.VagSizes[v];
            if (size <= 0)
            {
                continue;
            }

            long? decodedFrameCount = null;
            if (IsDataRangeWithinStream(sampleOffset, size, stream.Length))
            {
                decodedFrameCount = CountDecodedSamples(stream, sampleOffset, size);
                cancellationToken.ThrowIfCancellationRequested();
            }

            results.Add(new VabSampleInfo(
                v,
                size,
                GetSuggestedSampleRate(layout, v))
            {
                DecodedFrameCount = decodedFrameCount
            });
            sampleOffset += size;
        }

        return results;
    }

    private static long CountDecodedSamples(Stream stream, long offset, int byteCount)
    {
        stream.Position = offset;
        return SpuAdpcm.CountDecodedSamples(stream, byteCount);
    }

    /// <summary>
    ///     Extracts a single VAG sample by index to a WAV file.
    ///     Returns the output path on success, or null on failure.
    /// </summary>
    public static string? ExtractSingleToWav(string inputPath, int sampleIndex, string outputDir,
        int sampleRate = 0)
    {
        try
        {
            using var stream = File.OpenRead(inputPath);
            return ExtractSingleToWavFromStream(stream, Path.GetFileNameWithoutExtension(inputPath),
                sampleIndex, outputDir, sampleRate);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>In-memory variant.</summary>
    public static string? ExtractSingleToWav(byte[] data, string stem, int sampleIndex, string outputDir,
        int sampleRate = 0)
    {
        try
        {
            using var stream = new MemoryStream(data, false);
            return ExtractSingleToWavFromStream(stream, stem, sampleIndex, outputDir, sampleRate);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Prepares one original bank with bounded capture memory before extracting a selected waveform.</summary>
    /// <param name="source">The borrowed asset whose source or archive lease remains owned by the caller.</param>
    /// <param name="stem">The unchanged basename for the stem_index.wav preview output.</param>
    /// <param name="sampleIndex">The original one-based VAG index, including sparse bank slots.</param>
    /// <param name="outputDir">The caller's existing preview destination.</param>
    /// <param name="sampleRate">A positive override, or zero to use the original tone-table rate.</param>
    /// <param name="cancellationToken">Cancels capture, metadata and the boundaries around decoding and writing.</param>
    /// <returns>The original WAV path, or null for a decoder, selected-range or output failure.</returns>
    /// <exception cref="ArgumentNullException">The source is null.</exception>
    /// <exception cref="OperationCanceledException">The caller's request is canceled.</exception>
    /// <exception cref="IOException">Source capture or owned-input retirement fails before or after decoding.</exception>
    /// <remarks>The existing whole-bank capture remains; selected extents and PCM use bounded rereads without another snapshot.</remarks>
    public static string? ExtractSingleSourceToWav(AssetSource source, string stem, int sampleIndex,
        string outputDir, int sampleRate = 0, CancellationToken cancellationToken = default) =>
        ReadCapturedSource(source, stream =>
        {
            try
            {
                return ExtractSingleToWavFromStream(stream, stem, sampleIndex, outputDir, sampleRate, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch
            {
                cancellationToken.ThrowIfCancellationRequested();
                return null;
            }
        }, cancellationToken);

    /// <summary>Extracts one admitted waveform through the existing decoder and filename/rate policy.</summary>
    /// <param name="stream">The caller-owned seekable bank cursor positioned at its header.</param>
    /// <param name="stem">The original output basename.</param>
    /// <param name="sampleIndex">The original one-based VAG index.</param>
    /// <param name="outputDir">The caller's output destination.</param>
    /// <param name="sampleRate">A positive override, or zero for tone-table interpretation.</param>
    /// <param name="cancellationToken">Cancels metadata, selected reads and bounded waveform decoding/writing.</param>
    /// <returns>The WAV path, or null for an invalid index, range or empty waveform.</returns>
    /// <exception cref="IOException">Existing metadata reads or WAV writing fail.</exception>
    /// <exception cref="OperationCanceledException">The request is canceled.</exception>
    internal static string? ExtractSingleToWavFromStream(
        Stream stream, string stem, int sampleIndex, string outputDir, int sampleRate,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var reader = new BinaryReader(stream, Encoding.ASCII, true);

        var layout = ReadLayout(reader, cancellationToken);
        if (layout == null || sampleIndex < 1 || sampleIndex > layout.Header.VagCount ||
            sampleIndex >= VagSizeTableEntries)
        {
            return null;
        }

        var size = layout.VagSizes[sampleIndex];
        if (size <= 0)
        {
            return null;
        }

        var currentOffset = layout.VagDataOffset;
        for (var v = 0; v < sampleIndex; v++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            currentOffset += layout.VagSizes[v];
        }

        if (!IsDataRangeWithinStream(currentOffset, size, stream.Length))
        {
            return null;
        }

        var frames = CountSelectedWaveform(stream, currentOffset, size, cancellationToken);
        if (frames == 0)
        {
            return null;
        }

        var wavPath = Path.Combine(outputDir, $"{stem}_{sampleIndex:D3}.wav");
        var resolvedSampleRate = sampleRate > 0 ? sampleRate : GetSuggestedSampleRate(layout, sampleIndex);
        WritePreparedWaveform(stream, currentOffset, frames, wavPath, resolvedSampleRate, cancellationToken);
        return wavPath;
    }

    public static AudioConvertResult ExtractToWav(string inputPath, string outputDir,
        int sampleRate = DefaultSampleRate)
    {
        try
        {
            using var stream = File.OpenRead(inputPath);
            return ExtractToWavFromStream(stream, Path.GetFileNameWithoutExtension(inputPath), outputDir, sampleRate);
        }
        catch (Exception ex)
        {
            return new AudioConvertResult { ErrorMessage = ex.Message };
        }
    }

    /// <summary>In-memory variant.</summary>
    public static AudioConvertResult ExtractToWav(byte[] data, string stem, string outputDir,
        int sampleRate = DefaultSampleRate)
    {
        try
        {
            using var stream = new MemoryStream(data, false);
            return ExtractToWavFromStream(stream, stem, outputDir, sampleRate);
        }
        catch (Exception ex)
        {
            return new AudioConvertResult { ErrorMessage = ex.Message };
        }
    }

    /// <summary>Captures one complete original bank before applying its unchanged sample preflight and extraction.</summary>
    /// <param name="source">The borrowed asset whose source or archive lease remains owned by the caller.</param>
    /// <param name="stem">The preplanned bank subdirectory name.</param>
    /// <param name="outputDir">The caller's output root.</param>
    /// <param name="sampleRate">A positive override, or zero for tone-table interpretation; the default remains 11025 Hz.</param>
    /// <param name="cancellationToken">Cancels capture, metadata, preflight and boundaries between waveform outputs.</param>
    /// <returns>The original extraction result; decoder and output failures retain their ErrorMessage policy.</returns>
    /// <exception cref="ArgumentNullException">The source is null.</exception>
    /// <exception cref="OperationCanceledException">The caller's request is canceled; successful prior outputs remain.</exception>
    /// <exception cref="IOException">Source capture or owned-input retirement fails outside decoder normalization.</exception>
    /// <remarks>Whole-bank capture and source closure precede output. Selected extents are observed completely, then reread with bounded PCM windows.</remarks>
    public static AudioConvertResult ExtractSourceToWav(AssetSource source, string stem, string outputDir,
        int sampleRate = DefaultSampleRate, CancellationToken cancellationToken = default) =>
        ReadCapturedSource(source,
            stream => ExtractPreparedToWav(stream, stem, outputDir, sampleRate, cancellationToken), cancellationToken);

    /// <summary>Writes the chosen original waveforms with the whole-bank output names and source-retirement policy.</summary>
    internal static AudioConvertResult ExtractSelectedSourceToWav(AssetSource source, string stem, string outputDir,
        int sampleRate, IReadOnlySet<VabMemberIdentity> members, CancellationToken cancellationToken) =>
        ReadCapturedSource(source,
            stream => ExtractPreparedToWav(stream, stem, outputDir, sampleRate, cancellationToken, members),
            cancellationToken);

    /// <summary>Uses the existing raw-bank result policy over a borrowed capture without reopening its original source.</summary>
    /// <param name="stream">One complete stable seekable bank, positioned at its header and retained by the caller.</param>
    /// <param name="stem">The unchanged bank output-directory stem.</param>
    /// <param name="outputDir">The caller-owned output root, including completed earlier files.</param>
    /// <param name="sampleRate">A positive override, or zero for the existing tone-table rate.</param>
    /// <param name="cancellationToken">The original operation token, never normalized into an ordinary failure.</param>
    /// <param name="members">An explicit raw waveform subset, or null for the entire bank.</param>
    /// <returns>The existing metadata, decoder or output result, including ordinary failure text.</returns>
    internal static AudioConvertResult ExtractPreparedToWav(Stream stream, string stem, string outputDir,
        int sampleRate, CancellationToken cancellationToken, IReadOnlySet<VabMemberIdentity>? members = null)
    {
        try
        {
            return ExtractToWavFromStream(stream, stem, outputDir, sampleRate, cancellationToken, members);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception error)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return new AudioConvertResult { ErrorMessage = error.Message };
        }
    }

    /// <summary>Owns one Shared snapshot around a caller's existing metadata or decoder policy.</summary>
    /// <typeparam name="TResult">The unchanged metadata, path or conversion result.</typeparam>
    /// <param name="source">The borrowed original asset; this method owns only its opened cursor and completed snapshot.</param>
    /// <param name="operation">The existing operation over the completed seekable bank positioned at zero.</param>
    /// <param name="cancellationToken">Cancels complete capture and the original operation's supported boundaries.</param>
    /// <returns>The operation result after snapshot retirement.</returns>
    /// <exception cref="ArgumentNullException">The source is null.</exception>
    /// <exception cref="OperationCanceledException">The caller's request is canceled.</exception>
    /// <exception cref="IOException">Capture, cursor closure, metadata or snapshot retirement fails.</exception>
    /// <remarks>Capture and original cursor closure precede operation admission. Failed retirement retains an active
    /// failure or completed result through AudioSourceInput's existing markers without owning the source lease.</remarks>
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

    /// <summary>Preflights every original waveform before writing ordered outputs through the existing SPU decoder.</summary>
    /// <param name="stream">The caller-owned seekable bank cursor positioned at its header.</param>
    /// <param name="stem">The original bank subdirectory name.</param>
    /// <param name="outputDir">The output root retained by the caller.</param>
    /// <param name="sampleRate">A positive override, or zero for tone-table interpretation.</param>
    /// <param name="cancellationToken">Cancels metadata, preflight and the boundaries around each waveform decode/write.</param>
    /// <returns>The original validation error or successful waveform count.</returns>
    /// <exception cref="IOException">Existing metadata reads or WAV writing fail.</exception>
    /// <exception cref="OperationCanceledException">The request is canceled; successful prior outputs remain.</exception>
    internal static AudioConvertResult ExtractToWavFromStream(
        Stream stream, string stem, string outputDir, int sampleRate, CancellationToken cancellationToken = default,
        IReadOnlySet<VabMemberIdentity>? members = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var reader = new BinaryReader(stream, Encoding.ASCII, true);

        var layout = ReadLayout(reader, cancellationToken);
        if (layout == null)
        {
            return new AudioConvertResult { ErrorMessage = "Invalid VAB header (missing pBAV magic)" };
        }

        if (members is not null && (members.Count == 0 || members.Any(member => !member.IsRaw ||
                member.SampleIndex <= 0 || member.SampleIndex >= VagSizeTableEntries ||
                member.SampleIndex > layout.Header.VagCount || layout.VagSizes[member.SampleIndex] <= 0)))
        {
            return new AudioConvertResult { ErrorMessage = "The selected VAB members do not match this bank" };
        }

        var preflightOffset = layout.VagDataOffset;
        for (var v = 0; v < VagSizeTableEntries; v++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var size = layout.VagSizes[v];
            if (size <= 0)
            {
                continue;
            }

            if (v > 0 && v <= layout.Header.VagCount &&
                !IsDataRangeWithinStream(preflightOffset, size, stream.Length))
            {
                return new AudioConvertResult
                {
                    ErrorMessage =
                        $"VAB sample {v} data range ({preflightOffset}, {size}) extends past end of file ({stream.Length} bytes)"
                };
            }

            preflightOffset += size;
        }

        var outDir = Path.Combine(outputDir, stem);
        var filesWritten = 0;

        var currentOffset = layout.VagDataOffset;
        for (var v = 0; v < VagSizeTableEntries; v++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var size = layout.VagSizes[v];
            if (size <= 0)
            {
                continue;
            }

            if (v > 0 && v <= layout.Header.VagCount &&
                (members is null || members.Contains(new VabMemberIdentity(v))))
            {
                var frames = CountSelectedWaveform(stream, currentOffset, size, cancellationToken);
                if (frames > 0)
                {
                    var wavPath = Path.Combine(outDir, $"{v:D3}.wav");
                    var resolvedSampleRate = sampleRate > 0 ? sampleRate : GetSuggestedSampleRate(layout, v);
                    WritePreparedWaveform(stream, currentOffset, frames, wavPath, resolvedSampleRate, cancellationToken);
                    filesWritten++;
                }
            }

            currentOffset += size;
        }

        if (members is not null && filesWritten != members.Count)
        {
            return new AudioConvertResult
            {
                SamplesWritten = filesWritten,
                ErrorMessage = $"{filesWritten} of {members.Count} selected VAB waveforms were written."
            };
        }

        return new AudioConvertResult { Success = true, SamplesWritten = filesWritten };
    }

    /// <summary>Observes all selected bytes before counting only the actual prefix returned before EOF.</summary>
    /// <param name="stream">The borrowed seekable bank cursor, left open and reused for counting and writing.</param>
    /// <param name="offset">The original selected waveform offset.</param>
    /// <param name="size">The original eight-byte-unit extent, bounded by the VAB size table.</param>
    /// <param name="cancellationToken">Cancels between bounded reads and around the count pass.</param>
    /// <returns>Complete decoded frames through the first end marker, excluding a partial trailing block.</returns>
    /// <exception cref="IOException">Reading or repositioning the original cursor fails.</exception>
    /// <exception cref="OperationCanceledException">The request is canceled.</exception>
    /// <remarks>Full selected-extent I/O precedes end-marker interpretation, as with BinaryReader.ReadBytes.
    /// Actual EOF limits the count/decode extent rather than becoming a new truncation error. The cursor is
    /// reread, not frozen: mutable inputs can change or fail between passes. Source entry points already use
    /// their existing complete-bank snapshot; no second payload snapshot or ownership layer is created.</remarks>
    private static long CountSelectedWaveform(Stream stream, long offset, int size,
        CancellationToken cancellationToken)
    {
        stream.Position = offset;
        var buffer = new byte[Math.Min(size, 64 * 1024)];
        var remaining = size;
        while (remaining > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var count = stream.Read(buffer.AsSpan(0, Math.Min(remaining, buffer.Length)));
            cancellationToken.ThrowIfCancellationRequested();
            if (count == 0)
            {
                break;
            }
            remaining -= count;
        }

        stream.Position = offset;
        var frames = SpuAdpcm.CountDecodedSamples(stream, size - remaining);
        cancellationToken.ThrowIfCancellationRequested();
        return frames;
    }

    /// <summary>Writes one counted mono waveform with the existing direct overwrite and partial-output policy.</summary>
    /// <param name="input">The borrowed selected waveform cursor.</param>
    /// <param name="offset">The original selected waveform offset, reused after full-extent observation.</param>
    /// <param name="frames">Complete decoded frames through the first end marker, always positive here.</param>
    /// <param name="path">The unchanged flat or bank-relative WAV path.</param>
    /// <param name="sampleRate">The existing positive override or tone-table rate.</param>
    /// <param name="cancellationToken">Checked by the shared mono writer and after completion.</param>
    /// <exception cref="IOException">Directory creation, output creation, writing or closing fails.</exception>
    /// <exception cref="OperationCanceledException">The request is canceled; direct output can remain partial.</exception>
    private static void WritePreparedWaveform(Stream input, long offset, long frames, string path, int sampleRate,
        CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }
        using (var output = File.Create(path))
        {
            WavWriter.WritePcm16Header(output, sampleRate, 1, frames);
            SpuAdpcm.WriteMonoSamples(input, offset, frames, output, cancellationToken);
        }
        cancellationToken.ThrowIfCancellationRequested();
    }

    private static bool IsDataRangeWithinStream(long offset, int size, long streamLength)
    {
        return offset >= 0 &&
               offset <= streamLength &&
               size >= 0 &&
               size <= streamLength - offset;
    }

    /// <summary>Reads the unchanged header, complete program/tone tables and fixed VAG size table.</summary>
    /// <param name="reader">The borrowed seekable bank reader positioned at its header.</param>
    /// <param name="cancellationToken">Cancels between bounded metadata reads.</param>
    /// <returns>The original layout, or null when the header is unrecognized.</returns>
    /// <exception cref="IOException">The original table grammar cannot be read.</exception>
    /// <exception cref="OperationCanceledException">The request is canceled.</exception>
    private static VabLayout? ReadLayout(BinaryReader reader, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var header = ReadHeader(reader);
        if (header == null)
        {
            return null;
        }

        var programToneCounts = ReadProgramToneCounts(reader, header.ProgramCount, cancellationToken);
        var toneMap = ReadToneMap(reader, header.ProgramCount, header.VagCount, programToneCounts, cancellationToken);
        var vagSizes = ReadVagSizes(reader, cancellationToken);

        return new VabLayout(header, vagSizes, toneMap, reader.BaseStream.Position);
    }

    /// <summary>Reads each original program's first-byte tone count without changing table stride.</summary>
    /// <param name="reader">The borrowed bank reader.</param>
    /// <param name="programCount">The original header's program count.</param>
    /// <param name="cancellationToken">Cancels between program entries.</param>
    /// <returns>One tone count per original program.</returns>
    /// <exception cref="IOException">The table cannot be read.</exception>
    /// <exception cref="OperationCanceledException">The request is canceled.</exception>
    private static int[] ReadProgramToneCounts(BinaryReader reader, int programCount,
        CancellationToken cancellationToken)
    {
        var toneCounts = new int[programCount];
        reader.BaseStream.Position = ProgramTableOffset;

        for (var programIndex = 0; programIndex < programCount; programIndex++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            toneCounts[programIndex] = reader.ReadByte();
            reader.BaseStream.Position += ProgramEntrySize - 1;
        }

        return toneCounts;
    }

    /// <summary>Retains the original per-VAG majority tone and earliest-occurrence tie-breaking policy.</summary>
    /// <param name="reader">The borrowed bank reader.</param>
    /// <param name="programCount">The original number of programs.</param>
    /// <param name="vagCount">The original highest waveform index.</param>
    /// <param name="programToneCounts">The previously read counts, one per program.</param>
    /// <param name="cancellationToken">Cancels between fixed-size tone entries.</param>
    /// <returns>The original tone interpretation, or an empty map for an incomplete tone table.</returns>
    /// <exception cref="IOException">The tone table cannot be read.</exception>
    /// <exception cref="OperationCanceledException">The request is canceled.</exception>
    private static Dictionary<int, VabToneInfo> ReadToneMap(
        BinaryReader reader,
        int programCount,
        int vagCount,
        int[] programToneCounts,
        CancellationToken cancellationToken)
    {
        var toneInfos = new Dictionary<int, List<VabToneInfo>>();
        reader.BaseStream.Position = ProgramTableOffset + ProgramSlots * ProgramEntrySize;

        for (var programIndex = 0; programIndex < programCount; programIndex++)
        {
            var toneCount = Math.Min(programToneCounts[programIndex], TonesPerProgram);
            for (var toneIndex = 0; toneIndex < TonesPerProgram; toneIndex++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var toneBytes = reader.ReadBytes(ToneEntrySize);
                if (toneBytes.Length < ToneEntrySize)
                {
                    return [];
                }

                if (toneIndex >= toneCount)
                {
                    continue;
                }

                var vagIndex = BinaryPrimitives.ReadInt16LittleEndian(toneBytes.AsSpan(22, 2));
                if (vagIndex <= 0 || vagIndex > vagCount)
                {
                    continue;
                }

                var center = toneBytes[4];
                var shift = toneBytes[5];
                if (!toneInfos.TryGetValue(vagIndex, out var infoList))
                {
                    infoList = [];
                    toneInfos[vagIndex] = infoList;
                }

                infoList.Add(new VabToneInfo(center, shift, infoList.Count));
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        return toneInfos.ToDictionary(
            static pair => pair.Key,
            static pair => pair.Value
                .GroupBy(static info => (info.Center, info.Shift))
                .OrderByDescending(static group => group.Count())
                .ThenBy(static group => group.Min(static info => info.Order))
                .Select(static group => group.First() with { Order = 0 })
                .First());
    }

    /// <summary>Reads all 256 original encoded waveform extents in eight-byte units.</summary>
    /// <param name="reader">The borrowed bank reader positioned at the size table.</param>
    /// <param name="cancellationToken">Cancels between size entries.</param>
    /// <returns>The complete original byte extents, including reserved and zero slots.</returns>
    /// <exception cref="IOException">The size table cannot be read.</exception>
    /// <exception cref="OperationCanceledException">The request is canceled.</exception>
    private static int[] ReadVagSizes(BinaryReader reader, CancellationToken cancellationToken)
    {
        var vagSizes = new int[VagSizeTableEntries];
        for (var i = 0; i < VagSizeTableEntries; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            vagSizes[i] = reader.ReadUInt16() * 8;
        }

        return vagSizes;
    }

    private static int GetSuggestedSampleRate(VabLayout layout, int sampleIndex)
    {
        return layout.ToneMap.TryGetValue(sampleIndex, out var toneInfo)
            ? EstimateSampleRate(toneInfo.Center, toneInfo.Shift)
            : DefaultSampleRate;
    }

    private static int EstimateSampleRate(byte center, byte shift)
    {
        var fineTuneCents = shift * 100.0 / 128.0;
        var semitoneOffset = NeutralMidiNote - center - fineTuneCents / 100.0;
        var sampleRate = RawSpuBaseRate * Math.Pow(2.0, semitoneOffset / 12.0);
        return Math.Clamp((int)Math.Round(sampleRate), 2000, 96000);
    }

    private static VabHeader? ReadHeader(BinaryReader reader)
    {
        if (reader.BaseStream.Length < HeaderSize)
        {
            return null;
        }

        var magic = reader.ReadUInt32();
        if (magic != 0x56414270) // "pBAV" in little-endian
        {
            return null;
        }

        reader.ReadUInt32(); // version
        reader.ReadUInt32(); // vabId
        reader.ReadUInt32(); // totalSize
        reader.ReadUInt16(); // reserved (0xEEEE)
        var programCount = reader.ReadUInt16();
        reader.ReadUInt16(); // toneCount
        var vagCount = reader.ReadUInt16();

        return new VabHeader
        {
            ProgramCount = programCount,
            VagCount = vagCount
        };
    }

    public sealed record VabSampleInfo(int Index, int DataSize, int SampleRate)
    {
        public long? DecodedFrameCount { get; init; }
    }

    private readonly record struct VabToneInfo(byte Center, byte Shift, int Order);

    private sealed class VabLayout(VabExtractor.VabHeader header, int[] vagSizes, IReadOnlyDictionary<int, VabExtractor.VabToneInfo> toneMap,
        long vagDataOffset)
    {
        public VabHeader Header { get; } = header;
        public int[] VagSizes { get; } = vagSizes;
        public IReadOnlyDictionary<int, VabToneInfo> ToneMap { get; } = toneMap;
        public long VagDataOffset { get; } = vagDataOffset;
    }

    private sealed class VabHeader
    {
        public int ProgramCount { get; init; }
        public int VagCount { get; init; }
    }
}
