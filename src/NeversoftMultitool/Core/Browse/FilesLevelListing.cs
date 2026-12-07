// SPDX-License-Identifier: 0BSD

using Slfx77.Multitool.Core.Browsing;

namespace NeversoftMultitool.Core.Browse;

/// <summary>Everything one level shows, computed together off the UI thread.</summary>
/// <param name="Level">The level shown.</param>
/// <param name="IncludeSubfolders">Whether files of subfolders are listed.</param>
/// <param name="Nodes">The rows in display order.</param>
/// <param name="Folders">Each row's folder relative to the level, in row order.</param>
/// <param name="Options">The type filter census of the rows.</param>
/// <param name="HasSubfolder">Whether the level has a folder child, which shows the Include subfolders check box.</param>
internal sealed record FilesLevelListing(
    BrowseNode Level,
    bool IncludeSubfolders,
    IReadOnlyList<BrowseNode> Nodes,
    IReadOnlyList<string> Folders,
    IReadOnlyList<BrowserTypeFilterOption> Options,
    bool HasSubfolder);
