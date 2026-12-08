// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Formats.Mesh.Psx;

/// <summary>
///     The six ways the PlayStation executables on hand run M3d_PreprocessPulsingColours and
///     M3d_PreprocessWibblyTextures. Every variant shares the same sine table, scroll and phase shifts, tile
///     arithmetic and pulse walk; they differ only in the load-time wibble gate, the 16-step cap on the tile wrap,
///     the return on region 255 and the Xblanks step.
/// </summary>
/// <remarks>
///     <see cref="PsxSurfaceEffectProfile.Variant" /> maps the facts read from an executable onto these values, and
///     gives none for a combination no executable on hand has. The display rate is read apart from the variant
///     (<see cref="PsxSurfaceEffectProfile.PalVideo" />).
/// </remarks>
internal enum PsxSurfaceEffectVariant
{
    /// <summary>
    ///     V1: no load-time gate, an unbounded tile wrap, a return on region -1 only, one Xblank per vertical blank:
    ///     Apocalypse, THPS1 1999-1-4 and SLUS_008.60, and the Spider-Man engine of the 2000-2-4 demo (HARNESS.EXE,
    ///     which sets a 50 Hz PAL display).
    /// </summary>
    NoGate = 1,

    /// <summary>V2: V1 with the tile wrap stopped after 16 additions: Spider-Man 1999-12-15.</summary>
    NoGateCapped = 2,

    /// <summary>
    ///     V3: gate 6 and the 16-step cap: THPS2 2000-3-29 and 2000-6-2, Spider-Man 2000-4-29, 2000-6-12 and
    ///     SLUS_008.75, and Spider-Man 2 2001-8-13 and 2001-9-28.
    /// </summary>
    GateSix = 3,

    /// <summary>
    ///     V4: V3 stepped by 307/256 Xblanks per vertical blank, the PAL design's clock: Spider-Man 2 2001-8-15
    ///     (SLES_036.23). The image on hand asks for PAL but its GetVideoMode returns 0, so it drives NTSC timing,
    ///     71.9 Xblanks a second; whether the retail disc carries the same getter was not read.
    /// </summary>
    GateSixPalClock = 4,

    /// <summary>V5: gate 2 and the 16-step cap: the THPS2 2000-5-9 demo.</summary>
    GateTwo = 5,

    /// <summary>V6: V5 with both routines returning on region 255: THPS2 SLUS_010.66, THPS3 and THPS4.</summary>
    GateTwoRegion255 = 6
}
