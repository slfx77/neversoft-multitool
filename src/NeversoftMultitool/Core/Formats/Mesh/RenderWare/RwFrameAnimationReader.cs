using System.Buffers.Binary;
using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mesh.RenderWare;

/// <summary>Observes complete frame 0x108 payloads without changing compatibility parsing or native eligibility.</summary>
/// <remarks>
/// Original THPS3 SLUS_200.13 SHA256 361b89107b8acb87dcd89b71330f0ae54ff6acc498f40e9462d4ccfb24b8e00c:
/// frame reader 0x238068, channel reader 0x2364F8, key readers 0x235FE8/0x235EC8/0x236140.
/// These prove storage, not selected-SKA precedence or playback semantics. Unknown records are never partially published.
/// </remarks>
internal static class RwFrameAnimationReader
{
    /// <summary>Observes exactly one complete animation declaration in a physically and parent-bounded extension.</summary>
    /// <param name="extension">The borrowed extension payload, excluding its enclosing header.</param>
    /// <param name="animation">Owned complete data, or null for missing, duplicate, unknown or incomplete declarations.</param>
    /// <returns>True only after all plugin extents and the complete animation payload were consumed.</returns>
    internal static bool TryReadExtension(ReadOnlySpan<byte> extension, out RwFrameAnimationData? animation)
    {
        animation = null;
        RwFrameAnimationData? candidate = null;
        var offset = 0;
        while (offset < extension.Length)
        {
            if (extension.Length - offset < 12)
            {
                return false;
            }
            var type = BinaryPrimitives.ReadUInt32LittleEndian(extension[offset..]);
            var size = BinaryPrimitives.ReadUInt32LittleEndian(extension[(offset + 4)..]);
            var version = BinaryPrimitives.ReadUInt32LittleEndian(extension[(offset + 8)..]);
            offset += 12;
            if (size > extension.Length - (long)offset)
            {
                return false;
            }
            if (type == 0x108)
            {
                if (version != 0x0310 || candidate is not null || !TryRead(extension.Slice(offset, (int)size), out candidate))
                {
                    return false;
                }
            }
            offset += (int)size;
        }
        animation = candidate;
        return animation is not null;
    }

    /// <summary>Reads both source lists atomically; unsupported types, counts and trailing bytes retain refusal.</summary>
    /// <param name="data">The complete borrowed 0x108 payload.</param>
    /// <param name="animation">Owned data only after exact payload consumption.</param>
    /// <returns>Whether the entire source declaration has a known storage layout.</returns>
    private static bool TryRead(ReadOnlySpan<byte> data, out RwFrameAnimationData? animation)
    {
        animation = null;
        var offset = 0;
        if (!TryReadInt(data, ref offset, out var id) || !TryReadInt(data, ref offset, out var presence))
        {
            return false;
        }
        if (presence == 0)
        {
            if (offset != data.Length)
            {
                return false;
            }
            animation = new RwFrameAnimationData(id, presence, null, [], []);
            return true;
        }
        if (!TryReadInt(data, ref offset, out var value) ||
            !TryReadInt(data, ref offset, out var firstCount) || !TryReadInt(data, ref offset, out var secondCount) ||
            !TryReadChannels(data, ref offset, firstCount, out var first) ||
            !TryReadChannels(data, ref offset, secondCount, out var second) || offset != data.Length)
        {
            return false;
        }
        animation = new RwFrameAnimationData(id, presence, value, first, second);
        return true;
    }

    /// <summary>Reads one complete ordered list with allocation bounded by the remaining source bytes.</summary>
    /// <param name="data">The complete payload.</param>
    /// <param name="offset">The current checked source cursor.</param>
    /// <param name="count">The declared list length.</param>
    /// <param name="channels">Owned channels only when every declared record was complete.</param>
    /// <returns>Whether all records were read.</returns>
    private static bool TryReadChannels(ReadOnlySpan<byte> data, ref int offset, int count,
        out RwFrameAnimationChannel[] channels)
    {
        channels = [];
        if (count < 0 || count > (data.Length - offset) / 16)
        {
            return false;
        }
        var result = new RwFrameAnimationChannel[count];
        for (var index = 0; index < count; index++)
        {
            if (!TryReadChannel(data, ref offset, out var channel))
            {
                return false;
            }
            result[index] = channel!;
        }
        channels = result;
        return true;
    }

    /// <summary>Retains the exact name, component samples and range records without normalizing authored values.</summary>
    /// <param name="data">The complete source payload.</param>
    /// <param name="offset">The current checked source cursor.</param>
    /// <param name="channel">A complete owned record or null.</param>
    /// <returns>Whether the supported storage selector and every declared element were complete.</returns>
    private static bool TryReadChannel(ReadOnlySpan<byte> data, ref int offset, out RwFrameAnimationChannel? channel)
    {
        channel = null;
        if (!TryReadInt(data, ref offset, out var nameLength) || nameLength < 0 || nameLength > data.Length - offset)
        {
            return false;
        }
        var name = data.Slice(offset, nameLength);
        offset += nameLength;
        if (!TryReadInt(data, ref offset, out var type) || type is not (1 or 2) ||
            !TryReadInt(data, ref offset, out var keyCount) || !TryReadInt(data, ref offset, out var rangeCount) ||
            keyCount < 0 || rangeCount < 0)
        {
            return false;
        }
        var stride = type == 1 ? 12 : 16;
        if (keyCount > (data.Length - offset) / stride)
        {
            return false;
        }
        var keyBytes = keyCount * stride;
        if (rangeCount > (data.Length - offset - keyBytes) / 12)
        {
            return false;
        }
        Vector3[] triples = type == 1 ? new Vector3[keyCount] : [];
        Vector4[] quadruples = type == 2 ? new Vector4[keyCount] : [];
        for (var index = 0; index < keyCount; index++)
        {
            var x = ReadFloat(data, ref offset);
            var y = ReadFloat(data, ref offset);
            var z = ReadFloat(data, ref offset);
            if (type == 1)
            {
                triples[index] = new Vector3(x, y, z);
            }
            else
            {
                quadruples[index] = new Vector4(x, y, z, ReadFloat(data, ref offset));
            }
        }
        var ranges = new RwFrameAnimationRange[rangeCount];
        for (var index = 0; index < rangeCount; index++)
        {
            TryReadInt(data, ref offset, out var first);
            TryReadInt(data, ref offset, out var second);
            ranges[index] = new RwFrameAnimationRange(first, second, ReadFloat(data, ref offset));
        }
        channel = new RwFrameAnimationChannel(name.ToArray(), type, triples, quadruples, ranges);
        return true;
    }

    /// <summary>Reads a signed source word only when all four bytes remain.</summary>
    /// <param name="data">The borrowed payload.</param>
    /// <param name="offset">The checked cursor, advanced on success.</param>
    /// <param name="value">The unmodified source word.</param>
    /// <returns>Whether four bytes were available.</returns>
    private static bool TryReadInt(ReadOnlySpan<byte> data, ref int offset, out int value)
    {
        value = 0;
        if (data.Length - offset < 4)
        {
            return false;
        }
        value = BinaryPrimitives.ReadInt32LittleEndian(data[offset..]);
        offset += 4;
        return true;
    }

    /// <summary>Reads one source float after the complete owning array's byte extent has been checked.</summary>
    /// <param name="data">The borrowed payload.</param>
    /// <param name="offset">The checked cursor, advanced by four bytes.</param>
    /// <returns>The original float, including its source sign and magnitude.</returns>
    private static float ReadFloat(ReadOnlySpan<byte> data, ref int offset)
    {
        var value = BinaryPrimitives.ReadSingleLittleEndian(data[offset..]);
        offset += 4;
        return value;
    }
}
