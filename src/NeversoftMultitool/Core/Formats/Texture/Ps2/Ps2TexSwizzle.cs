namespace NeversoftMultitool.Core.Formats.Texture.Ps2;

/// <summary>
///     Copies stored PSMT8 bytes or PSMT4 nibbles into linear order using Shared upload mappings.
/// </summary>
/// <remarks>
///     Historical implementation: ported from THUG Gfx/NGPS/NX/texturemem.cpp. The current transport
///     and eligibility adapters express the retained caller contract; Shared supplies the separately
///     authored address composition. Historical provenance remains in Ps2GsUploadMapping.NOTICE.md.
///     This bounded replacement is not a clean-room or licensing-clearance claim.
/// </remarks>
internal static class Ps2TexSwizzle
{
    private static readonly Dictionary<(int, int), int[]> Conv8To32Cache = [];
    private static readonly Dictionary<(int, int), int[]> Conv4To32Cache = [];
    private static readonly Dictionary<(int, int), int[]> Conv4To16Cache = [];
    private static readonly Lock CacheLock = new();

    /// <summary>Scatters available stored bytes in order; missing bytes leave zero-filled output.</summary>
    /// <remarks>This entry point does not apply the application eligibility gate. Repeated destinations
    /// retain the last available stored byte, including partial-page zero slots in the mapping.</remarks>
    internal static byte[] UnswizzlePsmt8(ReadOnlySpan<byte> swizzled, int width, int height)
    {
        var mapping = GetOrBuildMapping(
            Conv8To32Cache,
            width,
            height,
            Ps2TexSwizzlePageMappingBuilder.BuildConv8To32Mapping);
        var output = new byte[width * height];

        var availableBytes = Math.Min(swizzled.Length, mapping.Length);
        for (var storedIndex = 0; storedIndex < availableBytes; storedIndex++)
        {
            var destination = mapping[storedIndex];
            if ((uint)destination < (uint)output.Length)
            {
                output[destination] = swizzled[storedIndex];
            }
        }

        return output;
    }

    /// <summary>Prefers the 32-bit upload layout, then the 16-bit layout, or copies the input unchanged.</summary>
    internal static byte[] UnswizzlePsmt4(ReadOnlySpan<byte> swizzled, int width, int height) =>
        UnswizzlePsmt4WithUploadDpsm(swizzled, width, height, Ps2TexPixelDecoder.PSMCT32);

    /// <summary>Prefers an explicitly requested eligible PSMCT16 layout before the ordinary selection.</summary>
    /// <remarks>Other upload values retain ordinary selection. An ineligible shape returns a fresh copy
    /// of the complete input, rather than a dimension-sized output.</remarks>
    internal static byte[] UnswizzlePsmt4WithUploadDpsm(ReadOnlySpan<byte> swizzled, int width, int height,
        uint uploadDpsm)
    {
        var mapping = SelectNibbleMapping(width, height, uploadDpsm == Ps2TexPixelDecoder.PSMCT16);
        if (mapping is null)
        {
            return swizzled.ToArray();
        }

        return ApplyNibbleMapping(swizzled, mapping, width * height);
    }

    /// <summary>Checks application 8-bit upload eligibility without constructing a mapping.</summary>
    internal static bool CanConv8To32(int width, int height)
    {
        return Ps2TexSwizzlePageMappingBuilder.CanConv8To32(width, height);
    }

    /// <summary>Checks application 4-bit-to-32-bit eligibility without constructing a mapping.</summary>
    internal static bool CanConv4To32(int width, int height)
    {
        return Ps2TexSwizzlePageMappingBuilder.CanConv4To32(width, height);
    }

    /// <summary>Selects one immutable cached mapping, keeping explicit upload preference separate from eligibility.</summary>
    private static int[]? SelectNibbleMapping(int width, int height, bool prefer16BitUpload)
    {
        var allows16BitUpload = Ps2TexSwizzleVramMappingBuilder.CanConv4To16(width, height);
        if (prefer16BitUpload && allows16BitUpload)
        {
            return GetOrBuildMapping(Conv4To16Cache, width, height,
                Ps2TexSwizzleVramMappingBuilder.BuildConv4To16Mapping);
        }
        if (CanConv4To32(width, height))
        {
            return GetOrBuildMapping(Conv4To32Cache, width, height,
                Ps2TexSwizzlePageMappingBuilder.BuildConv4To32Mapping);
        }
        return allows16BitUpload
            ? GetOrBuildMapping(Conv4To16Cache, width, height,
                Ps2TexSwizzleVramMappingBuilder.BuildConv4To16Mapping)
            : null;
    }

    /// <summary>Copies each available byte's low then high nibble to the mapped linear destinations.</summary>
    /// <remarks>The output keeps the existing floor-half length for odd dimensions. A mapped final odd
    /// nibble therefore retains the existing bounds failure rather than silently rounding up the buffer.</remarks>
    private static byte[] ApplyNibbleMapping(ReadOnlySpan<byte> swizzled, int[] mapping, int totalNibbles)
    {
        var output = new byte[totalNibbles / 2];
        var mappedBytes = mapping.Length / 2 + (mapping.Length & 1);
        var availableBytes = Math.Min(swizzled.Length, mappedBytes);
        for (var storedByte = 0; storedByte < availableBytes; storedByte++)
        {
            var storedNibble = storedByte * 2;
            var value = swizzled[storedByte];
            WriteMappedNibble(output, mapping[storedNibble], totalNibbles, value & 0x0F);
            if (storedNibble + 1 < mapping.Length)
            {
                WriteMappedNibble(output, mapping[storedNibble + 1], totalNibbles, value >> 4);
            }
        }
        return output;
    }

    /// <summary>Replaces one valid destination nibble, preserving its adjacent nibble and stored write order.</summary>
    private static void WriteMappedNibble(Span<byte> output, int destination, int totalNibbles, int value)
    {
        if ((uint)destination >= (uint)totalNibbles)
        {
            return;
        }
        var destinationByte = destination / 2;
        var previous = output[destinationByte];
        output[destinationByte] = (destination & 1) == 0
            ? (byte)((previous & 0xF0) | value)
            : (byte)((previous & 0x0F) | (value << 4));
    }

    /// <summary>Caches only immutable mappings; caller payloads and returned pixel arrays are never retained.</summary>
    /// <remarks>Construction remains outside the lock. Concurrent misses may construct independently,
    /// but the second lookup returns the single mapping retained for this family and dimension pair.</remarks>
    private static int[] GetOrBuildMapping(
        Dictionary<(int, int), int[]> cache,
        int width,
        int height,
        Func<int, int, int[]> buildMapping)
    {
        var key = (width, height);
        lock (CacheLock)
        {
            if (cache.TryGetValue(key, out var cached))
            {
                return cached;
            }
        }

        var mapping = buildMapping(width, height);

        lock (CacheLock)
        {
            cache.TryAdd(key, mapping);
            return cache[key];
        }
    }
}
