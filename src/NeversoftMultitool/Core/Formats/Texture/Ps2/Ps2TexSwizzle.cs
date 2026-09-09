namespace NeversoftMultitool.Core.Formats.Texture.Ps2;

/// <summary>
///     Un-swizzle algorithms for PS2 GS VRAM tiled pixel layouts (PSMT8, PSMT4).
///     THUG2+ build tools pre-apply Conv8to32/Conv4to32/Conv4to16 swizzle to paletted texture data,
///     storing it in PS2 GS VRAM page layout in the file. These methods reverse that transformation.
///     Ported from THUG source: Gfx/NGPS/NX/texturemem.cpp.
/// </summary>
internal static class Ps2TexSwizzle
{
    private static readonly Dictionary<(int, int), int[]> Conv8To32Cache = [];
    private static readonly Dictionary<(int, int), int[]> Conv4To32Cache = [];
    private static readonly Dictionary<(int, int), int[]> Conv4To16Cache = [];
    private static readonly Lock CacheLock = new();

    internal static byte[] UnswizzlePsmt8(ReadOnlySpan<byte> swizzled, int width, int height)
    {
        var mapping = GetOrBuildMapping(
            Conv8To32Cache,
            width,
            height,
            Ps2TexSwizzlePageMappingBuilder.BuildConv8To32Mapping);
        var output = new byte[width * height];

        for (var filePos = 0; filePos < mapping.Length && filePos < swizzled.Length; filePos++)
        {
            var linearPos = mapping[filePos];
            if (linearPos >= 0 && linearPos < output.Length)
            {
                output[linearPos] = swizzled[filePos];
            }
        }

        return output;
    }

    internal static byte[] UnswizzlePsmt4(ReadOnlySpan<byte> swizzled, int width, int height)
    {
        int[] mapping;
        if (CanConv4To32(width, height))
        {
            mapping = GetOrBuildMapping(
                Conv4To32Cache,
                width,
                height,
                Ps2TexSwizzlePageMappingBuilder.BuildConv4To32Mapping);
        }
        else if (CanConv4To16(width, height))
        {
            mapping = GetOrBuildMapping(
                Conv4To16Cache,
                width,
                height,
                Ps2TexSwizzleVramMappingBuilder.BuildConv4To16Mapping);
        }
        else
        {
            return swizzled.ToArray();
        }

        return ApplyNibbleMapping(swizzled, mapping, width * height);
    }

    internal static byte[] UnswizzlePsmt4WithUploadDpsm(ReadOnlySpan<byte> swizzled, int width, int height,
        uint uploadDpsm)
    {
        int[] mapping;
        if (uploadDpsm == Ps2TexPixelDecoder.PSMCT16 && CanConv4To16(width, height))
        {
            mapping = GetOrBuildMapping(
                Conv4To16Cache,
                width,
                height,
                Ps2TexSwizzleVramMappingBuilder.BuildConv4To16Mapping);
        }
        else if (CanConv4To32(width, height))
        {
            mapping = GetOrBuildMapping(
                Conv4To32Cache,
                width,
                height,
                Ps2TexSwizzlePageMappingBuilder.BuildConv4To32Mapping);
        }
        else if (CanConv4To16(width, height))
        {
            mapping = GetOrBuildMapping(
                Conv4To16Cache,
                width,
                height,
                Ps2TexSwizzleVramMappingBuilder.BuildConv4To16Mapping);
        }
        else
        {
            return swizzled.ToArray();
        }

        return ApplyNibbleMapping(swizzled, mapping, width * height);
    }

    internal static bool CanConv8To32(int width, int height)
    {
        return Ps2TexSwizzlePageMappingBuilder.CanConv8To32(width, height);
    }

    internal static bool CanConv4To32(int width, int height)
    {
        return Ps2TexSwizzlePageMappingBuilder.CanConv4To32(width, height);
    }

    private static bool CanConv4To16(int width, int height)
    {
        return Ps2TexSwizzleVramMappingBuilder.CanConv4To16(width, height);
    }

    private static byte[] ApplyNibbleMapping(ReadOnlySpan<byte> swizzled, int[] mapping, int totalNibbles)
    {
        var output = new byte[totalNibbles / 2];

        for (var outNibble = 0; outNibble < mapping.Length; outNibble++)
        {
            var linearNibble = mapping[outNibble];
            if (linearNibble < 0 || linearNibble >= totalNibbles)
            {
                continue;
            }

            var swizzledByte = outNibble / 2;
            var swizzledShift = (outNibble & 1) * 4;
            if (swizzledByte >= swizzled.Length)
            {
                continue;
            }

            var value = (swizzled[swizzledByte] >> swizzledShift) & 0x0F;

            var outputByte = linearNibble / 2;
            var outputShift = (linearNibble & 1) * 4;
            output[outputByte] = (byte)((output[outputByte] & ~(0x0F << outputShift)) | (value << outputShift));
        }

        return output;
    }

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
