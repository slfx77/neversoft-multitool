// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.Core.Models.Sources;

namespace NeversoftMultitool.Core.Formats.Mesh.Psx;

/// <summary>Physical PS1 CLUT and image records, indexed independently from the texture-name table.</summary>
internal sealed class PsxIndexedBankLayout
{
    internal readonly record struct Clut(uint Id, int Colors, int Offset);
    internal readonly record struct Image(uint Hash, int NameIndex, int ClutIndex, int Bits, int Width, int Height,
        int HeaderOffset, int PixelOffset, int PixelBytes, int RowBytes);

    internal List<Clut> Palettes { get; } = [];
    internal List<Image> Images { get; } = [];
    internal int[] ImageByName { get; private init; } = [];

    internal static PsxIndexedBankLayout Read(ReadOnlySpan<byte> bytes, int at, int end, int existingPalettes,
        CancellationToken token)
    {
        var names = Count(bytes, ref at, end, 4);
        var hashes = new uint[names];
        var layout = new PsxIndexedBankLayout { ImageByName = new int[names] };
        Array.Fill(layout.ImageByName, -1);
        var unique = new HashSet<uint>();
        for (var i = 0; i < names; i++, at += 4)
        {
            token.ThrowIfCancellationRequested();
            hashes[i] = U32(bytes, at);
            if (hashes[i] == 0 || !unique.Add(hashes[i]))
                throw new NotSupportedException("A PSX texture name is zero or duplicated; its runtime binding is ambiguous.");
        }

        if (at == end && names == 0) return layout;
        var palettes = new Dictionary<(uint Id, int Colors), int>();
        var maxCluts = ModelDocument.MaximumPalettes - existingPalettes;
        layout.ReadCluts(bytes, ref at, end, 16, palettes, maxCluts, token);
        layout.ReadCluts(bytes, ref at, end, 256, palettes, maxCluts, token);
        var imageCount = Count(bytes, ref at, end, 4);
        var pointers = at;
        at += imageCount * 4;
        for (var i = 0; i < imageCount; i++)
        {
            token.ThrowIfCancellationRequested();
            Require(at, 20, end);
            if (U32(bytes, pointers + i * 4) != at)
                throw new InvalidDataException("A PSX texture pointer differs from its physical header.");
            var colors = U32(bytes, at + 4);
            if (colors is not (16 or 256))
                throw new NotSupportedException("Static PSX inspection supports embedded 4-bit and 8-bit indexed images.");
            var id = U32(bytes, at + 8);
            var slot = U32(bytes, at + 12);
            if (slot >= hashes.Length || layout.ImageByName[(int)slot] >= 0)
                throw new InvalidDataException("A PSX image declares a missing or repeated name-table slot.");
            if (!palettes.TryGetValue((id, (int)colors), out var clut))
                throw new InvalidDataException("A PSX indexed image has no matching palette of its declared depth.");
            var width = BinaryPrimitives.ReadUInt16LittleEndian(bytes[(at + 16)..]);
            var height = BinaryPrimitives.ReadUInt16LittleEndian(bytes[(at + 18)..]);
            if (width == 0 || height == 0)
                throw new NotSupportedException("A PSX indexed image has no base-level dimensions.");
            var bits = colors == 16 ? 4 : 8;
            var rowBytes = bits == 4 ? ((width + 3) & ~3) / 2 : (width + 1) & ~1;
            var pixelAt = at + 20;
            Require(pixelAt, (long)height * rowBytes, end);
            var pixelBytes = height * rowBytes;
            var image = new Image(hashes[(int)slot], (int)slot, clut, bits, width, height, at, pixelAt, pixelBytes, rowBytes);
            layout.ImageByName[(int)slot] = i;
            layout.Images.Add(image);
            at = pixelAt + pixelBytes;
            // The PS1 decoder permits only the final image to omit its entire two-byte alignment gap.
            if ((height & 1) != 0 && (rowBytes & 3) != 0 && (i + 1 != imageCount || at != end))
            {
                Require(at, 2, end);
                at += 2;
            }
        }

        if (at != end)
            throw new NotSupportedException("Additional payload follows the PSX indexed image records.");
        if (Array.IndexOf(layout.ImageByName, -1) >= 0)
            throw new NotSupportedException("A named PSX texture requires an external library.");
        return layout;
    }

    private void ReadCluts(ReadOnlySpan<byte> bytes, ref int at, int end, int colors,
        Dictionary<(uint Id, int Colors), int> indices, int maxCluts, CancellationToken token)
    {
        var size = 4 + 2 * colors;
        var count = Count(bytes, ref at, end, size);
        if (count > maxCluts - Palettes.Count)
            throw new NotSupportedException("The PSX bank exceeds the model palette budget.");
        for (var index = 0; index < count; index++, at += size)
        {
            token.ThrowIfCancellationRequested();
            var id = U32(bytes, at);
            // The PS1 decoder selects the first physical CLUT matching the depth and ID.
            indices.TryAdd((id, colors), Palettes.Count);
            Palettes.Add(new Clut(id, colors, at + 4));
        }
    }

    private static int Count(ReadOnlySpan<byte> bytes, ref int at, int end, int stride)
    {
        Require(at, 4, end);
        var count = U32(bytes, at);
        at += 4;
        Require(at, (long)count * stride, end);
        if (count > ModelSourceCoverage.MaximumElements)
            throw new NotSupportedException("The PSX index table exceeds the inspection element budget.");
        return (int)count;
    }

    private static void Require(int start, long extent, int end)
    {
        if (extent > end - start) throw new InvalidDataException("A PSX indexed texture table exceeds its physical section.");
    }

    private static uint U32(ReadOnlySpan<byte> bytes, int at) => BinaryPrimitives.ReadUInt32LittleEndian(bytes[at..]);
}
