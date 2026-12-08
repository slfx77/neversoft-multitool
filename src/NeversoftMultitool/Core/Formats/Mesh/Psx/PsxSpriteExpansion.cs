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
///         view build scales view row 0 by <see cref="RowZeroNumerator" /> / <see cref="RowZeroDenominator" /> and
///         leaves row 1 as it is. In the Neversoft builds that stretch is PixelAspectY / 4096, the global SetResolution
///         derives from the display mode, and row 1 is scaled by PixelAspectX, which the reader requires to be 4096.
///         Apocalypse has no SetResolution and multiplies row 0 by 8/5 in the view build itself.
///     </para>
///     <para>
///         In a view space with Y up and -Z forward, with u = x/(-z), v = y/(-z), du = u(mate) - u(anchor) and dv
///         likewise, the corner is then anchor + w*(c*dv, -s*du, 0)/sqrt((s*du)^2 + dv^2) at the anchor's depth, with
///         s = <see cref="AspectScale" /> and c = <see cref="CornerScale" /> = R11 / (4096 * s). That form holds only
///         when row 1 is left at one, because the handler's middle row is a fixed 4096, so the reader gives no
///         expansion otherwise.
///     </para>
///     <para>
///         The NTSC builds, THPS1 final among them, read (10485, 6553, 4096) from a 512x240 mode, so c = 1.600031 and
///         s = 1.599854. The PAL Spider-Man 2 final (SLES_036.23) reads (10485, 6144, 4096) from 512x256, so
///         c = 1.706543 and s = 1.5. Apocalypse (SLUS_003.73) reads (10485, 8, 5), so c = 1.599884 and s = 1.6.
///     </para>
///     <para>
///         <see cref="CornerScale" /> divides R11 times the denominator by 4096 times the numerator in single
///         precision. With the denominator 4096 the two products are R11 and PixelAspectY times 4096, which single
///         precision holds exactly, so the quotient is bit for bit R11 / PixelAspectY as these builds drew it before
///         the stretch was carried as a ratio. <see cref="AspectScale" /> is likewise PixelAspectY / 4096f.
///     </para>
/// </remarks>
/// <param name="R11">The first diagonal element the sprite handler loads into the rotation matrix.</param>
/// <param name="RowZeroNumerator">
///     The numerator of the stretch the view build gives view row 0: PixelAspectY for a build with SetResolution, 8
///     for Apocalypse.
/// </param>
/// <param name="RowZeroDenominator">The denominator of that stretch: 4096 for a build with SetResolution, 5 for Apocalypse.</param>
internal sealed record PsxSpriteExpansion(int R11, int RowZeroNumerator, int RowZeroDenominator)
{
    /// <summary>Fixed-point one: the handler's middle diagonal.</summary>
    private const int FixedOne = 4096;

    /// <summary>c of the corner rule: R11 / (4096 * s), the horizontal scale of a corner's offset in view space.</summary>
    internal float CornerScale => (float)((long)R11 * RowZeroDenominator) / ((long)FixedOne * RowZeroNumerator);

    /// <summary>s of the corner rule: the stretch the view build gives view X, the numerator over the denominator.</summary>
    internal float AspectScale => (float)RowZeroNumerator / RowZeroDenominator;
}
