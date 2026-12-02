// SPDX-License-Identifier: 0BSD
using System.Globalization;

namespace NeversoftMultitool.Core.Formats.Gbc;

/// <summary>Reads and formats the original THPS1 cartridge's general object programs.</summary>
internal static class GbcThps1ProgramListing
{
    internal static GbcThps1SpriteProgramCatalog Read(AssetSource source, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(source);
        token.ThrowIfCancellationRequested();
        using var rom = source.OpenRead(token);
        return GbcThps1SpriteProgramCatalog.LoadFrom(rom, token);
    }

    internal static void Write(TextWriter writer, GbcThps1SpriteProgramCatalog catalog, int? selector,
        CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(catalog);
        token.ThrowIfCancellationRequested();
        if (selector is { } index && (uint)index >= (uint)catalog.Programs.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(selector), index, "THPS1 program selector must be 0..87.");
        }

        if (selector is { } selected)
        {
            WriteProgram(catalog.Programs[selected]);
            return;
        }

        for (var i = 0; i < catalog.Programs.Count; i++)
        {
            if (i > 0)
            {
                writer.WriteLine();
            }
            WriteProgram(catalog.Programs[i]);
        }

        void WriteProgram(GbcThps1SpriteProgramCatalog.Program program)
        {
            token.ThrowIfCancellationRequested();
            var address = program.IsNull
                ? "--"
                : string.Create(CultureInfo.InvariantCulture, $"{program.Pointer.Bank:X2}:{program.Address:X4}");
            writer.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"Program {program.Index:D2}  {address}  {program.ControlOutcome}"));
            foreach (var target in program.ControlCommands)
            {
                token.ThrowIfCancellationRequested();
                var command = catalog.GetCommand(target);
                var bytes = Convert.ToHexString(catalog.ReadSource(command.Source));
                writer.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"  {command.Source.Bank:X2}:{command.Address:X4}  {bytes,-8}  {command.Name}"));
            }
        }
    }
}
