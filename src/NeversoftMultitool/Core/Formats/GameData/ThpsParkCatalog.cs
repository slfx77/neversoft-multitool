// SPDX-License-Identifier: 0BSD

using System.Text;

namespace NeversoftMultitool.Core.Formats.GameData;

/// <summary>One park-editor piece.</summary>
/// <param name="ThemeModels">The piece's model number in each of the four themes.</param>
/// <param name="Name">The editor's name for the piece.</param>
/// <param name="Icon">The menu icon file; null where the rows carry none.</param>
/// <param name="Flags">The piece's flag byte.</param>
internal sealed record ThpsParkPiece(IReadOnlyList<int> ThemeModels, string Name, string? Icon, int Flags);

/// <summary>One park-editor menu category.</summary>
/// <param name="Name">The category's name.</param>
/// <param name="FirstPiece">The index in <see cref="ThpsParkCatalog.Pieces" /> of the category's first piece.</param>
internal sealed record ThpsParkCategory(string Name, int FirstPiece);

/// <summary>The park editor's piece, category and save tables.</summary>
/// <param name="Pieces">The pieces in table order.</param>
/// <param name="Categories">The categories in menu order.</param>
/// <param name="SaveMap">
///     For each piece number a park file stores, the index of the piece in <see cref="Pieces" />; null for a number the
///     game does not use.
/// </param>
/// <remarks>
///     <para>
///         The THPS2 prototype keeps the tables in its executable and the May 2000 demo and the retail PlayStation
///         games in the editor overlay, <c>edmod.bin</c>. Pieces are rows of four model bytes (one per theme), an
///         optional 13-byte icon file name, a 32-byte name and a flag byte, ended by a row whose first byte is 0xFF
///         (EditorPieces.cpp <c>PieceMap</c>); the retail rows drop the icon. Categories follow as 34-byte rows of the
///         first piece's theme-zero model, a 32-byte name and the last piece chosen, ended the same way
///         (<c>CategoryMap</c>). After them, at the next four-byte boundary, the save map gives the theme-zero model
///         stored at each save number, 0xFF for an unused number and 0xFE at its end (<c>SaveMap</c>, read by
///         <c>EditorPieces_TranslatePieceIn</c>).
///     </para>
///     <para>Each table is accepted only when exactly one run of its shape exists in the file.</para>
/// </remarks>
internal sealed record ThpsParkCatalog(
    IReadOnlyList<ThpsParkPiece> Pieces,
    IReadOnlyList<ThpsParkCategory> Categories,
    IReadOnlyList<int?> SaveMap)
{
    private const int Themes = 4;
    private const int NameLength = 32;
    private const int IconLength = 13;
    private const int CategoryRow = 1 + NameLength + 1;
    private const int End = 0xFF;
    private const int SaveMapEnd = 0xFE;
    private const int MinimumPieces = 100;
    private const int MinimumCategories = 8;
    private const int MaximumSaveMap = 0x100;

    /// <summary>The piece a park file's piece number names, or null for an unused number.</summary>
    internal ThpsParkPiece? FromSave(int number) =>
        (uint)number < (uint)SaveMap.Count && SaveMap[number] is { } index ? Pieces[index] : null;

    /// <summary>Reads the tables from an executable or editor overlay.</summary>
    /// <returns>The catalog, or null unless each table occurs exactly once.</returns>
    internal static ThpsParkCatalog? Read(ReadOnlySpan<byte> data)
    {
        if (FindPieces(data, 4 + IconLength + NameLength + 1, IconLength) is not { } withIcons)
        {
            return null;
        }

        if (FindPieces(data, 4 + NameLength + 1, 0) is not { } retail)
        {
            return null;
        }

        if ((withIcons.Start < 0) == (retail.Start < 0))
        {
            return null;
        }

        var pieces = withIcons.Start >= 0 ? withIcons.Pieces : retail.Pieces;
        var models = new Dictionary<int, int>();
        for (var i = pieces.Count - 1; i >= 0; i--)
        {
            models[pieces[i].ThemeModels[0]] = i;
        }

        if (FindCategories(data, models) is not { } categories)
        {
            return null;
        }

        var saveMap = new List<int?>();
        for (var at = (categories.End + CategoryRow + 3) & ~3; ; at++)
        {
            if (at >= data.Length || saveMap.Count >= MaximumSaveMap)
            {
                return null;
            }

            if (data[at] == SaveMapEnd)
            {
                break;
            }

            if (data[at] == End)
            {
                saveMap.Add(null);
            }
            else if (models.TryGetValue(data[at], out var index))
            {
                saveMap.Add(index);
            }
            else
            {
                return null;
            }
        }

        return new ThpsParkCatalog(pieces, categories.Rows, saveMap);
    }

    // Returns null when more than one run exists, a Start of -1 when none does.
    private static (int Start, List<ThpsParkPiece> Pieces)? FindPieces(ReadOnlySpan<byte> data, int stride, int icon)
    {
        (int Start, List<ThpsParkPiece> Pieces) found = (-1, []);
        for (var start = 0; start + stride <= data.Length; start++)
        {
            if (Piece(data, start, stride, icon) is null || Piece(data, start - stride, stride, icon) is not null)
            {
                continue;
            }

            var rows = new List<ThpsParkPiece>();
            var at = start;
            while (Piece(data, at, stride, icon) is { } piece)
            {
                rows.Add(piece);
                at += stride;
            }

            if (rows.Count < MinimumPieces || at >= data.Length || data[at] != End)
            {
                continue;
            }

            if (found.Start >= 0)
            {
                return null;
            }

            found = (start, rows);
            start = at;
        }

        return found;
    }

    private static ThpsParkPiece? Piece(ReadOnlySpan<byte> data, int at, int stride, int icon)
    {
        if (at < 0 || at + stride > data.Length || data[at] == End)
        {
            return null;
        }

        string? iconName = null;
        if (icon > 0 && (iconName = Text(data.Slice(at + Themes, icon))) is null)
        {
            return null;
        }

        var nameAt = at + Themes + icon;
        if (Text(data.Slice(nameAt, NameLength)) is not { } name)
        {
            return null;
        }

        int[] models = [data[at], data[at + 1], data[at + 2], data[at + 3]];
        return new ThpsParkPiece(models, name, iconName, data[nameAt + NameLength]);
    }

    private static (int End, List<ThpsParkCategory> Rows)? FindCategories(ReadOnlySpan<byte> data,
        Dictionary<int, int> models)
    {
        (int End, List<ThpsParkCategory> Rows)? found = null;
        var runs = 0;
        for (var start = 0; start + CategoryRow <= data.Length; start++)
        {
            if (Category(data, start, models) is null || Category(data, start - CategoryRow, models) is not null)
            {
                continue;
            }

            var rows = new List<ThpsParkCategory>();
            var at = start;
            while (Category(data, at, models) is { } category)
            {
                rows.Add(category);
                at += CategoryRow;
            }

            if (rows.Count < MinimumCategories || at >= data.Length || data[at] != End)
            {
                continue;
            }

            runs++;
            found = (at, rows);
            start = at;
        }

        return runs == 1 ? found : null;
    }

    private static ThpsParkCategory? Category(ReadOnlySpan<byte> data, int at, Dictionary<int, int> models) =>
        at >= 0 && at + CategoryRow <= data.Length && models.TryGetValue(data[at], out var piece) &&
        Text(data.Slice(at + 1, NameLength)) is { } name
            ? new ThpsParkCategory(name, piece)
            : null;

    // A non-empty printable name, NUL-terminated and zero to the end of its field.
    private static string? Text(ReadOnlySpan<byte> field)
    {
        var length = field.IndexOf((byte)0);
        if (length <= 0 || field[length..].ContainsAnyExcept((byte)0))
        {
            return null;
        }

        var text = field[..length];
        return text.ContainsAnyExceptInRange((byte)0x20, (byte)0x7E) ? null : Encoding.ASCII.GetString(text);
    }
}
