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

    internal const int DefaultAtomicLengthDifference = 52 - 47;

    /// <summary>Recognizes a final atomic whose AF01 size callback counted 52 bytes and whose version-two reader consumed 47.</summary>
    /// <remarks>Retail THPS3 stream callback 0x12A198 reads 4+1+40+2 bytes on the default effect. The registry
    /// at 0x2DE810 accounts for the declared sizes. Validate both totals, the following skin and effects plug-ins,
    /// and the terminal clump extension before advancing by the physical count.</remarks>
    internal static bool HasCountedDefaultAtomic(ReadOnlySpan<byte> remaining, uint declaredExtensionSize)
    {
        const int effectHeaderAndPayload = 12 + 47;
        const int skinStart = effectHeaderAndPayload + 12;
        if (declaredExtensionSize > remaining.Length || declaredExtensionSize < skinStart + 8 + 16 + DefaultAtomicLengthDifference)
            return false;
        var physicalSize = (int)declaredExtensionSize - DefaultAtomicLengthDifference;
        var atomic = remaining[..physicalSize];
        // Regular pants serialize the zero effect before AF01; cargo shorts serialize it after the skin.
        var effectsFirst = HeaderIs(atomic, 0x120, 4);
        var effects = effectsFirst ? atomic[..16] : atomic[^16..];
        if (!HeaderIs(effects, 0x120, 4) || !IsDefaultAtomic(0x120, 0x310, effects[12..])) return false;
        var effectAndSkin = effectsFirst ? atomic[16..] : atomic[..^16];
        if (!HeaderIs(effectAndSkin, 0x0294AF01, 52) ||
            !IsDefaultAtomic(0x0294AF01, 0x310, effectAndSkin.Slice(12, 47)))
            return false;

        var skin = effectAndSkin[skinStart..];
        if (!HeaderIs(effectAndSkin[effectHeaderAndPayload..], 0x116, skin.Length)) return false;
        var bones = BinaryPrimitives.ReadInt32LittleEndian(skin);
        var vertices = BinaryPrimitives.ReadInt32LittleEndian(skin[4..]);
        if (bones is < 1 or > 256 || vertices <= 0 || 8L + vertices * 20L + bones * 76L != skin.Length)
            return false;

        var final = remaining[physicalSize..];
        return HeaderIs(final, 3, final.Length - 12) && TryReadClump(final[12..], out var clump) &&
               clump is { HasInactiveFrameCatalog: true, CatalogKey: not null };
    }

    private static bool HeaderIs(ReadOnlySpan<byte> bytes, uint type, int size) =>
        bytes.Length >= 12 && BinaryPrimitives.ReadUInt32LittleEndian(bytes) == type &&
        BinaryPrimitives.ReadInt32LittleEndian(bytes[4..]) == size && BinaryPrimitives.ReadUInt32LittleEndian(bytes[8..]) == 0x310;

    /// <summary>Accepts only complete stored frame lists from the known layout; fresh clump binding must separately remain inactive.</summary>
    internal static bool IsFrameCatalog(RwFrameAnimationData value) => value.Presence == 0 ||
        value.Presence == 1 && value.RuntimeValue == 0;
}
