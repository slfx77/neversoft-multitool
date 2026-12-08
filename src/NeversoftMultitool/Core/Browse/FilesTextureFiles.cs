// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Browse;

/// <summary>
///     What one Extract of the Files view exports: the texture files of the selected node, and the relative path the
///     Textures view gives each one, which places the outputs of the image formats when Create subdirectories is on. A
///     texture file is a file whose name the Textures view claims (texture media), a listed PSX or texture bank
///     included. It is exported whole, as the Textures view exports its rows, so a selected texture member stands for
///     its container.
/// </summary>
/// <remarks>
///     Read on the thread that reads the tree. The archives the Textures view's scan reads, those nested in an opened
///     archive and the DS carts in the opened folder, are listed first (<see cref="ListTextureArchivesAsync" />); any
///     other archive in the opened folder that is not opened yet adds nothing.
/// </remarks>
internal static class FilesTextureFiles
{
    /// <summary>
    ///     The texture files a selected node covers: a texture file itself, a member's container, and every texture file
    ///     listed under a folder or an opened archive, in display order.
    /// </summary>
    /// <param name="selected">The node the preview shows, or the level the gallery lists.</param>
    /// <returns>The texture files; empty when the node holds none that are listed.</returns>
    /// <exception cref="ArgumentNullException">The node is null.</exception>
    internal static IReadOnlyList<BrowseNode> Under(BrowseNode selected)
    {
        ArgumentNullException.ThrowIfNull(selected);
        var start = selected.Kind == BrowseNodeKind.Member && selected.Parent is { } container ? container : selected;
        List<BrowseNode> files = [];
        Stack<BrowseNode> pending = new();
        pending.Push(start);
        while (pending.TryPop(out var node))
        {
            if (IsTextureFile(node))
            {
                files.Add(node);
                continue;
            }

            if (node.ChildState != BrowseChildState.Loaded)
            {
                continue;
            }

            // Pushed last to first, so the files come out in the tree's display order.
            for (var index = node.Children.Count - 1; index >= 0; index--)
            {
                pending.Push(node.Children[index]);
            }
        }

        return files;
    }

    /// <summary>
    ///     Lists the archives under a selection whose texture files the Textures view's scan reads: the archives nested
    ///     in an opened archive (a level's .tex in a .pre of SKATE3.WAD), which were opened with their root archive, so
    ///     only the entries their scope holds are adopted; and the DS carts in the opened folder, which the scan opens.
    ///     Any other archive in the opened folder that is not opened yet stays closed.
    /// </summary>
    /// <param name="tree">The tree the node belongs to.</param>
    /// <param name="selected">The node the preview shows, or the level the gallery lists.</param>
    /// <param name="progress">Receives the name of each archive being opened, for an "Opening" status; or null.</param>
    /// <param name="token">Stops the listing; the tree's disposal and the source's retirement stop it too.</param>
    /// <returns>Completion once every such archive under the node is listed or failed.</returns>
    /// <exception cref="ArgumentNullException">The tree or the node is null.</exception>
    /// <exception cref="OperationCanceledException">The listing was canceled, or the tree or source closed.</exception>
    /// <exception cref="ObjectDisposedException">The tree was disposed.</exception>
    /// <remarks>Call on the thread that reads the tree: the entries are adopted there. A failed open is recorded on its node.</remarks>
    internal static async Task ListTextureArchivesAsync(BrowseTree tree, BrowseNode selected,
        IProgress<string>? progress, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(selected);
        Queue<BrowseNode> pending = new();
        pending.Enqueue(selected);
        while (pending.TryDequeue(out var node))
        {
            if (OpensForTextures(node))
            {
                progress?.Report(node.Name);
                await tree.EnterArchiveAsync(node, progress, token);
            }

            if (node.ChildState != BrowseChildState.Loaded || IsTextureFile(node))
            {
                continue;
            }

            foreach (var child in node.Children)
            {
                pending.Enqueue(child);
            }
        }
    }

    /// <summary>
    ///     Whether <see cref="ListTextureArchivesAsync" /> opens a node: an archive nested in an opened archive, or a DS
    ///     cart (.nds) in the opened folder, that is not opened yet.
    /// </summary>
    /// <param name="node">Any node.</param>
    /// <returns>True for an archive whose texture files the Textures view's scan reads.</returns>
    /// <exception cref="ArgumentNullException">The node is null.</exception>
    internal static bool OpensForTextures(BrowseNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (node.ChildState != BrowseChildState.NotLoaded || !BrowseNavigation.OpensAsArchive(node))
        {
            return false;
        }

        return (node.Kind == BrowseNodeKind.Archive && node.Origin is ArchiveEntryOrigin) ||
               (node.Origin is SourceEntryOrigin && OrdinalFileName.HasSuffix(node.Name, ".nds"));
    }

    /// <summary>
    ///     Whether a node is a texture file: texture media and bytes of its own, a loose file or an archive entry. A
    ///     member, a folder and the root of what was opened are not.
    /// </summary>
    /// <param name="node">Any node.</param>
    /// <returns>True for a file the texture exporters read.</returns>
    /// <exception cref="ArgumentNullException">The node is null.</exception>
    internal static bool IsTextureFile(BrowseNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return (node.Media & BrowseMedia.Texture) != 0 && node.Kind != BrowseNodeKind.Member &&
               node.Origin is SourceEntryOrigin or ArchiveEntryOrigin;
    }

    /// <summary>
    ///     The relative path the Textures view gave a file: a loose file's path below the opened folder with the
    ///     system's separator; an archive entry's archive path, "::" and the entry's full name, after the folder that
    ///     holds the outermost archive when a folder was opened.
    /// </summary>
    /// <param name="file">A texture file node.</param>
    /// <returns>The relative path.</returns>
    /// <exception cref="ArgumentNullException">The node is null.</exception>
    internal static string RelativePath(BrowseNode file)
    {
        ArgumentNullException.ThrowIfNull(file);
        if (file.Origin is not ArchiveEntryOrigin entry)
        {
            return LoosePath(file.Path);
        }

        return ArchiveEntryPath(OuterArchiveDirectory(file), entry.FileSystem.DisplayPath, entry.Entry.FullName);
    }

    /// <summary>A loose file's Textures path: the '/'-separated tree path with the system's separator.</summary>
    /// <param name="treePath">The node's path from the source root.</param>
    /// <returns>The relative path.</returns>
    internal static string LoosePath(string treePath) => treePath.Replace('/', Path.DirectorySeparatorChar);

    /// <summary>An archive entry's Textures path: "archive::entry", after the outermost archive's folder if any.</summary>
    /// <param name="outerDirectory">The folder holding the outermost archive, empty at the top, or null for an archive source.</param>
    /// <param name="archiveDisplayPath">The display path of the archive holding the entry.</param>
    /// <param name="entryFullName">The entry's full name in that archive.</param>
    /// <returns>The relative path.</returns>
    internal static string ArchiveEntryPath(string? outerDirectory, string archiveDisplayPath, string entryFullName) =>
        Path.Join(outerDirectory, archiveDisplayPath + "::" + entryFullName);

    /// <summary>
    ///     The folder that holds the outermost archive of an archive entry: the nearest ancestor that is a loose file
    ///     (an archive in the opened folder) gives its folder; the root of an archive opened as the source gives none.
    /// </summary>
    /// <param name="file">An archive entry node.</param>
    /// <returns>The folder, empty at the top of the opened folder, or null.</returns>
    private static string? OuterArchiveDirectory(BrowseNode file)
    {
        for (var ancestor = file.Parent; ancestor is not null; ancestor = ancestor.Parent)
        {
            if (ancestor.Origin is SourceEntryOrigin)
            {
                return Path.GetDirectoryName(LoosePath(ancestor.Path));
            }
        }

        return null;
    }
}
