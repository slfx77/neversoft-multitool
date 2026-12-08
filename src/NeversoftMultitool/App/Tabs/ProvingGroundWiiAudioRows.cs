// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Audio;
using Slfx77.Multitool.Core.Playback;

namespace NeversoftMultitool;

/// <summary>Projects original Wii stream pairs into the Audio browser's retained source.</summary>
internal static class ProvingGroundWiiAudioRows
{
    private const string WadName = "streamsn.wad";

    internal static bool HasWadName(string path) =>
        Path.GetFileName(path).Equals(WadName, StringComparison.OrdinalIgnoreCase);

    internal static IReadOnlyList<AudioFileEntry> ReadWad(string wadPath, string? relativeFolder,
        ExploreSourceLifetime owner, CancellationToken token)
    {
        var indexPath = ProvingGroundWiiStreamBank.FindIndexes(wadPath, token).FirstOrDefault();
        return indexPath is null ? [] : ReadIndex(indexPath, relativeFolder, owner, token);
    }

    internal static IReadOnlyList<AudioFileEntry> ReadIndex(string indexPath, string? relativeFolder,
        ExploreSourceLifetime owner, CancellationToken token)
    {
        var bank = ProvingGroundWiiStreamBank.Open(indexPath, token);
        try
        {
            owner.RegisterResource(bank);
        }
        catch (Exception error)
        {
            var retirement = new ExploreArchiveOwner(bank);
            try { retirement.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
            catch (Exception cleanup)
            {
                error.Data[AudioSourceInput.RetirementDataKey] = retirement;
                error.Data["ProvingGroundWiiAudioRows.CleanupFailure"] = cleanup;
            }
            throw;
        }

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
