// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Qb;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Saves;

/// <summary>The scripts of one build of a game that its saves refer to.</summary>
/// <param name="namesPath">The script that holds the name tables, <c>compress.qb</c>.</param>
/// <param name="names">The name tables.</param>
/// <param name="piecesPath">The script that holds the park editor's piece list, <c>EdPieces2.qb</c>, or null when none is beside the tables.</param>
internal sealed class NeversoftSaveScripts(string namesPath, QbStructNameTables names, string? piecesPath = null)
{
    private const string NamesScript = "compress.qb";
    private const string PiecesScript = "edpieces2.qb";
    private const int MaximumPieces = 1024;

    private static readonly uint PiecesKey = QbChecksum.HashLower("Ed_Save_Map");
    private static readonly string[] PlatformSuffixes = ["", ".ps2", ".xbx", ".wpc", ".ngc"];

    private IReadOnlyList<uint>? _pieces;

    internal string NamesPath => namesPath;

    internal QbStructNameTables Names => names;

    internal string? PiecesPath => piecesPath;

    /// <summary>The names a park's piece indexes select, in order. Empty without a piece list. Read when a park first asks.</summary>
    internal IReadOnlyList<uint> Pieces => _pieces ??= piecesPath is null ? [] : ReadPieces(QbFile.Parse(piecesPath));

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

        var pieceScripts = Files(path, PiecesScript).ToArray();
        var found = new List<NeversoftSaveScripts>();
        foreach (var file in Files(path, NamesScript))
        {
            token.ThrowIfCancellationRequested();
            if (QbStructNameTables.TryRead(QbFile.Parse(file), token) is not { } names
                || found.Exists(other => other.Names.SameNamesAs(names)))
            {
                continue;
            }

            found.Add(new NeversoftSaveScripts(file, names, pieceScripts.MaxBy(other => SharedLength(file, other))));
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

    /// <summary>The name a park's piece index selects, or null.</summary>
    internal uint? PieceName(int index) => index < Pieces.Count ? Pieces[index] : null;

    private static IReadOnlyList<uint> ReadPieces(QbFile script) =>
        new Thps3ProQb(script, CancellationToken.None).Global(PiecesKey) is { } list ? QbNameList.Read(list, MaximumPieces) : [];

    private static IOrderedEnumerable<string> Files(string folder, string script)
    {
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            MatchCasing = MatchCasing.CaseInsensitive
        };
        return Directory.EnumerateFiles(folder, script + "*", options)
            .Where(file => PlatformSuffixes.Any(suffix =>
                Path.GetFileName(file).Equals(script + suffix, StringComparison.OrdinalIgnoreCase)))
            .Order(StringComparer.OrdinalIgnoreCase);
    }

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
