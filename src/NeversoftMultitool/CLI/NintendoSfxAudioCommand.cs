// SPDX-License-Identifier: 0BSD

using System.Globalization;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Audio;
using Slfx77.Multitool.Core.Localization;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

internal static class NintendoSfxAudioCommand
{
    internal static int Execute(string input, string output, bool verbose, string? selection, IStringCatalog catalog,
        CancellationToken token)
    {
        try
        {
            using var bank = NintendoSfxBank.Open(input, token);
            var samples = Select(bank, selection);
            if (samples.Count == 0)
            {
                AudioCommand.WriteMessage(catalog, "CLI.Audio.NoFiles");
                return 0;
            }

            foreach (var sample in samples)
            {
                token.ThrowIfCancellationRequested();
                TransactionalOutputFile.RejectSourceAliases(Path.Combine(output, sample.Stem + ".wav"),
                    bank.ProtectedPaths, token);
            }
            Directory.CreateDirectory(output);
            AudioCommand.WriteMessage(catalog, "CLI.Audio.Found", samples.Count);
            var totals = new AudioCommand.ConversionTotals(verbose, catalog);
            foreach (var (sample, stem) in samples)
            {
                token.ThrowIfCancellationRequested();
                totals.Observe(stem, bank.Export(sample, stem, output, token));
            }
            return totals.Complete(samples.Count);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException
                                      or ArgumentException or NotSupportedException)
        {
            token.ThrowIfCancellationRequested();
            AudioCommand.WriteMessage(catalog, "CLI.Audio.Error", Markup.Escape(error.Message));
            return 1;
        }
    }

    private static IReadOnlyList<(NintendoSfxSample Sample, string Stem)> Select(NintendoSfxBank bank, string? selection)
    {
        var rows = bank.Samples.Select((s, index) =>
            (Sample: s, Stem: FormattableString.Invariant($"{bank.Name}_{s.Checksum:X8}_{index:D3}"))).ToArray();
        if (selection is null)
        {
            return rows;
        }
        if (selection.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            selection = selection[2..];
        }
        if (selection.Length != 8 || !uint.TryParse(selection, NumberStyles.AllowHexSpecifier,
                CultureInfo.InvariantCulture, out var checksum))
        {
            throw new InvalidDataException("Select a raw sound by its eight-digit hexadecimal checksum.");
        }

        var matches = rows.Where(row => row.Sample.Checksum == checksum).ToArray();
        return matches.Length == 1 ? matches
            : throw new InvalidDataException($"Sound checksum {checksum:X8} matches {matches.Length} entries.");
    }
}
