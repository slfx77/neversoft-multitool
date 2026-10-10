using System.Buffers.Binary;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Builds deterministic metadata-only BIKi fixtures from the established DEE/SMO test layout.</summary>
internal static class BinkProbeTestData
{
    /// <summary>Builds the original 128-byte, four-frame fixture with authored unequal frame spans.</summary>
    /// <param name="sampleRate">The literal track sample rate.</param>
    /// <param name="flags">The literal mono/stereo DCT flags.</param>
    /// <param name="maximumDecodedAudioSize">The literal decoded-audio bound, without decoding it.</param>
    /// <returns>A new independently owned container.</returns>
    internal static byte[] Small(int sampleRate = 44_100, ushort flags = 0x5000,
        uint maximumDecodedAudioSize = 4096)
    {
        var data = new byte[128];
        Header(data, 128, sampleRate, flags, 16, maximumDecodedAudioSize);
        uint[] offsets = [77, 88, 100, 112, 128];
        for (var index = 0; index < offsets.Length; index++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(56 + index * 4), offsets[index]);
        }

        return data;
    }

    /// <summary>Builds only the header/index for four equal frames in a much larger logical sparse container.</summary>
    /// <param name="frameBytes">The even byte count in each logical packet.</param>
    /// <param name="smo">Whether to use the measured stereo SMO profile.</param>
    /// <returns>The 76-byte prefix; payload bytes are supplied sparsely by the test cursor.</returns>
    internal static byte[] SparsePrefix(uint frameBytes, bool smo = false)
    {
        var data = new byte[76];
        var length = checked(76U + 4U * frameBytes);
        Header(data, length, smo ? 48_000 : 44_100, smo ? (ushort)0x7000 : (ushort)0x5000,
            frameBytes, smo ? 145_920U : 4096U);
        for (var index = 0U; index <= 4; index++)
        {
            var offset = checked(76U + index * frameBytes);
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(56 + (int)index * 4),
                index == 0 ? offset | 1U : offset);
        }

        return data;
    }

    /// <summary>Prepends unrelated bytes to verify that metadata starts at the borrowed cursor's current origin.</summary>
    /// <param name="data">The complete small container or sparse metadata prefix.</param>
    /// <param name="origin">The number of unrelated bytes before that container.</param>
    /// <returns>A new prefix with the original container bytes unchanged.</returns>
    internal static byte[] AtOrigin(byte[] data, int origin)
    {
        var positioned = new byte[origin + data.Length];
        positioned.AsSpan(0, origin).Fill(0xA5);
        data.CopyTo(positioned, origin);
        return positioned;
    }

    /// <summary>Builds a small complete container whose authored frame index crosses a 4 KiB metadata block boundary.</summary>
    /// <returns>A new 1,025-frame carrier with literal two-byte spans and no decoder-dependent payload.</returns>
    internal static byte[] ManyFrames()
    {
        const uint frames = 1025;
        const uint first = 56 + (frames + 1) * 4;
        const uint length = first + frames * 2;
        var bytes = new byte[length];
        Header(bytes, length, 44_100, 0x5000, 2, 4096);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(8), frames);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(16), frames);
        for (var index = 0U; index <= frames; index++)
        {
            var offset = first + index * 2;
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(56 + (int)index * 4),
                index == 0 ? offset | 1U : offset);
        }

        return bytes;
    }

    /// <summary>Writes established scalar fields without deriving them through the production parser.</summary>
    /// <param name="data">The independently owned fixture buffer.</param>
    /// <param name="length">The authored complete extent.</param>
    /// <param name="sampleRate">The authored audio sample rate.</param>
    /// <param name="flags">The authored channel flags.</param>
    /// <param name="largestFrame">The authored maximum indexed span.</param>
    /// <param name="maximumDecodedAudioSize">The authored decoded-audio bound.</param>
    private static void Header(byte[] data, uint length, int sampleRate, ushort flags,
        uint largestFrame, uint maximumDecodedAudioSize)
    {
        "BIKi"u8.CopyTo(data);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), length - 8);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(8), 4);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(12), largestFrame);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(16), 4);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(20), 4);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(24), 4);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(28), 15);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(32), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(40), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(44), maximumDecodedAudioSize);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(48), checked((ushort)sampleRate));
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(50), flags);
    }
}
