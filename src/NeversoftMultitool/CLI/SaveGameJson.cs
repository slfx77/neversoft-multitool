// SPDX-License-Identifier: 0BSD

using System.Text;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.SkaterEditor;
using NeversoftMultitool.Core.Formats.Qb;
using NeversoftMultitool.Core.Formats.Saves;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.CLI;

/// <summary>Writes a save as JSON.</summary>
/// <remarks>
///     It holds every field of both structs and, for what this tool understands, a section of its own: the park with its
///     map, rails and goals, the graphic, the skater and the goals of the game. The packed map is then left out of the fields.
/// </remarks>
internal static class SaveGameJson
{
    private const int Schema = 1;

    /// <summary>Writes the document.</summary>
    internal static string Write(string file, SaveGameContent content)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("schema", Schema);
            writer.WriteString("file", file);
            WriteIdentity(writer, content);
            if (content.Scripts is { } scripts)
            {
                writer.WriteString("nameTables", scripts.NamesPath);
                writer.WriteString("pieceList", scripts.PiecesPath);
            }

            if (content.Header is { } header)
            {
                WriteSizes(writer, header, content.Bytes);
            }

            if (content.Save is { } save)
            {
                QbStructJson.Write(writer, "summary", save.Summary);
                QbStructJson.Write(writer, "data", save.Data, content.Park is null ? 0 : QbChecksum.HashLower(ThugPark.MapField));
            }

            if (content.Park is { } park)
            {
                ThugParkJson.Write(writer, park, content.Scripts, content.Pieces);
            }

            if (content.Graphic is { } graphic)
            {
                CreatedGraphicJson.Write(writer, graphic);
            }

            foreach (var (mode, skater) in content.Skaters)
            {
                ThugSkaterJson.Write(writer, mode is ThugSavedSkater.GameMode.Story ? "storySkater" : "skater", skater);
            }

            if (content.Goals.Count > 0)
            {
                SavedGoalsJson.Write(writer, content.Goals, content.Titles);
            }

            if (content.Definitions is { } definitions)
            {
                WriteDefinitions(writer, definitions);
            }

            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray()) + "\n";
    }

    private static void WriteIdentity(Utf8JsonWriter writer, SaveGameContent content)
    {
        if (content.Name is { } name)
        {
            writer.WriteString("serial", name.Serial);
            if (name.Game is { } game)
            {
                writer.WriteString("game", game);
            }
        }

        if (content.Kind is { } kind)
        {
            writer.WriteString("kind", kind.ToString().ToLowerInvariant());
        }
    }

    // The parts add up to the whole file.
    private static void WriteSizes(Utf8JsonWriter writer, NeversoftSaveHeader header, int bytes)
    {
        writer.WriteNumber("version", header.Version);
        writer.WriteNumber("dataBytes", header.DataBytes);
        writer.WriteStartObject("sizes");
        writer.WriteNumber("file", bytes);
        writer.WriteNumber("header", NeversoftSaveHeader.Bytes);
        writer.WriteNumber("summary", header.SummaryBytes);
        writer.WriteNumber("data", header.DataBytes - header.SummaryBytes - NeversoftSaveHeader.Bytes);
        writer.WriteNumber("padding", bytes - header.DataBytes);
        writer.WriteEndObject();
    }

    private static void WriteDefinitions(Utf8JsonWriter writer, IReadOnlyList<QbDefinition> definitions)
    {
        writer.WriteStartArray("definitions");
        foreach (var name in definitions.GroupBy(definition => definition.Name))
        {
            writer.WriteStartObject();
            QbStructJson.WriteKey(writer, "key", "name", name.Key);
            writer.WriteStartArray("places");
            foreach (var definition in name)
            {
                writer.WriteStartObject();
                writer.WriteString("type", definition.Kind == QbItemKind.Script ? "script" : ValueType(definition.Value));
                writer.WriteString("file", definition.File);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    private static string ValueType(QbTokenType? type) => type switch
    {
        QbTokenType.StartStruct => "structure",
        QbTokenType.StartArray => "array",
        QbTokenType.Integer or QbTokenType.HexInteger => "integer",
        QbTokenType.Float => "float",
        QbTokenType.String or QbTokenType.LocalString => "string",
        QbTokenType.Name => "name",
        QbTokenType.Pair => "pair",
        QbTokenType.Vector => "vector",
        _ => "expression"
    };
}
