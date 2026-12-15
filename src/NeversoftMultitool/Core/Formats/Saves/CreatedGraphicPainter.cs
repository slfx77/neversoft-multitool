// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats.Texture;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Saves;

/// <summary>Draws a created graphic as Underground 2 does: its layers from the back to the front on a clear canvas.</summary>
/// <remarks>The text layout is the one of the script edit_graphic_prepare_text_sprite_infos.</remarks>
internal static class CreatedGraphicPainter
{
    // The console multiplies by a colour or opacity of 128 without a change.
    private const float Neutral = 128f;

    private readonly record struct Sprite(Ps2Texture Picture, Vector2 Centre, float Scale);

    /// <summary>Draws the graphic.</summary>
    /// <param name="graphic">The graphic.</param>
    /// <param name="pieces">The game's pictures and fonts.</param>
    /// <param name="size">How many pixels the picture is wide and high. The layers stay where they are on the canvas.</param>
    /// <param name="token">Cancels the drawing.</param>
    /// <returns>The picture as RGBA bytes, top row first.</returns>
    /// <exception cref="InvalidDataException">The game has no such picture, letter or font.</exception>
    internal static byte[] Draw(CreatedGraphic graphic, CreatedGraphicPieces pieces, int size = CreatedGraphic.Canvas,
        CancellationToken token = default)
    {
        // Colours are kept multiplied by the opacity until the end.
        var canvas = new Vector4[size * size];
        foreach (var layer in graphic.Layers)
        {
            foreach (var sprite in layer.Picture == 0 ? Letters(layer, pieces) : [Picture(layer, pieces)])
            {
                token.ThrowIfCancellationRequested();
                Paint(canvas, size, layer, sprite);
            }
        }

        var pixels = new byte[canvas.Length * 4];
        for (var i = 0; i < canvas.Length; i++)
        {
            var colour = canvas[i];
            var straight = colour.W > 0 ? new Vector4(colour.AsVector3() / colour.W, colour.W) : Vector4.Zero;
            for (var channel = 0; channel < 4; channel++)
            {
                pixels[i * 4 + channel] = (byte)(Math.Clamp(straight[channel], 0f, 1f) * 255f + 0.5f);
            }
        }

        return pixels;
    }

    private static Sprite Picture(CreatedGraphicLayer layer, CreatedGraphicPieces pieces) =>
        new(Require(pieces, layer.Picture, QbChecksum.TryResolve(layer.Picture) ?? $"0x{layer.Picture:X8}"), layer.Centre, layer.Scale);

    // Every letter gets an equal share of the line. The last letter is drawn first, so each one covers the next.
    private static IEnumerable<Sprite> Letters(CreatedGraphicLayer layer, CreatedGraphicPieces pieces)
    {
        if ((uint)layer.Font >= (uint)pieces.Fonts.Count)
        {
            throw new InvalidDataException($"The game has no graphic font {layer.Font}.");
        }

        var font = pieces.Fonts[layer.Font];
        var count = layer.Text.Length;
        var size = CreatedGraphic.Canvas / (float)count * layer.Scale;
        var scale = size / CreatedGraphic.Canvas / (count > 1 && font.Spacing != 0 ? font.Spacing : 1);
        var (sine, cosine) = MathF.SinCos(float.DegreesToRadians(layer.Rotation));
        for (var i = count - 1; i >= 0; i--)
        {
            if (layer.Text[i] == ' ')
            {
                continue;
            }

            var name = $"{font.Name}_{layer.Text[i]}";
            var along = (i - (count - 1) / 2f) * size;
            yield return new Sprite(Require(pieces, QbChecksum.HashLower(name), name),
                layer.Centre + new Vector2(cosine, sine) * along, scale);
        }
    }

    private static Ps2Texture Require(CreatedGraphicPieces pieces, uint key, string name) =>
        pieces.Picture(key) ?? throw new InvalidDataException($"The game has no graphic piece '{name}'.");

    private static void Paint(Vector4[] canvas, int size, CreatedGraphicLayer layer, Sprite sprite)
    {
        var tint = new Vector4(NeversoftHsv.ToRgb(layer.Hue, layer.Saturation / 100, layer.Value / 100) * (255f / Neutral),
            layer.Alpha / Neutral);
        var (sine, cosine) = MathF.SinCos(float.DegreesToRadians(layer.Rotation));
        var half = new Vector2(sprite.Picture.Width, sprite.Picture.Height) / 2;
        var pixel = CreatedGraphic.Canvas / (float)size;
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                var offset = (new Vector2(x + 0.5f, y + 0.5f) * pixel - sprite.Centre) / sprite.Scale;
                var place = new Vector2(offset.X * cosine + offset.Y * sine, offset.Y * cosine - offset.X * sine);
                place = new Vector2(layer.FlipX ? -place.X : place.X, layer.FlipY ? -place.Y : place.Y) + half;
                if (place.X < 0 || place.Y < 0 || place.X >= sprite.Picture.Width || place.Y >= sprite.Picture.Height)
                {
                    continue;
                }

                var colour = Vector4.Clamp(Sample(sprite.Picture, place) * tint, Vector4.Zero, Vector4.One);
                ref var under = ref canvas[y * size + x];
                under = under * (1 - colour.W) + new Vector4(colour.AsVector3() * colour.W, colour.W);
            }
        }
    }

    // Blends the four nearest texels, as the console's filter does.
    private static Vector4 Sample(Ps2Texture picture, Vector2 place)
    {
        var corner = place - new Vector2(0.5f);
        var left = (int)MathF.Floor(corner.X);
        var top = (int)MathF.Floor(corner.Y);
        var across = corner.X - left;
        var down = corner.Y - top;
        return Vector4.Lerp(Vector4.Lerp(Texel(left, top), Texel(left + 1, top), across),
            Vector4.Lerp(Texel(left, top + 1), Texel(left + 1, top + 1), across), down);

        Vector4 Texel(int x, int y)
        {
            var at = (Math.Clamp(y, 0, picture.Height - 1) * picture.Width + Math.Clamp(x, 0, picture.Width - 1)) * 4;
            var pixels = picture.Pixels!;
            return new Vector4(pixels[at], pixels[at + 1], pixels[at + 2], pixels[at + 3]) / 255f;
        }
    }
}
