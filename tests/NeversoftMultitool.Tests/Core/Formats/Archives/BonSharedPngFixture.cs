using System.Buffers.Binary;
using System.Text;

namespace NeversoftMultitool.Tests.Core.Formats.Archives;

/// <summary>Authors small BON1 and direct PVRT fixtures without production readers or writers.</summary>
internal static class BonSharedPngFixture
{
    /// <summary>Writes minimal BON1 materials carrying the supplied developer paths and complete PVR payloads.</summary>
    /// <param name="entries">Source-order textures, including duplicates or unsupported payloads when requested.</param>
    /// <returns>The complete independently authored archive.</returns>
    internal static byte[] VersionOne(params (string DevPath, byte[] Payload)[] entries)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true);
        writer.Write("Bon\0"u8);
        writer.Write(1u);
        writer.Write(checked((uint)entries.Length));
        foreach (var entry in entries)
        {
            writer.Write((byte)0); // part-name length
            writer.Write(new byte[7 * 4]); // material floats
            writer.Write((byte)0); // flag1
            writer.Write((byte)1); // has texture
            var pathBytes = Encoding.ASCII.GetBytes(entry.DevPath);
            writer.Write(checked((byte)pathBytes.Length));
            writer.Write(pathBytes);
            writer.Write(new byte[3]);
            writer.Write(checked((uint)entry.Payload.Length));
            writer.Write(entry.Payload);
        }
        return stream.ToArray();
    }

    /// <summary>Writes a direct PVRT header and four explicit little-endian RGB565 words in row-major order.</summary>
    /// <param name="pixels">Exactly four independently chosen RGB565 source values.</param>
    /// <returns>A complete 24-byte, 2 by 2 rectangular PVR texture.</returns>
    internal static byte[] Rgb565Rectangle(params ushort[] pixels)
    {
        if (pixels.Length != 4)
        {
            throw new ArgumentException("The fixture requires exactly four pixels.", nameof(pixels));
        }
        var data = new byte[24];
        "PVRT"u8.CopyTo(data);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), 16);
        data[8] = 1; // RGB565
        data[9] = 9; // rectangle
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(12), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(14), 2);
        for (var index = 0; index < pixels.Length; index++)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(16 + index * 2), pixels[index]);
        }
        return data;
    }
}
