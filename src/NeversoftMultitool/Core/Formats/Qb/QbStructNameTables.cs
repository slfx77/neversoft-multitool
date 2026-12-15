// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Qb;

/// <summary>The two lists of names a game's <c>WriteToBuffer</c> replaces with indexes to make its structs smaller.</summary>
/// <param name="Names8">The names a one-byte index selects.</param>
/// <param name="Names16">The names a two-byte index selects. Empty when the game has none.</param>
/// <remarks>
///     The lists are globals of each game's own <c>compress.qb</c> script and differ between games (and between the two
///     builds on the Underground disc), so a struct can only be read with the tables of the game that wrote it.
/// </remarks>
internal sealed record QbStructNameTables(IReadOnlyList<uint> Names8, IReadOnlyList<uint> Names16)
{
    internal const int MaximumNames8 = 256;
    private const int MaximumNames16 = 65536;

    private static readonly uint Table8Key = QbChecksum.HashLower("WriteToBuffer_CompressionLookupTable_8");
    private static readonly uint Table16Key = QbChecksum.HashLower("WriteToBuffer_CompressionLookupTable_16");

    /// <summary>Reads the tables from a compiled script.</summary>
    /// <returns>The tables, or null when the script does not define the 8-bit one.</returns>
    /// <exception cref="InvalidDataException">A table is defined but is not a list of names of a possible length.</exception>
    internal static QbStructNameTables? TryRead(QbFile script, CancellationToken token = default)
    {
        var globals = new Thps3ProQb(script, token);
        if (globals.Global(Table8Key) is not { } table8)
        {
            return null;
        }

        var names8 = QbNameList.Read(table8, MaximumNames8);
        return names8.Count == 0
            ? throw globals.Bad("The 8-bit name table is empty.")
            : new QbStructNameTables(names8, globals.Global(Table16Key) is { } table16 ? QbNameList.Read(table16, MaximumNames16) : []);
    }

    /// <summary>Whether both tables hold the same names in the same order.</summary>
    internal bool SameNamesAs(QbStructNameTables other) =>
        Names8.SequenceEqual(other.Names8) && Names16.SequenceEqual(other.Names16);
}
