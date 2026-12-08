using System.Buffers.Binary;

namespace NeversoftMultitool.Core.Formats.Vid1;

/// <summary>Writes Ogg pages containing complete packets for VID1 Vorbis tracks.</summary>
internal static class Vid1OggPageWriter
{
    private const int HeaderLength = 27;
    private const int SegmentSize = 255;
    private const int MaximumSegments = byte.MaxValue;
    private const uint OggCrcPolynomial = 0x04C11DB7;

    /// <summary>Writes one page with the supplied packets in their original order.</summary>
    /// <exception cref="InvalidDataException">The packets require fewer than one or more than 255 lacing values.</exception>
    internal static void Write(Stream output, IReadOnlyList<byte[]> packets, byte headerType, ulong granulePosition,
        uint serialNumber, uint sequenceNumber)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(packets);

        Span<byte> header = stackalloc byte[HeaderLength + MaximumSegments];
        var nextLace = HeaderLength;
        foreach (var packet in packets)
        {
            ArgumentNullException.ThrowIfNull(packet);
            var fullSegments = packet.Length / SegmentSize;
            var lacesRequired = fullSegments + 1;
            if (lacesRequired > header.Length - nextLace)
            {
                throw new InvalidDataException("VID1 Ogg page exceeds the limit of 255 lacing values.");
            }

            header.Slice(nextLace, fullSegments).Fill(byte.MaxValue);
            nextLace += fullSegments;
            // A terminal zero also ends a packet whose length is a multiple of 255.
            header[nextLace++] = (byte)(packet.Length % SegmentSize);
        }

        var segmentCount = nextLace - HeaderLength;
        if (segmentCount == 0)
        {
            throw new InvalidDataException("VID1 Ogg page requires at least one complete packet.");
        }

        header = header[..nextLace];
        header[..HeaderLength].Clear();
        "OggS"u8.CopyTo(header);
        header[5] = headerType;
        BinaryPrimitives.WriteUInt64LittleEndian(header[6..], granulePosition);
        BinaryPrimitives.WriteUInt32LittleEndian(header[14..], serialNumber);
        BinaryPrimitives.WriteUInt32LittleEndian(header[18..], sequenceNumber);
        header[26] = (byte)segmentCount;

        var crc = UpdateOggCrc(0, header);
        foreach (var packet in packets)
        {
            crc = UpdateOggCrc(crc, packet);
        }

        BinaryPrimitives.WriteUInt32LittleEndian(header[22..], crc);
        output.Write(header);
        foreach (var packet in packets)
        {
            output.Write(packet);
        }
    }

    private static uint UpdateOggCrc(uint crc, ReadOnlySpan<byte> bytes)
    {
        foreach (var value in bytes)
        {
            crc ^= (uint)value << 24;
            for (var i = 0; i < 8; i++)
            {
                crc = (crc & 0x80000000) != 0
                    ? (crc << 1) ^ OggCrcPolynomial
                    : crc << 1;
            }
        }

        return crc;
    }
}
