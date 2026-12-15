// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats.Texture;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.SkaterEditor;

/// <summary>Fits the graphic a player made to a hat, a shirt or a board, as Underground 2 does.</summary>
/// <remarks>
///     Read from the game's program, SLUS-20965: <c>GeomSetCreatedTexture</c> at 0x131F48. The game then reduces the picture to
///     a palette, which is left out here.
/// </remarks>
internal static class Thug2CreatedLogo
{
    private const int BytesPerPixel = 4;

    // The game counts positions in 1024ths of a pixel.
    private const int Bits = 10;
    private const int One = 1 << Bits;

    private delegate (int X, int Y) Place(int x, int y);

    /// <summary>Makes the picture that goes into the model.</summary>
    /// <param name="graphic">The player's graphic.</param>
    /// <param name="template">A picture of the size the result gets.</param>
    /// <param name="scale">The share of the width and the height that the graphic fills.</param>
    /// <param name="isTurned">Whether to turn it to the right by a quarter.</param>
    /// <param name="board">The picture to print it on, or null.</param>
    internal static Ps2Texture Fit(Ps2Texture graphic, Ps2Texture template, Vector2 scale, bool isTurned, Ps2Texture? board)
    {
        var (width, height) = (template.Width, template.Height);
        var (stepX, stepY) = (Step(graphic.Width / (float)width), Step(graphic.Height / (float)height));
        var picture = template with { Pixels = Draw(graphic, width, height, (x, y) => (x * stepX, y * stepY)) };

        // What lies outside the graphic repeats its edge, so the edge is made clear.
        ClearEdge(picture);
        var (shrinkX, shrinkY) = (Step(1 / scale.X), Step(1 / scale.Y));
        var (left, top) = ((width * One - width * shrinkX) >> 1, (height * One - height * shrinkY) >> 1);
        picture = picture with { Pixels = Draw(picture, width, height, (x, y) => (left + x * shrinkX, top + y * shrinkY)) };
        if (isTurned)
        {
            var (halfX, halfY) = ((width - 1) * One / 2, (height - 1) * One / 2);
            picture = picture with { Pixels = Draw(picture, width, height, (x, y) => (halfX - halfY + y * One, halfX + halfY - x * One)) };
        }

        return board is null ? picture : Print(picture, board);
    }

    private static int Step(float ratio) => (int)(ratio * One);

    // Blends the four nearest pixels.
    private static byte[] Draw(Ps2Texture source, int width, int height, Place place)
    {
        var pixels = source.Pixels!;
        var drawn = new byte[width * height * BytesPerPixel];
        for (var i = 0; i < width * height; i++)
        {
            var (x, y) = place(i % width, i / width);
            x = Math.Clamp(x, 0, (source.Width - 1) * One);
            y = Math.Clamp(y, 0, (source.Height - 1) * One);
            var (across, down) = (x & (One - 1), y & (One - 1));
            var corner = ((y >> Bits) * source.Width + (x >> Bits)) * BytesPerPixel;
            var right = x >> Bits < source.Width - 1 ? BytesPerPixel : 0;
            var below = y >> Bits < source.Height - 1 ? source.Width * BytesPerPixel : 0;
            for (var channel = 0; channel < BytesPerPixel; channel++)
            {
                var sum = pixels[corner + channel] * ((One - across) * (One - down) >> Bits)
                          + pixels[corner + right + channel] * (across * (One - down) >> Bits)
                          + pixels[corner + below + channel] * ((One - across) * down >> Bits)
                          + pixels[corner + below + right + channel] * (across * down >> Bits);
                drawn[i * BytesPerPixel + channel] = (byte)((sum + One / 2) >> Bits);
            }
        }

        return drawn;
    }

    private static void ClearEdge(Ps2Texture picture)
    {
        for (var i = 0; i < picture.Width * picture.Height; i++)
        {
            var (x, y) = (i % picture.Width, i / picture.Width);
            if (x == 0 || y == 0 || x == picture.Width - 1 || y == picture.Height - 1)
            {
                picture.Pixels.AsSpan(i * BytesPerPixel, BytesPerPixel).Clear();
            }
        }
    }

    private static Ps2Texture Print(Ps2Texture picture, Ps2Texture board)
    {
        if ((board.Width, board.Height) != (picture.Width, picture.Height))
        {
            throw new InvalidDataException("The board's picture has another size than the graphic on it.");
        }

        var printed = (byte[])board.Pixels!.Clone();
        for (var i = 0; i < printed.Length; i += BytesPerPixel)
        {
            var over = picture.Pixels.AsSpan(i, BytesPerPixel);
            var under = printed.AsSpan(i, BytesPerPixel);
            if (under[3] == 0)
            {
                over.CopyTo(under);
                continue;
            }

            for (var channel = 0; channel < 3; channel++)
            {
                under[channel] = (byte)((over[channel] * over[3] + under[channel] * (byte.MaxValue - over[3])) / byte.MaxValue);
            }

            under[3] = Math.Max(under[3], over[3]);
        }

        return board with { Pixels = printed };
    }
}
