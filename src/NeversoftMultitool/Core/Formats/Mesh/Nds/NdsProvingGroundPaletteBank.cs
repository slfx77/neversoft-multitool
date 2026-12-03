// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;

namespace NeversoftMultitool.Core.Formats.Mesh.Nds;

/// <summary>Original RGB555 swatches used by Proving Ground's fixed skater appearances.</summary>
internal sealed class NdsProvingGroundPaletteBank(ushort[][] palettes)
{
    private const int SkinSwatches = 0x948d8;
    private const int ComponentSwatches = 0xb51cc;
    private const int ComponentStride = 0x3c;
    private const int ColorsPerSwatch = 16;

    internal static NdsProvingGroundPaletteBank? Read(ReadOnlySpan<byte> sac)
    {
        if (sac.Length < 16 || Word(sac, 0) != 0x004b0020)
        {
            return null;
        }

        var addressBase = Word(sac, 0);
        var table = (long)Word(sac, 8) - addressBase;
        var count = Word(sac, 12);
        if (count is 0 or > 256 || table < 16 || table + count * 24 > sac.Length)
        {
            return null;
        }

        var swatches = new ushort[count][];
        for (var index = 0; index < swatches.Length; index++)
        {
            var data = (long)Word(sac, (int)table + index * 24 + 8) - addressBase;
            if (data < 16 || data + ColorsPerSwatch * 2 > sac.Length)
            {
                return null;
            }

            var colors = new ushort[ColorsPerSwatch];
            for (var entry = 0; entry < colors.Length; entry++)
            {
                colors[entry] = BinaryPrimitives.ReadUInt16LittleEndian(sac[((int)data + 2 * entry)..]);
                if ((colors[entry] & 0x8000) != 0)
                {
                    return null;
                }
            }
            swatches[index] = colors;
        }

        return new(swatches);
    }

    internal Remap? Resolve(ReadOnlySpan<byte> code, uint addressBase, int part, int skin, int component)
    {
        if ((uint)part >= 3 || (uint)skin >= 4 || (uint)component >= ComponentStride / 4)
        {
            return null;
        }

        var table = ComponentSwatches + part * ComponentStride;
        var originalSkin = ReadSwatch(code, addressBase, SkinSwatches);
        var selectedSkin = ReadSwatch(code, addressBase, SkinSwatches + 4 * skin);
        var originalComponent = ReadSwatch(code, addressBase, table);
        var selectedComponent = ReadSwatch(code, addressBase, table + 4 * component);
        if (originalSkin is null || selectedSkin is null || originalComponent is null || selectedComponent is null)
        {
            return null;
        }

        return new(originalSkin, selectedSkin, originalComponent, selectedComponent);
    }

    private ushort[]? ReadSwatch(ReadOnlySpan<byte> code, uint addressBase, int pointerAt)
    {
        if (pointerAt > code.Length - 4)
        {
            return null;
        }

        var data = (long)Word(code, pointerAt) - addressBase;
        if (data < 0 || data > code.Length - 8 || Word(code, (int)data) != 0)
        {
            return null;
        }

        var index = Word(code, (int)data + 4);
        return index < palettes.Length ? palettes[index] : null;
    }

    private static uint Word(ReadOnlySpan<byte> data, int offset) =>
        BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);

    internal sealed record Remap(ushort[] OriginalSkin, ushort[] SelectedSkin, ushort[] OriginalComponent,
        ushort[] SelectedComponent)
    {
        internal ushort[] Apply(ReadOnlySpan<ushort> original)
        {
            var result = original.ToArray();
            Replace(result, OriginalSkin, SelectedSkin);
            Replace(result, OriginalComponent, SelectedComponent);
            return result;
        }

        // 0205BE98 compares RGB alone and uses the first matching swatch entry.
        private static void Replace(Span<ushort> colors, ReadOnlySpan<ushort> source, ReadOnlySpan<ushort> target)
        {
            for (var index = 0; index < colors.Length; index++)
            {
                var color = colors[index];
                var replacement = source.IndexOf((ushort)(color & 0x7fff));
                if (replacement >= 0)
                {
                    colors[index] = (ushort)(target[replacement] | (color & 0x8000));
                }
            }
        }
    }
}
