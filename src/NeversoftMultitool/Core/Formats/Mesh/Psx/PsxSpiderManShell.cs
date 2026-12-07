// SPDX-License-Identifier: 0BSD

using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using NeversoftMultitool.Core.Formats.Archives;

namespace NeversoftMultitool.Core.Formats.Mesh.Psx;

/// <summary>
///     The tables of a Spider-Man shell.bin (the front-end overlay) that say how the game shows its models outside
///     play: the main menu's records and the character viewer's rows, and whether the viewer lights a figure only when
///     one of its faces is lit.
/// </summary>
/// <remarks>
///     <para>
///         shell.bin is a companion of the model: the file of that name beside a loose model, or the entry the
///         archive's own companion rule picks for a member of an archive such as CD.WAD (the same folder of the
///         archive first, else the one entry of that name). Any other source is asked for the companion through
///         <see cref="AssetSource.TryReadCompanion(string)" />, so a source that observes its reads, such as a
///         thumbnail's, sees the bytes the tables come from. The tables are found by structure
///         (<see cref="PsxSpiderManShellTables" />) and the light rule by instruction shape
///         (<see cref="PsxSpiderManViewerLightRule" />).
///     </para>
///     <para>
///         What is read is kept in memory only: per path for a loose file, read again when its length or last write
///         time changes, and per archive and archive folder for an archive member, for as long as the archive is
///         open. Other sources are read each time.
///     </para>
/// </remarks>
internal sealed class PsxSpiderManShell
{
    /// <summary>The companion's file name.</summary>
    private const string FileName = "shell.bin";

    /// <summary>Larger than any shell.bin read here (the largest, the 2000-9-1 final's, is 112,912 bytes).</summary>
    private const long MaximumShellBytes = 1024 * 1024;

    /// <summary>The tables per shell.bin path, with the file's length and last write time when it was read.</summary>
    private static readonly ConcurrentDictionary<string, CachedShell> Files = new(StringComparer.Ordinal);

    /// <summary>The tables per open archive and per folder of the archive the model sits in.</summary>
    private static readonly ConditionalWeakTable<ArchiveAssetBackend,
        ConcurrentDictionary<string, Lazy<PsxSpiderManShell?>>> Archives = new();

    private PsxSpiderManShell(
        IReadOnlyList<PsxSpiderManMenuRecord> menuRecords,
        IReadOnlyList<PsxSpiderManViewerRow> viewerRows,
        bool viewerLightsOnlyFiguresWithALitFace,
        IReadOnlyList<int> viewerAlwaysLitTypes)
    {
        MenuRecords = menuRecords;
        ViewerRows = viewerRows;
        ViewerLightsOnlyFiguresWithALitFace = viewerLightsOnlyFiguresWithALitFace;
        ViewerAlwaysLitTypes = viewerAlwaysLitTypes;
    }

    /// <summary>The main-menu records in table order; none when the file holds no menu table.</summary>
    internal IReadOnlyList<PsxSpiderManMenuRecord> MenuRecords { get; }

    /// <summary>The character-viewer rows in table order; none when the file holds no viewer table.</summary>
    internal IReadOnlyList<PsxSpiderManViewerRow> ViewerRows { get; }

    /// <summary>
    ///     True when this build's character viewer gives the item light and flags 0x480 only to a figure with a face
    ///     that has bit 0x4; false when that routine is not found in the file or differs from the shape read.
    /// </summary>
    internal bool ViewerLightsOnlyFiguresWithALitFace { get; }

    /// <summary>
    ///     The figure types this build's character viewer lights whatever their faces, in ascending order: the cases of
    ///     the type switch after the lit-face rule that set flags 0x480 with no test (Enter Electro: 334, the
    ///     mercenary). None when the rule is not found or the switch has no such case, as in the 2000-9-1 final.
    /// </summary>
    internal IReadOnlyList<int> ViewerAlwaysLitTypes { get; }

    /// <summary>Reads the shell.bin beside a model source.</summary>
    /// <param name="source">A loose model file, a member of an archive, or any other source with companions.</param>
    /// <param name="cancellationToken">Cancels before the companion is looked for and before it is read.</param>
    /// <returns>
    ///     The tables, or null when no shell.bin sits beside the model's source, it cannot be read or is too large, or
    ///     it holds neither table.
    /// </returns>
    internal static PsxSpiderManShell? TryRead(AssetSource source, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        cancellationToken.ThrowIfCancellationRequested();
        return source switch
        {
            FileSystemAssetSource file => file.TryResolveCompanionPath(FileName) is { } path
                ? ReadCachedFile(path, cancellationToken)
                : null,
            ArchiveAssetSource archive => ReadArchiveCompanion(archive, cancellationToken),
            _ => ReadCompanion(source, cancellationToken)
        };
    }

    /// <summary>
    ///     Reads the shell.bin beside a model when one of its tables can apply to the model: a version 4 super (a
    ///     viewer figure, or a figure whose parts the game hides) or a version 4 file of two or more objects (a file
    ///     whose models a menu shows one at a time). Every build read keeps its models in version 4 files.
    /// </summary>
    /// <param name="source">The model's source.</param>
    /// <param name="file">The parsed model.</param>
    /// <param name="cancellationToken">Cancels before the companion is looked for and before it is read.</param>
    /// <returns>
    ///     The tables as <see cref="TryRead" /> gives them, or null without asking the source for shell.bin when no
    ///     table can apply to the model, so a source that observes its reads sees none.
    /// </returns>
    internal static PsxSpiderManShell? TryReadFor(AssetSource source, PsxMeshFile file, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(file);
        return file.Version == 4 && (file.IsSuperModel || file.Objects.Count >= 2)
            ? TryRead(source, cancellationToken)
            : null;
    }

    /// <summary>Reads the tables and the light rule from shell.bin's bytes.</summary>
    /// <param name="shell">The whole shell.bin.</param>
    /// <returns>The tables, or null when the bytes hold neither table.</returns>
    internal static PsxSpiderManShell? Read(ReadOnlySpan<byte> shell)
    {
        var menuRecords = PsxSpiderManShellTables.ReadMenuRecords(shell);
        var viewerRows = PsxSpiderManShellTables.ReadViewerRows(shell);
        return menuRecords.Count == 0 && viewerRows.Count == 0
            ? null
            : new PsxSpiderManShell(menuRecords, viewerRows, PsxSpiderManViewerLightRule.IsPresent(shell),
                PsxSpiderManViewerLightRule.FindAlwaysLitTypes(shell));
    }

    /// <summary>Finds the viewer row that shows a model file.</summary>
    /// <param name="modelStem">The model file's name without its extension, such as <c>henchman</c>.</param>
    /// <returns>
    ///     The first row in table order whose model name matches, ignoring case, or null when none does. No build read
    ///     has two rows for one model.
    /// </returns>
    internal PsxSpiderManViewerRow? FindViewerRow(string modelStem)
    {
        ArgumentNullException.ThrowIfNull(modelStem);
        foreach (var row in ViewerRows)
        {
            if (row.Model.Equals(modelStem, StringComparison.OrdinalIgnoreCase))
            {
                return row;
            }
        }

        return null;
    }

    /// <summary>Whether the character viewer lights the figure of a model file whatever its faces.</summary>
    /// <param name="modelStem">The model file's name without its extension, such as <c>mercthug</c>.</param>
    /// <returns>True when the file has a viewer row whose type is one of <see cref="ViewerAlwaysLitTypes" />.</returns>
    internal bool ViewerAlwaysLights(string modelStem) =>
        FindViewerRow(modelStem) is { } row && ViewerAlwaysLitTypes.Contains(row.Type);

    /// <summary>Returns the cached tables of a shell.bin on disk, reading the file when it is new or has changed.</summary>
    /// <param name="path">The companion's path.</param>
    /// <param name="cancellationToken">Cancels before the file is read.</param>
    /// <returns>The tables, or null when the file cannot be read, is too large or holds neither table.</returns>
    private static PsxSpiderManShell? ReadCachedFile(string path, CancellationToken cancellationToken)
    {
        try
        {
            var fullPath = Path.GetFullPath(path);
            var info = new FileInfo(fullPath);
            var length = info.Length;
            var written = info.LastWriteTimeUtc;
            if (Files.TryGetValue(fullPath, out var cached) && cached.Length == length &&
                cached.LastWriteTimeUtc == written)
            {
                return cached.Shell;
            }

            cancellationToken.ThrowIfCancellationRequested();
            var shell = length > MaximumShellBytes ? null : Read(File.ReadAllBytes(fullPath));
            Files[fullPath] = new CachedShell(length, written, shell);
            return shell;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    ///     Returns the cached tables of the shell.bin the archive's companion rule picks for a member. The pick depends
    ///     only on the member's folder in the archive, so the tables are kept per folder.
    /// </summary>
    /// <param name="archive">The model, a member of an open archive.</param>
    /// <param name="cancellationToken">Cancels before the companion is looked for.</param>
    /// <returns>
    ///     The tables, or null when the archive holds no shell.bin for the member, it cannot be read (not kept, so it is
    ///     read again next time), it is too large or it holds neither table.
    /// </returns>
    private static PsxSpiderManShell? ReadArchiveCompanion(ArchiveAssetSource archive, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var folders = Archives.GetValue(archive.Backend,
            static _ => new ConcurrentDictionary<string, Lazy<PsxSpiderManShell?>>(StringComparer.OrdinalIgnoreCase));
        try
        {
            // A failed read is not cached: the next request reads the member again.
            return folders.GetOrAdd(ArchiveFolder(archive.Entry),
                _ => new Lazy<PsxSpiderManShell?>(() => ReadBytes(archive.TryReadCompanion(FileName)),
                    LazyThreadSafetyMode.PublicationOnly)).Value;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Asks a source for shell.bin and reads it.</summary>
    /// <param name="source">The model source.</param>
    /// <param name="cancellationToken">Cancels before the companion is read.</param>
    /// <returns>The tables, or null when the source has no shell.bin, cannot read it, it is too large or holds neither table.</returns>
    private static PsxSpiderManShell? ReadCompanion(AssetSource source, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            return ReadBytes(source.TryReadCompanion(FileName));
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Reads shell.bin's bytes when there are any and they are not too many.</summary>
    /// <param name="bytes">The companion's bytes, or null when it is missing.</param>
    /// <returns>The tables, or null.</returns>
    private static PsxSpiderManShell? ReadBytes(byte[]? bytes) =>
        bytes is null || bytes.LongLength > MaximumShellBytes ? null : Read(bytes);

    /// <summary>The folder of an archive member, the way the archive's companion rule compares folders.</summary>
    /// <param name="entry">The member.</param>
    /// <returns>The folder with forward slashes and no leading or trailing slash; empty at the archive's root.</returns>
    private static string ArchiveFolder(ArchiveEntry entry)
    {
        if (!string.IsNullOrEmpty(entry.Directory))
        {
            return entry.Directory.Replace('\\', '/').Trim('/');
        }

        var name = entry.Name.Replace('\\', '/');
        var separator = name.LastIndexOf('/');
        return separator < 0 ? string.Empty : name[..separator].Trim('/');
    }

    /// <summary>The tables of a shell.bin with the file's length and last write time when it was read.</summary>
    private readonly record struct CachedShell(long Length, DateTime LastWriteTimeUtc, PsxSpiderManShell? Shell);
}
