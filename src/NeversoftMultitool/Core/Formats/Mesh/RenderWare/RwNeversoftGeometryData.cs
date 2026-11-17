using System.Buffers.Binary;

namespace NeversoftMultitool.Core.Formats.Mesh.RenderWare;

/// <summary>Owns a complete version-six AF02 declaration without applying external part-replacement operations.</summary>
/// <remarks>A standalone clump preserves its authored triangles. The incoming mask belongs to a later merge request.</remarks>
internal sealed record RwNeversoftGeometryData(ReadOnlyMemory<byte> SourcePayload,
    uint IncomingMask, ReadOnlyMemory<uint> TriangleMasks, ReadOnlyMemory<uint> BoneHashes);

/// <summary>Bounds the original AF02 reader's complete version-six serialization.</summary>
internal static class RwNeversoftGeometryReader
{
    internal const uint PluginId = 0x0294AF02;

    /// <summary>Copies known metadata only after every counted field and the exact payload end have been checked.</summary>
    /// <param name="payload">Borrowed plugin bytes.</param>
    /// <param name="libraryId">The enclosing RW chunk's serialization identifier.</param>
    /// <param name="value">An independent immutable declaration on success; otherwise null.</param>
    /// <param name="reason">A compatibility-viewer reason for an unknown or incomplete declaration.</param>
    /// <param name="token">Cancellation observed while validating and copying counted words.</param>
    /// <returns>True only for the complete supported serialization.</returns>
    /// <remarks>Time and owned space are linear in payload bytes; counts never allocate beyond that extent.</remarks>
    internal static bool TryRead(ReadOnlySpan<byte> payload, uint libraryId,
        out RwNeversoftGeometryData? value, out string? reason, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        value = null;
        reason = "An unknown or incomplete DFF AF02 declaration retains the compatibility viewer.";
        var offset = 0;
        if (libraryId != 0x310 || !TryWord(payload, ref offset, out var version) || version != 6 ||
            !TryCountedExtent(payload, ref offset, 24) || !TryCountedExtent(payload, ref offset, 2) ||
            !TrySkip(payload, ref offset, 2) || payload.Length - offset < 4)
        {
            return false;
        }

        var pairCount = BinaryPrimitives.ReadUInt16LittleEndian(payload[offset..]);
        offset += 4; // Pair count and the second original, uninterpreted ushort.
        if (!TrySkip(payload, ref offset, pairCount * 8) ||
            !TryWords(payload, ref offset, token, out var triangleMasks) ||
            !TryWord(payload, ref offset, out var incomingMask) ||
            !TryWords(payload, ref offset, token, out var boneHashes) || offset != payload.Length)
        {
            return false;
        }

        token.ThrowIfCancellationRequested();
        value = new RwNeversoftGeometryData(payload.ToArray(), incomingMask, triangleMasks, boneHashes);
        reason = null;
        return true;
    }

    /// <summary>Consumes a count and its complete fixed-width records without allocating or multiplying untrusted counts.</summary>
    private static bool TryCountedExtent(ReadOnlySpan<byte> payload, ref int offset, int stride)
    {
        return TryWord(payload, ref offset, out var count) && count <= (payload.Length - offset) / stride &&
            TrySkip(payload, ref offset, (int)count * stride);
    }

    /// <summary>Copies a bounded counted word array, checking cancellation for each source word.</summary>
    private static bool TryWords(ReadOnlySpan<byte> payload, ref int offset, CancellationToken token,
        out uint[] values)
    {
        values = [];
        if (!TryWord(payload, ref offset, out var count) || count > (payload.Length - offset) / 4)
        {
            return false;
        }
        values = new uint[(int)count];
        for (var index = 0; index < values.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            values[index] = BinaryPrimitives.ReadUInt32LittleEndian(payload[offset..]);
            offset += 4;
        }
        return true;
    }

    /// <summary>Consumes one complete little-endian source word.</summary>
    private static bool TryWord(ReadOnlySpan<byte> payload, ref int offset, out uint value)
    {
        value = 0;
        if (payload.Length - offset < 4)
        {
            return false;
        }
        value = BinaryPrimitives.ReadUInt32LittleEndian(payload[offset..]);
        offset += 4;
        return true;
    }

    /// <summary>Advances over an already bounded nonnegative byte extent.</summary>
    private static bool TrySkip(ReadOnlySpan<byte> payload, ref int offset, int count)
    {
        if (count > payload.Length - offset)
        {
            return false;
        }
        offset += count;
        return true;
    }
}
