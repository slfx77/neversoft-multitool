// SPDX-License-Identifier: 0BSD
using System.Globalization;

namespace NeversoftMultitool.Core.Formats.Gbc;

/// <summary>Formats the original THPS2 short frame programs in cartridge order.</summary>
internal static class GbcThps2FrameProgramListing
{
    internal static void Write(TextWriter writer, GbcThps2FrameProgramCatalog catalog, int? selector,
        CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(catalog);
        token.ThrowIfCancellationRequested();
        if (selector is { } index && (uint)index >= (uint)catalog.Programs.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(selector), index, "THPS2 frame-program selector must be 0..7.");
        }

        var start = selector ?? 0;
        var end = selector.HasValue ? start + 1 : catalog.Programs.Count;
        for (var i = start; i < end; i++)
        {
            token.ThrowIfCancellationRequested();
            if (i > start)
            {
                writer.WriteLine();
            }

            var program = catalog.Programs[i];
            writer.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"Program {program.Index:D2}  {program.Source.Bank:X2}:{program.Address:X4}  short frame program"));
            foreach (var record in program.Records)
            {
                token.ThrowIfCancellationRequested();
                var address = string.Create(CultureInfo.InvariantCulture, $"{record.Source.Bank:X2}:{record.Source.Address:X4}");
                // The dispatcher reads the next byte at FE, but that byte does not belong to this record.
                writer.WriteLine(record.Duration == 0xFE
                    ? string.Create(CultureInfo.InvariantCulture, $"  {address}  FE    loop (lookahead {record.Value:X2} ignored)")
                    : string.Create(CultureInfo.InvariantCulture,
                        $"  {address}  {record.Duration:X2}{record.Value:X2}  duration {record.Duration}, value 0x{record.Value:X2}"));
            }
        }
    }
}
