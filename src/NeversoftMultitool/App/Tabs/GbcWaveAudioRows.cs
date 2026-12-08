// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Audio;
using NeversoftMultitool.Core.Formats.Gbc;

namespace NeversoftMultitool;

/// <summary>Connects the verified THPS3 Wave RAM resources to the Audio browser's bank workflow.</summary>
internal static class GbcWaveAudioRows
{
    internal static AudioFileEntry? TryCreate(AssetSource source, string relativePath, long size, CancellationToken token)
    {
        if (size != GbcThps3AudioCatalog.SupportedRomBytes)
        {
            return null;
        }

        GbcThps3AudioCatalog catalog;
        try
        {
            catalog = AudioSourceInput.ExecuteReadable(source, cursor => GbcThps3WaveAudition.Load(cursor, token), token);
        }
        catch (Exception error) when ((error is IOException or InvalidDataException or UnauthorizedAccessException) &&
                                      AudioSourceInput.GetRetirement(error) is null)
        {
            token.ThrowIfCancellationRequested();
            return null;
        }
        return new AudioFileEntry
        {
            FileName = source.EntryName,
            AudioFormat = GbcThps3WaveAudition.Format,
            Source = source,
            RelativePath = relativePath,
            Size = size,
            StandardMetadataPrepared = true,
            GbcWaveCatalog = catalog
        };
    }

    internal static List<AudioSampleEntry> Enumerate(AudioFileEntry parent) => parent.GbcWaveCatalog!.Streams
        .Select(stream => new AudioSampleEntry
        {
            Parent = parent,
            SampleIndex = stream.Index,
            Encoding = GbcThps3WaveAudition.Format,
            SampleRate = GbcThps3WaveAudition.SampleRate,
            Channels = 1,
            DataSize = stream.Source.Bytes,
            DurationSeconds = stream.StoredNibbles / (double)GbcThps3WaveAudition.SampleRate
        }).ToList();

    internal static AudioConvertResult Export(AudioFileEntry parent, int? streamIndex, string directory, string stem,
        CancellationToken token)
    {
        var physical = parent.Source is ArchiveAssetSource archive
            ? archive.Backend.ArchivePath : parent.Source.FileSystemPath;
        return GbcThps3WaveAudition.Export(parent.GbcWaveCatalog!, streamIndex, directory, stem, [physical], token);
    }
}
