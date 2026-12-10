// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Audio;
using Slfx77.Multitool.Core.Playback;

namespace NeversoftMultitool;

/// <summary>Lists the original Wii stream pairs of one language's index as rows of their own.</summary>
internal static class ProvingGroundWiiAudioRows
{
    private const string WadName = "streamsn.wad";

    internal static bool HasWadName(string path) =>
        Path.GetFileName(path).Equals(WadName, StringComparison.OrdinalIgnoreCase);

    internal static IReadOnlyList<AudioFileEntry> ReadWad(string wadPath, string? relativeFolder,
        CancellationToken token)
    {
        var indexPath = ProvingGroundWiiStreamBank.FindIndexes(wadPath, token).FirstOrDefault();
        return indexPath is null ? [] : ReadIndex(indexPath, relativeFolder, token);
    }

    internal static IReadOnlyList<AudioFileEntry> ReadIndex(string indexPath, string? relativeFolder,
        CancellationToken token)
    {
        var bank = ProvingGroundWiiStreamBank.Open(indexPath, token);
        var relativeIndex = Path.Combine(relativeFolder ?? string.Empty, Path.GetFileName(indexPath));
        var rows = new List<AudioFileEntry>();
        foreach (var pair in bank.Pairs)
        {
            token.ThrowIfCancellationRequested();
            var cue = bank.CreateCue(pair, token);
            rows.Add(new AudioFileEntry
            {
                FileName = cue.Title + ".wav",
                RelativePath = Path.Combine(relativeIndex, cue.EntryName),
                AudioFormat = "DSP",
                Details = "Stereo DSP-ADPCM",
                Source = cue,
                Size = cue.Length,
                StandardMetadataPrepared = true,
                DurationSeconds = (double)cue.FrameCount / cue.SampleRate
            });
        }
        return rows;
    }

    internal static Task<PreparedMediaFile> PreparePlaybackAsync(ProvingGroundWiiStereoSource cue,
        CancellationToken token)
    {
        return PreparedMediaFile.CreateAsync((output, cancellationToken) =>
        {
            cue.WriteWave(output, cancellationToken);
            return Task.CompletedTask;
        }, ".wav", cue.WaveLength, token);
    }
}
