// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Formats.Mesh.Psx;

/// <summary>
///     The three signed 16-bit angles of a PSX object record, at +16, +18 and +20 (the item's <c>Angles.vx</c>,
///     <c>vy</c> and <c>vz</c> in the THPS2 prototype).
/// </summary>
/// <param name="X">The angle at +16.</param>
/// <param name="Y">The angle at +18.</param>
/// <param name="Z">The angle at +20.</param>
internal readonly record struct PsxItemAngles(short X, short Y, short Z)
{
    /// <summary>
    ///     Whether all three are zero. The item renderer tests the word at +16 and the halfword at +20, and draws an
    ///     item through the block path, the only path that expands sprite corners, only when both are zero and item
    ///     flag 0x200 is clear (Spider-Man final 0x80076DCC-0x80076DE4).
    /// </summary>
    internal bool IsZero => X == 0 && Y == 0 && Z == 0;
}
