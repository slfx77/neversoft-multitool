// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;

namespace NeversoftMultitool.Core.Formats.Saves;

/// <summary>The 20-byte header of a PlayStation 2 save from THPS4, Underground, Underground 2, American Wasteland or Proving Ground.</summary>
/// <param name="Checksum">The checksum of the header and both structs, counting this field as zero.</param>
/// <param name="SummaryChecksum">The checksum of the summary struct.</param>
/// <param name="SummaryBytes">The length of the summary struct, which follows the header.</param>
/// <param name="DataBytes">The length of the header and both structs. The rest of the file is padding.</param>
/// <param name="Version">The version of this kind of save.</param>
/// <remarks>
///     THUG source, Sk/Scripting/mcfuncs.cpp, <c>SMcFileHeader</c>. The game's Xbox version signs its saves instead and the
///     GameCube one puts the icon first; neither passes this reader's checks. THPS3's saves have another header.
/// </remarks>
internal readonly record struct NeversoftSaveHeader(uint Checksum, uint SummaryChecksum, int SummaryBytes, int DataBytes,
    int Version)
{
    internal const int Bytes = 20;

    /// <summary>Reads a header whose lengths fit the file and whose two checksums match it.</summary>
    /// <returns>The header, or null when the file is not such a save or is damaged.</returns>
    internal static NeversoftSaveHeader? TryRead(ReadOnlySpan<byte> file)
    {
        if (file.Length < Bytes)
        {
            return null;
        }

        var header = new NeversoftSaveHeader(BinaryPrimitives.ReadUInt32LittleEndian(file),
            BinaryPrimitives.ReadUInt32LittleEndian(file[4..]), BinaryPrimitives.ReadInt32LittleEndian(file[8..]),
            BinaryPrimitives.ReadInt32LittleEndian(file[12..]), BinaryPrimitives.ReadInt32LittleEndian(file[16..]));
        return header.SummaryBytes > 0 && header.DataBytes > Bytes && header.DataBytes <= file.Length
               && header.SummaryBytes < header.DataBytes - Bytes
               && NeversoftChecksum.Of(header.Summary(file)) == header.SummaryChecksum
               && NeversoftChecksum.WithBlankField(file[..header.DataBytes]) == header.Checksum
            ? header
            : null;
    }

    /// <summary>The encoded summary struct.</summary>
    internal ReadOnlySpan<byte> Summary(ReadOnlySpan<byte> file) => file.Slice(Bytes, SummaryBytes);

    /// <summary>The encoded main struct.</summary>
    internal ReadOnlySpan<byte> Data(ReadOnlySpan<byte> file) => file[(Bytes + SummaryBytes)..DataBytes];
}
