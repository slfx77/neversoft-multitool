using System.Text;
using Slfx77.Multitool.Media.RenderWare;

namespace NeversoftMultitool.Core.Formats.Mesh.RenderWare;

/// <summary>
///     Shared RenderWare 3.x chunk reading utilities.
///     Used by both RwTxdFile (texture dictionaries) and RwDffFile (3D models).
///     Chunk header: type(u32) + size(u32) + version(u32) = 12 bytes.
/// </summary>
internal static class RwChunkReader
{
    // ── Chunk type constants ──
    internal const uint RW_STRUCT = 0x0001;
    internal const uint RW_STRING = 0x0002;
    internal const uint RW_EXTENSION = 0x0003;
    internal const uint RW_TEXTURE = 0x0006;
    internal const uint RW_MATERIAL = 0x0007;
    internal const uint RW_MATERIAL_LIST = 0x0008;
    internal const uint RW_FRAME_LIST = 0x000E;
    internal const uint RW_GEOMETRY = 0x000F;
    internal const uint RW_CLUMP = 0x0010;
    internal const uint RW_ATOMIC = 0x0014;
    internal const uint RW_TEX_NATIVE = 0x0015;
    internal const uint RW_TEX_DICT = 0x0016;
    internal const uint RW_GEOMETRY_LIST = 0x001A;
    internal const uint RW_ATOMIC_SECTION = 0x0009;
    internal const uint RW_PLANE_SECTION = 0x000A;
    internal const uint RW_WORLD = 0x000B;
    internal const uint RW_SKIN_PLG = 0x0116;
    // RW_BINMESH_PLG = 0x050E: native binary-mesh plugin chunk identifier.
    internal const uint RW_NS_MATERIAL_PLG = 0x0294AF01;

    /// <summary>Reads an original declaration through Shared, preserving legacy malformed-input exceptions.</summary>
    /// <param name="data">The borrowed encoded source.</param>
    /// <param name="offset">The header offset, advanced only after all three words are read.</param>
    /// <returns>The unmodified type, payload size and library identifier.</returns>
    /// <exception cref="ArgumentException">The source does not contain a complete header.</exception>
    internal static (uint type, uint size, uint version) ReadChunkHeader(byte[] data, ref int offset)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (RenderWareChunkReader.TryReadHeader(data, offset, data.Length, out var header))
        {
            offset += RenderWareChunkReader.HeaderSize;
            return (header.Type, header.DeclaredSize, header.LibraryId);
        }

        // Only malformed input reaches these reads. Preserve BitConverter's exception type
        // and the unchanged cursor without imposing strict payload bounds on legacy callers.
        var type = BitConverter.ToUInt32(data, offset);
        var size = BitConverter.ToUInt32(data, offset + 4);
        var version = BitConverter.ToUInt32(data, offset + 8);
        offset += RenderWareChunkReader.HeaderSize;
        return (type, size, version);
    }

    /// <summary>Reads a STRUCT header, retaining the observed type and size on a type mismatch.</summary>
    /// <param name="data">The borrowed encoded source.</param>
    /// <param name="offset">The cursor advanced only for a matching complete header.</param>
    /// <param name="endOffset">The declared parent end, clamped to physical EOF.</param>
    /// <param name="type">The observed type, or zero if no header fits.</param>
    /// <param name="size">The observed size, or zero if no header fits.</param>
    /// <returns>Whether a complete STRUCT header was read.</returns>
    internal static bool TryReadStruct(byte[] data, ref int offset, int endOffset,
        out uint type, out uint size)
    {
        var available = TryReadHeader(data, offset, endOffset, out var header);
        type = header.Type;
        size = header.DeclaredSize;
        if (!available || type != RW_STRUCT)
        {
            return false;
        }
        offset += RenderWareChunkReader.HeaderSize;
        return true;
    }

    /// <summary>Reads the expected header type without changing the cursor on a mismatch or truncation.</summary>
    /// <param name="data">The borrowed encoded source.</param>
    /// <param name="offset">The cursor advanced only for a matching complete header.</param>
    /// <param name="endOffset">The declared parent end, clamped to physical EOF.</param>
    /// <param name="expectedType">The requested chunk identifier.</param>
    /// <param name="size">The observed size even on a type mismatch, or zero if no header fits.</param>
    /// <returns>Whether a matching complete header was read.</returns>
    internal static bool TryReadChunk(byte[] data, ref int offset, int endOffset,
        uint expectedType, out uint size)
    {
        var available = TryReadHeader(data, offset, endOffset, out var header);
        size = header.DeclaredSize;
        if (!available || header.Type != expectedType)
        {
            return false;
        }
        offset += RenderWareChunkReader.HeaderSize;
        return true;
    }

    /// <summary>Reads any complete header without requiring the declared payload to fit.</summary>
    /// <param name="data">The borrowed encoded source.</param>
    /// <param name="offset">The cursor advanced only when the header fits.</param>
    /// <param name="endOffset">The declared parent end, clamped to physical EOF.</param>
    /// <param name="type">The observed type, or zero if no header fits.</param>
    /// <param name="size">The observed size, or zero if no header fits.</param>
    /// <returns>Whether a complete header was read.</returns>
    internal static bool TryReadAnyChunk(byte[] data, ref int offset, int endOffset,
        out uint type, out uint size)
    {
        var available = TryReadHeader(data, offset, endOffset, out var header);
        type = header.Type;
        size = header.DeclaredSize;
        if (!available)
        {
            return false;
        }
        offset += RenderWareChunkReader.HeaderSize;
        return true;
    }

    /// <summary>Preserves the application's physical-EOF salvage when its declared parent extends beyond the input.</summary>
    /// <param name="data">The borrowed encoded source.</param>
    /// <param name="offset">The proposed header offset.</param>
    /// <param name="endOffset">The declared parent end.</param>
    /// <param name="header">The unmodified declaration, or default when incomplete.</param>
    /// <returns>Whether the header fits both the source and the parent.</returns>
    private static bool TryReadHeader(byte[] data, int offset, int endOffset, out RenderWareChunkHeader header) =>
        RenderWareChunkReader.TryReadHeader(data, offset, Math.Min(endOffset, data.Length), out header);

    internal static string ReadNullTerminatedString(byte[] data, int offset, int maxLength)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(offset, data.Length);
        ArgumentOutOfRangeException.ThrowIfNegative(maxLength);

        var boundedLength = Math.Min(maxLength, data.Length - offset);
        var end = offset + boundedLength;

        var len = 0;
        while (offset + len < end && data[offset + len] != 0)
        {
            len++;
        }

        return Encoding.ASCII.GetString(data, offset, len);
    }
}
