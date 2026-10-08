using System.Buffers.Binary;

namespace NeversoftMultitool.Tests.Core.Formats.Video;

/// <summary>Builds independently encoded constant-color MDEC sectors with explicit frame timing.</summary>
internal static class StrPosterFixture
{
    /// <summary>Encodes six DC-only blocks per macroblock using the established STR v2 bit layout.</summary>
    /// <param name="lumaDc">The signed luma DC value; chroma DC remains zero.</param>
    /// <param name="width">Positive frame width.</param><param name="height">Positive frame height.</param>
    /// <returns>A complete v2 payload in little-endian 16-bit words, including zero padding.</returns>
    internal static byte[] Frame(int lumaDc = 0, int width = 16, int height = 16)
    {
        var blocks = checked(((width + 15) / 16) * ((height + 15) / 16) * 6);
        var result = new byte[8 + ((blocks * 12 + 15) / 16 + 1) * 2];
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(2), 0x3800);
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(4), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(6), 2);
        for (var block = 0; block < blocks; block++)
        {
            // Ten signed DC bits followed by the two-bit end-of-block code 10.
            var value = (((block % 6 < 2 ? 0 : lumaDc) & 1023) << 2) | 2;
            for (var bit = 0; bit < 12; bit++)
            {
                if ((value & (1 << (11 - bit))) == 0) continue;
                var position = block * 12 + bit;
                var word = 8 + position / 16 * 2;
                var existing = BinaryPrimitives.ReadUInt16LittleEndian(result.AsSpan(word));
                BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(word), (ushort)(existing | (1 << (15 - position % 16))));
            }
        }
        return result;
    }

    /// <summary>Creates one video chunk and nine interleaved audio sectors per frame for exactly 15 fps.</summary>
    /// <param name="frameCount">The number of complete independent frames.</param>
    /// <param name="brightOrdinal">The ordinal whose luma DC is 128, yielding RGB160 rather than RGB128.</param>
    /// <param name="corruptOrdinal">The ordinal whose bitstream version is deliberately unsupported.</param>
    /// <param name="riff">Whether to wrap raw sectors in the existing RIFF/CDXA layout.</param>
    /// <returns>An aligned stream with explicit sector/header fields and no external corpus dependency.</returns>
    internal static byte[] Video(int frameCount = 20, int brightOrdinal = 2, int corruptOrdinal = -1, bool riff = false)
    {
        var sectorSize = riff ? 2352 : 2336;
        var prefix = riff ? 44 : 0;
        var data = new byte[prefix + frameCount * 10 * sectorSize];
        if (riff)
        {
            "RIFF"u8.CopyTo(data);
            "CDXA"u8.CopyTo(data.AsSpan(8));
        }
        for (var frame = 0; frame < frameCount; frame++)
        {
            for (var sector = 0; sector < 10; sector++)
            {
                var offset = prefix + (frame * 10 + sector) * sectorSize + (riff ? 16 : 0);
                data[offset + 2] = sector == 0 ? (byte)0x48 : (byte)0x04;
                if (sector != 0) continue;
                var header = data.AsSpan(offset + 8);
                BinaryPrimitives.WriteUInt16LittleEndian(header, 0x0160);
                BinaryPrimitives.WriteUInt16LittleEndian(header[2..], 0x8001);
                BinaryPrimitives.WriteUInt16LittleEndian(header[6..], 1);
                BinaryPrimitives.WriteUInt32LittleEndian(header[8..], (uint)(frame + 100));
                BinaryPrimitives.WriteUInt32LittleEndian(header[12..], 2016);
                BinaryPrimitives.WriteUInt16LittleEndian(header[16..], 16);
                BinaryPrimitives.WriteUInt16LittleEndian(header[18..], 16);
                var payload = Frame(frame == brightOrdinal ? 128 : 0);
                if (frame == corruptOrdinal) BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(6), 3);
                payload.CopyTo(header[32..]);
            }
        }
        return data;
    }
}
