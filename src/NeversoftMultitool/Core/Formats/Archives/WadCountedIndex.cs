// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Archives;

/// <summary>
///     The index beside the WADs with the music and speech of Disney's Extreme Skate Adventure for the Xbox: a <c>.dat</c> file with
///     the number of entries, then the checksum, offset and size of each. The entries are Windows Media sound.
/// </summary>
internal static class WadCountedIndex
{
    private const string Extension = ".dat";
    private const string EntryExtension = ".wma";
    private const int HeaderSize = 4;
    private const int EntrySize = 12;

    /// <summary>Finds the index of a WAD, or returns null when the file of that name is something else.</summary>
    /// <param name="wadPath">The WAD.</param>
    internal static string? Find(string wadPath)
    {
        var path = Path.ChangeExtension(wadPath, Extension);
        if (!File.Exists(path))
        {
            return null;
        }

        using var stream = File.OpenRead(path);
        return Matches(stream) ? path : null;
    }

    /// <summary>Whether a file holds exactly as many entries as it says.</summary>
    internal static bool Matches(Stream stream)
    {
        Span<byte> count = stackalloc byte[HeaderSize];
        stream.Position = 0;
        return stream.ReadAtLeast(count, HeaderSize, false) == HeaderSize && BinaryPrimitives.ReadUInt32LittleEndian(count) is > 0 and var entries &&
               stream.Length == HeaderSize + (long)entries * EntrySize;
    }

    /// <summary>Reads the entries of a file that <see cref="Matches" />.</summary>
    internal static List<ArchiveEntry> Read(BinaryReader reader)
    {
        reader.BaseStream.Position = 0;
        var entries = new List<ArchiveEntry>();
        for (var left = reader.ReadUInt32(); left > 0; left--)
        {
            var checksum = reader.ReadUInt32();
            entries.Add(new ArchiveEntry
            {
                Name = (QbChecksum.TryResolve(checksum) ?? checksum.ToString("X8")) + EntryExtension,
                Crc = checksum,
                Offset = reader.ReadUInt32(),
                Size = reader.ReadUInt32()
            });
        }

        return entries;
    }
}
