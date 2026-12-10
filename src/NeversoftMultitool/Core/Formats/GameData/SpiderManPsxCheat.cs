// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Formats.GameData;

/// <summary>One row of a Spider-Man PlayStation cheat table.</summary>
/// <param name="Index">The row's position, which the game passes to its cheat routine.</param>
/// <param name="Code">The word typed on the cheat screen.</param>
/// <param name="Effect">The text the game shows for the cheat; empty when the row names none.</param>
internal sealed record SpiderManPsxCheat(int Index, string Code, string Effect);
