// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.DiscImage;
using Slfx77.Multitool.Core.Assets;

namespace NeversoftMultitool.Core.Browse;

/// <summary>
///     The physical files behind entries the opened source lists: a loose file of a folder source, or the one file
///     opened as the source when it is no archive the archive filesystem reads.
/// </summary>
internal static class BrowseSourceFiles
{
    /// <summary>The physical path of an entry the source lists.</summary>
    /// <param name="source">The tree's source.</param>
    /// <param name="entry">The entry's origin.</param>
    /// <returns>The full path, or null for a source without physical files.</returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    public static string? PhysicalPath(IAssetSource source, SourceEntryOrigin entry)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(entry);
        return source switch
        {
            FolderAssetSource folder => Path.Combine(new Uri(folder.Id).LocalPath,
                entry.Reference.Path.Replace('/', Path.DirectorySeparatorChar)),
            // A file opened as the source lists itself as its one entry.
            ExploreArchiveSource => new Uri(source.Id).LocalPath,
            _ => null
        };
    }

    /// <summary>
    ///     Whether a physical file is a disc image (ISO, CUE, GDI, or IMG beside its CCD). Those have their own sector
    ///     reader, which Archive Extractor uses and Files does not list yet. Reads a few bytes: call it on a worker.
    /// </summary>
    /// <param name="fullPath">The file's full path.</param>
    /// <returns>True for a disc image this tool can read.</returns>
    /// <exception cref="ArgumentNullException">The path is null.</exception>
    public static bool IsDiscImage(string fullPath)
    {
        ArgumentNullException.ThrowIfNull(fullPath);
        return DiscImageArchive.IsDiscImage(fullPath);
    }
}
