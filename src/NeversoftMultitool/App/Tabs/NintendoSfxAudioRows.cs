// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool;

/// <summary>Opens one physical Nintendo effects bank and describes its original sample occurrences.</summary>
internal static class NintendoSfxAudioRows
{
    internal static bool IsBankCandidate(string path) => NintendoSfxBank.HasBankName(path) &&
        Path.GetDirectoryName(path) is { } folder &&
        Path.GetFileName(folder).Equals("pak", StringComparison.OrdinalIgnoreCase) &&
        string.Equals(Path.GetFileName(Path.GetDirectoryName(folder)), "sounds", StringComparison.OrdinalIgnoreCase);

    internal static IReadOnlyList<AudioFileEntry> Read(string path, string relativePath,
        ExploreSourceLifetime owner, CancellationToken token)
    {
        var bank = NintendoSfxBank.Open(path, token);
        try
        {
            owner.RegisterResource(bank);
        }
        catch
        {
            bank.Dispose();
            throw;
        }

        var rows = new AudioFileEntry[bank.Samples.Count];
        for (var index = 0; index < rows.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            var sample = bank.GetSampleSource(index);
            rows[index] = new AudioFileEntry
            {
                FileName = sample.EntryName,
                RelativePath = Path.Combine(relativePath, sample.EntryName),
                AudioFormat = "DSP",
                Source = sample,
                Size = sample.EncodedSize,
                StandardMetadataPrepared = true,
                DurationSeconds = (double)sample.Sample.SampleCount / sample.SampleRate
            };
        }
        return rows;
    }
}
