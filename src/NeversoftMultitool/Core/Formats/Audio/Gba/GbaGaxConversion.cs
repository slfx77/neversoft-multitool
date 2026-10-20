using NeversoftMultitool.Core.BinaryIO;
using Slfx77.Multitool.Media.Audio;

namespace NeversoftMultitool.Core.Formats.Audio.Gba;

/// <summary>Renders borrowed GAX ROM content through bounded exact PCM blocks and source-protected WAV publication.</summary>
internal static class GbaGaxConversion
{
    /// <summary>Exports one selected row or the complete original catalog without taking ownership of the ROM source.</summary>
    /// <param name="request">The borrowed source or prepared ROM, optional row, and caller-planned output name.</param>
    /// <param name="cancellationToken">Cancels source admission, rendering, bounded writes and publication.</param>
    /// <returns>The existing catalog counts and messages, with exact frame/rate details only for a successful selected row.</returns>
    /// <exception cref="OperationCanceledException">Cancellation is observed before or after reading, during rendering, or before publication.</exception>
    /// <exception cref="Exception">A source read, renderer, output validation or publication fails; completed outputs remain available.</exception>
    internal static AudioConvertResult Convert(AudioConversionRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var rom = request.Payload ?? request.Source.ReadBytes();
        cancellationToken.ThrowIfCancellationRequested();
        if (request.GaxEntry is { } selected)
        {
            return ConvertEntry(rom, selected, Path.Combine(request.OutputDirectory, request.OutputStem + ".wav"),
                request.Source.FileSystemPath, request.SampleRate, request.GaxWaveSets, request.GaxSongHeaders,
                cancellationToken);
        }

        var entries = GbaGaxCatalog.Enumerate(rom);
        cancellationToken.ThrowIfCancellationRequested();
        if (entries.Count == 0)
        {
            return new AudioConvertResult { Skipped = true, ErrorMessage = "Not a GAX Sound Engine ROM" };
        }

        var directory = Path.Combine(request.OutputDirectory, request.OutputStem);
        Directory.CreateDirectory(directory);
        var written = 0;
        GbaGaxBatchOperation.Execute(entries.Count, (index, token) =>
        {
            var entry = entries[index];
            return ConvertEntry(rom, entry, Path.Combine(directory, entry.Name + ".wav"),
                request.Source.FileSystemPath, 0, null, null, token);
        }, (_, result) => written += result.SamplesWritten, cancellationToken);

        return new AudioConvertResult
        {
            Success = written > 0,
            SamplesWritten = written,
            ErrorMessage = written > 0 ? null : "No GAX content rendered"
        };
    }

    /// <summary>Prefetches actual audio before staging one WAV and consumes each reused sample block before advancing its producer.</summary>
    /// <param name="rom">The borrowed ROM, unchanged throughout synchronous rendering.</param>
    /// <param name="entry">The exact selected catalog row; stale rows produce no output.</param>
    /// <param name="outputPath">The complete planned WAV destination.</param>
    /// <param name="sourcePath">The original physical input protected against output aliases, or null for an archived source.</param>
    /// <param name="sampleRateOverride">The selected stored-sample rate; zero keeps the catalog rate and songs ignore this value.</param>
    /// <param name="waveSets">Optional immutable sample metadata discovered from this exact retained ROM; null uses ordinary discovery.</param>
    /// <param name="songHeaders">Optional immutable song headers discovered from this exact retained ROM; null uses ordinary discovery.</param>
    /// <param name="cancellationToken">Cancels generation, staged writes and publication.</param>
    /// <returns>One published file with exact frame/rate details, or the original no-content result without a WAV.</returns>
    /// <exception cref="Exception">Rendering, source protection, writing or publication fails without replacing a prior destination.</exception>
    private static AudioConvertResult ConvertEntry(byte[] rom, GbaGaxEntry entry, string outputPath,
        string? sourcePath, int sampleRateOverride, IReadOnlyList<GbaGaxAudio.GaxWaveSet>? waveSets,
        IReadOnlyList<GbaGaxMusic.GaxSongHeader>? songHeaders, CancellationToken cancellationToken)
    {
        var blocks = GbaGaxCatalog.RenderBlocks(rom, entry, out var sampleRate, token: cancellationToken,
            waveSets: waveSets, songHeaders: songHeaders);
        if (entry.Kind == GbaGaxEntryKind.Sample && sampleRateOverride != 0)
        {
            sampleRate = sampleRateOverride;
        }
        using var cursor = blocks.GetEnumerator();
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var hasBlock = cursor.MoveNext();
            cancellationToken.ThrowIfCancellationRequested();
            if (!hasBlock)
            {
                return new AudioConvertResult { ErrorMessage = "No GAX content rendered" };
            }
            if (!cursor.Current.IsEmpty)
            {
                break;
            }
        }

        long frames = 0;
        TransactionalOutputFile.WriteTransactionally(outputPath, [sourcePath], stage =>
        {
            using var output = new FileStream(stage, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            frames = WaveExporter.WritePcm16Blocks(output, sampleRate, 1,
                CurrentAndRemaining(cursor, cancellationToken), cancellationToken);
        }, cancellationToken);

        return new AudioConvertResult
        {
            Success = true,
            SamplesWritten = 1,
            PcmFrameCount = frames,
            OutputSampleRate = sampleRate
        };
    }

    /// <summary>Replays a prefetched block and the remaining synchronous sequence without owning its original cursor.</summary>
    /// <param name="cursor">The borrowed cursor positioned at its first nonempty block; its caller disposes it exactly once.</param>
    /// <param name="cancellationToken">Cancels before each block and after the producer advances or reaches its end.</param>
    /// <returns>Borrowed blocks whose storage remains valid until the next enumeration request.</returns>
    private static IEnumerable<ReadOnlyMemory<short>> CurrentAndRemaining(
        IEnumerator<ReadOnlyMemory<short>> cursor, CancellationToken cancellationToken)
    {
        do
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return cursor.Current;
            cancellationToken.ThrowIfCancellationRequested();
        }
        while (cursor.MoveNext());
        cancellationToken.ThrowIfCancellationRequested();
    }
}
