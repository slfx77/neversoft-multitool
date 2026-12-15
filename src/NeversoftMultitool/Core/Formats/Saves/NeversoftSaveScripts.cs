// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.ParkEditor;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Qb;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Saves;

/// <summary>The scripts of one build of a game that its saves refer to.</summary>
/// <param name="namesPath">The script that holds the name tables, <c>compress.qb</c>.</param>
/// <param name="names">The name tables.</param>
/// <param name="piecesPath">
///     The script that holds the park editor's piece list, <c>EdPieces2.qb</c>, or American Wasteland's package with it. Null
///     when the game's folder has neither.
/// </param>
internal sealed class NeversoftSaveScripts(string namesPath, QbStructNameTables names, string? piecesPath = null)
{
    private const string NamesScript = "compress";
    private const string PiecesScript = "edpieces2";
    private const int MaximumPieces = 1024;

    private static readonly uint PiecesKey = QbChecksum.HashLower("Ed_Save_Map");

    private IReadOnlyList<uint>? _pieces;

    internal string NamesPath => namesPath;

    internal QbStructNameTables Names => names;

    internal string? PiecesPath => piecesPath;

    /// <summary>The names a park's piece indexes select, in order. Empty without a piece list. Read when a park first asks.</summary>
    internal IReadOnlyList<uint> Pieces => _pieces ??= piecesPath is null ? [] : ReadPieces(ReadScript(piecesPath));

    /// <summary>Finds every different set of name tables under a folder, or reads the one in a script.</summary>
    /// <param name="path">An unpacked game folder, or a <c>compress.qb</c> file.</param>
    /// <param name="token">Cancels the search.</param>
    /// <remarks>
    ///     A disc can hold two builds whose tables differ (Underground's has a second one under MTX), so each set keeps the
    ///     piece list nearest to it.
    /// </remarks>
    internal static IReadOnlyList<NeversoftSaveScripts> Find(string path, CancellationToken token = default)
    {
        if (File.Exists(path))
        {
            return QbStructNameTables.TryRead(QbFile.Parse(path), token) is { } names
                ? [new NeversoftSaveScripts(path, names)]
                : [];
        }

        var files = QbScriptFiles.Find(path, name => name is NamesScript or PiecesScript).ToLookup(file => QbScriptFiles.Name(file)!);
        var found = new List<NeversoftSaveScripts>();
        foreach (var file in files[NamesScript])
        {
            token.ThrowIfCancellationRequested();
            if (QbStructNameTables.TryRead(QbFile.Parse(file), token) is not { } names
                || found.Exists(other => other.Names.SameNamesAs(names)))
            {
                continue;
            }

            found.Add(new NeversoftSaveScripts(file, names,
                files[PiecesScript].MaxBy(other => SharedLength(file, other)) ?? ThugParkSource.Find(path)?.PiecePath));
        }

        return found;
    }

    /// <summary>Decodes with the one set of name tables that fits.</summary>
    /// <param name="scripts">The sets found.</param>
    /// <param name="decode">Decodes with a set, and throws <see cref="InvalidDataException" /> when it does not fit.</param>
    /// <returns>The set and what it decoded.</returns>
    /// <exception cref="InvalidDataException">No set fits, or more than one does.</exception>
    internal static (NeversoftSaveScripts Scripts, T Decoded) Fit<T>(IReadOnlyList<NeversoftSaveScripts> scripts,
        Func<QbStructNameTables, T> decode)
    {
        var fits = new List<(NeversoftSaveScripts, T)>();
        InvalidDataException? refused = null;
        foreach (var candidate in scripts)
        {
            try
            {
                fits.Add((candidate, decode(candidate.Names)));
            }
            catch (InvalidDataException ex)
            {
                refused = ex;
            }
        }

        return fits.Count switch
        {
            1 => fits[0],
            0 => throw refused ?? new InvalidDataException("No name tables were given."),
            _ => throw new InvalidDataException("More than one build's name tables fit the file. Name the right one: "
                                                + string.Join(", ", fits.Select(fit => fit.Item1.NamesPath)))
        };
    }

    /// <summary>The folder of a game that holds this build of it, such as <c>DATAP</c>.</summary>
    /// <param name="game">The unpacked game the tables were found in.</param>
    internal string BuildFolder(string game) =>
        Path.GetRelativePath(game, namesPath).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) is [var first, _, ..]
            ? Path.Combine(game, first)
            : game;

    /// <summary>The name a park's piece index selects, or null.</summary>
    internal uint? PieceName(int index) => index < Pieces.Count ? Pieces[index] : null;

    private static QbFile ReadScript(string path) =>
        ThugParkPackage.Is(path) ? ThugParkPackage.ReadScript(path) : QbFile.Parse(path);

    private static IReadOnlyList<uint> ReadPieces(QbFile script) =>
        new Thps3ProQb(script, CancellationToken.None).Global(PiecesKey) is { } list ? QbNameList.Read(list, MaximumPieces) : [];

    private static int SharedLength(string left, string right)
    {
        var length = 0;
        while (length < Math.Min(left.Length, right.Length) && char.ToUpperInvariant(left[length]) == char.ToUpperInvariant(right[length]))
        {
            length++;
        }

        return length;
    }
}
