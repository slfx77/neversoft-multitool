// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Formats.GameData;

/// <summary>A theme-bank model as the park editor sizes it.</summary>
/// <param name="Bounds">The model's stored bounding box.</param>
/// <param name="Width">Cells along X.</param>
/// <param name="Height">Slots it rises through; one unless the piece's flags have 0x10.</param>
/// <param name="Length">Cells along Z.</param>
/// <param name="Flags">The piece flags of the first piece row that draws this model in the theme, or 3.</param>
internal sealed record ThpsParkSourceModel(PsxV4Bounds Bounds, int Width, int Height, int Length, int Flags);

/// <summary>One model the park builder places.</summary>
/// <param name="Model">The theme-bank model number.</param>
/// <param name="Rotation">Quarter turns, 0 to 3.</param>
/// <param name="X">World X of the model's origin.</param>
/// <param name="Y">World Y of the model's origin; PlayStation Y points down.</param>
/// <param name="Z">World Z of the model's origin.</param>
/// <param name="Floor">Whether the builder generated it as open ground rather than the park placing it.</param>
internal sealed record ThpsParkPlacement(int Model, int Rotation, int X, int Y, int Z, bool Floor);

/// <summary>The models the park builder places for a park: its pieces, then the floor it generates around them.</summary>
/// <remarks>
///     <para>
///         A model is sized from its bounding box (GENOBJS.cpp <c>EditorInModel::SetData</c>): cells are 340 units and
///         slots 170, each side is the truncated quotient plus one when the remainder exceeds the cell less four, and
///         the height is one unless the piece's flags have 0x10. The flags are those of the first piece row whose model
///         in the theme is the model, or 3 where none is.
///     </para>
///     <para>
///         The floor is built as THPS2 edmod.bin 0x84C4 builds it for play: every slot below a cell's used-slot count
///         starts with the slot's 1-by-1 piece; each placed piece then clears, over its footprint, the slots it rises
///         through (flags 0x10, keeping slot 0 under a piece standing on it), its own slot (flags 0x02) and, above slot
///         0, its own slot again (flags 0x04). Four equal 1-by-1 pieces at even coordinates become one 2-by-2 piece,
///         then two neighbours become a 1-by-2 piece, east to west first (rotation 0), else north to south (rotation
///         3). Writes past the grid, which the game does not guard against, are skipped.
///     </para>
///     <para>
///         A model at cell (i, j) and slot s stands at X = (i - (W &gt;&gt; 1)) * 340 + xoff, Y = -170 * s and
///         Z = ((H &gt;&gt; 1) - j) * 340 - zoff, where xoff is minus the rotated box's X minimum and zoff its Z maximum
///         (LEVELGEN.cpp <c>GenerateOutModels</c>); a quarter turn takes (x, z) to (-z, x) (edmod.bin 0x10200).
///     </para>
/// </remarks>
internal static class ThpsParkLayout
{
    internal const int CellSize = 340;
    internal const int SlotHeight = 170;
    internal const int Slots = 5;
    internal const int DefaultFlags = 3;
    internal const int HiddenFlag = 0x20;
    private const int RisesFlag = 0x10;
    private const int ClearsSlotFlag = 0x02;
    private const int ClearsUpperSlotFlag = 0x04;
    private const int Margin = 4;
    private const int Empty = -1;
    private const int NorthSouth = 3;

    /// <summary>Sizes a theme-bank model.</summary>
    internal static ThpsParkSourceModel Source(PsxV4MeshBlock mesh, int flags)
    {
        var bounds = mesh.Bounds;
        var height = (flags & RisesFlag) != 0 ? Cells(bounds.YMax - bounds.YMin, SlotHeight) : 1;
        return new ThpsParkSourceModel(bounds, Cells(bounds.XMax - bounds.XMin, CellSize), height,
            Cells(bounds.ZMax - bounds.ZMin, CellSize), flags);
    }

    /// <summary>The piece flags the editor gives a model of a theme.</summary>
    internal static int FlagsOf(ThpsParkCatalog catalog, int theme, int model) =>
        catalog.Pieces.FirstOrDefault(piece => piece.ThemeModels[theme] == model)?.Flags ?? DefaultFlags;

    /// <summary>Turns a point a number of quarter turns about the vertical axis.</summary>
    internal static (int X, int Z) Rotate(int x, int z, int rotation) => (rotation & 3) switch
    {
        1 => (-z, x),
        2 => (-x, -z),
        3 => (z, -x),
        _ => (x, z)
    };

    /// <summary>Turns a bounding box a number of quarter turns about the vertical axis.</summary>
    internal static PsxV4Bounds Rotate(PsxV4Bounds bounds, int rotation)
    {
        var (x0, z0) = Rotate(bounds.XMin, bounds.ZMin, rotation);
        var (x1, z1) = Rotate(bounds.XMax, bounds.ZMax, rotation);
        return new PsxV4Bounds((short)Math.Max(x0, x1), (short)Math.Min(x0, x1), bounds.YMax, bounds.YMin,
            (short)Math.Max(z0, z1), (short)Math.Min(z0, z1));
    }

    /// <summary>Places a park's models.</summary>
    /// <param name="grid">The park's pieces as theme-bank model numbers.</param>
    /// <param name="sources">The theme bank's models, sized.</param>
    /// <param name="floor">The floor pieces, mapped to the theme.</param>
    internal static IReadOnlyList<ThpsParkPlacement> Place(ThpsParkGrid grid, IReadOnlyList<ThpsParkSourceModel> sources,
        ThpsParkFloorSet floor)
    {
        var placements = new List<ThpsParkPlacement>();
        for (var j = 0; j < grid.Height; j++)
        {
            for (var i = 0; i < grid.Width; i++)
            {
                for (var slot = 0; slot < Slots; slot++)
                {
                    if (grid.Model(i, j, slot) is var model and >= 0 && slot < grid.UsedSlots(i, j))
                    {
                        placements.Add(At(grid, sources, i, j, slot, model, grid.Rotation(i, j, slot), false));
                    }
                }
            }
        }

        var ground = BuildFloor(grid, sources, floor);
        for (var j = 0; j < grid.Height; j++)
        {
            for (var i = 0; i < grid.Width; i++)
            {
                for (var slot = 0; slot < Slots; slot++)
                {
                    if (ground.Model(i, j, slot) is var model and >= 0)
                    {
                        placements.Add(At(grid, sources, i, j, slot, model, ground.Rotation(i, j, slot), true));
                    }
                }
            }
        }

        return placements;
    }

    /// <summary>The floor the builder generates for a park, as a grid of floor-piece models and rotations.</summary>
    internal static ThpsParkGrid BuildFloor(ThpsParkGrid grid, IReadOnlyList<ThpsParkSourceModel> sources, ThpsParkFloorSet floor)
    {
        var ground = new ThpsParkGrid(grid.Width, grid.Height);
        for (var j = 0; j < grid.Height; j++)
        {
            for (var i = 0; i < grid.Width; i++)
            {
                for (var slot = 0; slot < Slots; slot++)
                {
                    ground.Set(i, j, slot, slot < grid.UsedSlots(i, j) ? floor.Single[slot] : Empty, 0);
                }
            }
        }

        for (var slot = 0; slot < Slots; slot++)
        {
            for (var j = 0; j < grid.Height; j++)
            {
                for (var i = 0; i < grid.Width; i++)
                {
                    if (slot < grid.UsedSlots(i, j) && grid.Model(i, j, slot) is var model and >= 0 && model < sources.Count)
                    {
                        Clear(ground, sources[model], i, j, slot, grid.Rotation(i, j, slot));
                    }
                }
            }
        }

        for (var slot = 0; slot < Slots; slot++)
        {
            MergeQuads(ground, floor, slot);
        }

        for (var slot = 0; slot < Slots; slot++)
        {
            MergePairs(ground, floor, slot);
        }

        return ground;
    }

    private static void Clear(ThpsParkGrid ground, ThpsParkSourceModel source, int i, int j, int slot, int rotation)
    {
        var (width, length) = (rotation & 1) == 0 ? (source.Width, source.Length) : (source.Length, source.Width);
        for (var row = j; row < j + length; row++)
        {
            for (var column = i; column < i + width; column++)
            {
                if ((source.Flags & RisesFlag) != 0)
                {
                    for (var above = slot < 1 ? 1 : 0; above < source.Height; above++)
                    {
                        ground.TryClear(column, row, slot + above);
                    }
                }

                if ((source.Flags & ClearsSlotFlag) != 0 || ((source.Flags & ClearsUpperSlotFlag) != 0 && slot > 0))
                {
                    ground.TryClear(column, row, slot);
                }
            }
        }
    }

    private static void MergeQuads(ThpsParkGrid ground, ThpsParkFloorSet floor, int slot)
    {
        var single = floor.Single[slot];
        for (var j = 0; j + 1 < ground.Height; j += 2)
        {
            for (var i = 0; i + 1 < ground.Width; i += 2)
            {
                if (ground.Model(i, j, slot) == single && ground.Model(i + 1, j, slot) == single &&
                    ground.Model(i, j + 1, slot) == single && ground.Model(i + 1, j + 1, slot) == single)
                {
                    ground.Set(i, j, slot, floor.Quad[slot], ground.Rotation(i, j, slot));
                    ground.TryClear(i + 1, j, slot);
                    ground.TryClear(i, j + 1, slot);
                    ground.TryClear(i + 1, j + 1, slot);
                }
            }
        }
    }

    private static void MergePairs(ThpsParkGrid ground, ThpsParkFloorSet floor, int slot)
    {
        var single = floor.Single[slot];
        for (var j = 0; j < ground.Height; j++)
        {
            for (var i = 0; i < ground.Width; i++)
            {
                if (ground.Model(i, j, slot) != single)
                {
                    continue;
                }

                if (i < ground.Width - 1 && ground.Model(i + 1, j, slot) == single)
                {
                    ground.Set(i, j, slot, floor.Double[slot], 0);
                    ground.TryClear(i + 1, j, slot);
                }
                else if (j < ground.Height - 1 && ground.Model(i, j + 1, slot) == single)
                {
                    ground.Set(i, j, slot, floor.Double[slot], NorthSouth);
                    ground.TryClear(i, j + 1, slot);
                }
            }
        }
    }

    private static ThpsParkPlacement At(ThpsParkGrid grid, IReadOnlyList<ThpsParkSourceModel> sources, int i, int j, int slot,
        int model, int rotation, bool floor)
    {
        var bounds = model < sources.Count ? Rotate(sources[model].Bounds, rotation) : default;
        var x = ((i - (grid.Width >> 1)) * CellSize) - bounds.XMin;
        var z = (((grid.Height >> 1) - j) * CellSize) - bounds.ZMax;
        return new ThpsParkPlacement(model, rotation, x, -SlotHeight * slot, z, floor);
    }

    private static int Cells(int extent, int size) => (extent / size) + (extent % size > size - Margin ? 1 : 0);
}

/// <summary>A park grid of five slots per cell, each holding a model number (-1 for none) and a rotation.</summary>
internal sealed class ThpsParkGrid
{
    private readonly int[] _models;
    private readonly int[] _rotations;
    private readonly int[] _usedSlots;

    internal ThpsParkGrid(int width, int height)
    {
        Width = width;
        Height = height;
        _models = new int[width * height * ThpsParkLayout.Slots];
        _rotations = new int[_models.Length];
        _usedSlots = new int[width * height];
        Array.Fill(_models, -1);
    }

    internal int Width { get; }

    internal int Height { get; }

    /// <summary>Reads a park's pieces as models of its theme: each save number through the catalog to its piece.</summary>
    /// <param name="park">The park.</param>
    /// <param name="catalog">The editor's piece tables.</param>
    /// <param name="theme">The theme, 0 to 3.</param>
    /// <param name="unresolved">How many slots named no piece or a model outside the theme bank.</param>
    /// <param name="models">How many models the theme bank has.</param>
    internal static ThpsParkGrid FromPark(ThpsPark park, ThpsParkCatalog catalog, int theme, int models, out int unresolved)
    {
        var grid = new ThpsParkGrid(park.Width, park.Height);
        unresolved = 0;
        for (var j = 0; j < park.Height; j++)
        {
            for (var i = 0; i < park.Width; i++)
            {
                var cell = park.Cells[(j * park.Width) + i];
                grid.SetUsedSlots(i, j, cell.UsedSlots);
                for (var slot = 0; slot < ThpsParkLayout.Slots; slot++)
                {
                    if (cell.Pieces[slot] < 0)
                    {
                        continue;
                    }

                    if (catalog.FromSave(cell.Pieces[slot]) is { } piece && piece.ThemeModels[theme] < models)
                    {
                        grid.Set(i, j, slot, piece.ThemeModels[theme], cell.Rotations[slot]);
                    }
                    else
                    {
                        unresolved++;
                    }
                }
            }
        }

        return grid;
    }

    internal int UsedSlots(int i, int j) => _usedSlots[(j * Width) + i];

    internal void SetUsedSlots(int i, int j, int count) => _usedSlots[(j * Width) + i] = count;

    internal int Model(int i, int j, int slot) => _models[Index(i, j, slot)];

    internal int Rotation(int i, int j, int slot) => _rotations[Index(i, j, slot)];

    internal void Set(int i, int j, int slot, int model, int rotation)
    {
        _models[Index(i, j, slot)] = model;
        _rotations[Index(i, j, slot)] = rotation;
    }

    /// <summary>Empties a slot, unless it lies outside the grid.</summary>
    internal void TryClear(int i, int j, int slot)
    {
        if ((uint)i < (uint)Width && (uint)j < (uint)Height && (uint)slot < ThpsParkLayout.Slots)
        {
            _models[Index(i, j, slot)] = -1;
        }
    }

    private int Index(int i, int j, int slot) => (((j * Width) + i) * ThpsParkLayout.Slots) + slot;
}
