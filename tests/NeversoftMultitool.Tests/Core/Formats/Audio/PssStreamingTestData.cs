// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Builds small independent ADS/PSS fixtures and fixed PCM oracles without invoking a production decoder.</summary>
internal static class PssStreamingTestData
{
    internal static readonly byte[] OddPcmBody = [1, 2, 3, 4, 5, 6, 7];
    internal static readonly short[] OddPcmSamples = [513, 1284, 1027, 1798];
    internal static readonly byte[] PriorOutput = [9, 8, 7, 6, 5];

    /// <summary>Writes an ADS header with independently selectable declared and available body extents.</summary>
    /// <param name="body">Actual bytes appended after the forty-byte header.</param>
    /// <param name="channels">Literal source channel count.</param>
    /// <param name="interleave">Literal physical channel-block extent.</param>
    /// <param name="codec">One for PCM16, sixteen for SPU-ADPCM.</param>
    /// <param name="declaredLength">Optional header extent, independent of available bytes.</param>
    /// <returns>The complete synthetic ADS payload.</returns>
    internal static byte[] CreateAds(ReadOnlySpan<byte> body, int channels, int interleave, uint codec = 1,
        int? declaredLength = null)
    {
        var ads = new byte[0x28 + body.Length];
        "SShd"u8.CopyTo(ads);
        BinaryPrimitives.WriteInt32LittleEndian(ads.AsSpan(4), 0x18);
        BinaryPrimitives.WriteUInt32LittleEndian(ads.AsSpan(8), codec);
        BinaryPrimitives.WriteInt32LittleEndian(ads.AsSpan(12), 48000);
        BinaryPrimitives.WriteInt32LittleEndian(ads.AsSpan(16), channels);
        BinaryPrimitives.WriteInt32LittleEndian(ads.AsSpan(20), interleave);
        ads.AsSpan(24, 8).Fill(byte.MaxValue);
        "SSbd"u8.CopyTo(ads.AsSpan(32));
        BinaryPrimitives.WriteInt32LittleEndian(ads.AsSpan(36), declaredLength ?? body.Length);
        body.CopyTo(ads.AsSpan(40));
        return ads;
    }

    /// <summary>Splits one ADS stream into complete private packets without imposing stream-read boundaries.</summary>
    /// <param name="ads">The independent source ADS payload.</param>
    /// <param name="maximumPayload">Maximum ADS bytes in each packet, from one through 65,532.</param>
    /// <returns>The concatenated first-stream packets.</returns>
    internal static byte[] Packetize(ReadOnlySpan<byte> ads, int maximumPayload = 0x8000)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumPayload);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maximumPayload, ushort.MaxValue - 3);
        using var stream = new MemoryStream();
        while (!ads.IsEmpty)
        {
            var count = Math.Min(maximumPayload, ads.Length);
            WritePacket(stream, ads[..count], 0xA0);
            ads = ads[count..];
        }
        return stream.ToArray();
    }

    /// <summary>Splits the selected ADS header around an unrelated complete private audio stream.</summary>
    /// <returns>Packets whose first stream alone reconstructs the odd-interleave PCM fixture.</returns>
    internal static byte[] CreateFragmentedFirstStream()
    {
        var selected = CreateAds(OddPcmBody, 2, 3);
        ReadOnlySpan<byte> otherBody = [100, 0, 101, 0];
        var other = CreateAds(otherBody, 1, 0);
        using var stream = new MemoryStream();
        WritePacket(stream, selected.AsSpan(0, 7), 0xA0);
        WritePacket(stream, other, 0xA1);
        WritePacket(stream, selected.AsSpan(7, 11), 0xA0);
        WritePacket(stream, selected.AsSpan(18), 0xA0);
        return stream.ToArray();
    }

    /// <summary>Selects the first private audio identity before its ADS signature arrives, ahead of another complete stream.</summary>
    /// <returns>Packets whose later first-stream ADS must win over an earlier complete second-stream ADS.</returns>
    internal static byte[] CreateFirstChoiceBeforeHeader()
    {
        var selected = CreateAds(OddPcmBody, 2, 3);
        ReadOnlySpan<byte> otherBody = [100, 0, 101, 0];
        var other = CreateAds(otherBody, 1, 0);
        using var stream = new MemoryStream();
        WritePacket(stream, "not ADS"u8, 0xA0);
        WritePacket(stream, other, 0xA1);
        WritePacket(stream, selected, 0xA0);
        return stream.ToArray();
    }

    /// <summary>Interleaves two independently authored ADPCM lanes in five-byte chunks with a partial final chunk.</summary>
    /// <returns>A physical body with a first-end lane and a longer predictor-dependent lane ending in thirteen incomplete bytes.</returns>
    internal static byte[] CreateUnalignedAdpcmBody()
    {
        var first = new byte[48];
        first.AsSpan().Fill(0x7F);
        WriteBlock(first, 0x0C, 1, 0x11);
        var second = new byte[45];
        second.AsSpan().Fill(byte.MaxValue);
        WriteBlock(second, 0x0C, 0, 0x71);
        WriteBlock(second.AsSpan(16), 0x1C, 0, 0);
        using var body = new MemoryStream();
        for (var offset = 0; offset < first.Length; offset += 5)
        {
            body.Write(first.AsSpan(offset, Math.Min(5, first.Length - offset)));
            if (offset < second.Length)
            {
                body.Write(second.AsSpan(offset, Math.Min(5, second.Length - offset)));
            }
        }
        return body.ToArray();
    }

    /// <summary>Supplies the fixed 56-frame stereo oracle: first-end padding and the exact continuation 6,5,4,3,2,1,0.</summary>
    /// <returns>Interleaved samples derived from the authored block values, never from production ADPCM decoding.</returns>
    internal static short[] CreateUnalignedAdpcmSamples()
    {
        var samples = new short[56 * 2];
        for (var frame = 0; frame < 28; frame++)
        {
            samples[frame * 2] = 1;
            samples[frame * 2 + 1] = frame % 2 == 0 ? (short)1 : (short)7;
        }
        for (var frame = 0; frame < 6; frame++)
        {
            samples[(28 + frame) * 2 + 1] = (short)(6 - frame);
        }
        return samples;
    }

    /// <summary>Writes one literal ADPCM block into caller-owned fixture storage.</summary>
    /// <param name="block">At least sixteen destination bytes.</param>
    /// <param name="header">Literal shift/filter byte.</param>
    /// <param name="flags">Literal end/loop flags.</param>
    /// <param name="packed">Repeated low/high signed-nibble payload.</param>
    private static void WriteBlock(Span<byte> block, byte header, byte flags, byte packed)
    {
        block[0] = header;
        block[1] = flags;
        block.Slice(2, 14).Fill(packed);
    }

    /// <summary>Writes the existing private-stream packet envelope with one explicitly identified audio lane.</summary>
    /// <param name="stream">The borrowed fixture output.</param>
    /// <param name="payload">At most 65,532 ADS bytes.</param>
    /// <param name="audioStreamId">The original private-stream audio identifier.</param>
    private static void WritePacket(Stream stream, ReadOnlySpan<byte> payload, byte audioStreamId)
    {
        ReadOnlySpan<byte> prefix = [0, 0, 1, 0xBD];
        stream.Write(prefix);
        Span<byte> length = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(length, checked((ushort)(payload.Length + 3)));
        stream.Write(length);
        stream.WriteByte(audioStreamId);
        stream.WriteByte(0);
        stream.WriteByte(0);
        stream.Write(payload);
    }
}
