// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Mesh.RenderWare;

namespace NeversoftMultitool.Core.Formats.Qb;

/// <summary>Reads a script global that is a plain list of names.</summary>
internal static class QbNameList
{
    /// <summary>Reads the names in order.</summary>
    /// <param name="list">The global's value.</param>
    /// <param name="maximum">The most names the list can hold.</param>
    /// <remarks>American Wasteland's scripts store an empty list as one element that is not a name; it reads as empty.</remarks>
    /// <exception cref="InvalidDataException">The value is not a list, mixes names with other values, or is too long.</exception>
    internal static IReadOnlyList<uint> Read(Thps3ProQb.Value list, int maximum)
    {
        var values = list.Elements().Take(maximum + 1).ToArray();
        if (values.Length > maximum)
        {
            throw list.Source.Bad($"A name list has more than {maximum} entries.");
        }

        return values is [{ Kind: not QbTokenType.Name }] ? [] : values.Select(value => value.Key).ToArray();
    }
}
