// SPDX-License-Identifier: 0BSD

using System.Globalization;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Rle;
using Slfx77.Multitool.Core.Assets;

namespace NeversoftMultitool.Core.Browse;

/// <summary>
///     The bitmap files an Extract of Explore &gt; Assets converts to PNG when Convert bitmaps is on, and the output
///     names the Bitmaps view gave them. A bitmap file is a file only the bitmap rules claim (RLE, BMR, ZLB, TGA,
///     JPEG, GIF, TIFF, an N64 full-screen image). A GIF is one because Files' texture rule leaves it to the bitmap
///     decoder (<see cref="FilesThumbnailLanes.IsBitmapFirst" />): an animated GIF converts its first frame, and its
///     output is named as the Bitmaps view named it. PNG and BMP are claimed by the texture rules as well; Files
///     previews them as textures (<see cref="FilesThumbnailLanes.IsTexture" />), so they convert with the textures.
/// </summary>
/// <remarks>
///     <para>
///         The names come from the Bitmaps view's planner (<see cref="BitmapOutputPathPlanner" />) over the set of
///         names that view's scan listed (<see cref="IsPlannedName" />): every bitmap file of an opened folder,
///         subfolders included, and every bitmap entry of an opened archive and of the archives nested in it, except
///         BMPs. Files that are not converted take part only so that the converted ones keep the names they had there:
///         two files of one stem go into folders that mirror their source folders, and the stem of an authored PNG is
///         never reused, so an output written into the input folder cannot replace it. A GIF, JPEG or TIFF kept as it
///         is by "Do not convert common formats" stays in the set, so names stay the same from one Extract to the next.
///     </para>
///     <para>
///         A BMP leaves the set: Files converts it with the textures, as "name.bmp.png", so no bitmap output can take
///         its name. (The Bitmaps view converted BMPs itself, which is why it reserved them; THPS1's CD.WAD lists both
///         title_h.bmp and title_h.zlb, and the reservation named the ZLB's output title_h_2.png.)
///     </para>
///     <para>
///         The Bitmaps view never read an archive inside an opened folder. Its entries join the set when Files exports
///         one of them, named after the folder that holds the archive, so their mirrored folders follow the source.
///     </para>
/// </remarks>
internal static class FilesBitmapFiles
{
    /// <summary>
    ///     Whether a node is a bitmap file: bitmap media and no texture media, bytes of its own, a loose file or an
    ///     archive entry. A member, a folder and the root of what was opened are not.
    /// </summary>
    /// <param name="node">Any node.</param>
    /// <returns>True for a file the bitmap conversion reads.</returns>
    /// <exception cref="ArgumentNullException">The node is null.</exception>
    internal static bool IsBitmapFile(BrowseNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return (node.Media & BrowseMedia.Bitmap) != 0 && !FilesThumbnailLanes.IsTexture(node.Media) &&
               node.Kind != BrowseNodeKind.Member && node.Origin is SourceEntryOrigin or ArchiveEntryOrigin;
    }

    /// <summary>
    ///     Whether a name joins the set the bitmap outputs are planned over: a name the bitmap rules claim, except a
    ///     BMP, which Files converts with the textures under a name no bitmap output can take.
    /// </summary>
    /// <param name="name">A file or entry name.</param>
    /// <returns>True for RLE, BMR, ZLB, TGA, PNG, JPEG, GIF, TIFF and N64 image names.</returns>
    /// <exception cref="ArgumentNullException">The name is null.</exception>
    internal static bool IsPlannedName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return BitmapFile.IsSupportedExtension(name) && !OrdinalFileName.HasSuffix(name, ".bmp");
    }

    /// <summary>The folder the Bitmaps view named outputs from: the opened folder, or the opened archive's folder.</summary>
    /// <param name="source">The tree's source.</param>
    /// <returns>The folder, or null for a source without physical files.</returns>
    /// <exception cref="ArgumentNullException">The source is null.</exception>
    internal static string? PlanningRoot(IAssetSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return source switch
        {
            FolderAssetSource folder => new Uri(folder.Id).LocalPath,
            ExploreArchiveSource => Path.GetDirectoryName(new Uri(source.Id).LocalPath),
            _ => null
        };
    }

    /// <summary>
    ///     The full path of every loose file of the planned set (<see cref="IsPlannedName" />) the source lists, under
    ///     all its folders, as the Bitmaps view's folder scan listed them. Archives in the folder are not read.
    /// </summary>
    /// <param name="tree">The tree shown.</param>
    /// <returns>The paths; the planner orders them itself.</returns>
    /// <exception cref="ArgumentNullException">The tree is null.</exception>
    /// <remarks>Call on the thread that reads the tree.</remarks>
    internal static IReadOnlyList<string> LooseNames(BrowseTree tree)
    {
        ArgumentNullException.ThrowIfNull(tree);
        List<string> names = [];
        Stack<BrowseNode> pending = new();
        pending.Push(tree.Root);
        while (pending.TryPop(out var level))
        {
            foreach (var child in level.Children)
            {
                if (child.IsFolder)
                {
                    pending.Push(child);
                }
                else if (child.Origin is SourceEntryOrigin loose && IsPlannedName(child.Name) &&
                         BrowseSourceFiles.PhysicalPath(tree.Snapshot.Source, loose) is { } path)
                {
                    names.Add(path);
                }
            }
        }

        return names;
    }

    /// <summary>
    ///     The folder an archive entry's outermost archive lies in when it was opened from the opened folder; null for
    ///     an entry of the archive opened as the source.
    /// </summary>
    /// <param name="file">An archive entry node.</param>
    /// <param name="tree">The tree the node belongs to.</param>
    /// <returns>The folder's full path, or null.</returns>
    /// <exception cref="ArgumentNullException">The node or tree is null.</exception>
    internal static string? OuterArchiveFolder(BrowseNode file, BrowseTree tree)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(tree);
        for (var ancestor = file.Parent; ancestor is not null; ancestor = ancestor.Parent)
        {
            if (ancestor.Origin is SourceEntryOrigin loose)
            {
                return BrowseSourceFiles.PhysicalPath(tree.Snapshot.Source, loose) is { } path
                    ? Path.GetDirectoryName(path)
                    : null;
            }
        }

        return null;
    }

    /// <summary>
    ///     Adds every entry of the planned set (<see cref="IsPlannedName" />) of an entered root archive and of the
    ///     archives its scope opened, as the Bitmaps view's archive scan listed them: such a name is never opened as an
    ///     archive, and any other entry the scope opened is read in turn.
    /// </summary>
    /// <param name="scope">The scope; its lease must be held, which keeps every archive of it open.</param>
    /// <param name="outerFolder">The folder that holds the root archive inside an opened folder, or null.</param>
    /// <param name="names">Receives the entries.</param>
    /// <param name="token">Stops a long walk.</param>
    /// <exception cref="ArgumentNullException">The scope or the list is null.</exception>
    /// <exception cref="OperationCanceledException">The token was canceled.</exception>
    /// <remarks>Safe on any thread: an opened scope does not change.</remarks>
    internal static void AddArchiveNames(ArchiveScope scope, string? outerFolder, List<FilesBitmapName> names,
        CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(names);
        Queue<(IArchiveFileSystem Archive, string Chain)> pending = new();
        pending.Enqueue((scope.Root, string.Empty));
        while (pending.TryDequeue(out var current))
        {
            var entries = current.Archive.Entries;
            for (var ordinal = 0; ordinal < entries.Count; ordinal++)
            {
                if (ordinal % 1024 == 0)
                {
                    token.ThrowIfCancellationRequested();
                }

                var entry = entries[ordinal];
                // The table slots from the root down: the order the Bitmaps view gave entries of one path.
                var chain = current.Chain + ordinal.ToString("x8", CultureInfo.InvariantCulture);
                if (IsPlannedName(entry.Name))
                {
                    names.Add(new FilesBitmapName(entry,
                        Path.Join(outerFolder, current.Archive.DisplayPath + "::" + entry.FullName), chain));
                }
                else if (scope.NestedOf(current.Archive, entry) is { } nested)
                {
                    pending.Enqueue((nested, chain + "/"));
                }
            }
        }
    }

    /// <summary>
    ///     Names every output as the Bitmaps view did: the planner over all the names, with entries that share a
    ///     path kept in table order.
    /// </summary>
    /// <param name="names">Every name of the set, each key once.</param>
    /// <param name="root">The folder outputs are named from (<see cref="PlanningRoot" />), or null.</param>
    /// <returns>The relative PNG path of each key.</returns>
    /// <exception cref="ArgumentNullException">The names are null.</exception>
    internal static Dictionary<object, string> PlanOutputs(IReadOnlyList<FilesBitmapName> names, string? root)
    {
        ArgumentNullException.ThrowIfNull(names);
        var ordered = names.OrderBy(static name => name.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(static name => name.DisplayName, StringComparer.Ordinal)
            .ThenBy(static name => name.Occurrence, StringComparer.Ordinal)
            .ToArray();
        var plans = BitmapOutputPathPlanner.Plan(ordered.Select(static name => name.DisplayName).ToArray(), root);
        Dictionary<object, string> outputs = new(ordered.Length);
        for (var index = 0; index < ordered.Length; index++)
        {
            outputs[ordered[index].Key] = plans[index].RelativePngPath;
        }

        return outputs;
    }
}

/// <summary>One name of the set the bitmap outputs are planned over.</summary>
/// <param name="Key">A loose file's full path, or the archive entry object itself.</param>
/// <param name="DisplayName">The name the Bitmaps view planned with: the full path, or "archive::entry".</param>
/// <param name="Occurrence">An archive entry's table slots from its root archive down; empty for a loose file.</param>
internal sealed record FilesBitmapName(object Key, string DisplayName, string Occurrence);
