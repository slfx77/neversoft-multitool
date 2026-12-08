// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Browse;

namespace NeversoftMultitool;

/// <summary>The level Files shows after entering a level or going up, and the row to select there.</summary>
/// <param name="Level">The level now shown.</param>
/// <param name="Select">
///     The row selected and scrolled into view: the level just left after Up, or the file picked in the tree; null
///     after entering from the gallery.
/// </param>
internal readonly record struct FilesLevelChange(BrowseNode Level, BrowseNode? Select);
