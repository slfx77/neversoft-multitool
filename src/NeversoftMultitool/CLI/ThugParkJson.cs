// SPDX-License-Identifier: 0BSD

using System.Numerics;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.ParkEditor;
using NeversoftMultitool.Core.Formats.Saves;

namespace NeversoftMultitool.CLI;

/// <summary>Writes a decoded park as JSON.</summary>
internal static class ThugParkJson
{
    /// <summary>Writes the park as an object property.</summary>
    /// <param name="writer">The writer, inside an object.</param>
    /// <param name="park">The park.</param>
    /// <param name="scripts">The scripts that name the pieces, or null.</param>
    /// <param name="sizes">The sizes of the pieces, or null.</param>
    internal static void Write(Utf8JsonWriter writer, ThugPark park, NeversoftSaveScripts? scripts, ThugParkPieces? sizes)
    {
        var map = park.Map;
        writer.WriteStartObject("park");
        writer.WriteString("name", map.Name);
        writer.WriteNumber("mapVersion", map.Version);
        writer.WriteNumber("theme", map.Theme);
        writer.WriteNumber("x", map.X);
        writer.WriteNumber("z", map.Z);
        writer.WriteNumber("width", map.Width);
        writer.WriteNumber("length", map.Length);
        writer.WriteNumber("cellSize", ThugParkPieces.CellSize);
        writer.WriteNumber("stepHeight", ThugParkPieces.StepHeight);
        if (map.MaximumPlayers is { } players)
        {
            writer.WriteNumber("maximumPlayers", players);
        }

        if (map.TimeOfDayScript is { } timeOfDay and not 0)
        {
            QbStructJson.WriteKey(writer, "timeOfDayScript", "timeOfDayScriptName", timeOfDay);
        }

        WriteFloor(writer, map);
        WritePieces(writer, map.Pieces, scripts, sizes);
        WriteGaps(writer, map.Gaps);
        WriteRails(writer, park.Rails, map.FloorSide);
        WriteGoals(writer, park.Goals, map.FloorSide);
        writer.WriteEndObject();
    }

    // One row of heights per cell column of the floor, the border cells included.
    private static void WriteFloor(Utf8JsonWriter writer, ThugParkMap map)
    {
        writer.WriteStartArray("floor");
        for (var x = 0; x < map.FloorSide; x++)
        {
            writer.WriteStringValue(string.Join(' ', Enumerable.Range(0, map.FloorSide).Select(z => map.FloorHeight(x, z))));
        }

        writer.WriteEndArray();
    }

    private static void WritePieces(Utf8JsonWriter writer, IReadOnlyList<ThugParkPiece> pieces, NeversoftSaveScripts? scripts,
        ThugParkPieces? sizes)
    {
        writer.WriteStartArray("pieces");
        foreach (var piece in pieces)
        {
            writer.WriteStartObject();
            writer.WriteNumber("index", piece.Index);
            var name = scripts?.PieceName(piece.Index);
            if (name is { } key)
            {
                QbStructJson.WriteKey(writer, "key", "name", key);
            }

            writer.WriteNumber("x", piece.X);
            writer.WriteNumber("y", piece.Y);
            writer.WriteNumber("z", piece.Z);
            writer.WriteNumber("rotation", piece.Rotation);
            if (name is { } placed && sizes?.Extent(placed, piece.Rotation) is { } extent)
            {
                // The cells it covers from X and Z on, turned, and the floor steps it is high.
                writer.WriteNumber("width", extent.Width);
                writer.WriteNumber("height", extent.Height);
                writer.WriteNumber("length", extent.Length);
            }

            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    private static void WriteGaps(Utf8JsonWriter writer, IReadOnlyList<ThugParkGap> gaps)
    {
        writer.WriteStartArray("gaps");
        foreach (var gap in gaps)
        {
            writer.WriteStartObject();
            writer.WriteString("name", gap.Text);
            writer.WriteNumber("score", gap.Score);
            if (gap.CancelFlags is { } flags)
            {
                writer.WriteString("cancelFlags", QbStructJson.Hex(flags));
            }

            WriteEnd("first", gap.First);
            WriteEnd("second", gap.Second);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();

        void WriteEnd(string property, ThugParkGapEnd end)
        {
            writer.WriteStartObject(property);
            writer.WriteNumber("x", end.X);
            writer.WriteNumber("y", end.Y);
            writer.WriteNumber("z", end.Z);
            writer.WriteNumber("rotation", end.Rotation);
            writer.WriteNumber("leftExtent", end.LeftExtent);
            writer.WriteNumber("rightExtent", end.RightExtent);
            writer.WriteEndObject();
        }
    }

    private static void WriteRails(Utf8JsonWriter writer, IReadOnlyList<IReadOnlyList<ThugParkRailPoint>> rails, int floorSide)
    {
        writer.WriteStartArray("rails");
        foreach (var rail in rails)
        {
            writer.WriteStartArray();
            foreach (var point in rail)
            {
                writer.WriteStartObject();
                WritePosition(writer, point.Position, floorSide);
                writer.WriteBoolean("post", point.HasPost);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
        }

        writer.WriteEndArray();
    }

    private static void WriteGoals(Utf8JsonWriter writer, IReadOnlyList<ThugParkGoal> goals, int floorSide)
    {
        writer.WriteStartArray("goals");
        foreach (var goal in goals)
        {
            writer.WriteStartObject();
            writer.WriteString("title", goal.Title);
            QbStructJson.WriteKey(writer, "typeKey", "type", goal.Type);
            writer.WriteString("description", goal.Description);
            writer.WriteString("giver", goal.Giver);
            if (goal.TimeLimit is { } seconds)
            {
                writer.WriteNumber("timeLimit", seconds);
            }

            writer.WriteStartArray("places");
            foreach (var place in goal.Places)
            {
                writer.WriteStartObject();
                WritePosition(writer, place.Position, floorSide);
                writer.WriteNumber("height", place.Height);
                writer.WriteNumber("angle", place.Angle);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    // A place in the world, whose zero is the middle of the floor, and the same place in cells and floor steps.
    private static void WritePosition(Utf8JsonWriter writer, Vector3 position, int floorSide)
    {
        var middle = floorSide / 2;
        writer.WritePropertyName("position");
        QbStructJson.WriteNumbers(writer, [position.X, position.Y, position.Z]);
        writer.WritePropertyName("cell");
        QbStructJson.WriteNumbers(writer, [middle + position.X / ThugParkPieces.CellSize, position.Y / ThugParkPieces.StepHeight,
            middle + position.Z / ThugParkPieces.CellSize]);
    }
}
