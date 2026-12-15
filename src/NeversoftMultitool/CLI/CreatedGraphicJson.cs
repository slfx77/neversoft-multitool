// SPDX-License-Identifier: 0BSD

using System.Text.Json;
using NeversoftMultitool.Core.Formats.Saves;

namespace NeversoftMultitool.CLI;

/// <summary>Writes a created graphic as JSON.</summary>
internal static class CreatedGraphicJson
{
    /// <summary>Writes the graphic as an object property, its layers from the back to the front.</summary>
    /// <param name="writer">The writer, inside an object.</param>
    /// <param name="graphic">The graphic.</param>
    internal static void Write(Utf8JsonWriter writer, CreatedGraphic graphic)
    {
        writer.WriteStartObject("graphic");
        writer.WriteNumber("width", CreatedGraphic.Canvas);
        writer.WriteNumber("height", CreatedGraphic.Canvas);
        writer.WriteStartArray("layers");
        foreach (var layer in graphic.Layers)
        {
            writer.WriteStartObject();
            writer.WriteNumber("order", layer.Order);
            if (layer.Picture != 0)
            {
                QbStructJson.WriteKey(writer, "pictureKey", "picture", layer.Picture);
            }
            else
            {
                writer.WriteString("text", layer.Text);
                writer.WriteNumber("font", layer.Font);
            }

            writer.WriteNumber("x", layer.Centre.X);
            writer.WriteNumber("y", layer.Centre.Y);
            writer.WriteNumber("rotation", layer.Rotation);
            writer.WriteNumber("scale", layer.Scale);
            writer.WriteBoolean("flipHorizontal", layer.FlipX);
            writer.WriteBoolean("flipVertical", layer.FlipY);
            writer.WriteNumber("hue", layer.Hue);
            writer.WriteNumber("saturation", layer.Saturation);
            writer.WriteNumber("value", layer.Value);
            writer.WriteNumber("alpha", layer.Alpha);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
    }
}
