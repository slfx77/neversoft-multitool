using System.Buffers.Binary;

namespace NeversoftMultitool.Core.Formats.Mesh.RenderWare;

/// <summary>Retains fresh-file catalog identity and the explicit inactive controller binding.</summary>
/// <param name="CatalogKey">The library lookup key, not a material, animation or profile choice.</param>
/// <param name="HasInactiveFrameCatalog">The original loader linked stored frame channels into its inactive list.</param>
internal sealed record RwFreshPs2ClumpMetadata(uint? CatalogKey, bool HasInactiveFrameCatalog);

/// <summary>Recognizes only complete original PS2 constructor/catalog declarations with established fresh-load behavior.</summary>
internal static class RwFreshPs2SourceMetadata
{
    /// <summary>Reads one whole clump extension without activating stored channels or resolving external library keys.</summary>
    /// <param name="data">Exact extension bytes; copied scalar metadata does not borrow the input.</param>
    /// <param name="metadata">Complete metadata on success, including an empty extension.</param>
    /// <returns>False for duplicate, unknown, truncated or nonoriginal-library declarations.</returns>
    /// <remarks>Time O(P) for extension bytes, O(1) auxiliary storage, and no external I/O.</remarks>
    internal static bool TryReadClump(ReadOnlySpan<byte> data, out RwFreshPs2ClumpMetadata? metadata)
    {
        metadata = null;
        uint? key = null;
        var controller = false;
        var offset = 0;
        while (offset < data.Length)
        {
            if (data.Length - offset < 12)
            {
                return false;
            }
            var type = BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);
            var size = BinaryPrimitives.ReadUInt32LittleEndian(data[(offset + 4)..]);
            var library = BinaryPrimitives.ReadUInt32LittleEndian(data[(offset + 8)..]);
            offset += 12;
            if (library != 0x310 || size > data.Length - (long)offset)
            {
                return false;
            }
            var payload = data.Slice(offset, (int)size);
            if (type == 0x108 && !controller && payload.Length == 4 && BinaryPrimitives.ReadUInt32LittleEndian(payload) == 1)
            {
                controller = true;
            }
            else if (type == 0x0294AF01 && key is null && payload.Length == 8 &&
                BinaryPrimitives.ReadUInt32LittleEndian(payload) == 1)
            {
                key = BinaryPrimitives.ReadUInt32LittleEndian(payload[4..]);
            }
            else
            {
                return false;
            }
            offset += (int)size;
        }
        metadata = new RwFreshPs2ClumpMetadata(key, controller);
        return true;
    }

    /// <summary>Matches atomic effects to exact constructor defaults, with no count, filter flags or effect activation.</summary>
    internal static bool IsDefaultAtomic(uint type, uint library, ReadOnlySpan<byte> payload) => library == 0x310 &&
        (type == 0x120 && payload.Length == 4 && BinaryPrimitives.ReadUInt32LittleEndian(payload) == 0 ||
         type == 0x0294AF01 && payload.Length == 47 && BinaryPrimitives.ReadUInt32LittleEndian(payload) == 2 &&
         payload[4..].IndexOfAnyExcept((byte)0) < 0);

    /// <summary>Accepts only complete stored frame lists from the known layout; fresh clump binding must separately remain inactive.</summary>
    internal static bool IsFrameCatalog(RwFrameAnimationData value) => value.Presence == 0 ||
        value.Presence == 1 && value.RuntimeValue == 0;
}
