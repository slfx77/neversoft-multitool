// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     The CPU reference for M3d_PreprocessWibblyTextures: the whole texels one wibbled face's four corners hold at an
///     XblanksNow.
/// </summary>
/// <remarks>
///     <para>
///         Every executable on hand runs the same arithmetic (THPS2 prototype 0x80097858 and its equivalents):
///         <c>uScroll = (int)(XblanksNow * uVel) &gt;&gt; 4</c> and <c>vScroll</c> alike, <c>BasePhase =
///         (int)(XblanksNow * Frequency) &gt;&gt; 10</c>, both from the low 32 bits of the product. Corner <c>k</c> is
///         <c>(base &lt;&lt; 8) + scroll + wave</c> in 1/256 texel, where the wave of a byte with amplitude <c>A</c>
///         (high nibble) and phase <c>p</c> (low nibble) is 0 for <c>A = 0</c> and otherwise
///         <c>(S[(BasePhase + 4p) &amp; 63] * A) &gt;&gt; 4</c>, S being the 64 samples of rcossin_tbl the routine's
///         table is built from. While the four corners disagree on bit 16, the tile (texture-window side in 1/256
///         texel) is added to all four; the builds with the cap stop after 16 additions. Each corner then keeps
///         <c>(x &amp; 0xFF00) &gt;&gt; 8</c>.
///     </para>
///     <para>
///         Without the cap a face whose corners never come to agree keeps the engine in the loop for good. The
///         additions repeat after at most 512 steps (the tile is a multiple of 8 texels), so the evaluator stops there
///         and reports that the face has no picture; a tile of 0 never changes the corners and is reported at once.
///         Admission refuses such faces beforehand (<see cref="MayNeverSettle" />).
///     </para>
///     <para>
///         The tile is the engine's <c>((-(w &amp; 0x1F)) &lt;&lt; 11) &amp; 0xF800</c> (and the V form) of the face
///         texture word w, which every build reads (face +0x1C, Apocalypse +0x20). This evaluator takes it from the
///         texture's size instead (<see cref="PsxRestTextureWibble.TileSize" />), through the texture window
///         Spool_LoadTexturesToVRAM gives a texture of that size in the THPS2 prototype (decomp SPOOL.cpp:983-989); for
///         sides of 8 to 256 texels the two agree. That rule, and the VRAM alignment that makes the window repeat the
///         texture, were read in the THPS2 prototype only and are applied to every build.
///     </para>
/// </remarks>
internal static class PsxTextureWibbleClock
{
    /// <summary>The corners of a wibble face record.</summary>
    internal const int CornerCount = 4;

    private const int TileWrapCap = 16;
    private const int TileWrapPeriod = 512;
    private const int SampleMask = 63;
    private const int AmplitudeShift = 4;
    private const int ScrollShift = 4;
    private const int PhaseShift = 10;
    private const int TexelShift = 8;
    private const int TileBit = 0x10000;

    /// <summary>The high nibble of each of the four packed corner bytes: their sine amplitudes.</summary>
    private const uint AmplitudeNibbles = 0xF0F0F0F0;

    /// <summary>The rcossin_tbl sine at each 64th of a turn (4096 is one), the same in every executable on hand.</summary>
    private static readonly short[] Sine =
    [
        0, 401, 799, 1189, 1567, 1931, 2276, 2598, 2896, 3166, 3406, 3612, 3784, 3920, 4017, 4076,
        4096, 4076, 4017, 3920, 3784, 3612, 3406, 3166, 2896, 2598, 2276, 1931, 1567, 1189, 799, 401,
        0, -401, -799, -1189, -1567, -1931, -2276, -2598, -2896, -3166, -3406, -3612, -3784, -3920, -4017, -4076,
        -4096, -4076, -4017, -3920, -3784, -3612, -3406, -3166, -2896, -2598, -2276, -1931, -1567, -1189, -799, -401
    ];

    /// <summary>Evaluates one face's four corners at an XblanksNow.</summary>
    /// <param name="face">The face's record.</param>
    /// <param name="xblanksNow">The latched vertical-blank counter.</param>
    /// <param name="capsTileWrap">Whether the build stops each tile-wrap loop after 16 additions.</param>
    /// <param name="uTexels">Receives the four whole U texels, 0 to 255.</param>
    /// <param name="vTexels">Receives the four whole V texels, 0 to 255.</param>
    /// <returns>False when an uncapped wrap never ends, where the game would hang; the texels are then unchanged.</returns>
    internal static bool Evaluate(in PsxTextureWibbleFace face, uint xblanksNow, bool capsTileWrap, Span<int> uTexels,
        Span<int> vTexels)
    {
        if (uTexels.Length < CornerCount || vTexels.Length < CornerCount)
        {
            throw new ArgumentException("A wibble face writes four corners.");
        }

        var uScroll = LowProduct(xblanksNow, face.UVelocity) >> ScrollShift;
        var vScroll = LowProduct(xblanksNow, face.VVelocity) >> ScrollShift;
        var basePhase = LowProduct(xblanksNow, face.Frequency) >> PhaseShift;
        Span<int> u = stackalloc int[CornerCount];
        Span<int> v = stackalloc int[CornerCount];
        for (var corner = 0; corner < CornerCount; corner++)
        {
            u[corner] = (PsxTextureWibbleFace.Corner(face.UBases, corner) << TexelShift) + uScroll +
                        Wave(PsxTextureWibbleFace.Corner(face.UWaves, corner), basePhase);
            v[corner] = (PsxTextureWibbleFace.Corner(face.VBases, corner) << TexelShift) + vScroll +
                        Wave(PsxTextureWibbleFace.Corner(face.VWaves, corner), basePhase);
        }

        if (!Wrap(u, face.TileWidth << TexelShift, capsTileWrap) || !Wrap(v, face.TileHeight << TexelShift, capsTileWrap))
        {
            return false;
        }

        for (var corner = 0; corner < CornerCount; corner++)
        {
            uTexels[corner] = (u[corner] & 0xFF00) >> TexelShift;
            vTexels[corner] = (v[corner] & 0xFF00) >> TexelShift;
        }

        return true;
    }

    /// <summary>
    ///     Whether the uncapped tile wrap could loop for good on a face: an axis whose tile is 0 (a 256-texel window)
    ///     and whose corners scroll or carry a sine can straddle bit 16 at some XblanksNow, and adding 0 never ends
    ///     the loop. An axis that neither scrolls nor waves stays on its base texels, which never straddle.
    /// </summary>
    /// <param name="face">The face's record.</param>
    /// <returns>Whether the face could hang a build without the cap.</returns>
    internal static bool MayNeverSettle(in PsxTextureWibbleFace face) =>
        (face.TileWidth == 0 && Moves(face.UVelocity, face.UWaves)) ||
        (face.TileHeight == 0 && Moves(face.VVelocity, face.VWaves));

    /// <summary>uWibble or vWibble: one corner's sine offset in 1/256 texel.</summary>
    /// <param name="amplitudePhase">The corner's amplitude (high nibble) and phase (low nibble).</param>
    /// <param name="basePhase">The item's base phase at this XblanksNow.</param>
    /// <returns>The offset.</returns>
    internal static int Wave(byte amplitudePhase, int basePhase)
    {
        var amplitude = amplitudePhase >> AmplitudeShift;
        if (amplitude == 0)
        {
            return 0;
        }

        return (Sine[(basePhase + (amplitudePhase & 0x0F) * 4) & SampleMask] * amplitude) >> AmplitudeShift;
    }

    /// <summary>Whether an axis scrolls or any of its four corners has a non-zero amplitude nibble.</summary>
    private static bool Moves(short velocity, uint waves) => velocity != 0 || (waves & AmplitudeNibbles) != 0;

    /// <summary>The low 32 bits of an unsigned counter times a signed factor, read as signed, as <c>mult</c>/<c>mflo</c> leave them.</summary>
    private static int LowProduct(uint counter, int factor) => unchecked((int)(counter * (uint)factor));

    /// <summary>Adds the tile to all four corners while they disagree on bit 16.</summary>
    /// <returns>False when an uncapped loop would never end.</returns>
    private static bool Wrap(Span<int> corners, int tile, bool capped)
    {
        var limit = capped ? TileWrapCap : TileWrapPeriod;
        for (var count = 0; Straddles(corners); count++)
        {
            if (count == limit)
            {
                return capped;
            }

            if (tile == 0 && !capped)
            {
                return false;
            }

            for (var corner = 0; corner < CornerCount; corner++)
            {
                corners[corner] = unchecked(corners[corner] + tile);
            }
        }

        return true;
    }

    private static bool Straddles(ReadOnlySpan<int> corners)
    {
        var all = corners[0] & corners[1] & corners[2] & corners[3];
        var any = corners[0] | corners[1] | corners[2] | corners[3];
        return ((all ^ any) & TileBit) != 0;
    }
}
