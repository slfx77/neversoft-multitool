using NeversoftMultitool.Tests.Core.Formats.Video;

namespace NeversoftMultitool.Tests.Core.Formats.Vid1;

/// <summary>Encodes uncommon header state independently of the production parser while reusing the existing chunk builder.</summary>
internal static class Vid1VideoStreamFixture
{
    /// <summary>Combines exact FRAM bytes with an ordinary video header and optional uninterpreted audio header.</summary>
    /// <param name="frames">Already encoded FRAM chunks in decode order.</param>
    /// <param name="audio">Whether the HEAD contains an AUDH occurrence.</param>
    /// <returns>A complete small VID1 container.</returns>
    internal static byte[] Container(IReadOnlyList<byte[]> frames, bool audio = false)
    {
        using var head = new MemoryStream();
        head.Write(new byte[4]);
        head.Write(Vid1VideoTestBuilder.CreateVidhChunk(16, 16, frames.Count, 30000, 1001));
        if (audio)
        {
            head.Write(Vid1VideoTestBuilder.BuildChunk("AUDH", new byte[4]));
        }
        using var output = new MemoryStream();
        output.Write(Vid1VideoTestBuilder.BuildChunk("VID1", new byte[0x18]));
        output.Write(Vid1VideoTestBuilder.BuildChunk("HEAD", head.ToArray()));
        foreach (var frame in frames)
        {
            output.Write(frame);
        }
        return output.ToArray();
    }

    /// <summary>Encodes persistent sprite configuration, maximum-sized matrices or a deliberate post-configuration truncation.</summary>
    /// <param name="preamble">The two-bit frame class.</param>
    /// <param name="points">New persistent sprite-point count, or null to inherit.</param>
    /// <param name="accuracy">The new sprite-warp accuracy when configuration is present.</param>
    /// <param name="inheritedPoints">The expected inherited point count used to encode a sprite frame's trajectories.</param>
    /// <param name="partial">Whether to end during a matrix after publishing the new sprite state.</param>
    /// <param name="matrices">Whether to encode both complete 64-entry matrices without early terminators.</param>
    /// <returns>One FRAM chunk with independently encoded VIDD bits.</returns>
    internal static byte[] Frame(int preamble, int? points = null, int accuracy = 0,
        int inheritedPoints = 0, bool partial = false, bool matrices = false)
    {
        var bits = new List<byte>();
        WriteBits(bits, 0, 16);
        WriteBits(bits, (uint)preamble, 2);
        WriteBits(bits, 1, 1);
        WriteBits(bits, points.HasValue ? 1u : 0u, 1);
        if (points is { } configured)
        {
            WriteBits(bits, (uint)configured, 2);
            WriteBits(bits, (uint)accuracy, 2);
        }
        WriteBits(bits, partial || matrices ? 1u : 0u, 1);
        if (partial)
        {
            WriteBits(bits, 1, 1);
            return Wrap(bits, []);
        }
        if (matrices)
        {
            WriteBits(bits, 1, 1);
            for (uint value = 1; value <= 64; value++)
            {
                WriteBits(bits, value, 8);
            }
            WriteBits(bits, 1, 1);
            for (uint value = 65; value <= 128; value++)
            {
                WriteBits(bits, value, 8);
            }
        }
        WriteBits(bits, 0, 1);
        WriteBits(bits, 0, 1);
        WriteBits(bits, 0, 1);
        WriteBits(bits, 2, 3);
        WriteBits(bits, 7, 5);
        if (preamble != 0)
        {
            WriteBits(bits, 2, 3);
        }
        if (preamble == 2)
        {
            WriteBits(bits, 3, 3);
        }
        WriteBits(bits, 0x12345678, 32);
        if (preamble == 3)
        {
            for (var point = 0; point < (points ?? inheritedPoints); point++)
            {
                WriteBits(bits, (uint)(3 + point * 2), 14);
                WriteBits(bits, 0, 1);
                WriteBits(bits, (uint)(4 + point * 2), 14);
                WriteBits(bits, 1, 1);
            }
        }
        return Wrap(bits, matrices ? new byte[1024] : [0x12, 0x34, 0x56, 0x78]);
    }

    /// <summary>Appends a field in the codec's most-significant-bit-first order.</summary>
    /// <param name="bits">The small header under construction.</param>
    /// <param name="value">The unsigned field value.</param>
    /// <param name="count">The number of field bits.</param>
    private static void WriteBits(List<byte> bits, uint value, int count)
    {
        for (var bit = count - 1; bit >= 0; bit--)
        {
            bits.Add((byte)((value >> bit) & 1));
        }
    }

    /// <summary>Packs header bits after the four-byte VIDD seed and encloses them in the existing chunk layout.</summary>
    /// <param name="bits">Encoded header bits, padded only to the next complete byte.</param>
    /// <param name="coded">Exact trailing payload bytes, empty for deliberate header truncation.</param>
    /// <returns>The complete synthetic FRAM bytes.</returns>
    private static byte[] Wrap(List<byte> bits, byte[] coded)
    {
        var headerBytes = (bits.Count + 7) / 8;
        var payload = new byte[4 + headerBytes + coded.Length];
        for (var bit = 0; bit < bits.Count; bit++)
        {
            payload[4 + bit / 8] |= (byte)(bits[bit] << (7 - bit % 8));
        }
        coded.CopyTo(payload.AsSpan(4 + headerBytes));
        var vidd = Vid1VideoTestBuilder.BuildChunk("VIDD", payload);
        var framePayload = new byte[24 + vidd.Length];
        vidd.CopyTo(framePayload.AsSpan(24));
        return Vid1VideoTestBuilder.BuildChunk("FRAM", framePayload);
    }
}
