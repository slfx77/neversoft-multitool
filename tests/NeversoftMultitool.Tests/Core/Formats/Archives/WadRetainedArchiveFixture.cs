using System.Text;

namespace NeversoftMultitool.Tests.Core.Formats.Archives;

/// <summary>Authors bounded WAD carriers and independent plaintext, hashed and localized HED tables.</summary>
internal static class WadRetainedArchiveFixture
{
    /// <summary>Concatenates two payloads and writes a same-stem index in the selected legacy dialect.</summary>
    /// <param name="dialect">Zero for PS1 names, one for THUG names, or two for hash descriptors.</param>
    /// <param name="first">The first physical payload.</param>
    /// <param name="second">The second physical payload immediately following the first.</param>
    /// <returns>The complete original carrier and companion table bytes.</returns>
    internal static (byte[] Wad, byte[] Hed) Legacy(int dialect, byte[] first, byte[] second)
    {
        var carrier = new byte[first.Length + second.Length];
        first.CopyTo(carrier, 0);
        second.CopyTo(carrier, first.Length);
        var firstSize = checked((uint)first.Length);
        var secondSize = checked((uint)second.Length);
        var index = dialect switch
        {
            0 => Ps1Index(("a", 0, firstSize), ("normal.bin", firstSize, secondSize)),
            1 => ThugIndex(("assets/first.bin", 0, firstSize), (@"\assets\second.bin", firstSize, secondSize)),
            2 => HashedIndex((0x01020304, 0, firstSize), (0x01020305, firstSize, secondSize)),
            _ => throw new ArgumentOutOfRangeException(nameof(dialect))
        };
        return (carrier, index);
    }

    /// <summary>Writes PS1 null-terminated aligned names, byte offsets and sizes with its one-byte sentinel.</summary>
    /// <param name="entries">Names and exact physical extents in authored order.</param>
    /// <returns>The independent PS1 companion table.</returns>
    internal static byte[] Ps1Index(params (string Name, uint Offset, uint Size)[] entries)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true);
        foreach (var entry in entries)
        {
            Name(writer, entry.Name);
            writer.Write(entry.Offset);
            writer.Write(entry.Size);
        }
        writer.Write((byte)0xFF);
        return stream.ToArray();
    }

    /// <summary>Writes THUG names after their offsets and raw sizes, including optional external-entry flags.</summary>
    /// <param name="entries">Names, offsets and unmodified size fields in source order.</param>
    /// <returns>The independent THUG table; localized callers supply rooted stream paths and sector offsets.</returns>
    internal static byte[] ThugIndex(params (string Name, uint Offset, uint Size)[] entries)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true);
        foreach (var entry in entries)
        {
            writer.Write(entry.Offset);
            writer.Write(entry.Size);
            Name(writer, entry.Name);
        }
        writer.Write(uint.MaxValue);
        return stream.ToArray();
    }

    /// <summary>Writes fixed hash descriptors followed by the original all-zero descriptor sentinel.</summary>
    /// <param name="entries">Native hashes with byte offsets and lengths.</param>
    /// <returns>The independent hashed companion table.</returns>
    internal static byte[] HashedIndex(params (uint Hash, uint Offset, uint Size)[] entries)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true);
        foreach (var entry in entries)
        {
            writer.Write(entry.Hash);
            writer.Write(entry.Offset);
            writer.Write(entry.Size);
        }
        writer.Write(0u);
        writer.Write(0u);
        writer.Write(0u);
        return stream.ToArray();
    }

    /// <summary>Places exact bytes at explicit 2048-byte sectors without deriving offsets from production.</summary>
    /// <param name="entries">Physical sectors and small corresponding payloads.</param>
    /// <returns>The smallest complete carrier containing all requested extents.</returns>
    internal static byte[] SectorCarrier(params (int Sector, byte[] Payload)[] entries)
    {
        var length = entries.Max(static entry => checked(entry.Sector * 2048 + entry.Payload.Length));
        var carrier = new byte[length];
        foreach (var entry in entries)
        {
            entry.Payload.CopyTo(carrier, checked(entry.Sector * 2048));
        }
        return carrier;
    }

    /// <summary>Writes an ASCII name and zero alignment padding through the borrowed fixture writer.</summary>
    /// <param name="writer">The synthetic table's writer.</param>
    /// <param name="name">The authored name, including separators or deliberate unsafe components.</param>
    private static void Name(BinaryWriter writer, string name)
    {
        writer.Write(Encoding.ASCII.GetBytes(name));
        writer.Write((byte)0);
        while ((writer.BaseStream.Position & 3) != 0)
        {
            writer.Write((byte)0);
        }
    }
}
