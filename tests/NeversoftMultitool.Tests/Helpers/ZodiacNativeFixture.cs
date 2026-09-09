using System.Buffers.Binary;
using System.IO.Compression;

namespace NeversoftMultitool.Tests.Helpers;

internal static class ZodiacNativeFixture
{
    internal static byte[] Image()
    {
        var image = new byte[304];

        void Word(int offset, uint value)
        {
            ZodiacCorpus.Word(image, offset, value);
        }

        Word(0x40 + 52, 0x80);
        Word(0x80, 2);
        Word(0x84, 1);
        Word(0x88, 0xB0);
        Word(0x8C, 0xB4);
        Word(0x90, 0xC0);
        Word(0x9C, 0xE8);
        Word(0xB4, unchecked((uint)-4096));
        Word(0xE8, 0x100);
        Word(0x100, 0x81449);
        Word(0x104, 0x81691);
        Word(0x108, 0x203);
        Word(0x10C, unchecked((uint)-10));
        Word(0x110, 20);
        Word(0x114, 30);
        Word(0x118, 40);
        Word(0x11C, 50);
        Word(0x120, 60);
        return image;
    }

    internal static byte[] Prc(byte[] payload)
    {
        using var stream = new MemoryStream();
        using (var gzip = new GZipStream(stream, CompressionLevel.Fastest, true))
        {
            gzip.Write(payload);
        }

        var compressed = stream.ToArray();
        var prc = new byte[90 + compressed.Length];
        BinaryPrimitives.WriteUInt16BigEndian(prc.AsSpan(32, 2), 1);
        "applTHSL"u8.CopyTo(prc.AsSpan(60));
        BinaryPrimitives.WriteUInt16BigEndian(prc.AsSpan(76, 2), 1);
        "ARMZ"u8.CopyTo(prc.AsSpan(78));
        BinaryPrimitives.WriteUInt16BigEndian(prc.AsSpan(82, 2), 1);
        BinaryPrimitives.WriteUInt32BigEndian(prc.AsSpan(84, 4), 90);
        compressed.CopyTo(prc, 90);
        return prc;
    }
}