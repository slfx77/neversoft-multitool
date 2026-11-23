# Third-party notices

The scoped notice below supplements the dependency texts under `LICENSES/nuget/`,
the notices contributed by the pinned Shared projects, and the Blender exporter
notice under `src/NeversoftMultitool/BlenderExporter/`. It does not replace their terms.

## FFmpeg-derived PS1 MDEC inverse transform

The `Idct` and `Idct1D` routines in
`src/NeversoftMultitool/Core/Formats/Video/MdecDecoder.cs` and their `W1` through `W7`,
`RowShift` and `ColShift` constants in `MdecTables.cs` adapt FFmpeg's `simple_idct`.
These portions are copyright (c) 2001 Michael Niedermayer <michaelni@gmx.at> and are
licensed under the GNU Lesser General Public License, version 2.1 or (at your option)
any later version. The complete license is in `LICENSES/LGPL-2.1-or-later.txt`.
The surrounding application code retains its existing terms; this attribution does
not assign the IDCT's license to unrelated decoder sections or tables.

The C# adaptation was first recorded on February 20, 2026 in commit
`1447a7958b7dade3959aefb31acd44c112683d55`. Its original comments identified FFmpeg
and LGPL but did not record the imported upstream revision, which remains unknown.
The constants were separated into `MdecTables.cs` on February 28, 2026.

The official [FFmpeg n0.8 `libavcodec/simple_idct.c`](https://github.com/FFmpeg/FFmpeg/blob/n0.8/libavcodec/simple_idct.c)
is a comparison reference, not a claim that this exact revision was imported.
The upstream header credits Michael Niedermayer and notes ancestry from Aaron
Holtzman's commented C implementation in mpeg2dec's `idct_mmx.c`. The local adaptation
uses C# `int` arrays, unifies the row and column passes, omits the upstream DC
shortcut, and uses a column rounding bias of 524288 rather than that reference's
524256. The attribution was clarified on October 24, 2026 without changing those
routines or constants.

This adapted implementation is compiled into the NMT executable and is used by STR
preview, poster generation and conversion. Modifying it requires rebuilding NMT;
replacing a separately installed FFmpeg executable does not replace this code.
The source repository's `docs/framework-build-candidate.md`, under "Rebuilding
binaries containing the adapted MDEC code", describes the source and rebuild inputs
that a binary distribution must identify. Source availability in the repository
and this notice do not qualify a particular binary/source delivery or complete
licensing acceptance.

## PS2 GS source provenance under review

The following ten files are excluded from the project's 0BSD grant and are
conservatively treated as potentially derived from PCSX2:

- `src/NeversoftMultitool/Core/Formats/Texture/Ps2/Ps2GsVram.cs`
- `src/NeversoftMultitool/Core/Formats/Texture/Ps2/Ps2GsVram.PixelFormats.cs`
- `src/NeversoftMultitool/Core/Formats/Texture/Ps2/Ps2GsVram.WritePixel.cs`
- `src/NeversoftMultitool/Core/Formats/Texture/Ps2/Ps2GsVramTables.cs`
- `src/NeversoftMultitool/Core/Formats/GsDump/GsGifInterpreter.cs`
- `src/NeversoftMultitool/Core/Formats/GsDump/GsGifInterpreter.State.cs`
- `src/NeversoftMultitool/Core/Formats/GsDump/GsGifInterpreter.Vertex.cs`
- `src/NeversoftMultitool/Core/Formats/GsDump/GsGifInterpreter.TextureResolve.cs`
- `src/NeversoftMultitool/Core/Formats/GsDump/GsGifInterpreter.PixelPipeline.cs`
- `src/NeversoftMultitool/Core/Formats/GsDump/GsGifInterpreter.Present.cs`

The retained PCSX2 reference headers identify copyright 2002-2026 PCSX2 Dev Team
and GPL-3.0-or-later; see the upstream
[GS register source](https://github.com/PCSX2/pcsx2/blob/master/pcsx2/GS/GSRegs.h)
and [GPL version 3 text](https://github.com/PCSX2/pcsx2/blob/master/COPYING.GPLv3).
These are identified comparison sources, not a claim that this exact upstream
revision was imported. Existing source references and historical attributions
remain. The local lineage also includes earlier THUG-attributed VRAM code;
assuming PCSX2 derivation does not establish the terms of every historical input.

The November 13-14, 2026 review retained source comparisons and three recovered
agent notes documenting PCSX2-guided cache, depth and Z-swizzle changes. The owner
recalled that the implementation may have come from PCSX2. The exact imported
revision and copying extent remain unknown, and the original creation transcripts
were not found in the targeted locations. This conservative exclusion does not
assert independent authorship or assign a new license to these files or the
application. The review is recorded in the Foundation's
`docs/owned-source-licensing.md` under "PS2 upload mapping transfer" and the
November 13-14 follow-ups.

These files are compiled into NMT, rather than supplied as a separate tool. This
notice does not establish permission to distribute a combined binary. A delivery
must resolve the applicable terms, combined-work/dependency compatibility,
attribution and license-text requirements, and access to matching source and
build inputs before it is qualified. Existing reviewed owned-source grants and
unrelated component notices are unchanged.

On November 19, 2026, the replacement for `Ps2GsVramTables.cs` generated all
eight hardware maps from the address bits documented in the reviewed Shared
`Ps2GsPageMappingBuilder.cs` and `Ps2Gs16Addressing.cs` and the CT16S diagram
in Sony's GS User's Manual v6.0, p. 165. An isolated build against NMT's pinned
Shared binaries passed all 86 hardware-map, VRAM, odd-pixel and texture-swizzle
cases. The ten-file exclusion above still applies. Revising the table file's
entry requires a provenance decision on the replacement. The other nine files
retain their separate VRAM and interpreter provenance questions.

PSMT4 and PSMT8 texture reads and uploads now use `Ps2GsIndexedTransfer.cs`.
It composes a block-relative word address and a byte or nibble lane from those
maps using the page geometry and buffer-origin rules in Sony's GS User's Manual
v6.0, pp. 162–171. The historical methods were in `Ps2GsVram.cs` and
`Ps2GsVram.PixelFormats.cs`. The remaining color, depth and interpreter code
in the listed files stays under the existing review.
