// SPDX-License-Identifier: 0BSD

using System.IO.Compression;
using System.Text;
using NeversoftMultitool.Core.Formats.Archives;

namespace NeversoftMultitool.Tests.Core.Formats.ArchiveFs;

/// <summary>Constructs small independent PKR3 catalogs with raw and zlib members in their original table order.</summary>
internal static class NestedPkrCapturedInputFixture
{
    /// <summary>Creates an original parent occurrence without resolving a repeated name through an index.</summary>
    /// <param name="size">The exact complete nested package size.</param>
    /// <returns>A directory-qualified PKR descriptor.</returns>
    internal static ArchiveEntry Entry(long size)
        => new() { Name = "child.pkr", Directory = "packages", Size = size };

    /// <summary>Builds the documented PKR3 fields independently of the production parser and snapshot implementation.</summary>
    /// <param name="files">Ordered member names, decoded bytes and compression flags; names may repeat.</param>
    /// <returns>A complete package with payloads before its directory and file tables.</returns>
    /// <remarks>The aggregate file count is deliberately advisory, as in the existing parser tests.
    /// CRC is not validated by the legacy requested-member API used as the behavioral oracle.</remarks>
    internal static byte[] Package(params (string Name, byte[] Payload, bool Compressed)[] files)
    {
        var stored = files.Select(file => file.Compressed ? Compress(file.Payload) : file.Payload).ToArray();
        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output, Encoding.ASCII, leaveOpen: true);
        writer.Write("PKR3"u8);
        writer.Write(checked((uint)(8 + stored.Sum(bytes => bytes.Length))));
        foreach (var bytes in stored)
        {
            writer.Write(bytes);
        }
        writer.Write(0u);
        writer.Write(files.Length == 0 ? 0u : 1u);
        writer.Write(checked((uint)files.Length + 23u));
        if (files.Length == 0)
        {
            return output.ToArray();
        }

        WriteName(writer, "\\assets\\");
        writer.Write(0u);
        writer.Write((uint)files.Length);
        uint offset = 8;
        for (var index = 0; index < files.Length; index++)
        {
            var file = files[index];
            WriteName(writer, file.Name);
            writer.Write(0u);
            writer.Write(file.Compressed ? 2u : 0u);
            writer.Write(offset);
            writer.Write((uint)file.Payload.Length);
            writer.Write((uint)stored[index].Length);
            offset += (uint)stored[index].Length;
        }
        return output.ToArray();
    }

    /// <summary>Creates deterministic nonconstant raw bytes spanning several capture windows.</summary>
    /// <param name="length">The requested decoded fixture extent.</param>
    /// <returns>Independent bytes whose order is visible in member comparisons.</returns>
    internal static byte[] Payload(int length)
    {
        var bytes = new byte[length];
        for (var index = 0; index < bytes.Length; index++)
        {
            bytes[index] = (byte)(index * 29 + index / 251);
        }
        return bytes;
    }

    /// <summary>Compresses one fixture member with the platform zlib writer and appends stored padding.</summary>
    /// <param name="payload">The independent decoded expectation.</param>
    /// <returns>A legal compressed member whose complete stored extent includes two ignored trailing bytes.</returns>
    private static byte[] Compress(byte[] payload)
    {
        using var output = new MemoryStream();
        using (var zlib = new ZLibStream(output, CompressionLevel.Fastest, leaveOpen: true))
        {
            zlib.Write(payload);
        }
        output.WriteByte(0x39);
        output.WriteByte(0xA7);
        return output.ToArray();
    }

    /// <summary>Writes one fixed 32-byte ASCII catalog field.</summary>
    /// <param name="writer">The borrowed package writer.</param>
    /// <param name="name">A fixture name fitting the original fixed-width field.</param>
    private static void WriteName(BinaryWriter writer, string name)
    {
        var bytes = Encoding.ASCII.GetBytes(name);
        Assert.InRange(bytes.Length, 0, 32);
        writer.Write(bytes);
        writer.Write(new byte[32 - bytes.Length]);
    }
}
