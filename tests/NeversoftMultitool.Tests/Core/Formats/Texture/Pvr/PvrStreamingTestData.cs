// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;

namespace NeversoftMultitool.Tests.Core.Formats.Texture.Pvr;

/// <summary>Authors small PVRT inputs from literal RGB565 colors without invoking a production encoder.</summary>
internal static class PvrStreamingTestData
{
    /// <summary>Gets literal row-major red, green, blue and white RGBA pixels for the rectangle fixture.</summary>
    internal static ReadOnlySpan<byte> RectanglePixels =>
    [
        255, 0, 0, 255, 0, 255, 0, 255,
        0, 0, 255, 255, 255, 255, 255, 255
    ];

    /// <summary>Creates a two-by-two rectangle with four independently specified colors.</summary>
    /// <returns>A complete self-contained direct PVRT container.</returns>
    internal static byte[] Rectangle()
    {
        var payload = new byte[8];
        BinaryPrimitives.WriteUInt16LittleEndian(payload, 0xF800);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(2), 0x07E0);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(4), 0x001F);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(6), 0xFFFF);
        return Container(payload, 9, 2, 2);
    }

    /// <summary>Creates distinct red, green and blue authored twiddled levels with optional GBIX metadata.</summary>
    /// <param name="gbix">Whether to prepend a complete GBIX chunk.</param>
    /// <returns>A four-by-four twiddled mip chain whose levels are solid literal colors.</returns>
    internal static byte[] Twiddled(bool gbix = false)
    {
        var payload = new byte[44];
        WriteWords(payload, 0, 1, 0xFFFF); // Stored sentinel, not a displayed image.
        WriteWords(payload, 2, 1, 0x001F);
        WriteWords(payload, 4, 4, 0x07E0);
        WriteWords(payload, 12, 16, 0xF800);
        return Container(payload, 2, 4, 4, gbix);
    }

    /// <summary>Creates red and green VQ levels without encoding an artificial one-by-one image.</summary>
    /// <returns>A complete four-by-four VQ mip container with its original codebook and sentinel.</returns>
    internal static byte[] Vq()
    {
        var payload = new byte[0x806];
        WriteWords(payload, 0, 4, 0xF800);
        WriteWords(payload, 8, 4, 0x07E0);
        payload[0x800] = 0xFF; // Sentinel; the displayed levels use only entries zero and one.
        payload[0x801] = 1;
        return Container(payload, 4, 4, 4);
    }

    /// <summary>Creates a recognizable PVRT header with the existing invalid sub-metadata extent.</summary>
    /// <returns>Eight bytes which the legacy header parser rejects with a null result.</returns>
    internal static byte[] Malformed()
    {
        var data = new byte[8];
        "PVRT"u8.CopyTo(data);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), 7);
        return data;
    }

    /// <summary>Wraps literal encoded pixels in independently specified PVRT and optional GBIX headers.</summary>
    /// <param name="payload">The exact stored pixel, mip or codebook bytes.</param>
    /// <param name="dataType">The published PVRT storage-layout byte.</param>
    /// <param name="width">The declared base width.</param>
    /// <param name="height">The declared base height.</param>
    /// <param name="gbix">Whether to include the optional eight-byte GBIX payload.</param>
    /// <returns>A complete little-endian RGB565 container.</returns>
    private static byte[] Container(byte[] payload, byte dataType, ushort width, ushort height, bool gbix = false)
    {
        var offset = gbix ? 16 : 0;
        var data = new byte[offset + 16 + payload.Length];
        if (gbix)
        {
            "GBIX"u8.CopyTo(data);
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), 8);
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(8), 0x12345678);
        }
        "PVRT"u8.CopyTo(data.AsSpan(offset));
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(offset + 4), (uint)payload.Length + 8);
        data[offset + 8] = 1; // RGB565.
        data[offset + 9] = dataType;
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(offset + 12), width);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(offset + 14), height);
        payload.CopyTo(data, offset + 16);
        return data;
    }

    /// <summary>Repeats only a literal test color, without reproducing twiddle or vector-quantization equations.</summary>
    /// <param name="data">The small fixture payload to modify.</param>
    /// <param name="offset">The first word's byte offset.</param>
    /// <param name="count">The number of identical stored words.</param>
    /// <param name="word">The independently specified RGB565 color.</param>
    private static void WriteWords(byte[] data, int offset, int count, ushort word)
    {
        for (var index = 0; index < count; index++)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(offset + index * 2), word);
        }
    }
}
