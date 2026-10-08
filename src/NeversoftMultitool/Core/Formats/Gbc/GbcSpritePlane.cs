using System.Buffers.Binary;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Core.Formats.Gbc;

/// <summary>Pure 8x16 CGB sprite-plane composition from explicit hardware memory.</summary>
public static class GbcSpritePlane
{
    public const string Policy =
        "Explicit 160x144 CGB sprite plane, 8x16 objects, first ten Y-eligible OAM records per scanline including offscreen-X and transparent entries, lower OAM index priority, even tile index, physical VRAM bank, flips and eight OBJ palettes. Color zero is transparent. Background priority, LCD enable, palette changes and timing remain external";

    public static Image<Rgba32> Render(ReadOnlySpan<byte> oam, ReadOnlySpan<byte> vram,
        ReadOnlySpan<byte> objectPalettes, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (oam.Length != 160 || vram.Length != 16384 || objectPalettes.Length != 64)
        {
            throw new ArgumentException("Sprite composition requires 160 OAM, 16384 VRAM and 64 OBJ palette bytes");
        }

        Span<Rgba32> colors = stackalloc Rgba32[32];
        for (var index = 0; index < colors.Length; index++)
        {
            colors[index] = GbcGraphics.DecodeColor(
                BinaryPrimitives.ReadUInt16LittleEndian(objectPalettes.Slice(index * 2, 2)));
        }

        var image = new Image<Rgba32>(160, 144);
        try
        {
            Span<int> selected = stackalloc int[10];
            for (var y = 0; y < 144; y++)
            {
                token.ThrowIfCancellationRequested();
                var count = 0;
                for (var index = 0; index < 40 && count < selected.Length; index++)
                {
                    var bottom = oam[index * 4];
                    if (bottom - 16 <= y && y < bottom)
                    {
                        selected[count++] = index;
                    }
                }

                for (var x = 0; x < 160; x++)
                {
                    for (var candidate = 0; candidate < count; candidate++)
                    {
                        var index = selected[candidate] * 4;
                        var left = oam[index + 1] - 8;
                        if (x < left || x >= left + 8)
                        {
                            continue;
                        }

                        var flags = oam[index + 3];
                        var sourceY = y - (oam[index] - 16);
                        if ((flags & 64) != 0)
                        {
                            sourceY = 15 - sourceY;
                        }

                        var bit = (flags & 32) != 0 ? x - left : 7 - (x - left);
                        var address = ((flags & 8) != 0 ? 8192 : 0) + (oam[index + 2] & 254) * 16 + sourceY * 2;
                        var color = ((vram[address] >> bit) & 1) | (((vram[address + 1] >> bit) & 1) << 1);
                        if (color == 0)
                        {
                            continue;
                        }

                        image[x, y] = colors[(flags & 7) * 4 + color];
                        break;
                    }
                }
            }

            token.ThrowIfCancellationRequested();
            return image;
        }
        catch
        {
            image.Dispose();
            throw;
        }
    }
}
