# Third-party notices

The scoped notice below supplements the dependency texts under `LICENSES/nuget/`,
the notices contributed by the pinned Shared projects, and the Blender exporter
notice under `src/NeversoftMultitool/BlenderExporter/`. It does not replace their terms.

## Application icon

The project author made the skateboard and wrench icon in
`src/NeversoftMultitool/Assets/AppIcon.png` and `src/NeversoftMultitool/Assets/AppIcon.ico`
entirely from two pieces of royalty-free clip art sourced outside the games.
Both pieces require no attribution.

## Embedded names and short strings

The Windows application and portable CLI embed fourteen lookup tables totaling
about 15.5 MB. They associate checksums and other identifiers with recovered
names, paths and short strings so the application can label assets from game
files supplied by the user. Some entries include fragments of in-game dialogue
or interface text.

- `src/NeversoftMultitool/Core/QbKey/QbKeyNames*.txt` (11 tables) contains names
  from scripts and their inline name registrations, disc filenames, cutscenes,
  archive entries and shipped debug data from Tony Hawk's American Wasteland
  and Proving Ground. Some Project 8 PS3 names were reconstructed from related
  builds and checked against the original checksums. The source of the base
  list was unrecorded when it was added in February 2026.
- `src/NeversoftMultitool/Core/Formats/Texture/ThawTextureNames.txt` maps
  American Wasteland's texture identifiers to source names from its shipped
  texture debug log.
- `src/NeversoftMultitool/Core/Formats/Mesh/N64/N64BundleNames.txt` associates
  Nintendo 64 bundles with filenames from the PlayStation releases by matching
  the mesh identifiers in their contents.
- `src/NeversoftMultitool/Core/Formats/Gob/GobNames.txt` contains Nintendo DS
  GOB and GFC entry names recovered from strings in cartridge binaries and
  content, including filename templates. Candidates were checked against the
  stored checksums.

## Managed dependencies and self-contained runtime

The following MIT-licensed components are used by both the Windows application
and the portable CLI. Their complete texts are copied under `LICENSES/nuget/`
beside the executable, including single-file publishes.

| Component | Version | Texts |
| --- | --- | --- |
| Spectre.Console | 0.57.2 | `spectre.console/0.57.2/LICENSE.md` |
| Spectre.Console.Ansi | 0.57.2 | `spectre.console.ansi/0.57.2/LICENSE.md` |
| System.CommandLine | 2.0.11 | `system.commandline/2.0.11/LICENSE.md` |
| System.IO.Hashing | 10.0.8 | `system.io.hashing/10.0.8/LICENSE.TXT` and `THIRD-PARTY-NOTICES.TXT` |
| Microsoft.NETCore.App runtime, self-contained Windows or Linux delivery | 10.0.12 | `microsoft.netcore.app.runtime.<rid>/10.0.12/LICENSE.TXT` and `THIRD-PARTY-NOTICES.TXT`, for the delivered `win-x64` or `linux-x64` runtime |

The Spectre.Console, Spectre.Console.Ansi and System.CommandLine licenses come from the upstream commits recorded in their NuGet packages.
[Spectre license](https://github.com/spectreconsole/spectre.console/blob/bbbb5729dde27b58deee44f447a788eea46ee451/LICENSE.md) · [CommandLine license](https://github.com/dotnet/dotnet/blob/e2f47b0110ed922f21a1522da67279133ce28f32/src/command-line-api/LICENSE.md)

System.IO.Hashing supplies its third-party notices in its NuGet package. Its MIT license comes from the .NET runtime pack.
Each self-contained publish includes the license and third-party notices from its platform's runtime pack.

The Windows target also uses MIT-licensed System.Numerics.Tensors 9.0.0.
Its package-provided `LICENSE.TXT` and `THIRD-PARTY-NOTICES.TXT` are in
`LICENSES/nuget/system.numerics.tensors/9.0.0/`.

## SixLabors.ImageSharp 3.1.12

The Windows application and the portable CLI use SixLabors.ImageSharp 3.1.12 under the Six Labors Split License,
version 1.0. Its text is copied to `LICENSES/nuget/sixlabors.imagesharp/3.1.12/LICENSE` beside the executable
(SHA-256 `fdb7f24db8a6838eba1477242d2457bf6db2f3682b7cb3a16824e9f2f07936c2`, the package's own file).

Known advisories for 3.1.12. Version 3.2.0 fixes all six. This release stays on 3.1.12 by the owner's decision of
October 11, 2026, confirmed December 8; replacing ImageSharp in this application is planned for January 2027.

| Advisory | Severity | Area |
| --- | --- | --- |
| [GHSA-j3p4-wp97-rph4](https://github.com/SixLabors/ImageSharp/security/advisories/GHSA-j3p4-wp97-rph4) | High | Histogram equalization indexing |
| [GHSA-j9gm-c75j-xc9q](https://github.com/SixLabors/ImageSharp/security/advisories/GHSA-j9gm-c75j-xc9q) | High | TIFF T4 (fax) encoding |
| [GHSA-jjfr-hcj7-qf5w](https://github.com/SixLabors/ImageSharp/security/advisories/GHSA-jjfr-hcj7-qf5w) | High | TIFF T6 (fax) encoding |
| [GHSA-v76p-62qx-wwq2](https://github.com/SixLabors/ImageSharp/security/advisories/GHSA-v76p-62qx-wwq2) | High | TIFF fax decoding |
| [GHSA-gwg2-r3hj-4w44](https://github.com/SixLabors/ImageSharp/security/advisories/GHSA-gwg2-r3hj-4w44) | Moderate | ICC profile allocation |
| [GHSA-wmxv-xphr-5c9g](https://github.com/SixLabors/ImageSharp/security/advisories/GHSA-wmxv-xphr-5c9g) | Moderate | BigTIFF directory loop |

The application never encodes TIFF and never runs histogram equalization, so the two encoding advisories and the
histogram advisory are not reached. It does decode TIFF: the authoring `.tif` files on the Proving Ground and THAW
discs go through ImageSharp's TIFF decoder, one mip level at a time. The TIFF fax decoding, BigTIFF directory and ICC
profile advisories therefore apply to TIFF and image files opened from a disc or folder. Open only files you trust.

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

## three.js (Windows model viewer)

`src/NeversoftMultitool/Assets/three/` holds files of three.js release r170 (the
build names itself revision "170"), copyright (c) 2010-2024 three.js authors, under
the MIT License:

- `three.module.min.js`
- `controls/OrbitControls.js`
- `loaders/GLTFLoader.js`
- `utils/BufferGeometryUtils.js`

The complete license text is `src/NeversoftMultitool/Assets/three/LICENSE`. The
Windows application project marks this folder, the license file included, as
content copied with `Assets/mesh-viewer.html`, which loads these files for the
model preview.

## PS2 GS source replaced in November 2026

Until November 23, 2026 ten files were excluded from the project's 0BSD grant and treated as potentially
derived from PCSX2, whose source headers identify copyright 2002-2026 PCSX2 Dev Team and GPL-3.0-or-later:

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

None of that code remains in the current source. The owner decided on November 23, 2026 to replace it
rather than to settle its terms.

- `Ps2GsVramTables.cs` was regenerated on November 19, 2026: all eight hardware maps are computed from the
  address bits in Sony's GS User's Manual v6.0 (pp. 162-171) and the reviewed Shared `Ps2GsPageMappingBuilder.cs`
  and `Ps2Gs16Addressing.cs`. `Ps2GsIndexedTransfer.cs` composes PSMT4 and PSMT8 addresses from those maps.
- The three other graphics-memory files were replaced on November 23, 2026 by `Ps2GsVram.cs`,
  `Ps2GsPixelAddress.cs` and `Ps2GsPixelPacking.cs`.
- The six interpreter files were replaced on November 23, 2026 by twenty files:
  `GsGifInterpreter.cs`, `GsReplayState.cs`, `GsReplayAudit.cs`, `GsGifPacketReader.cs`,
  `GsRegisterWriter.cs`, `GsPrimitiveAssembler.cs`, `GsRasterizer.cs`, `GsPixelPipeline.cs`,
  `GsTextureSampler.cs`, `GsAlphaTest.cs`, `GsAlphaBlend.cs`, `GsTextureStore.cs`,
  `GsImageTransferReceiver.cs`, `GsDisplayOutput.cs`, `GsMaterialTally.cs`, `GsMissingTextureTally.cs`,
  `GsAlphaFailureTally.cs`, `GsDrawPass.cs`, `GsRegisters.cs` and `GsInterpreterTypes.cs`.

How the replacements of November 23 were written: a reader described the observable behaviour of the old
files in prose, without code. Authors who never opened the old files wrote the new ones from those
descriptions, from Sony's GS User's Manual v6.0 and from the existing tests; one reviewer per part and an
integrator read the result, also without the old files. One exposure is recorded: the session that wrote the
shared declarations saw one line of the old interpreter, the one that formats the label of an unnamed
register, and the new code uses a different label. The working descriptions and interface contract were
retained locally. This notice and commit `0a71c71f` retain the method, exposure and source boundary in the
repository. That revision built without errors. Its focused GS dump and PS2 texture tests recorded
317 passed, 0 failed, and 33 skipped.

The replacement files are covered by the project's 0BSD grant like the rest of the source. Six of them were
edited again on December 3, 2026 after PCSX2's source was read; see "Emulator source read in December 2026". The earlier
files remain in the repository's history up to commit `84c4fd4d`; the earlier notice applies to those
revisions and to any binary built from them. The local stable tag `v1.3.4` points to `d5e6ddae`,
which predates the replacement.

NMT still reads PCSX2's `.gs` dump format to replay captures in its validation tools. Reading that file
format includes no PCSX2 code.

This section records how the code was made. It is not legal advice and does not by itself qualify a
distribution.

## PS2 GS framebuffer cache replacement in December 2026

`GsFramebufferStore.cs` replaces `GsRenderTargetCache.cs`, whose implementation origin remained
unresolved in the ownership review. The replacement author worked from a description of the cache's
observable behavior and NMT's existing callers and tests, without reading the prior implementation
or PCSX2 source. A standalone component check matched the previous NMT binary on 12 deterministic
scenes covering surface reads, scanout alpha, and framebuffer sampling. The new file carries the
project's 0BSD license. Application build and retail capture verification are pending.

## Emulator source read in December 2026

While writing the changes below, the development sessions read source code of six emulators to learn how
the consoles' hardware behaves and how its registers and formats are laid out. The records of that work name
the files that were read and record no copied code. The emulators are named here so that the reading is
public; this is not a statement that NMT contains their code. The owner chose on December 15, 2026 to keep
the changes and name every emulator. They had entered the repository in commit `969ea878` on December 10, 2026.

| Project | License | Read for |
| --- | --- | --- |
| [xenia](https://github.com/xenia-project/xenia) | BSD-3-Clause | Xbox 360 image row pitch (`XenImgFile.cs`), packed mip levels (`XenosPackedMipChain.cs`), and the Proving Ground Xbox 360 park scenes, texture animation and their Blender scripts. Files read include `texture_util.cc`, `texture_info.cc`, `ucode.h` and the shader translators. |
| [melonDS](https://github.com/melonDS-emu/melonDS) | GPL-3.0 | Nintendo DS polygon order (`NdsPolygonMetadata.cs`) and the Downhill Jam construction barrels' ground placement (`NdsEntityPlacer.cs`, `NdsCollisionGroundTree.cs`). Files read: `GPU3D.cpp`, `GPU3D_Soft.cpp`. |
| [PPSSPP](https://github.com/hrydgard/ppsspp) | GPL-2.0-or-later | PSP texture level selection (`PspGeMipChainExport.cs`, `PspGeMaterialRenderMetadata.cs`) and the Project 8 PSP selector portraits. Files read include `ge_constants.h`, `GPUState.h` and `Software/Sampler.cpp`. |
| [Dolphin](https://github.com/dolphin-emu/dolphin) | GPL-2.0-or-later | Downhill Jam Wii materials (`NgcWiiGxProgram.cs`, `wii_gx_four_layer.py`), read shortly before the Wii course scenes were edited. Files read include `BPMemory.h`, `PixelShaderGen.cpp`, `XFMemory.h`, `VertexLoader_Normal.cpp`, the texture decoder and `Software/Tev.cpp`. |
| [RPCS3](https://github.com/RPCS3/rpcs3) | GPL-2.0 | Project 8 PS3 park and Training scenes (`P8Ps3Park*.cs`, `P8Ps3Training*.cs`) and a skin alpha test in the Blender scripts. Files read include `gcm_enums.h`, `rsx_methods.h`, `RSXFragmentProgram.h` and `RSXTexture.cpp`. |
| [PCSX2](https://github.com/PCSX2/pcsx2) | GPL-3.0-or-later | The opcode tables in `VUops.cpp`, used to disassemble American Wasteland's own shadow program (`Ps2ShadowPacket.cs`, `Ps2ShadowRecord.cs`), and the graphics change described next. |

The PlayStation 2 graphics change was written on December 3, 2026 after reading PCSX2's
`GSDrawScanline.cpp`, `GSRendererSW.cpp`, `GSScanline.cpp` and `GSState.cpp`. It makes the replay of graphics
captures follow the console's destination alpha test, color clamp, per-pixel blending switch and dither order,
and it changes the destination alpha test on 24-bit frames in the American Wasteland worldzone view. Six of the
files it edits are among the November replacements above: `GsAlphaBlend.cs`, `GsAlphaTest.cs`,
`GsGifInterpreter.cs`, `GsGifPacketReader.cs`, `GsPixelPipeline.cs` and `GsRegisters.cs`. Their authors had not
read PCSX2's source in November; this later change was made after reading it.

The format notes under `docs/` link further files of these projects beside the findings they support.
