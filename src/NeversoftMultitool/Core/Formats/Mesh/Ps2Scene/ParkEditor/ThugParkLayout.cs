// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats.Saves;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.ParkEditor;

/// <summary>Where every part of a park goes.</summary>
/// <param name="Parts">The parts: the player's pieces, the fence and the floor.</param>
/// <param name="HiddenInPlay">How many start points were left out, which the game hides while the park is played.</param>
/// <param name="Unresolved">How many pieces and floor blocks the editor's scene does not have.</param>
internal sealed record ThugParkLayout(IReadOnlyList<ThugParkPart> Parts, int HiddenInPlay, int Unresolved)
{
    private const string FencePiece = "Sk4Ed_Fence_20x20";
    private const int FenceCells = 2;

    // What the save map names where a piece of an earlier game has no successor. Underground 2 has the second.
    private static readonly uint[] EmptyPieces = [QbChecksum.HashLower("Sk4Ed_Dead"), QbChecksum.HashLower("Sk6Ed_Dead")];

    /// <summary>How many parts of a kind there are.</summary>
    internal int Count(ThugParkPartKind kind) => Parts.Count(part => part.Kind == kind);

    /// <summary>Sets a park up.</summary>
    /// <param name="map">The park's map.</param>
    /// <param name="saveMap">The names a map's piece indexes select, the script array <c>Ed_Save_Map</c>.</param>
    /// <param name="pieces">The editor's pieces.</param>
    /// <remarks>THUG source, Sk/ParkEditor2/EdMap.cpp: <c>CParkManager::RebuildInnerShell</c> for the fence and <c>RebuildWholePark</c> for the rest.</remarks>
    internal static ThugParkLayout Build(ThugParkMap map, IReadOnlyList<uint> saveMap, ThugParkPieces pieces)
    {
        var builder = new Builder(map, pieces);
        foreach (var placed in map.Pieces)
        {
            if (placed.Index >= saveMap.Count)
            {
                builder.Unresolved++;
            }
            else if (!EmptyPieces.Contains(saveMap[placed.Index]))
            {
                builder.Place(saveMap[placed.Index], placed.X, placed.Y, placed.Z, placed.Rotation, ThugParkPartKind.Piece);
            }
        }

        PlaceFence(map, builder);
        foreach (var block in builder.Floor.Blocks(map))
        {
            builder.Place(block.Piece, block.X, block.Y, block.Z, 0, ThugParkPartKind.Floor, block.Drop);
        }

        return new ThugParkLayout(builder.Parts, builder.Hidden, builder.Unresolved);
    }

    private static void PlaceFence(ThugParkMap map, Builder builder)
    {
        var fence = QbChecksum.HashLower(FencePiece);
        for (var x = map.X; x < map.X + map.Width; x += FenceCells)
        {
            builder.Place(fence, x, 0, map.Z - 1, 0, ThugParkPartKind.Fence);
            builder.Place(fence, x, 0, map.Z + map.Length, 2, ThugParkPartKind.Fence);
        }

        for (var z = map.Z; z < map.Z + map.Length; z += FenceCells)
        {
            builder.Place(fence, map.X - 1, 0, z, 1, ThugParkPartKind.Fence);
            builder.Place(fence, map.X + map.Width, 0, z, 3, ThugParkPartKind.Fence);
        }
    }

    private sealed class Builder(ThugParkMap map, ThugParkPieces pieces)
    {
        private readonly int _middle = map.FloorSide / 2 * ThugParkPieces.CellSize;

        internal List<ThugParkPart> Parts { get; } = [];

        internal ThugParkFloor Floor { get; } = new(map, pieces);

        internal int Hidden { get; private set; }

        internal int Unresolved { get; set; }

        internal void Place(uint piece, int x, int y, int z, int rotation, ThugParkPartKind kind, float drop = 0)
        {
            if (pieces.Build(piece, rotation) is not { } parts)
            {
                Unresolved++;
                return;
            }

            if (pieces.IsHiddenInPlay(piece))
            {
                Hidden++;
                return;
            }

            foreach (var part in parts)
            {
                var (column, step, row) = (x + part.X, y + part.Y, z + part.Z);
                var size = ThugParkPart.Turn(pieces.Size(part.SceneObject), part.Rotation);
                Parts.Add(new ThugParkPart(part.SceneObject, new Vector3(
                    column * ThugParkPieces.CellSize + Math.Abs(size.X) / 2 - _middle,
                    step * ThugParkPieces.StepHeight - drop,
                    row * ThugParkPieces.CellSize + Math.Abs(size.Z) / 2 - _middle), part.Rotation, kind));
                if (part.IsRiser)
                {
                    var (width, height, length) = pieces.Cells(part.SceneObject);
                    Floor.Raise(column, step, row, (part.Rotation & 1) == 0 ? width : length, height,
                        (part.Rotation & 1) == 0 ? length : width);
                }
            }
        }
    }
}
