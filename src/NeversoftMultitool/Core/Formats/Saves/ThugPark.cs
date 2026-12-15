// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using System.Numerics;
using NeversoftMultitool.Core.Formats.Qb;

namespace NeversoftMultitool.Core.Formats.Saves;

/// <summary>A corner of a rail the player drew.</summary>
/// <param name="Position">The place in the park's world units.</param>
/// <param name="HasPost">Whether a post stands under it.</param>
internal readonly record struct ThugParkRailPoint(Vector3 Position, bool HasPost);

/// <summary>A place a goal uses: the person who gives it, the player's start, or an item.</summary>
/// <param name="Position">The place in the park's world units.</param>
/// <param name="Height">The height above the ground.</param>
/// <param name="Angle">The direction in radians.</param>
internal readonly record struct ThugParkGoalPlace(Vector3 Position, float Height, float Angle);

/// <summary>A goal the player made for the park.</summary>
/// <param name="Title">The goal's name in the goal list.</param>
/// <param name="Type">The kind of goal, or zero when the save holds none.</param>
/// <param name="Description">What the goal giver says.</param>
/// <param name="Giver">The goal giver's name.</param>
/// <param name="TimeLimit">The time limit in seconds, or null.</param>
/// <param name="Places">The places it uses.</param>
/// <param name="Fields">Every field the save holds for the goal.</param>
internal sealed record ThugParkGoal(string Title, uint Type, string Description, string Giver, int? TimeLimit,
    IReadOnlyList<ThugParkGoalPlace> Places, IReadOnlyList<QbStructBuffer.Component> Fields);

/// <summary>A park made in the editor of THPS4, Underground, Underground 2 or American Wasteland.</summary>
/// <param name="Map">The packed map: floor, pieces and gaps.</param>
/// <param name="Rails">The rails the player drew, each a list of corners. THPS4 has none.</param>
/// <param name="Goals">The goals the player made for it. THPS4 and American Wasteland have none.</param>
internal sealed record ThugPark(ThugParkMap Map, IReadOnlyList<IReadOnlyList<ThugParkRailPoint>> Rails,
    IReadOnlyList<ThugParkGoal> Goals)
{
    /// <summary>The field that holds the packed map.</summary>
    internal const string MapField = "Park_editor_map";

    /// <summary>Reads the park out of a save's data, or out of one of the ready-made parks on a disc.</summary>
    /// <returns>The park, or null when the struct holds none.</returns>
    /// <exception cref="InvalidDataException">The struct holds a park map that is damaged or of another version.</exception>
    internal static ThugPark? TryRead(IReadOnlyList<QbStructBuffer.Component> data)
    {
        if (data.Value<QbStructBuffer.Array>(MapField) is not { } words)
        {
            return null;
        }

        var map = new byte[words.Elements.Count * sizeof(int)];
        for (var word = 0; word < words.Elements.Count; word++)
        {
            BinaryPrimitives.WriteInt32LittleEndian(map.AsSpan(word * sizeof(int)), words.Elements[word] as int?
                ?? throw new InvalidDataException("The park map is not a list of integers."));
        }

        var goals = data.Value<List<QbStructBuffer.Component>>("Park_editor_goals")?.Structs("Goals") ?? [];
        return new ThugPark(ThugParkMap.Read(map),
            [.. data.Structs("CreatedRails").Select(rail => rail.Structs("Points").Select(point =>
                new ThugParkRailPoint(Position(point), point.Flag("HasPost"))).ToArray())],
            [.. goals.Select(ReadGoal)]);
    }

    /// <summary>Reads one of the ready-made park files (<c>customN.prk</c>) on the games' discs.</summary>
    /// <param name="file">The whole file: either the packed map alone (THPS4) or the struct a save holds.</param>
    /// <param name="names">The name tables of the disc's game. Not needed for a map alone.</param>
    /// <exception cref="InvalidDataException">The file holds no park this reader knows.</exception>
    internal static ThugPark ReadFile(ReadOnlySpan<byte> file, QbStructNameTables? names)
    {
        if (ThugParkMap.HasKnownVersion(file))
        {
            return new ThugPark(ThugParkMap.Read(file), [], []);
        }

        return (names is null ? null : TryRead(QbStructBuffer.Parse(file, names)))
               ?? throw new InvalidDataException("The file holds no park this reader knows.");
    }

    private static ThugParkGoal ReadGoal(IReadOnlyList<QbStructBuffer.Component> goal) => new(
        goal.Value<string>("view_goals_text") ?? "", goal.Key("goal_type") ?? 0, goal.Value<string>("goal_description") ?? "",
        goal.Value<string>("ped_name") ?? "", goal.Integer("time_limit"),
        [.. goal.Structs("node_positions").Select(place =>
            new ThugParkGoalPlace(Position(place), place.Number("height") ?? 0, place.Number("angle") ?? 0))], goal);

    private static Vector3 Position(IReadOnlyList<QbStructBuffer.Component> fields) =>
        fields.Value<float[]>("Pos") is [var x, var y, var z]
            ? new Vector3(x, y, z)
            : throw new InvalidDataException("A park's rail or goal has a place without a position.");
}
