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
