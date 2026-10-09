using System.IO.Compression;
using System.Text;
using NeversoftMultitool.Core.Formats.Archives;

namespace NeversoftMultitool.Tests.Core.Formats.Archives;

/// <summary>Authors small independent PRE, PKR3 and Xbox BON fixtures without production writers.</summary>
internal static class SingleInputArchiveFixture
{
    /// <summary>Builds two stored records in the selected supported archive grammar.</summary>
    /// <param name="format">The plain PRE, PKR3 or Xbox BON route under test.</param>
    /// <param name="first">The exact first payload.</param>
    /// <param name="second">The exact second payload.</param>
    /// <returns>Complete archive bytes, including independently computed PKR CRC values.</returns>
    internal static byte[] Build(ArchiveExtractionFormat format, byte[] first, byte[] second) => format switch
    {
        ArchiveExtractionFormat.Pre => Pre(("first.bin", first), ("second.bin", second)),
        ArchiveExtractionFormat.Pkr => Pkr(
            ("first.bin", first, first.Length, Crc(first), false),
            ("second.bin", second, second.Length, Crc(second), false)),
        ArchiveExtractionFormat.Bon => Bon(4, ("first", first), ("second", second)),
        _ => throw new ArgumentOutOfRangeException(nameof(format))
    };

    /// <summary>Writes plain PRE's aligned null-terminated names followed by exact payload sizes.</summary>
    /// <param name="entries">Records in source order, including duplicate names when requested.</param>
    /// <returns>The independently authored plain PRE bytes.</returns>
    internal static byte[] Pre(params (string Name, byte[] Payload)[] entries)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true);
        writer.Write((uint)entries.Length);
        foreach (var entry in entries)
        {
            Align(writer);
            writer.Write(Encoding.ASCII.GetBytes(entry.Name));
            writer.Write((byte)0);
            Align(writer);
            writer.Write((uint)entry.Payload.Length);
            writer.Write(entry.Payload);
        }
        return stream.ToArray();
    }

    /// <summary>Writes payloads before the single PKR directory and its contiguous file descriptors.</summary>
    /// <param name="entries">Encoded bytes, declared output lengths, expected CRC values and compression flags.</param>
    /// <returns>The complete PKR3 archive with its own payload offsets.</returns>
    internal static byte[] Pkr(params (string Name, byte[] Encoded, int OutputLength, uint Crc, bool Compressed)[] entries)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true);
        writer.Write("PKR3"u8);
        writer.Write(0u);
        var offsets = new uint[entries.Length];
        for (var index = 0; index < entries.Length; index++)
        {
            offsets[index] = checked((uint)stream.Position);
            writer.Write(entries[index].Encoded);
        }
        var tableOffset = checked((uint)stream.Position);
        writer.Write(0u);
        writer.Write(1u);
        writer.Write((uint)entries.Length);
        FixedName(writer, "content/");
        writer.Write(0u);
        writer.Write((uint)entries.Length);
        for (var index = 0; index < entries.Length; index++)
        {
            var entry = entries[index];
            FixedName(writer, entry.Name);
            writer.Write(entry.Crc);
            writer.Write(entry.Compressed ? 2u : 0u);
            writer.Write(offsets[index]);
            writer.Write(checked((uint)entry.OutputLength));
            writer.Write(checked((uint)entry.Encoded.Length));
        }
        stream.Position = 4;
        writer.Write(tableOffset);
        return stream.ToArray();
    }

    /// <summary>Writes Xbox version 3 or 4 BON descriptors with their raw DDS payloads.</summary>
    /// <param name="version">The version controlling the archive count field width.</param>
    /// <param name="entries">Internal names and raw DDS bytes in source order.</param>
    /// <returns>Complete BON bytes without unrelated mesh or skeleton data.</returns>
    internal static byte[] Bon(uint version, params (string Name, byte[] Payload)[] entries)
    {
        if (version is not (3 or 4))
        {
            throw new ArgumentOutOfRangeException(nameof(version));
        }
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true);
        writer.Write("Bon\0"u8);
        writer.Write(version);
        if (version == 3)
        {
            writer.Write(checked((ushort)entries.Length));
        }
        else
        {
            writer.Write((uint)entries.Length);
        }
        foreach (var entry in entries)
        {
            writer.Write((ushort)0);
            writer.Write(new byte[12]);
            writer.Write((byte)1);
            var name = Encoding.ASCII.GetBytes(entry.Name);
            writer.Write(checked((ushort)name.Length));
            writer.Write(name);
            writer.Write(new byte[3]);
            writer.Write((uint)entry.Payload.Length);
            writer.Write(entry.Payload);
        }
        return stream.ToArray();
    }

    /// <summary>Compresses a synthetic payload with the framework's zlib writer, independent of extraction.</summary>
    /// <param name="payload">Bytes available after decoding the complete stream.</param>
    /// <returns>The complete encoded zlib member.</returns>
    internal static byte[] Zlib(byte[] payload)
    {
        using var output = new MemoryStream();
        using (var zlib = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            zlib.Write(payload);
        }
        return output.ToArray();
    }

    /// <summary>Computes the reflected IEEE CRC32 directly rather than using production's accumulator.</summary>
    /// <param name="payload">The declared output bytes, which may be only a decoded prefix.</param>
    /// <returns>The PKR file descriptor's finalized CRC32 value.</returns>
    internal static uint Crc(ReadOnlySpan<byte> payload)
    {
        var crc = uint.MaxValue;
        foreach (var value in payload)
        {
            crc ^= value;
            for (var bit = 0; bit < 8; bit++)
            {
                crc = (crc >> 1) ^ ((crc & 1) == 0 ? 0u : 0xEDB88320u);
            }
        }
        return ~crc;
    }

    /// <summary>Pads the borrowed fixture cursor to PRE's next four-byte field boundary.</summary>
    /// <param name="writer">The fixture writer whose cursor is advanced with zero bytes.</param>
    private static void Align(BinaryWriter writer)
    {
        while (writer.BaseStream.Position % 4 != 0)
        {
            writer.Write((byte)0);
        }
    }

    /// <summary>Writes a PKR directory or filename's fixed 32-byte ASCII field.</summary>
    /// <param name="writer">The borrowed fixture writer.</param>
    /// <param name="name">A short name that must fit the fixed field.</param>
    private static void FixedName(BinaryWriter writer, string name)
    {
        var bytes = Encoding.ASCII.GetBytes(name);
        if (bytes.Length > 32)
        {
            throw new ArgumentOutOfRangeException(nameof(name));
        }
        writer.Write(bytes);
        writer.Write(new byte[32 - bytes.Length]);
    }
}
