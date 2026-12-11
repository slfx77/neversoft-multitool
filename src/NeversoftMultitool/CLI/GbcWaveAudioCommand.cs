// SPDX-License-Identifier: 0BSD
using System.Globalization;
using NeversoftMultitool.Core.Formats.Gbc;
using Slfx77.Multitool.Core.Localization;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

/// <summary>Exports a retail THPS3 cartridge's stored waveforms through the ordinary audio command.</summary>
internal static class GbcWaveAudioCommand
{
    internal static bool IsInput(string path) => !Directory.Exists(path) &&
        (GbcThps3WaveAudition.HasCartridgeExtension(path) ||
         Path.GetExtension(path).Equals(".zip", StringComparison.OrdinalIgnoreCase));

    internal static int Execute(string input, string output, string? entry, int sampleRate,
        IStringCatalog strings, CancellationToken token)
    {
        try
        {
            int? index = null;
            if (entry is not null)
            {
                if (!int.TryParse(entry, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ||
                    number >= GbcThps3AudioCatalog.StreamCount)
                {
                    throw new ArgumentException(strings.GetString("CLI.Audio.GbcWaveEntry"));
                }
                index = number;
            }
            if (sampleRate != 0 && sampleRate != GbcThps3WaveAudition.SampleRate)
            {
                throw new ArgumentException(strings.GetString("CLI.Audio.GbcWaveRate"));
            }

            using var source = GbcCartridgeInput.Open(input, token,
                static length => length == GbcThps3AudioCatalog.SupportedRomBytes);
            var catalog = GbcThps3WaveAudition.Load(source, token);
            var result = GbcThps3WaveAudition.Export(catalog, index, output, "thps3-gbc", [input], token);
            AudioCommand.WriteMessage(strings, "CLI.Audio.GbcWaveCompleted", result.SamplesWritten);
            return 0;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or ArgumentException
                                            or UnauthorizedAccessException or NotSupportedException)
        {
            token.ThrowIfCancellationRequested();
            AudioCommand.WriteMessage(strings, "CLI.Audio.Error", Markup.Escape(error.Message));
            return 1;
        }
    }
}
