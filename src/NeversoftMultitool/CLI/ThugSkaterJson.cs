// SPDX-License-Identifier: 0BSD

using System.Text.Json;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.SkaterEditor;

namespace NeversoftMultitool.CLI;

/// <summary>Writes what a saved skater is made of as JSON.</summary>
internal static class ThugSkaterJson
{
    /// <summary>Writes the skater as an object property.</summary>
    /// <param name="writer">The writer, inside an object.</param>
    /// <param name="name">The property's name.</param>
    /// <param name="skater">The skater.</param>
    internal static void Write(Utf8JsonWriter writer, string name, ThugSkaterSheet skater)
    {
        writer.WriteStartObject(name);
        writer.WriteStartArray("parts");
        foreach (var choice in skater.Choices)
        {
            WriteChoice(writer, choice);
        }

        writer.WriteEndArray();
        writer.WriteStartArray("scales");
        foreach (var size in skater.Sizes)
        {
            writer.WriteStartObject();
            QbStructJson.WriteKey(writer, "groupKey", "group", size.Group);
            writer.WriteNumber("x", size.Percent.X);
            writer.WriteNumber("y", size.Percent.Y);
            writer.WriteNumber("z", size.Percent.Z);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    private static void WriteChoice(Utf8JsonWriter writer, ThugSkaterSheet.Choice choice)
    {
        writer.WriteStartObject();
        QbStructJson.WriteKey(writer, "partKey", "part", choice.Slot);
        if (choice.Name is { } name)
        {
            QbStructJson.WriteKey(writer, "choiceKey", "choice", name);
        }

        if (choice.Description is { } description)
        {
            writer.WriteString("description", description);
        }

        writer.WriteStartArray("models");
        foreach (var model in choice.Models)
        {
            writer.WriteStringValue(model);
        }

        writer.WriteEndArray();
        writer.WriteStartArray("pictures");
        foreach (var (target, old, with) in choice.Pictures)
        {
            writer.WriteStartObject();
            writer.WriteString("replaces", old);
            writer.WriteString("with", with);
            if (target is { } part)
            {
                QbStructJson.WriteKey(writer, "inKey", "in", part);
            }

            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        if (choice.Colour is { } colour)
        {
            var (red, green, blue) = colour.Rgb;
            writer.WriteStartObject("colour");
            writer.WriteBoolean("setByPlayer", colour.IsPlayers);
            writer.WriteNumber("hue", colour.Hue);
            writer.WriteNumber("saturation", colour.Saturation);
            writer.WriteNumber("value", colour.Value);
            writer.WriteNumber("red", red);
            writer.WriteNumber("green", green);
            writer.WriteNumber("blue", blue);
            writer.WriteEndObject();
        }

        if (choice.Placement is { } placement)
        {
            writer.WriteStartObject("placement");
            writer.WriteNumber("x", placement.X);
            writer.WriteNumber("y", placement.Y);
            writer.WriteNumber("rotation", placement.Rotation);
            writer.WriteNumber("scale", placement.Scale);
            writer.WriteEndObject();
        }

        writer.WriteEndObject();
    }
}
