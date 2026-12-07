// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Formats.Mesh.Psx;

/// <summary>
///     The constants with which one PlayStation build expands sprite corners (vertex type 0x10) in screen space, read
///     from its executable by <see cref="PsxSpriteExpansionReader" />.
/// </summary>
/// <remarks>
///     <para>
///         The sprite handler of BlockVertices loads the rotation matrix diag(R11, 4096, 4096), clears the screen
///         offset and projects each corner's offset (w*px, w*py) at its anchor's depth, where (px, py) is the unit
///         perpendicular of the anchor-to-mate line in screen pixels and w the corner's signed half-width. The camera's
///         view build scales view row 0 by <see cref="PixelAspectY" /> and row 1 by <see cref="PixelAspectX" />, the
///         two globals SetResolution derives from the display mode.
///     </para>
///     <para>
///         In a view space with Y up and -Z forward, with u = x/(-z), v = y/(-z), du = u(mate) - u(anchor) and dv
///         likewise, the corner is then anchor + w*(c*dv, -s*du, 0)/sqrt((s*du)^2 + dv^2) at the anchor's depth, with
///         c = <see cref="CornerScale" /> and s = <see cref="AspectScale" />. That form holds only when
///         <see cref="PixelAspectX" /> is 4096, because the handler's middle row is a fixed 4096, so the reader gives
///         no expansion otherwise.
///     </para>
///     <para>
///         The NTSC builds read (10485, 4096, 6553) from a 512x240 mode, so c = 1.600031 and s = 1.599854. The PAL
///         Spider-Man 2 final (SLES_036.23) reads (10485, 4096, 6144) from 512x256, so c = 1.706543 and s = 1.5.
///     </para>
/// </remarks>
/// <param name="R11">The first diagonal element the sprite handler loads into the rotation matrix.</param>
/// <param name="PixelAspectX">The global SetResolution writes for view row 1; 4096 for every expansion read.</param>
/// <param name="PixelAspectY">The global SetResolution writes for view row 0.</param>
internal sealed record PsxSpriteExpansion(int R11, int PixelAspectX, int PixelAspectY)
{
    /// <summary>c of the corner rule: R11 / PixelAspectY, the horizontal scale of a corner's offset in view space.</summary>
    internal float CornerScale => (float)R11 / PixelAspectY;

    /// <summary>s of the corner rule: PixelAspectY / 4096, the stretch the view build gives view X.</summary>
    internal float AspectScale => PixelAspectY / 4096f;
}
