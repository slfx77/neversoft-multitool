using System.Buffers.Binary;

namespace NeversoftMultitool.Core.Formats.Mesh.RenderWare;

/// <summary>Retains complete known owner-specific plugins without hiding duplicates or other source declarations.</summary>
internal static class RwDffNeversoftObservation
{
    /// <summary>Observes material or texture children without moving the compatibility parser's cursor.</summary>
    /// <param name="data">Borrowed complete source bytes.</param>
    /// <param name="offset">First child header.</param>
    /// <param name="end">Exact enclosing end.</param>
    /// <param name="owner">Material or texture chunk kind.</param>
    /// <param name="material">The first complete material plugin.</param>
    /// <param name="texture">The first complete texture plugin.</param>
    /// <returns>The first malformed, duplicate or unknown plugin reason; null does not grant shader admission.</returns>
    internal static string? Read(byte[] data, int offset, int end, uint owner,
        out RwNeversoftMaterialData? material, out RwNeversoftTextureWords? texture)
    {
        material = null;
        texture = null;
        if (offset < 0 || end < offset || end > data.Length)
        {
            return "An incomplete DFF source plugin retains the compatibility viewer.";
        }
        var seen = false;
        string? reason = null;
        while (offset < end)
        {
            if (!RwChunkReader.TryReadAnyChunk(data, ref offset, end, out var child, out var size) ||
                size > end - (long)offset)
            {
                return reason ?? "An incomplete DFF source child retains the compatibility viewer.";
            }
            var next = offset + (int)size;
            if (child == RwChunkReader.RW_EXTENSION)
            {
                while (offset < next)
                {
                    if (!RwChunkReader.TryReadAnyChunk(data, ref offset, next, out var type, out var length) ||
                        length > next - (long)offset)
                    {
                        return reason ?? "An incomplete DFF source plugin retains the compatibility viewer.";
                    }
                    if (type == RwChunkReader.RW_NS_MATERIAL_PLG)
                    {
                        if (seen)
                        {
                            reason ??= "Duplicate DFF Neversoft plugins retain the compatibility viewer.";
                        }
                        seen = true;
                        var library = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset - 4));
                        var payload = data.AsSpan(offset, (int)length);
                        if (owner == RwChunkReader.RW_MATERIAL)
                        {
                            if (RwNeversoftMaterialPayload.TryReadNative(payload, library, out var candidate, out var error))
                            {
                                material ??= candidate;
                            }
                            else
                            {
                                reason ??= error;
                            }
                        }
                        else if (owner == RwChunkReader.RW_TEXTURE && TryTexture(payload, library, out var candidate))
                        {
                            texture ??= candidate;
                        }
                        else
                        {
                            reason ??= "An unknown DFF texture plugin retains the compatibility viewer.";
                        }
                    }
                    offset += (int)length;
                }
            }
            offset = next;
        }
        return reason;
    }

    /// <summary>Copies the complete known texture-owned seven-word declaration without interpreting its fields.</summary>
    internal static bool TryTexture(ReadOnlySpan<byte> payload, uint library,
        out RwNeversoftTextureWords? value)
    {
        value = null;
        if (library != 0x310 || payload.Length != 28)
        {
            return false;
        }
        value = new RwNeversoftTextureWords(BinaryPrimitives.ReadUInt32LittleEndian(payload),
            BinaryPrimitives.ReadUInt32LittleEndian(payload[4..]), BinaryPrimitives.ReadUInt32LittleEndian(payload[8..]),
            BinaryPrimitives.ReadUInt32LittleEndian(payload[12..]), BinaryPrimitives.ReadUInt32LittleEndian(payload[16..]),
            BinaryPrimitives.ReadUInt32LittleEndian(payload[20..]), BinaryPrimitives.ReadUInt32LittleEndian(payload[24..]));
        return true;
    }
}
