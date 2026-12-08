// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Formats.Mesh.Psx;

/// <summary>
///     How one PlayStation executable runs colour pulses and texture wibbles, read from its code by
///     <see cref="PsxSurfaceEffectReader" />. The wibble gate is read separately
///     (<see cref="PsxEngineProfile.WibbleSineGate" />); <see cref="Variant" /> combines the two.
/// </summary>
/// <param name="CapsTileWrap">
///     Whether each tile-wrap loop of the wibble routine stops after 16 additions (two <c>slti n,16</c> tests).
/// </param>
/// <param name="ReturnsOnRegion255">
///     Whether both routines return at once for region 255 (<c>addiu v0,zero,255; beq a0,v0,exit</c> at their
///     entry).
/// </param>
/// <param name="XblankStep">
///     How far the counter the render setup latches moves per call of the code that writes it, in 256ths of an
///     Xblank: 256 for a plain <c>Xblanks += 1</c>, and the accumulator's step where Xblanks is <c>acc &gt;&gt; 8</c>
///     (256 in the Spider-Man 2 NTSC prototype, 307 in SLES_036.23).
/// </param>
/// <param name="Accumulates">
///     Whether Xblanks is the top 24 bits of a 32-bit accumulator, which wraps at 2^24 Xblanks, rather than a
///     32-bit counter.
/// </param>
/// <param name="PalVideo">
///     Whether the code sets a PAL display (<see cref="PsxVideoModeReader" />): SetVideoMode(1) with a GetVideoMode
///     that reads it. Only HARNESS.EXE of the Spider-Man 2000-2-4 demo does among the executables on hand.
/// </param>
/// <param name="PulsesItems">
///     Whether the render setup also passes the items region to the pulse routine (four pulse calls rather than
///     three).
/// </param>
/// <param name="WibblesItems">
///     Whether the render setup also passes the items region to the wibble routine (two wibble calls after the
///     pulses rather than one).
/// </param>
/// <param name="LightsColourTableEntries">
///     Whether ProcessPolys draws an engine-lit Gouraud corner as its current colour-table entry times the light stored
///     for its normal, read from the helper that loads the entry; every executable on hand but Apocalypse's.
/// </param>
internal sealed record PsxSurfaceEffectProfile(
    bool CapsTileWrap,
    bool ReturnsOnRegion255,
    int XblankStep,
    bool Accumulates,
    bool PalVideo,
    bool PulsesItems,
    bool WibblesItems,
    bool LightsColourTableEntries)
{
    /// <summary>One whole Xblank per vertical blank, in the accumulator's 256ths.</summary>
    internal const int WholeXblank = 256;

    /// <summary>The Spider-Man 2 SLES_036.23 step: 307/256 Xblanks per vertical blank.</summary>
    internal const int PalXblankStep = 307;

    /// <summary>
    ///     The vertical blanks per second of the display the code sets: 50 for PAL, 60000/1001 for NTSC.
    /// </summary>
    /// <remarks>
    ///     These are the interlaced field rates, taken as given. The display's interlace bit and line count were not
    ///     read; the builds' 512x240 and 512x256 buffers suggest non-interlaced output, which PlayStation hardware
    ///     documentation (not checked here) puts at about 59.83 and 49.76 Hz, 0.2% and 0.5% slower.
    /// </remarks>
    internal double VblanksPerSecond => PalVideo ? 50.0 : 60000.0 / 1001.0;

    /// <summary>The vertical-blank clock these facts describe.</summary>
    internal PsxVblankClock Clock => new(VblanksPerSecond, XblankStep, Accumulates);

    /// <summary>
    ///     The variant an executable with these facts and this load-time gate runs, or null for a combination that no
    ///     executable on hand has. The video mode is not part of it: it sets only the clock's rate.
    /// </summary>
    /// <param name="wibbleSineGate">The executable's <see cref="PsxEngineProfile.WibbleSineGate" />.</param>
    /// <returns>The variant, or null.</returns>
    internal PsxSurfaceEffectVariant? Variant(int? wibbleSineGate) =>
        (wibbleSineGate, CapsTileWrap, ReturnsOnRegion255, XblankStep) switch
        {
            (null, false, false, WholeXblank) => PsxSurfaceEffectVariant.NoGate,
            (null, true, false, WholeXblank) => PsxSurfaceEffectVariant.NoGateCapped,
            (6, true, false, WholeXblank) => PsxSurfaceEffectVariant.GateSix,
            (6, true, false, PalXblankStep) => PsxSurfaceEffectVariant.GateSixPalClock,
            (2, true, false, WholeXblank) => PsxSurfaceEffectVariant.GateTwo,
            (2, true, true, WholeXblank) => PsxSurfaceEffectVariant.GateTwoRegion255,
            _ => null
        };
}
