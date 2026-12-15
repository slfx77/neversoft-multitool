// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Saves;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.ParkEditor;

/// <summary>The floor of a park: how high each cell is, and the blocks the game fills it with.</summary>
/// <remarks>
///     Underground stacks blocks one step high (THUG source, Sk/ParkEditor2/EdMap.cpp:
///     <c>CParkManager::generate_floor_pieces_from_height_map</c> and <c>output_riser_stack</c>). A block has a wall, a top, or
///     both, and eight looks by height: sunk, at the ground and raised. Underground 2 has one block for each height a cell can
///     be raised to, and one that reaches fifteen steps down (THUG2.exe of 2004-10-5, the routine at 0x59B320).
/// </remarks>
internal sealed class ThugParkFloor
{
    private const int LowestStep = -16;
    private const int HighestStep = 15;
    private const int BlockLooks = 8;
    private const int SunkBlockSteps = 15;

    // How far the blocks beside the park are let down, so that the ground around the park covers their tops.
    private const float BorderDrop = 1.5f;

    private static readonly uint[] WallBlocks = Names("wall_block");
    private static readonly uint[] TopBlocks = Names("floor_block");
    private static readonly uint[] WallAndTopBlocks = Names("floor_wall_block");

    private static readonly uint[] RaisedBlocks =
        [.. Enumerable.Range(0, HighestStep).Select(step => QbChecksum.HashLower($"riser_above{step}"))];

    private static readonly uint SunkBlock = QbChecksum.HashLower("riser_below");
    private static readonly uint GroundTop = QbChecksum.HashLower("riser_floor");
    private static readonly uint SunkTop = QbChecksum.HashLower("riser_floor_below");

    private readonly int _side;
    private readonly bool _hasTallBlocks;
    private readonly int[,] _heights;

    // One bit for each step of a cell that a piece fills itself.
    private readonly ulong[,] _filled;

    /// <summary>Reads the floor of a park.</summary>
    /// <param name="map">The park's map.</param>
    /// <param name="pieces">The editor's pieces, which say how its game fills the floor.</param>
    internal ThugParkFloor(ThugParkMap map, ThugParkPieces pieces)
    {
        _hasTallBlocks = pieces.Has(RaisedBlocks[0]);
        _side = map.FloorSide;
        _heights = new int[_side, _side];
        _filled = new ulong[_side, _side];
        for (var x = map.X; x < Math.Min(map.X + map.Width, _side); x++)
        {
            for (var z = map.Z; z < Math.Min(map.Z + map.Length, _side); z++)
            {
                _heights[x, z] = map.FloorHeight(x, z);
            }
        }
    }

    /// <summary>A block of the floor.</summary>
    /// <param name="Piece">The piece it is.</param>
    /// <param name="X">The cell column.</param>
    /// <param name="Y">The height in floor steps.</param>
    /// <param name="Z">The cell row.</param>
    /// <param name="Drop">How far below that height it stands.</param>
    internal readonly record struct Block(uint Piece, int X, int Y, int Z, float Drop = 0);

    /// <summary>Raises the floor to the top of a piece that carries it.</summary>
    internal void Raise(int x, int y, int z, int width, int height, int length)
    {
        for (var column = Math.Max(0, x); column < Math.Min(x + width, _side); column++)
        {
            for (var row = Math.Max(0, z); row < Math.Min(z + length, _side); row++)
            {
                _heights[column, row] = Math.Max(_heights[column, row], Math.Clamp(y + height, LowestStep, HighestStep));
                for (var step = y; step < y + height; step++)
                {
                    _filled[column, row] |= Bit(step);
                }
            }
        }
    }

    /// <summary>The blocks that fill the floor of a park, and the walls around it where it is sunk.</summary>
    internal IEnumerable<Block> Blocks(ThugParkMap map)
    {
        for (var x = map.X - 1; x <= map.X + map.Width; x++)
        {
            for (var z = map.Z - 1; z <= map.Z + map.Length; z++)
            {
                if (x < 0 || z < 0 || x >= _side || z >= _side)
                {
                    continue;
                }

                // The cells around the park have no floor of their own, only walls down to the sunk cells beside them.
                var isBorder = x < map.X || z < map.Z || x == map.X + map.Width || z == map.Z + map.Length;
                var top = isBorder ? 0 : _heights[x, z];
                var lowest = Math.Min(Math.Min(Neighbour(x - 1, z), Neighbour(x + 1, z)),
                    Math.Min(Neighbour(x, z - 1), Neighbour(x, z + 1)));
                foreach (var block in _hasTallBlocks ? TallBlocks(x, z, top, lowest, !isBorder) : Stack(x, z, top, lowest, !isBorder))
                {
                    yield return block;
                }
            }
        }
    }

    private static IEnumerable<Block> TallBlocks(int x, int z, int top, int lowest, bool hasTop)
    {
        if (top > 0)
        {
            yield return new Block(RaisedBlocks[top - 1], x, 0, z);
        }

        var ground = Math.Min(top, 0);
        if (lowest < ground)
        {
            yield return new Block(SunkBlock, x, ground - SunkBlockSteps, z, hasTop ? 0 : BorderDrop);
        }
        else if (top < 0)
        {
            yield return new Block(SunkTop, x, top, z);
        }
        else if (top == 0 && hasTop)
        {
            yield return new Block(GroundTop, x, -1, z);
        }
    }

    private IEnumerable<Block> Stack(int x, int z, int top, int lowest, bool hasTop)
    {
        var hasWall = lowest < top;
        for (var y = hasWall ? lowest : top - 1; y < top; y++)
        {
            var isTop = hasTop && y == top - 1;
            if (!hasWall && !isTop || (_filled[x, z] & Bit(y)) != 0)
            {
                continue;
            }

            var blocks = (hasWall, isTop) switch
            {
                (false, _) => TopBlocks,
                (true, true) => WallAndTopBlocks,
                _ => WallBlocks
            };
            yield return new Block(blocks[Look(y, top, lowest)], x, y, z);
        }
    }

    // The outermost cells of the map are the border around the largest park, and count as ground.
    private int Neighbour(int x, int z) => x < 1 || z < 1 || x > _side - 2 || z > _side - 2 ? 0 : _heights[x, z];

    private static int Look(int y, int top, int lowest) => y switch
    {
        < -1 => y <= lowest ? 0 : 1,
        -1 => y <= lowest ? 3 : 2,
        _ when y == top - 1 => y == 0 ? 4 : 7,
        0 => 5,
        _ => 6
    };

    private static ulong Bit(int step) => 1UL << (step - LowestStep);

    private static uint[] Names(string block) =>
        [.. Enumerable.Range(1, BlockLooks).Select(look => QbChecksum.HashLower($"{block}{look}"))];
}
