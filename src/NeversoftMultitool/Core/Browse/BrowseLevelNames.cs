// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Mesh.Psx;
using Slfx77.Multitool.Core.Assets;

namespace NeversoftMultitool.Core.Browse;

/// <summary>
///     Gives the PlayStation level files of a listed level the in-game name their disc's executable lists, as Models
///     does, so Files rows read "In-game name (file)" (<see cref="BrowseNode.DisplayName" />).
/// </summary>
/// <remarks>
///     A name only labels the row: previews and exports read the file as before. Runs on the worker that lists the
///     level, before the level is published, and reads each executable once per pass.
/// </remarks>
internal sealed class BrowseLevelNames
{
    private const string LevelExtension = ".psx";
    private readonly Dictionary<string, IReadOnlyList<PsxLevelName>> _installs = new(Paths);

    private BrowseLevelNames()
    {
    }

    private static StringComparer Paths =>
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    /// <summary>
    ///     Names the level files of a folder source, or of a file opened as the source, wherever they sit below the
    ///     root. A file can have an executable alongside it or use the boot executable for the extracted CD tree.
    /// </summary>
    /// <param name="root">The listed root, its folders' children already adopted.</param>
    /// <param name="source">The tree's source, which gives each loose file its physical path.</param>
    /// <param name="token">Stops the pass.</param>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="OperationCanceledException">The pass was canceled.</exception>
    internal static void NameSource(BrowseNode root, IAssetSource source, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(source);
        var names = new BrowseLevelNames();
        var pending = new Stack<BrowseNode>();
        pending.Push(root);
        while (pending.TryPop(out var level))
        {
            foreach (var node in level.Children)
            {
                token.ThrowIfCancellationRequested();
                if (node.IsFolder)
                {
                    pending.Push(node);
                }
                else if (node.Origin is SourceEntryOrigin entry && IsLevelFile(node) &&
                         BrowseSourceFiles.PhysicalPath(source, entry) is { } path &&
                         Path.GetDirectoryName(path) is { } folder)
                {
                    names.Name(node, folder, IsExtractedDiscFolder(folder), token);
                }
            }
        }
    }

    /// <summary>
    ///     Names the files at the root of a disc's CD.WAD when it is entered: the executable sits beside the WAD.
    ///     Any other archive, and a file in a folder of the WAD, keeps its plain name.
    /// </summary>
    /// <param name="archivePath">The entered archive's physical path.</param>
    /// <param name="entries">The archive's root level, in any order.</param>
    /// <param name="token">Stops the pass.</param>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="OperationCanceledException">The pass was canceled.</exception>
    internal static void NameDiscArchive(string archivePath, IEnumerable<BrowseNode> entries,
        CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(archivePath);
        ArgumentNullException.ThrowIfNull(entries);
        if (!Path.GetFileName(archivePath).Equals(ThpsPsxLevelInstall.DiscName, StringComparison.OrdinalIgnoreCase) ||
            Path.GetDirectoryName(Path.GetFullPath(archivePath)) is not { } install)
        {
            return;
        }

        var names = new BrowseLevelNames();
        foreach (var node in entries)
        {
            token.ThrowIfCancellationRequested();
            if (!node.IsFolder && IsLevelFile(node))
            {
                names.Name(node, install, resolveDiscLayout: true, token);
            }
        }
    }

    /// <summary>Whether a node is a file a level table can name: a PSX file not named yet.</summary>
    /// <param name="node">A listed node.</param>
    /// <returns>True for an unnamed .psx file.</returns>
    private static bool IsLevelFile(BrowseNode node) =>
        node.LevelName is null && node.Name.EndsWith(LevelExtension, StringComparison.OrdinalIgnoreCase);

    private static bool IsExtractedDiscFolder(string folder)
    {
        for (DirectoryInfo? directory = new(folder); directory is not null; directory = directory.Parent)
        {
            if (directory.Name.Equals("CD", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>Takes the name from the owning executable's first matching level row.</summary>
    /// <param name="node">The level file.</param>
    /// <param name="folder">The physical folder holding the file or archive.</param>
    /// <param name="resolveDiscLayout">Resolve the disc hierarchy when the source belongs to its data tree.</param>
    /// <param name="token">Stops before an executable is read.</param>
    private void Name(BrowseNode node, string folder, bool resolveDiscLayout, CancellationToken token)
    {
        if (!_installs.TryGetValue(folder, out var names))
        {
            names = PsxLevelNameInstall.TryReadNames(folder, token, resolveDiscLayout);
            _installs.Add(folder, names);
        }
        if (ThpsPsxLevelCatalog.TryMatchName(names, node.Name, out var name))
        {
            node.LevelName = name.Name;
        }
    }
}
