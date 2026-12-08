// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Audio;
using Slfx77.Multitool.Media.Audio;

namespace NeversoftMultitool.Core.Formats.Gbc;

/// <summary>Exports THPS3's stored Wave RAM samples at the nominal hardware rate.</summary>
internal static class GbcThps3WaveAudition
{
    internal const string Format = "GBC wave audition";
    internal const int SampleRate = 8192;

    internal static bool HasCartridgeExtension(string path) =>
        Path.GetExtension(path).Equals(".gbc", StringComparison.OrdinalIgnoreCase);

    internal static GbcThps3AudioCatalog Load(Stream source, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var bytes = new byte[GbcThps3AudioCatalog.SupportedRomBytes];
        source.ReadExactly(bytes);
        if (source.ReadByte() != -1)
        {
            throw new InvalidDataException("Unsupported THPS3 GBC cartridge extent.");
        }
        return GbcThps3AudioCatalog.Load(bytes, token);
    }

    internal static byte[] EncodeWav(ReadOnlySpan<byte> samples)
    {
        using var output = new MemoryStream();
        WriteWav(output, samples);
        return output.ToArray();
    }

    internal static AudioConvertResult Export(GbcThps3AudioCatalog catalog, int? streamIndex, string outputDirectory,
        string stem, IReadOnlyList<string?> protectedSources, CancellationToken token)
    {
        IReadOnlyList<GbcThps3AudioCatalog.WaveStream> streams = streamIndex is { } selected
            ? [catalog.GetStream(selected)] : catalog.Streams;
        var destinations = streams.Select(entry => Path.Combine(outputDirectory,
            FormattableString.Invariant($"{stem}_wave_{entry.Index:D2}_audition.wav"))).ToArray();
        foreach (var path in destinations)
        {
            TransactionalOutputFile.RejectSourceAliases(path, protectedSources, token);
            if (Directory.Exists(path))
            {
                throw new IOException("A Wave RAM audition destination is a directory.");
            }
        }
        for (var i = 0; i < streams.Count; i++)
        {
            var samples = catalog.ReadNibbleIndices(streams[i].Index);
            TransactionalOutputFile.WriteTransactionally(destinations[i], protectedSources, temporary =>
            {
                using var output = File.Create(temporary);
                WriteWav(output, samples);
            }, token);
        }
        return new AudioConvertResult
        {
            Success = true,
            SamplesWritten = streams.Count,
            OutputPath = streamIndex.HasValue ? destinations[0] : null
        };
    }

    private static void WriteWav(Stream output, ReadOnlySpan<byte> values)
    {
        var samples = new short[values.Length];
        for (var i = 0; i < samples.Length; i++)
        {
            samples[i] = (short)(values[i] * 4369 + short.MinValue);
        }
        WaveExporter.WritePcm16(output, SampleRate, 1, samples);
    }
}
