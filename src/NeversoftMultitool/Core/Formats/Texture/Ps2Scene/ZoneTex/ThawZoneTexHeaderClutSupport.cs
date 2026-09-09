using NeversoftMultitool.Core.Formats.Texture.Ps2;
using static NeversoftMultitool.Core.Formats.Texture.Ps2Scene.ZoneTex.ThawZoneTexFile;
using static NeversoftMultitool.Core.Formats.Texture.Ps2Scene.ZoneTex.ThawZoneTexHeaderSourceResolver;

namespace NeversoftMultitool.Core.Formats.Texture.Ps2Scene.ZoneTex;

internal static class ThawZoneTexHeaderClutSupport
{
    internal static double ScorePaletteBytes(ReadOnlySpan<byte> paletteBytes)
    {
        if (paletteBytes.IsEmpty)
        {
            return 0;
        }

        Span<int> histogram = stackalloc int[256];
        foreach (var value in paletteBytes)
        {
            histogram[value]++;
        }

        double entropy = 0;
        foreach (var count in histogram)
        {
            if (count == 0)
            {
                continue;
            }

            var probability = (double)count / paletteBytes.Length;
            entropy -= probability * Math.Log2(probability);
        }

        return entropy;
    }

    internal static byte[]? TryReadHeaderClutBytes(
        ReadOnlySpan<byte> fileData,
        int dataBaseOffset,
        HeaderClutSourceContext clutSource,
        int clutBytes)
    {
        var slotOffset = (long)dataBaseOffset + clutSource.Bias + clutSource.Entry.DataOffset;
        if (slotOffset < 0 || slotOffset + clutBytes > fileData.Length)
        {
            return null;
        }

        if (clutSource.Entry.PaletteBytes < clutBytes)
        {
            return null;
        }

        return fileData.Slice((int)slotOffset, clutBytes).ToArray();
    }

    internal static byte[] ReorderClutPsmt4ForLayout(byte[] clut, uint cpsm, uint layoutMode)
    {
        if (layoutMode == 0x02000001 && cpsm == Ps2TexPixelDecoder.PSMCT16)
        {
            return clut;
        }

        if (layoutMode == 0x02000005 && cpsm == Ps2TexPixelDecoder.PSMCT32)
        {
            return clut;
        }

        return cpsm switch
        {
            Ps2TexPixelDecoder.PSMCT16 => ThawZoneTexHeaderLayoutSupport.ReorderClut(clut, ClutTableT32I4, 2),
            Ps2TexPixelDecoder.PSMCT32 => ThawZoneTexHeaderLayoutSupport.ReorderClut(clut, ClutTableT32I4, 4),
            _ => clut
        };
    }
}
