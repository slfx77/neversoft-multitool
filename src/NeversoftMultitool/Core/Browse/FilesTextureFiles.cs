// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Texture;

namespace NeversoftMultitool.Core.Browse;

/// <summary>
///     The texture files an Extract of the Files view converts, and the relative path the Textures view gave each one,
///     which places the outputs of the image formats when Create subdirectories is on. A texture file is a file whose
///     name the Textures view claimed (texture media), a listed PSX or texture bank included. It is converted whole, as
///     the Textures view exported its rows, so a checked texture member stands for its container
///     (<see cref="FilesChecks.CaptureFiles" />).
/// </summary>
/// <remarks>
///     Read on the thread that reads the tree. With Recursively extract archives on, an Extract opens the checked
///     archives first (<see cref="ListArchivesAsync" />). The tree's Expand all lists the archives the Textures view's
///     scan read, those nested in an opened archive and the DS carts in the opened folder
///     (<see cref="ListTextureArchivesAsync" />).
/// </remarks>
internal static class FilesTextureFiles
{
    /// <summary>
    ///     Opens the archives under a checked node for Recursively extract archives, as BMT expands each checked
    ///     archive: every archive not opened yet (<see cref="OpensForContents" />), then the archives nested in it, its
    ///     own folders included. A texture file opened as an archive (a GBA or GBC cart) and a container are neither
    ///     opened nor entered: they stay texture files.
    /// </summary>
    /// <param name="tree">The tree the node belongs to.</param>
    /// <param name="selected">A checked node (<see cref="FilesChecks.CheckedBranches" />), or a tree's root.</param>
    /// <param name="progress">Receives the name of each archive being opened, for an "Opening" status; or null.</param>
    /// <param name="token">Stops the listing; the tree's disposal and the source's retirement stop it too.</param>
    /// <returns>Completion once every such archive under the node is listed or failed.</returns>
    /// <exception cref="ArgumentNullException">The tree or the node is null.</exception>
    /// <exception cref="OperationCanceledException">The listing was canceled, or the tree or source closed.</exception>
    /// <exception cref="ObjectDisposedException">The tree was disposed.</exception>
    /// <remarks>
    ///     Call on the thread that reads the tree: the entries are adopted there. A failed open is recorded on its
    ///     node, which is then written as a file.
    /// </remarks>
    internal static async Task ListArchivesAsync(BrowseTree tree, BrowseNode selected, IProgress<string>? progress,
        CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(selected);
        Queue<BrowseNode> pending = new();
        pending.Enqueue(selected);
        while (pending.TryDequeue(out var node))
        {
            token.ThrowIfCancellationRequested();
            if (OpensForContents(node))
            {
                progress?.Report(node.Name);
                await tree.EnterArchiveAsync(node, progress, token);
            }

            if (node.ChildState != BrowseChildState.Loaded || IsTextureFile(node) ||
                node.Kind == BrowseNodeKind.Container)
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
    ///     Whether <see cref="ListArchivesAsync" /> opens a node: an archive not opened yet that is not a texture file
    ///     (a WAD, a PRE, a DS cart, a .pre nested in an opened archive). A GBA or GBC cart stays a texture file.
    /// </summary>
    /// <param name="node">Any node.</param>
    /// <returns>True for an archive whose contents Recursively extract archives writes.</returns>
    /// <exception cref="ArgumentNullException">The node is null.</exception>
    internal static bool OpensForContents(BrowseNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return node is { Kind: BrowseNodeKind.Archive, ChildState: BrowseChildState.NotLoaded } &&
               !IsTextureFile(node) && BrowseNavigation.OpensAsArchive(node);
    }

    /// <summary>
    ///     Lists the archives under a selection whose texture files the Textures view's scan reads: the archives nested
    ///     in an opened archive (a level's .tex in a .pre of SKATE3.WAD), which were opened with their root archive, so
    ///     only the entries their scope holds are adopted; and the DS carts in the opened folder, which the scan opens.
    ///     Any other archive in the opened folder that is not opened yet stays closed.
    /// </summary>
    /// <param name="tree">The tree the node belongs to.</param>
    /// <param name="selected">A checked node (<see cref="FilesChecks.CheckedBranches" />), or a tree's root.</param>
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

    /// <summary>
    ///     The one PNG a single-texture format writes (PVR, PS3 IMG, Xbox and THPS4 PC IMG, N64 TEX), named as the
    ///     texture exporters name it: "&lt;output&gt;/&lt;stem&gt;.png", or with Create subdirectories on
    ///     "&lt;output&gt;/&lt;stem&gt;/&lt;stem&gt;.png"; the stem is the request's own, or the file name without its
    ///     texture extension. The stored mip levels an N64 texture writes beside it are not named here.
    /// </summary>
    /// <param name="request">A texture request.</param>
    /// <returns>The PNG's path, or null for a format that writes a bank of textures or images.</returns>
    /// <exception cref="ArgumentNullException">The request is null.</exception>
    internal static string? SingleTextureOutputPath(TextureExtractionRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Format is not (TextureFileFormat.Pvr or TextureFileFormat.Ps3Img or TextureFileFormat.XbxImg
            or TextureFileFormat.Thps4PcDatImg or TextureFileFormat.N64Tex))
        {
            return null;
        }

        var stem = request.OutputStem ?? TextureSourceDecoding.StripCompoundExtension(request.FileName);
        return request.CreateSubdirectories
            ? Path.Combine(request.OutputDirectory, stem, stem + ".png")
            : Path.Combine(request.OutputDirectory, stem + ".png");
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
