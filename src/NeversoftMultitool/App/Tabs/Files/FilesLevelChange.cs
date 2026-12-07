// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Browse;

namespace NeversoftMultitool;

/// <summary>The level Files shows after entering a level or going up, and the row to select there.</summary>
/// <param name="Level">The level now shown.</param>
/// <param name="Select">The level just left after Up, selected and scrolled into view; null after entering.</param>
internal readonly record struct FilesLevelChange(BrowseNode Level, BrowseNode? Select);
