using System.Globalization;
using NeversoftMultitool.Core.Formats.Audio;
using NeversoftMultitool.Core.QbKey;
using Slfx77.Multitool.Core.Localization;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

internal static class ProvingGroundWiiAudioCommand
{
    internal static bool IsInput(string path) => ProvingGroundWiiStreamBank.HasIndexName(path);

    internal static int Execute(string input, string output, string? entry, IStringCatalog catalog,
        CancellationToken token)
    {
        try
        {
            using var bank = ProvingGroundWiiStreamBank.Open(input, token);
            if (entry is null)
            {
                AudioCommand.WriteMessage(catalog, "CLI.Audio.Found", bank.Count);
                foreach (var pair in bank.Pairs)
                {
                    token.ThrowIfCancellationRequested();
                    var key = pair.Master.Checksum;
                    var name = QbKey.TryResolve(key);
                    AnsiConsole.MarkupLine($"{key:X8}  {Markup.Escape(name ?? string.Empty)}");
                }

                return 0;
            }

            var checksum = ParseCueKey(entry);
            if (!bank.TryGetPair(checksum, out var selected))
            {
                throw new InvalidDataException($"No active stereo pair matches cue {checksum:X8} in this index.");
            }

            var totals = new AudioCommand.ConversionTotals(verbose: false, catalog);
            var cue = bank.CreateCue(selected, token);
            totals.Observe(cue.EntryName, cue.Export($"{checksum:X8}", output, token));
            return totals.Complete(1);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException
                                      or ArgumentException or NotSupportedException)
        {
            token.ThrowIfCancellationRequested();
            AudioCommand.WriteMessage(catalog, "CLI.Audio.Error", Markup.Escape(error.Message));
            return 1;
        }
    }

    private static uint ParseCueKey(string entry)
    {
        var prefixed = entry.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
        var digits = prefixed ? entry.AsSpan(2) : entry.AsSpan();
        if (digits.Length == 8 && uint.TryParse(digits, NumberStyles.AllowHexSpecifier,
                CultureInfo.InvariantCulture, out var checksum))
        {
            return checksum;
        }

        if (prefixed || entry.Length == 0 || entry.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_'))
        {
            throw new InvalidDataException("Select a Wii stereo cue by its script name or eight-digit checksum.");
        }

        return QbKey.HashLower(entry);
    }
}
