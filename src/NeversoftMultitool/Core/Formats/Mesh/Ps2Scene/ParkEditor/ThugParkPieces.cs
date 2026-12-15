// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.ParkEditor;

/// <summary>One scene object of a piece, in cells from the piece's corner.</summary>
/// <param name="SceneObject">The object's checksum.</param>
/// <param name="X">The cell column.</param>
/// <param name="Y">The height in floor steps.</param>
/// <param name="Z">The cell row.</param>
/// <param name="Rotation">Quarter turns.</param>
/// <param name="IsRiser">Whether the part carries the floor up with it.</param>
internal readonly record struct ThugParkPiecePart(uint SceneObject, int X, int Y, int Z, int Rotation, bool IsRiser);

/// <summary>The pieces of a park editor: which scene objects each one is made of, and where they stand in it.</summary>
/// <remarks>
///     THUG source, Sk/ParkEditor2/EdMap.cpp (<c>CParkManager::create_abstract_metapieces</c>, <c>CAbstractMetaPiece</c>,
///     <c>CConcreteMetaPiece</c>) and ParkGen.cpp (<c>CSourcePiece</c>). The list is the script array
///     <c>Ed_standard_metapieces</c>; every object of the scene that it does not name is a piece of its own.
/// </remarks>
internal sealed class ThugParkPieces
{
    /// <summary>The width and length of a cell.</summary>
    internal const int CellSize = 120;

    /// <summary>The height of a floor step.</summary>
    internal const int StepHeight = 48;

    // The game adds this before it divides a size into cells, so that a box a little too small still fills its cells.
    private const float SizeTolerance = 2;

    private const string ListName = "Ed_standard_metapieces";

    // The pieces CParkManager hides while a park is played: the places the player, the crown and the flags start at.
    private static readonly HashSet<uint> HiddenTypes =
    [
        .. new[]
        {
            "restart_1", "restart_multi", "restart_horse", "king_of_hill", "red_flag", "green_flag", "blue_flag", "yellow_flag"
        }.Select(QbChecksum.HashLower)
    ];

    private readonly Dictionary<uint, Definition> _definitions = [];
    private readonly Dictionary<uint, Vector3> _sizes;
    private readonly HashSet<uint> _hidden = [];

    private ThugParkPieces(IReadOnlyDictionary<uint, Ps2GeomObjectBox> boxes)
    {
        _sizes = boxes.ToDictionary(box => box.Key, box => SizeOf(box.Value));
    }

    /// <summary>Reads the piece list.</summary>
    /// <param name="script">The script that holds it, <c>EdPieces2.qb</c>.</param>
    /// <param name="boxes">The boxes of the editor scene's objects.</param>
    /// <exception cref="InvalidDataException">The list is missing or is not written as the editor expects.</exception>
    internal static ThugParkPieces Read(Thps3ProQb script, IReadOnlyDictionary<uint, Ps2GeomObjectBox> boxes)
    {
        var pieces = new ThugParkPieces(boxes);
        foreach (var entry in script.RequireGlobal(ListName).Elements())
        {
            pieces.Add(entry);
        }

        foreach (var sceneObject in pieces._sizes.Keys)
        {
            pieces._definitions.TryAdd(sceneObject, pieces.Single(new ThugParkPiecePart(sceneObject, 0, 0, 0, 0, false)));
        }

        return pieces;
    }

    /// <summary>How many pieces there are.</summary>
    internal int Count => _definitions.Count;

    /// <summary>Whether the editor has the piece.</summary>
    internal bool Has(uint piece) => _definitions.ContainsKey(piece);

    /// <summary>Whether the game hides the piece while the park is played.</summary>
    internal bool IsHiddenInPlay(uint piece) => _hidden.Contains(piece);

    /// <summary>The size of a scene object as the editor counts it: whole cells on the ground, at least one step high.</summary>
    internal Vector3 Size(uint sceneObject) => _sizes[sceneObject];

    /// <summary>The width, height and length of a scene object in cells and steps.</summary>
    internal (int Width, int Height, int Length) Cells(uint sceneObject)
    {
        var size = _sizes[sceneObject];
        return (Whole(size.X, CellSize), Whole(size.Y, StepHeight), Whole(size.Z, CellSize));
    }

    /// <summary>Puts a piece together, turned.</summary>
    /// <param name="piece">The piece's name.</param>
    /// <param name="rotation">Quarter turns.</param>
    /// <returns>Its parts, or null when the editor has no such piece.</returns>
    internal IReadOnlyList<ThugParkPiecePart>? Build(uint piece, int rotation)
    {
        if (!_definitions.TryGetValue(piece, out var definition))
        {
            return null;
        }

        var parts = Expand(definition);
        var width = parts.Max(part => part.X + Footprint(part).Width) - parts.Min(part => part.X);
        var length = parts.Max(part => part.Z + Footprint(part).Length) - parts.Min(part => part.Z);
        return [.. parts.Select(part => Turn(part, Footprint(part), width, length, rotation))];
    }

    /// <summary>The cells a turned piece covers and the floor steps it is high, or null when the editor has no such piece.</summary>
    /// <param name="piece">The piece's name.</param>
    /// <param name="rotation">Quarter turns.</param>
    internal (int Width, int Height, int Length)? Extent(uint piece, int rotation)
    {
        if (Build(piece, rotation) is not { } parts)
        {
            return null;
        }

        return (parts.Max(part => part.X + Footprint(part).Width) - parts.Min(part => part.X),
            parts.Max(part => part.Y + Cells(part.SceneObject).Height) - parts.Min(part => part.Y),
            parts.Max(part => part.Z + Footprint(part).Length) - parts.Min(part => part.Z));
    }

    private static ThugParkPiecePart Turn(ThugParkPiecePart part, (int Width, int Length) footprint, int width, int length,
        int rotation)
    {
        var (x, z) = (rotation & 3) switch
        {
            1 => (part.Z, width - part.X - footprint.Width),
            2 => (width - part.X - footprint.Width, length - part.Z - footprint.Length),
            3 => (length - part.Z - footprint.Length, part.X),
            _ => (part.X, part.Z)
        };
        return part with { X = x, Z = z, Rotation = part.Rotation + rotation & 3 };
    }

    // A piece can be made of other pieces, one level deep.
    private List<ThugParkPiecePart> Expand(Definition definition)
    {
        var expanded = new List<ThugParkPiecePart>();
        foreach (var part in definition.Parts)
        {
            var inner = _definitions.GetValueOrDefault(part.SceneObject);
            if (inner is null || inner.IsSingle)
            {
                expanded.Add(part);
                continue;
            }

            foreach (var nested in inner.Parts)
            {
                var (x, z) = part.Rotation switch
                {
                    1 => (nested.Z, definition.Width - nested.X - inner.Width),
                    2 => (definition.Width - nested.X - inner.Width, definition.Length - nested.Z - inner.Length),
                    3 => (definition.Length - nested.Z - inner.Length, nested.X),
                    _ => (nested.X, nested.Z)
                };
                expanded.Add(nested with
                {
                    X = part.X + x,
                    Y = part.Y + nested.Y,
                    Z = part.Z + z,
                    Rotation = part.Rotation + nested.Rotation & 3
                });
            }
        }

        return expanded;
    }

    private (int Width, int Length) Footprint(ThugParkPiecePart part)
    {
        var (width, length) = CellArea(part.SceneObject);
        return (part.Rotation & 1) == 0 ? (width, length) : (length, width);
    }

    private void Add(Thps3ProQb.Value entry)
    {
        Definition definition;
        if (entry.Field("single") is { } single)
        {
            if (!_sizes.ContainsKey(single.Key))
            {
                return;
            }

            var (x, y, z, _) = entry.Field("pos") is { } place ? ReadPlace(place) : default;
            definition = Single(new ThugParkPiecePart(single.Key, x, y, z, 0, false));
            if (entry.Field("special_type") is { } type && HiddenTypes.Contains(type.Key))
            {
                _hidden.Add(single.Key);
            }
        }
        else if (entry.Field("multiple") is { } objects)
        {
            var parts = objects.Elements().Select(ReadPart).ToArray();
            if (Array.Exists(parts, part => !_sizes.ContainsKey(part.SceneObject)))
            {
                return;
            }

            definition = Combine(parts, CellArea);
        }
        else if (entry.Field("ack") is { } pieces)
        {
            var parts = pieces.Elements().Select(ReadPart).ToArray();
            if (Array.Exists(parts, part => !_definitions.ContainsKey(part.SceneObject)))
            {
                return;
            }

            definition = Combine(parts, piece => (_definitions[piece].Width, _definitions[piece].Length));
        }
        else
        {
            throw entry.Source.Bad("A park piece is neither one object nor several.");
        }

        if (entry.Field("name") is { } name)
        {
            definition = definition with { Name = name.Key, IsSingle = false };
        }

        if (!_definitions.TryAdd(definition.Name, definition))
        {
            throw entry.Source.Bad($"Two park pieces are named '{entry.Source.ResolveName(definition.Name)}'.");
        }
    }

    // {name [x y z rotation] riser}, with the rotation and the flag left out where they are zero.
    private static ThugParkPiecePart ReadPart(Thps3ProQb.Value part)
    {
        var name = part.Fields().FirstOrDefault(field => field.Data is null).Key;
        var place = part.Unnamed().FirstOrDefault(value => value.Kind == Qb.QbTokenType.StartArray);
        if (name.Source is null || place.Source is null)
        {
            throw part.Source.Bad("A part of a park piece has no name or no place.");
        }

        var (x, y, z, rotation) = ReadPlace(place);
        return new ThugParkPiecePart(name.Key, x, y, z, rotation, part.Flag("riser"));
    }

    private static (int X, int Y, int Z, int Rotation) ReadPlace(Thps3ProQb.Value place)
    {
        var numbers = place.Elements().Select(value => value.Integer).ToArray();
        return numbers.Length is 3 or 4
            ? (numbers[0], numbers[1], numbers[2], numbers.Length == 4 ? numbers[3] & 3 : 0)
            : throw place.Source.Bad("A part of a park piece is not placed by three or four numbers.");
    }

    private Definition Single(ThugParkPiecePart part) =>
        Combine([part], CellArea) with { Name = part.SceneObject, IsSingle = true };

    private static Definition Combine(IReadOnlyList<ThugParkPiecePart> parts, Func<uint, (int Width, int Length)> area) => new(0,
        false, parts, parts.Max(part => part.X + area(part.SceneObject).Width), parts.Max(part => part.Z + area(part.SceneObject).Length));

    private (int Width, int Length) CellArea(uint sceneObject)
    {
        var (width, _, length) = Cells(sceneObject);
        return (width, length);
    }

    private static int Whole(float size, int unit) => (int)((size + SizeTolerance) / unit);

    private static Vector3 SizeOf(Ps2GeomObjectBox box)
    {
        var size = box.HalfExtents * 2;
        return new Vector3(Math.Max(1, Whole(size.X, CellSize)) * CellSize,
            size.Y is > 0 and < StepHeight ? StepHeight : size.Y,
            Math.Max(1, Whole(size.Z, CellSize)) * CellSize);
    }

    /// <summary>What a piece is made of, before it is turned.</summary>
    /// <param name="Name">The piece's name.</param>
    /// <param name="IsSingle">Whether it is one scene object under its own name.</param>
    /// <param name="Parts">What it is made of.</param>
    /// <param name="Width">Its width in cells.</param>
    /// <param name="Length">Its length in cells.</param>
    private sealed record Definition(uint Name, bool IsSingle, IReadOnlyList<ThugParkPiecePart> Parts, int Width, int Length);
}
