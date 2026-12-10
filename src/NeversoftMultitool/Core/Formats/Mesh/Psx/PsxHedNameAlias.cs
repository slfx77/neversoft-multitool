// SPDX-License-Identifier: 0BSD
using System.Text;
using NeversoftMultitool.Core.BinaryIO;

namespace NeversoftMultitool.Core.Formats.Mesh.Psx;

/// <summary>
///     The name an extracted late-PS1 disc gives a file whose CD.HED entry the name dictionary did not know.
/// </summary>
/// <remarks>
///     A hashed CD.HED keys each file by the Neversoft CRC of its lower-case name, and extraction writes an entry whose
///     name it cannot recover as <c>XXXXXXXX.dat</c> (<c>WadArchive</c>). THPS3's two-player banks and libraries sit in
///     such a tree under those names: <c>aaair2o.psx</c> as <c>98CAEB0D.dat</c>, <c>aaair2l.psx</c> as
///     <c>E4287272.dat</c>.
/// </remarks>
internal static class PsxHedNameAlias
{
    /// <summary>The hashed entry name of a file.</summary>
    /// <param name="fileName">The file name a script spells, extension included; its case does not matter.</param>
    /// <returns>The name extraction gives the file when it cannot recover the original.</returns>
    internal static string For(string fileName) =>
        $"{BinaryReaderExtensions.Crc32Neversoft(Encoding.ASCII.GetBytes(fileName.ToLowerInvariant())):X8}.dat";
}
