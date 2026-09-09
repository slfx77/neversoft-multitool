using System.Security.Cryptography;
using System.Text.Json.Serialization;

namespace NeversoftMultitool.Core.Formats.Mobile;

/// <summary>A native procedural slope tile, kept separate from missing encoded image records.</summary>
public sealed record P8GeneratedSlopeImage(
    int Slot,
    int Id,
    int DefinitionResourceId,
    int DefinitionOffset,
    int Angle,
    int Color,
    int Width,
    int Height,
    [property: JsonIgnore] byte[] Pixels)
{
    public string FileName => $"images/generated_slopes/layer_{Slot:D2}_image_{Id:D3}.png";
    public string RgbaSha256 => Convert.ToHexStringLower(SHA256.HashData(Pixels));

    internal P8SceneImage AsRenderImage()
    {
        return new P8SceneImage(Slot, Id, -1, DefinitionOffset, 0, Width, Height, Pixels);
    }

    internal static P8GeneratedSlopeImage Create(P8ObjectType definition, int definitionResourceId, int cell,
        int pixelBudget)
    {
        if (cell is < 1 or > 64 || definition.Missing || (definition.Flags & 3) != 3 ||
            definition.Angle is < -640 or > 635)
        {
            throw new InvalidDataException("Unsupported P8 procedural slope definition.");
        }

        var cosine = Math.Abs(P8SceneRenderer.Cos(definition.Angle));
        var sine = Math.Abs(P8SceneRenderer.Sin(definition.Angle));
        if (cosine == 0 || sine == 0)
        {
            throw new InvalidDataException("P8 procedural slope has a zero divisor or empty dimension.");
        }

        var width = cosine > sine ? cell : cell * cosine / sine;
        var height = cosine > sine ? cell * sine / cosine : cell;
        if (width == 0 || height == 0 || (long)width * height > pixelBudget)
        {
            throw new InvalidDataException("P8 procedural slope exceeds decoded-pixel bounds.");
        }

        var pixels = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var orientedX = definition.Angle > 0 ? x : width - 1 - x;
                var orientedY = definition.Angle is > -90 and < 90 ? y : height - 1 - y;
                var opaque = orientedX * height + orientedY * width + ((width + height) >> 1) >= width * height;
                var offset = (y * width + x) * 4;
                var rgb = opaque ? definition.Color : 0xff00ff;
                pixels[offset] = (byte)(rgb >> 16);
                pixels[offset + 1] = (byte)(rgb >> 8);
                pixels[offset + 2] = (byte)rgb;
                pixels[offset + 3] = opaque ? (byte)255 : (byte)0;
            }
        }

        return new P8GeneratedSlopeImage(definition.Layer, definition.Id, definitionResourceId, definition.Offset,
            definition.Angle, definition.Color, width, height, pixels);
    }
}
