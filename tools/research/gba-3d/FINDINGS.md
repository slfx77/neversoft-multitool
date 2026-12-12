# Vicarious Visions GBA engine — investigation record

Status: **the headline questions are answered and shipped.** Level appearance is
pre-baked tile art, while skating physics uses a separate parametric 3D collision
surface. THPS2's morph-target skater and Downhill Jam's posed rigid-part rider
meshes are also extractable; those are real 3D models even though the isometric
level art is not a polygon render. Images, music, level art and supported collision/model
exports are pinned by corpus tests. What remains open is listed under "Next steps".

Reusable tools: `tools/reverse-engineering/gba/gba_disasm.py` (ARM/THUMB Capstone)
and the vendored emulator at `tools/vendor/bizhawk/` (dynamic analysis; see its
README for the Lua patterns).

Most throwaway probes lived in `TestOutput/gba-probe/` (gitignored) and were
deleted once their conclusions were implemented and pinned by C# tests, per
`tools/README.md`. The focused scripts retained under `tools/research/gba-3d/`
are reproducibility aids; filenames mentioned only in older dated sections may
be historical and no longer exist. Everything load-bearing is preserved in this
document, in `Core/Formats/Gba/`, and in the tests; emulator captures are
re-creatable with the vendored BizHawk and the retained Lua recipes.

The first six Tony Hawk GBA carts in scope (THPS2 → American Sk8land,
Activision game codes ATHE52…BH9E52) run an evolving Vicarious Visions
isometric software-3D engine. Downhill Jam (BXSE52) is a separate Visual Impact
perspective engine. All seven use Shin'en's GAX Sound Engine (THPS2 v1.99d …
Sk8land 3.05A), whose sample and sequenced-music paths are now implemented.

## Method

- `lz77_sweep.py` — census of valid GBA BIOS LZ77 (SWI 0x11) streams per ROM.
  (Its decoder is now shipped as `Core/Formats/Gba/GbaBiosLz77.cs`.)
- `ptr_scan.py` / `stream_census.py` / `neighborhood.py` / `inspect_streams.py`
  — pointer-table and decompressed-payload triage.
- `attract_dump.lua` (BizHawk 2.6.3 mGBA core) — runs THPS2 to its attract
  demo and dumps EWRAM/IWRAM/VRAM/PAL/OAM three times, 3 s apart, with
  screenshots.
- `ewram_analyze.py` / `inspect_ewram.py` / `follow_table.py` / `follow_geom.py`
  / `find_verts.py` — trace the runtime state back to ROM.
  (`gdb_rsp.py` is a GDB-RSP client for mGBA's `-g` stub; superseded by the
  BizHawk Lua route because mGBA's stub rejected reads mid-run — kept for
  reference.)

## Findings

**GG1 — asset regions are pointer-indexed (like N64), not filesystem-named.**
No filename strings anywhere. LZ77 stream census: THPS2 384 streams / 12.6% of
ROM (span 0x426EBC–0x742FA8), the later titles 2.6–4.9%. Payload census
(THPS2): 175 4bpp tile-art, 53 palettes, 25 height/map arrays, 21 "geomcand"
s16-triple runs, 10 index maps. So a large fraction of level content is BIOS
LZ77-compressed and reached through pointer tables (`ptr_scan.py` finds
80–143 monotone in-ROM pointer runs per ROM).

**GG2 — geometry is STORED, not procedural.** This is the load-bearing result:
it de-risks the whole thrust (a THPS2-GBA dev interview noted *collision* is
parametric, raising the risk that render geometry might be too — it is not).
Evidence, from the attract-demo RAM trace:
- The frame-to-frame *changed* EWRAM regions (0x02013000, 0x02019400) are
  high-magnitude s16 arrays that grow/shrink each frame — the **transformed,
  screen-space vertex output**, not source data (and correctly absent from
  ROM).
- A genuine **in-RAM model directory** sits at EWRAM+0x7000 (130 ROM pointers)
  targeting a **raw, uncompressed ROM region at ~0x750000–0x7A0000** (past
  where the LZ77 streams end). Its records carry four leading u32s that read as
  a **bounding box** (e.g. `{1439, 512, 1844, 792, ptr=0x0875D460, count=17}`),
  a data pointer, and a count.
- The data pointers land on **index/face lists** — small u16 values (10, 11,
  12, 13, 14 …) referencing a vertex pool, exactly the shape of per-object
  triangle/quad connectivity.

## Renderer RE (2026-08-20) — it is a GRID/SECTOR-based software 3D engine

Ghidra (12.0, headless, ARM:LE:32:v4t @0x08000000 — the scratch project has since
been discarded; re-import the ROM to reproduce) plus a BizHawk memory-read
watchpoint pinned the geometry code. The watchpoint
on the descriptor addresses fired once per frame from **IWRAM 0x030005A8** — the
VV engine copies its hot routines into IWRAM at load (confirmed: that IWRAM code
matches ROM **0x087FE178**, in the 0x87Fxxxx IWRAM-overlay region the GAX
research also flagged). So the renderer/loader runs from IWRAM, which is why
static Ghidra xrefs to the 0x750000 region are empty (0 refs) — the data is
reached only through runtime-computed pointers.

Disassembling the ROM source (`gba_disasm.py thps2 0x087FE130 …`) decoded three
functions and reshaped the picture:

- **0x087FE150 — 2D AABB overlap test.** Compares two rects
  `{minX@0, minY@4, maxX@8, maxY@C}` and returns 1 on overlap. This is the
  per-object **visibility cull**, and it proves the descriptor's four leading
  fields are a **2D bounding box in world XZ** (the earlier "bounding box"
  reading was right). One call/object/frame = the single read the watchpoint saw.
- **0x087FE19C — the draw/traverse function.** A double-nested loop over a **2D
  grid of s16 indices** (`grid = *(descriptor+0x10)`, walked by a column
  counter). For each non-zero grid value `V`: `V*3` then `<<5` (so `V*96`) indexes
  a **96-byte geometry element** in a **runtime-built table** (`*(0x03001E50)`),
  which is handed to a rasterizer sub-call at 0x087FE068. Coordinates are **24.8
  fixed-point** (`asr #8` throughout).
- **0x087FE3AC — world→grid lookup.** Takes a world (x,y) in 24.8, `>>8` to
  integer cells, `cell = y*width + x` (`width = *(0x03002454)`), indexes a runtime
  grid `*(0x03002450)`. The spatial/collision query.

**Conclusion: THPS2 GBA renders real 3D**, but as **grid-indexed geometry**, not
triangle soup: the world is a 2D grid (world XZ); each populated cell references
a 96-byte geometry element; a software rasterizer (in IWRAM) draws them with
fixed-point transforms. This validates the user's "there is 3D" instinct while
explaining why a naive vertex-buffer scan found nothing — the drawable geometry
lives in **runtime-built RAM tables** (`*(0x03001E50)` / `*(0x03002450)` /
`*(0x03002454)`), decompressed/transformed from ROM at load. The 24-byte ROM
descriptors + s16 grids at 0x750000+ are the loader's INPUT; the 96-byte
elements are its OUTPUT.

Following those runtime pointers from the existing RAM dumps (`follow_elem.py`,
no live run needed — the IWRAM globals sit in `iwram.bin`, their targets in
`ewram_full.bin`): the attract demo has `*(0x03001E50)=0x020017BC` (element
table, EWRAM), `*(0x03002450)=0x0200769C` (grid, mostly zero in that demo),
`*(0x03002454)=0x5A` (grid width 90). The 96-byte elements are **not raw source
geometry** — they read as **processed render spans** (repeating fixed-point pairs
like `(0x8000, 0x00AA, 0x4000, 0x0055)`), i.e. the per-scanline output the
rasterizer consumes, one transform stage downstream of the model data.

**Historical GG3 blocker (superseded by the 2026-08-21 resolution below).** At
this point, full geometry extraction appeared to need the **runtime-table
BUILDER** reverse-engineered — the level-load code that converts the ROM
descriptors/grids into those elements. A write-watchpoint on `0x03001E50` stalled
the emulator (the pointer is rewritten per frame, not just at load), so the next
approach is to watchpoint the ELEMENT BUFFER's first bytes during level load (set
early, before the demo), or decompile the level-load path statically. This is the
largest remaining GBA effort.

## Other formats (2026-08-20)

- **Audio — initial GAX Sound Engine sample prototype (2026-08-20; superseded).**
  `Core/Formats/Audio/Gba/GbaGaxAudio.cs` + CLI `gba-audio`. GAX has no magic and
  (in v1.99) no per-song mixing-rate/instrument/wave fields — those are global —
  so the reliable anchor is the **wave set**: the `{u32 romAddr, u32 size}` array
  is self-validating because the samples are packed back-to-back
  (`addr[i]+size[i]==addr[i+1]`). The extractor scans for the longest such
  contiguous in-ROM run, then dumps each sample (mono **signed 8-bit PCM**,
  widened to 16-bit) to WAV. Verified on THPS2 GBA: engine banner
  `GAX Sound Engine v1.99d`, wave set at 0x7F26C0. That first longest-run scan
  undercounted the sparse tables and did not render sequenced music. The current
  two-bank parser and renderer supersede it; see “Audio — shipped across the
  whole line” and `docs/formats/gba-gax-audio.md`.
- **Images/tiles/textures — historical blocker, superseded below.** The entropy-based
  `stream_census` "tiles4" label is unreliable (a rendered "tiles4" payload at
  0x455FEC is noise, not art). Rendering the attract-demo VRAM as Mode-4 bitmap
  and as 4/8bpp tiles both came out garbled, so the level is NOT a trivial BG
  bitmap/tilemap — likely composited from OBJ sprites and/or an affine BG, or
  software-rasterized to a framebuffer the dump didn't capture cleanly. Next:
  read **DISPCNT/BGxCNT** (the Lua IO read via BizHawk's System Bus domain did
  not return — IO 0x04000000 may need a different domain or a savestate) to get
  the real mode, then trace the on-screen tiles/sprites back to their ROM LZ77
  source.

## Engine evolution across the 7 carts (2026-08-20)

The line spans two GBA generations and the engine clearly changed over time
(`cross_rom_survey.py`, `ptr_scan.py`):

| Cart | Game code | ROM | GAX version (build) | non-overlap LZ77 |
|---|---|---|---|---|
| THPS2 (2001) | ATHE | 8 MB | v1.99d (Mar 2001) | 384 / 12.6% |
| THPS3 (2002) | AT3E | 8 MB | 2.11 (Dec 2001) | 463 / 4.9% |
| THPS4 (2002) | AT6E | 8 MB | 3.0 (Jul 2002) | 53 / 2.7% |
| THUG (2003) | BTOE | 8 MB | 3.03A (Jul 2003) | 63 / 2.6% |
| THUG2 (2004) | B2TE | 8 MB | 3.05 (Aug 2003) | 69 / 4.9% |
| Sk8land (2005) | BH9E | 8 MB | 3.05A (Aug 2004) | 65 / 3.3% |
| **Downhill Jam (2006)** | **BXSE** | **16 MB** | **3.05 (Aug 2003)** | **3 / 0.1%** |

- **Two generations by game code:** A-prefix (THPS2/3/4) and B-prefix
  (THUG/THUG2/Sk8land/DHJ).
- **The geometry renderer changed after THPS2:** the exact THPS2 cull signature
  (`04 20 90 E5 …`) appears in no other cart, so the render code was rewritten.
- **Audio decouples from the game year:** DHJ (2006) ships the *same* GAX 3.05
  Aug-2003 build as THUG2 — its audio engine is not "new."
- **Downhill Jam is the structural outlier** and matches the user's read that it
  "seems completely different": it is the only 16 MB cart, and it uses almost no
  BIOS LZ77 (3 non-overlapping streams / 0.1%, vs 12.6% in THPS2) and no zlib —
  so its assets are stored **largely uncompressed** in a different layout (its
  pointer tables use 68-byte-stride records, unlike THPS2's 24-byte descriptors).
  Characterizing DHJ's geometry is its own RE effort, separate from THPS2's.

## Audio — shipped across the whole line (2026-08-20)

`GbaGaxAudio` + `gba-audio` extracts both sparse wave banks from **all 7 carts**
(the version-token fingerprint had to stop before the version, since the leading
`v` was dropped after v1.99). Populated/declared slots are: THPS2 34/35 +
126/132, THPS3 53/54 + 48/52, THPS4 52/54 + 61/62, THUG 55/57 + 24/24,
THUG2 55/57 + 26/26, Sk8land 55/57 + 54/59, and DHJ 57/57 + 98/100. Signed
PCM8 applies to GAX 1.x/2.x and unsigned PCM8 to GAX 3.x. Pinned by
`GbaGaxAudioTests`.

## Scene architecture (2026-08-20, Ghidra decompile of the builder)

Located the level-setup builder by searching the ROM for the runtime-global
literal pools (`find_globals.py` — Ghidra's own search missed them in the huge
undefined region): the globals `elemPtr/gridPtr/gridWidth` are referenced by a
THUMB cluster at **ROM 0x08011800** (`FUN_08011800`), decompiled cleanly:

- The scene is a **list of 96-byte polymorphic objects** (iterated at stride
  `0x60`, terminated by a per-object field). Each object's first 16 bytes are a
  2D world-XZ bounding box.
- `FUN_08011800` builds a **spatial acceleration grid**: world divided into
  256-unit cells (`cols = worldW/256`, grid width = `cols*10`, matching the
  width-90 seen at runtime); it allocates `elemPtr` = a size-prefixed element
  blob (`FUN_08034ae8` = `*p >> 8`) plus the grid, then for each cell stores
  pointers to every object whose box overlaps that cell.
- Object overlap is tested via **method dispatch** — `FUN_08037954` is an
  indirect `(*method)()` call, i.e. the objects are **C++-style polymorphic**
  (vtable/method-pointer), not plain structs. `FUN_08011bec` is the allocator,
  `FUN_08034a00` the block copy.

**Historical interpretation (superseded by the tile-blitter capture below).** The drawable
geometry is produced by **per-object-type methods** (polymorphic), and the
render path emits **spans**, not vertex buffers — so there is no flat
mesh-in-ROM to lift. Extracting real geometry means reverse-engineering each
object type's geometry method and reconstructing meshes from the span/parametric
representation. The 3D is real (world-space boxes, 24.8 fixed-point, a spatial
grid), but it is an engine-specific scene graph, so this is a genuinely
multi-session effort — the builder + object model are now mapped, but the
per-type geometry methods are not.

## RESOLVED (2026-08-21): the render path is 2D isometric TILE art, not 3D meshes

Capturing the builder's arguments live (`capture_builder.lua`, execute-breakpoint
on `FUN_08011800`) gave the ground truth: everything is in ROM.
`param_2` (object list) `= 0x08754E60`, `param_1` (element/tile library)
`= 0x0873DC78`, world `0x810 × 0x540`. So no runtime reconstruction is needed.

- **Objects** (`decode_objects.py`): ROM 0x08754E60, **96 bytes each**
  (`{s32 bbox[4], u32 tileGridPtr@0x10, u32 count@0x14, misc fields}`). The
  earlier 24-byte reading was a wrong stride. `tileGridPtr` → `count` rows of a
  2D grid of small **tile indices** `V`.
- **The draw loop** maps each grid value `V` to element `param_1[V]` (V×96) and
  hands it to the rasterizer.
- **The rasterizer at ROM 0x087FE068** (IWRAM-overlay, disassembled) is a **1-bit-per-pixel
  stencil blitter**: per row it reads a 32-bit word and, bit by bit (an unrolled
  `lsls #2` + `strbhs`/`strbmi` chain), writes a pixel into the framebuffer at a
  scanline stride. So a `param_1` element is a **1-bpp tile bitmap**, and
  `decode_elements.py` confirms the element bytes are packed bit-rows
  (`F0 07`/`01 F0` patterns), not vertex data.

**Conclusion — there are no extractable 3D meshes in the GBA render data.** The
level is drawn as **2D isometric tile art**: a grid of tile indices per object,
each index selecting a pre-drawn 1-bpp tile bitmap that the software blitter
composites to the screen. This matches the Vicarious Visions dev interview
verbatim ("the images were 2D tiles; the collision had to be represented in 3D").
The earlier "grid-based 3D engine" framing was half-right: the *spatial grid* and
world-space bounding boxes are real (and the **collision** is a separate 3D
parametric system, not yet decoded), but the **render geometry is 2D tiles**, so
extracting polygon meshes from it is not possible — there are none.

**What IS extractable** (the achievable "render a level" deliverable, in 2D):
compose the isometric level image by walking each object's tile grid and blitting
`param_1`'s 1-bpp tile bitmaps at each cell — i.e. reconstruct the tile art and
the level layout, not a 3D model.

## SHIPPED (2026-08-21): isometric level reconstruction (`gba-level`)

Reconstructs THPS2's 9 distinct levels to PNG from the ROM alone — no capture.
Two corrections to the notes above fell out of getting it working:

1. **The element library is BIOS-LZ77 COMPRESSED, not raw.** `param_1[0] == 0x10`;
   the header decompresses to 24288 bytes = **253 elements × 96 bytes**. The earlier
   `F0 07`/`01 F0` "bit-rows" were *compressed* bytes. Decompressed (via the shipped
   `GbaBiosLz77`), each 96-byte element is a **24×24 1-bpp bitmap**, one u32 per row,
   pixel column c = bit c (LSB first — derived from the blitter's shift math).
2. **The blitter writes a hardcoded value 0** (`mov r5,#0`), and the SMC table at
   0x087FE004 is a **left-clip computed-goto** (skip leading pixel-stores), NOT a
   blit-value table. The tile pass is therefore MONOCHROME index-0; the mid-tone
   in `zoom_surface.png` is a **50% checkerboard dither**, real drawn pixels, not a
   solid fill or an occlusion plane.

**ROM level table** (independently verified, `level_table_probe.py`): stride
**0x15C** at ~0x08753540, record `{ shared@+0, objectListPtr@+4, elementLibraryPtr@+8,
meta@+0xC }` (the RE agent's field order was off by one word; `@+0xC` is a pointer,
not an id). 14 valid records → 9 distinct object-list/element-library pairs (records
9–13 reuse Hangar). The table is located by content (4 consecutive records whose
object list opens on a real object and whose element library LZ77-decompresses to
N×96). **Object list**: 96-byte records `{s32 bbox@0, u32 gridPtr@0x10, u32
gridWidth@0x14}` ending at a **zero terminator** (level 0 = 31 objects); cell V≠0
blits element V at `(minX+col*24, minY+row*24)`.

`Core/Formats/Gba/GbaLevelImages.cs` + CLI `gba-level`, pinned by `GbaLevelImagesTests`
(9 levels, level-0 coverage SHA). Verified visually: level 0 is a recognizable Hangar
(rails, helicopter with rotor, halfpipe), level 2 a quarterpipe skatepark. **Faithful
in shape/layout; rendered 2-tone (ink coverage).**

### Colour: palette SOLVED (2026-08-21), surface colour SOLVED (2026-08-23)

**Correction to the record layout** (from the loader `FUN_08010CC8`): the true level
table is base **0x087533FC**, stride 0x15C, record `{ … palette@+0x3C, dims W/H@+0x13C/
+0x13E, colourMap u16[W*H]@+0x140, cellRecTable(32B)@+0x144, objectList@+0x148,
elementLibrary@+0x14C }`. `GbaLevelImages` content-scans the {obj,elem} pair, so its
"record" pointer is **+0x144** past the true base — extraction still works (fields
repeat at stride), and the palette is now read at scan-record −0x108 (= true +0x3C).

- **Palette — SOLVED, media-derived.** Each level's BG palette is BIOS-LZ77 at
  record+0x3C → **512 bytes = 256 BGR555** (index 0 = green transparent key). All 9
  levels have one. The attract-demo palette (0x0851EF5C) decompresses **byte-identical**
  to the emulator PAL dump, and re-quantising the demo screenshot to it gives mean
  error 2.79/255 (just LCD gamma) — proof it is the colour source.
  `GbaLevelImages.TryGetPalette` exposes it; `gba-level` emits `level_NN_palette.png`.
- **Geometry (heightfield) — SHIPPED.** The per-cell grid at the true record's
  `+0x13C/+0x13E` (W,H) + `+0x140` (colourMap `u16[W*H]`) + `+0x144` (32-byte cellRecs:
  `[0]`=shape 0–7 = D4 orientation, `[+2]`=material 0–36, `[+8]`=height 20.12) is
  media-derived and renders as an accurate **isometric heightfield** — the real 3D
  level structure (cell = 3 world units; iso basis TW18/TH9). Verified across all 9
  levels (0 bad cells; level 0 = Hangar, level 4 = a two-section skatepark).
  `GbaLevelImages.RenderIsoHeightfield`; `gba-level` emits `level_NN_iso.png`. Surfaces
  are height-shaded and tinted per material FOR STRUCTURE VISIBILITY (not the engine's
  colours). NB the cellRec heightfield is the **collision/physics terrain** (its vtables
  are called from collision code 0x0801Bxxx, e.g. slope tests), which mirrors the
  visual surface — so it is a faithful geometry render, not the literal render mesh.
- **Surface colour — SOLVED + SHIPPED (2026-08-23, dynamic analysis).** The level
  colour is NOT a shader and NOT a software framebuffer rasterizer (the material
  vtable system is PHYSICS; `0x06000000` is never a literal because there is no CPU
  write to VRAM). The engine draws the level as **GBA Mode-2 with two affine 8bpp
  tiled backgrounds** — the appearance is **pre-baked isometric 8-bit tile art in
  ROM**, DMA'd to VRAM and hardware-affine-transformed. Live BizHawk read: DISPCNT
  0x1C42 (Mode 2), BG2/BG3 8bpp affine. Colour = the tile art through the palette
  (frame quantises to the +0x3C palette at **1.03/255**; every tile byte-exact vs the
  pool). **Decode** (all offsets from the true record base 0x087533FC): `+0x24/+0x26`
  = 2×(tile width, height); `+0x2C` = raw 8bpp 64-byte tile pool (index 0 transparent);
  `+0x34` = plane 0 tilemap (main surface: floor/corrugated wall, drawn IN FRONT);
  `+0x38` = plane 1 tilemap (detail, behind); `+0x3C` = palette. `tile(V)=pool+V·64`,
  V=0 transparent, no masking/flip. Two gotchas cost a day: the pool base was first
  read 44 tiles too high (→ scrambled wall), and the plane order was inverted (+0x34
  must occlude +0x38, else the detail plane covers the surface). `GbaLevelImages.
  RenderColourSurface`; `gba-level` emits `level_NN_colour.png`. All 9 levels composite
  coherent full-colour isometric surfaces (Hangar = corrugated metal roof + concrete
  floor; level 2 = a full skatepark). Pinned by `GbaLevelImagesTests` (level-0 1032×672
  SHA). Residual: a minority of +0x38 detail tiles show noise (off-screen areas the
  emulator frames don't cover, plus ~24 non-pool sprite/overlay tiles) — the surface is
  faithful, the fine detail-plane decode is a follow-up.
- The two earlier candidate fns were NOT the fill: **0x087FE660** = screen-space
  clip/project; **0x087FEB90** = OAM affine setup for the skater sprite.

## SHIPPED (2026-08-21): full-screen BIOS-LZ77 image extraction (`gba-image`)

The first image deliverable is media-derived and in the tool. A census of BIOS
LZ77 (`SWI 0x11`) streams (`lz77_sweep.py` → `image_census.py`) found THPS2 packs
its front-end art as full-screen paletted screens:

- **240×160 8-bit screens** = 38400-byte LZ77 streams; **256-colour palettes** =
  512-byte streams (reduced-palette art ships a shorter one — the studio logo uses
  41 colours / 82 bytes). Pairing rule: **nearest preceding palette stream large
  enough to cover the indices used** (not nearest-512 — that mis-coloured the logo).
- Two pixel orders, mixed within the cart and decided **per image** by a
  horizontal-smoothness score (`discriminate.py`): **linear** mode-4 framebuffer
  order (7 images — Activision/VV logos, legal screen, title, both competition-invite
  cards, Rooftops) vs **tiled** 8×8 order, 30×20 tiles (6 menu backdrops). Same
  "pick the layout that stays continuous" test as the `.fnt` nibble-order picker.

Implemented as `Core/Formats/Gba/GbaBiosLz77.cs` (strict codec that doubles as the
stream validator — the carts have no filename table, so images are located by
content) + `Core/Formats/Texture/Gba/GbaRomImages.cs` (scanner/decoder) + CLI
`gba-image`. Pinned by `GbaRomImagesTests` (synthetic codec cases + THPS2's 13
screens with an aggregate RGBA digest + a 7-cart count sweep). All 13 decode
pixel-perfect.

**Cross-cart divergence (engine evolution):** THPS2 is the only cart with
BIOS-LZ77 full-screen art (Downhill Jam's art was later found in its resource
table instead — see the 2026-09-06 section below). THPS3 has 463 LZ77 streams but **0** of these screens
(distinctive 884-byte ×159 shape instead); THPS4→DHJ have only 53–69 LZ77 streams
total (DHJ just 3) — the later carts moved most art off BIOS LZ77 to a different
packaging. The scanner returns empty for them (pinned), and cracking the later
carts' art container is its own research arc.

## SHIPPED (2026-08-21): first-generation GAX sequenced music (`gba-music`)

**Audio — sequenced music.** The THPS2 GAX
   v1.99 song structure is fully decoded and rendered to WAV. Song headers (20
   bytes: `{u16 channels, rows, orderLength, loopPoint, u32 notesAddr, instrAddr,
   sampleAddr}`) are found by scanning for `sampleAddr == waveSetBase` (the null
   `{0,0}` record before the `gba-audio` wave set). **Order-list stride = `pats*4`**
   (per channel), the block sitting `[header − channels*pats*4, header)` — confirmed
   both structurally (100% in-pool pattern offsets across all 11 songs) and by
   disassembly (the engine's per-channel order pointer at `[channelObj+0x18]`,
   pattern-seek at ROM 0x080362FC). Pattern grammar per the note interpreter (flag
   byte, then `0xFF n` rest / `0x80` empty / `0x80|k` k≤0x79 note+instr / k=0x7A-7E
   effect / `<0x80` note+instr+effect). The order-entry **transpose byte (+2) is
   decoded but NOT applied** — THPS2 v1.99 note-on (0x080364CC) uses only `(note-2)`
   and never reads it (likely an authoring/later-version field). `Core/Formats/Audio/
   Gba/{GbaGaxMusic (faithful decoder), GaxRenderer (tone synth)}.cs`, pinned by
   `GbaGaxMusicTests` (11 songs; song0 615 notes/D4; song1 1356 — the stride guard).
   Faithful: pitch/rhythm/order. **Approximate: tempo** (no per-song field; policy
   10 rows/s ≈ 60Hz÷speed6) and **timbre** (tone synth, not the instruments' PCM —
   the audio-rate sample-binding DMA mixer is not yet RE'd). **THPS2-only:** later
    carts use GAX 2.11/3.x header layouts (v2/v3, per gaxtapper). This paragraph
    records the first-generation milestone: v2/v3 parsing and PCM-timbre rendering
    have since shipped. All 68 songs across the seven carts render end-to-end;
    see `docs/formats/gba-gax-audio.md` for the current fidelity boundary.

## FIXED (2026-08-23) — the two defects user review caught

Both are resolved; the levels now render as the real game art. Kept on the record
because the *cause* of each was not what the evidence first suggested.

1. **Garbled colour render — the maps are METATILED.** The pool base and the 8bpp
   64-byte tile format were **already correct**; the missing piece was an indirection.
   `+0x34`/`+0x38` hold **metatile** indices, not tile indices. `+0x30` is an LZ77
   stream of `nMeta × 4` u16 — each metatile names a 2×2 block of 8×8 tiles in
   row-major order (TL, TR, BL, BR). `+0x24/+0x26` are the level size in **tiles**
   (Hangar 258×168 → a 2064×1344 image), so each map is `(w8/2)×(h8/2)` metatiles.
   Counts at `+0x28`/`+0x2A` bound both tables exactly on all 9 levels, with zero
   out-of-range entries — so there are no flip/palette-bank/bias bits anywhere.
   Two red herrings worth recording: (a) *"art flows across tile boundaries in a
   contact sheet"* does **not** imply a bad base — this game's iso floor/wall tiles are
   genuinely near-seamless and were authored in horizontal runs; (b) the earlier
   "44 tiles too high" theory was wrong in both directions — a 381-candidate sweep
   (whole-tile and sub-tile phase) scored the declared base `+0x2C` best outright.
   Validation: seam scores 2–4× better than the old decode on all 9 levels, and NY
   City's "WHERE'S RIO?" ticker renders as **legible text**, which a misaligned tile
   decode cannot produce.
2. **Iso heightfield viewed from the wrong corner — it needed a mirror.** The
   horizontal term is `(gy − gx)`, not `(gx − gy)`. Measured, not assumed: every
   level's tall structures form a grid **row**, which `(gx − gy)` draws going
   right-and-**down**, whereas the art (e.g. the Hangar's vert ramp) runs
   right-and-**up**. The depth term `(gx + gy)` is unchanged by the mirror, so
   painter's ordering is unaffected. Corroborated by edge correlation against the
   corrected art (mirror wins 5/7 levels, by 2.7× on the Hangar and 8× on Marseille;
   the dissenters include Rooftops, where the correlation is negative either way, i.e.
   no signal). Note what did **not** work: silhouette IoU is degenerate here because
   the collision grid is ~100% occupied, so all 8 orientations give an identical
   filled diamond — and global edge correlation alone put a different winner on each
   level. Only the asymmetric structural feature settled it.

## SHIPPED (2026-08-24): shape-aware collision surface (`gba-level` `_iso` render)

User review caught that the old iso render turned quarter-pipes into walls and slopes
into staircases. Root cause: it sampled only the cell's base height (`cellRec[+8]`)
and ignored the shape byte — but the surface within a cell is a FUNCTION, not a value.

**The engine's height query** (ROM 0x08023168, transcribed): `gx = worldX/0x3000`,
`rec = cellRecs[cellIndex[gy*W+gx]]`, `(a,b) = shape[rec[0]](u,v)` where `(u,v)` is
the sub-cell offset and the 8 shapes are the **D4 square symmetries** with span
constant 0x2FFF (jump table 0x080231D4); then `h = materialVtable[rec[2]].slot0(a,b,rec)`
— the material vtable at 0x08745028 (37 × 20 bytes, five THUMB method pointers) has
**27 distinct slot-0 height accessors**. 74.7% of cells use `return rec[+8]` (flat);
the other quarter are real surfaces: 1-D cubic-Hermite quarter-pipe transitions,
piecewise-linear ramps, raised-region steps, thin rails, radial Hermites, bilinear
patches, diagonal splits.

**Implementation executes the ROM, not a transcription**: `Core/Formats/Gba/GbaThumbCpu.cs`
is a minimal ARMv4T THUMB interpreter (the accessors use only 44 instruction forms /
30 mnemonics, measured over all 8,520 cells × 9 levels; anything outside that set
throws rather than silently mis-computing — same approach as the N64 ERZ/MIPS work).
Three hooks: divide-by-cell (a runtime fn pointer at 0x03001E9C the code branches
through), signed divide (0x08001F6C), BIOS sqrt (SWI 8). `GbaCollisionSurface` owns the
grid/records/shape transform; `GbaCollisionRenderer` renders sub-sampled cell patches
through a z-buffer with true-normal shading and neighbour skirts. The one-cell
out-of-bounds kill-wall ring (base > 30 world units; Hangar 182 cells at 34.375) is
omitted so the playfield is visible — and note the base height at `+8` is a **signed
32-bit** value (the kill walls exceed 16 bits; a u16 read let them leak into the render
as a giant box around the level).

**Validation**: the C# heights match the research reference bit-for-bit — 213,000
samples (8,520 cells × 5×5) across all 9 levels, aggregate SHA pinned in
`GbaCollisionSurfaceTests` (plus per-level SHAs). The reference itself was validated
by a cross-cell edge-continuity test: the transcribed D4 table matches 78.5% of 52,110
border samples within 8/4096 world units (median 0), while all 11 controls (ignoring
the shape byte, the 7 wrong D4 relabellings, 3 random permutations) score 21–62% with
p75 residuals **1,400× worse**. Renders: the pool level is an actual bowl with curved
transitions and coping; the Hangar's vert ramp and quarter-pipe walls curve.

Known residuals (documented, not blocking): thin rails alias at 4 sub-samples per cell
(the raised band is narrower than a sub-sample); 18 of 27 accessors are executed
exactly but only classified numerically (4.3% of cells — a documentation gap, not a
rendering gap); the divide routine is modelled as truncate-toward-zero (differs from
floor only for negative operands, by 1/4096 unit); not validated against a live skater.

### Collision↔art alignment — SOLVED (2026-08-24), overlay SHIPPED

The engine's world→art transform, closed dynamically and then found to be ROM-stored:

```
artX = X0 + 16·(wy − wx)          (world units; collision cell = 3 units)
artY = Y0 +  8·(wx + wy) − 16·z
```

The 16/8/−16 px-per-world-unit constants are engine-wide; **the per-level origin
(X0, Y0) is a stored ROM field at the true record's +0x64/+0x68** (signed 24.8 fixed —
all 9 levels decode to whole pixels; verified 84–100% of interior playfield cells land
in-canvas per level, with the shortfall being the known asymmetric canvas crops). In
raw fixed-point the transform is pure shift arithmetic (`artX_24.8 = rec[+0x64] +
(wyRaw − wxRaw)`), corroborating the quantization.

**How it was closed** (BizHawk, attract demo — Hangar/School II/Marseille): an
execute-hook at the engine's own collision query 0x08023168 captured true world
coordinates; the absolute screen→art anchor came from NCC-matching screenshots into
the shipped colour render (median 0.96, proving the display is a 1:1 window of the
baked art); and the height anchor was the skater's **shadow** sprite (the skater
itself is airborne too often — an ill-conditioned RANSAC found three different wrong
consensus sets before the shadow fixed it). Joint fit: a=(−16.01,+15.99), b=(+7.98,
+8.01), c=−16.10 → exact (−16,+16,+8,+8,−16); median residual ~1.0–1.4 px over 417
anchors after resolving one frame of OAM pipeline lag. BG2X/BG2Y could not be read
(write-only, and this BizHawk's onmemorywrite passes no addr) — the NCC window match
replaced them. One instructive negative: the painted floor-tile seams sit ~(+4.5,−8.9)
px off the collision grid — same pitch, authored phase offset — which is why blind
FFT texture correlation was flat. Match geometry, never texture phase.

**Shipped**: `GbaCollisionRenderer.RenderArtOverlay` — the collision lattice + per-
material tint drawn over the level's own art via this transform (`gba-level` emits
`level_NN_overlay.png`; lattice lines bend up the quarter-pipe transitions exactly
where the art curves). Also corrected from user review: the standalone `_iso` render
was **vertically amplified 2×** (its projection halves the horizontal terms but didn't
halve the height term); HeightScale now matches the engine's 1:3 height-per-unit to
horizontal-per-cell proportion. Caveats: c=−16 was measured over ground z 0–10.5
(kill walls extrapolate); six levels' origins are ROM-read but not demo-visited; the
+0x64/+0x68 identification is numeric (three independently fitted origins matched the
fields), not traced through the loader's ldr instructions.

## SHIPPED (2026-08-24): textured 3D level models (`.gba` → Mesh tab → GLB)

A THPS2 `.gba` ROM now opens as an archive of its levels (`GbaLevelCarver`: one
0x15C level record per level, named from the ROM's own strings — record `+0x00` =
name, `+0x04` = location — plus the `rom.gbarom` companion the records dereference
into). Carved `levels/N_<name>.lvl.gba` records route through the mesh pipeline
(`MeshFileKind.GbaLevel`) and convert to a **textured 3D level model**: the
engine-exact collision surface (ROM-executed height functions, skirts, kill-wall
ring omitted) with the level's own composited art applied via the engine's art
transform as the UV projection — each surface point samples the art pixel that
draws it. All 9 levels convert (267,544 triangles), 0 glTF validator errors; the
pool renders as a real textured bowl viewable from angles the game never drew.
Iso-grazed steep walls stretch their art strip — the honest limit of one
pre-rendered view. Scale: 16 GLB units per world unit; Fly/Walk camera (eye 22).

## RESEARCH COMPLETE (2026-08-24): GAX timbre (historical pre-port milestone)

The full GAX v1.99 synthesis pipeline is decoded and hard-validated (per-voice:
1758/1758 + 2113/2113 live mixer events exact; audio: 0.927 log-spectrogram
correlation vs the emulator's real output, control 0.334). Key mechanics: waves
are 1-based slots into the song's `sampleAddr` record array (133 records — the
shipped 101-record contiguity scan UNDERCOUNTS; index the table directly); wave
records at instr+0x0C carry loop/ping-pong/window + s16 finetune (1/32-semitone);
pitch = perf + vibrato + note + **orderTranspose×32** (the shipped "transpose not
applied" claim is RETRACTED — it applies at mix time) + finetune, stepped through
the pitch table at banner+0x60 (`523.251 Hz × 2^(p/384) × 2048`); envelopes are
timed slope points with sustain/loop; tempo = 59.7275/speed rows/s (default
speed 6 ≈ 9.955 — the 10.0 policy was 0.5% fast); mix rates are call-site
(15769/18158 Hz). Porting spec: the timbre research spec (kept with the probes
until ported). Remaining gap: the boot jingle's 13380 Hz init path (irrelevant
to the 11 songs).

## RESEARCH COMPLETE (2026-08-24): sprites/UI — and the skater is REALTIME 3D

**The skater has no sprite frames in ROM — it is a runtime software-rendered 3D
character** (64×64 8bpp OBJ whose pixels match no ROM stream; 17 consecutive
captures show smooth continuous rotation). The old "2496-byte streams = skater
anim frames" hypothesis is REFUTED: those are per-character COLOUR streams (first
256 B = the 128-colour skater palette uploaded to OBJ entries 100–227, proven
live; the rest BGR555 shading ramps — i.e. the software renderer's shading
tables). **So the GBA engine does have a 3D character pipeline** — model format
unknown, a new research target. What extracts cleanly (colour-proven vs live
palette RAM, arrangement via OAM): 123 skateboard decks (table 0x0874FECC,
LZ77 2048 B = 32×128 4bpp + 32-byte palette at the art's aligned end — beware
the off-by-one: the table-adjacent palette belongs to the NEXT deck and still
looks plausible), 15 skater portraits (char table 0x08775870 stride 0x4C, 32×32
8bpp, select palette 0x084A0B68), 14 level-select venue photos (level record
+0x44/+0x48, 64×64 8bpp, palette 0x084A0C4C), HUD/menu fonts, badges, icons.
In-level OBJ palette = record +0x40 entries 0–99 (the tail is a default-skater
bake the character stream overwrites). Unpinned (kept greyscale): grind sparks
(likely code-generated), SWITCH/NOLLIE/FAKIE badges, three dither sheets.

## SHIPPED (2026-08-25): both research ports

- **GAX timbre** → `GaxSynth` (instruction-faithful frame machine; byte-exact
  against the validated reference on songs 0/1/5; `gba-music` now renders real
  instruments/envelopes/tempo at the true hardware rates, mono). The two
  shipped-claim corrections (mix-time order transpose; 133-record wave table)
  are folded in.
- **Sprite art** → `GbaSpriteArt` + `gba-image`: 123 decks (each with its own
  trailing palette — the aligned-end rule), 15 portraits (record 13 =
  Spider-Man), 14 venue photos; all tables located by content, select palette
  found by its 200-byte prefix pairing. Fonts/HUD glyphs/badges remain
  research-only (address-pinned tables, some palette banks unproven).

## SHIPPED (2026-08-26): the skater's 3D model — decoded, carved, converted

**The skater model is fully decoded** (`GbaSkaterModel` + `GbaModelGeometryWriter`;
carve emits `models/NN_<name>.chr.gba` per roster character, `.chr.gba` routes
through the Mesh tab/CLI to a coloured GLB). It is a **morph-target** model — no
skeleton; every animation frame stores the complete posed vertex set — and **one
mesh is shared by all 15 characters**; a character contributes only its colour
ramps and material→ramp binding.

- **Model header** 0x08775CDC (32 B): `{u32 frameStride=864; u8 vertCounts[8]
  ={6,16,18,4,99,3,26,0} (Σ172); u8 normCounts[8]={8,16,18,6,99,4,8,0};
  u8 faceCounts[8]={8,16,20,6,178,2,36,0} (Σ266); u32 facePtr=0x08779DF4}`.
  Located by content: `frameStride == 4 + Σ ceil(v/4)·12 + Σ ceil(n/2)·4` (the
  engine's own bind arithmetic) with an in-ROM face pointer. **The identity has
  exactly one other hit in the ROM** — a second, clipless mesh header at
  0x744C98 (stride 460, facePtr = header+0x20; likely a level-object mesh, an
  open lead) — so the locate walks candidates until the clip closure holds.
- **Clips** directly after the header: 221 × `{u16 tickStart, u16 tickCount}`,
  then a u16 tick→frame remap (7,874 ticks) ending exactly at facePtr — the
  boundary is solved from that closure. 4,772 distinct frames.
- **Frame pool** 0x080383BC: 4,772 × 864 B (~3.9 MB, half the cart), ending
  exactly at character 0's first asset (which is how the base is recovered:
  poolEnd − frameCount·stride). Frame = 3 s8 anchor bytes + pad, per-sub s8
  (x,y,z) triples in 12-byte-aligned blocks, then packed u16 normals
  (encoding undecoded, unused). Frame 0 spans exactly 101 z-up units
  (deck −16 … head +85).
- **Faces**: 266 × 8 B `{v0,v1,v2, n0,n1,n2, u16 material(0..45)|0x80 flag}`,
  sub-object-local indices. Sub 4 = 99-vert body, sub 6 = 26-vert deck.
- **Characters** 0x0877582C, stride 0x4C, name-first (idx 13 "Spider-Man",
  14 "Mindy"): +0x40 outfit binding (8×48 B material→ramp rows), +0x44 colour
  LZ77 (2,496 B = 8 outfits × 312 B = 156 BGR555; palette entry = 2·rowValue,
  export takes the mid shade +6 of the 12-shade ramp). Verified by the
  can't-pass-by-accident render: Spider-Man comes out in his red-mask/blue-suit
  scheme, Hawk in skin/blue shirt/khaki; both GLBs Khronos-clean.

Deferred: the u16 normal encoding (lit shading), the 0x80 face flag (wheels),
and the 0x744C98 sibling mesh. (Animation export and clip naming shipped the
same day — see below.)

## SHIPPED (2026-08-26): each skater wears only its own parts

**The roster record's u32 at `+0x04` is a sub-object visibility mask** — bit `i`
draws sub-object `i`. All 15 characters share one mesh, so before this every
export drew every part: Tony Hawk came out wearing Muska's hood *and* a
ponytail, and both leg styles at once (a user report).

Three independent facts fix the reading beyond coincidence:
- the ONLY sub-object no character draws is **sub-object 7, the only EMPTY one**
  (0 vertices);
- the only two every character draws are the **body (4)** and the **deck (6)**;
- **sub-objects 1 and 2 occupy the same space at the feet** and every character
  takes exactly one — two leg styles, 9 characters vs 6.

It then explains both reported defects unprompted: **sub-object 5** is a flat
3-vertex plane behind the head worn by exactly **Elissa Steamer and Mindy**, the
two female skaters — the ponytail; **sub-object 0** sits on top of the head and
is worn by four characters **including Chad Muska** — the hood. Triangle counts
now vary per character (Spider-Man 234, Muska 242) where they were a uniform
266.

## FIXED (2026-08-27): holes where staircases and benches stand

A user circled black holes in the collision surface that are staircases and park
benches in the artwork. They were not the art-surround problem below — those
cells were being **rejected as out-of-bounds kill wall**.

The kill-wall test read the cell record's raw base-height word at `+8`. For most
materials that word is the height, but **material 30 stores something else
there**: its cells read as absurd values (98304.75, 65536.00, 86017.00,
131073.50) while the surface their own height function returns sits on the
playfield. Since the surface is computed by *executing the material's function*
with the record, the raw word was never the thing to test.

The test is now the sampled surface, and it is right in **both** directions:

- **62 cells gained** — School II 21, NY City 38, Skate Street 3. School II's
  are unmistakable once sampled: `(19,15)` 8.50, `(19,16)` 7.00, `(19,17)` 5.50,
  `(19,19)` 4.00, `(19,20)` 2.50 — a descending staircase — plus `(20,24)`
  0.00..1.50, a bench.
- **48 cells newly rejected** — all Marseille's top border row, material 11,
  raw word 10.50 but sampled surface at **34.38**, the kill height. The raw
  reading had been drawing a strip of kill wall across the level's edge.

Six levels are unaffected in either direction (the Hangar stays at exactly
14,739 triangles). School II goes 52,245 → 52,753. Both the 3D writer and the
2D isometric render share the one test, so both stopped holing.

## FIXED (2026-08-27): black slabs where the art draws nothing

A user reported objects "missing / displaying black" in School II. The cause is
structural: **the collision grid is a rectangle, the authored art is not.**
School II has a deep notch between its two building wings; Rooftops is two
separate buildings; the Pool is a small shape in a large canvas. Surface cells
over those regions had no art to sample and emitted as flat black slabs.

The art is the authority on where the level exists, so a cell it never draws is
no longer emitted (`GbaLevelArtCoverage`). Measured on School II: 9.0% of the
mesh's vertices sampled pure black, and they sat at a mean height of −3 against
the level's own mean of +18 — low ground in the notch, not tall walls poking
past the art.

**Undrawn is pure black REACHABLE FROM THE CANVAS EDGE, not merely pure black.**
That distinction is load-bearing: the drawn art contains black pixels of its own
(20,178 in Rooftops, 1,497 in Warehouse), and dropping cells over those would
punch holes in real geometry. The separation is clean — 99.991% of School II's
black is border-reachable surround, and **no drawn pixel in any level is pure
black** (the darkest sums to 8 of a possible 765). A quad is dropped only when
**all four** corners are undrawn, so a cell straddling the art's edge keeps the
level's rim rather than eroding it.

Four of the nine levels have no undrawn pixel at all, so no mask is built and
their geometry provably cannot change (the Hangar stays at exactly 14,739
triangles). School II drops 57,783 → 52,245; the corpus total 267,544 → 257,569,
all nine still Khronos-clean.

Residue: a facade that extends below where the art draws it still shows a black
strip (Rooftops' lower-left corner) — those quads have a drawn corner, so the
all-four rule correctly declines to remove them. Trimming skirts by their lower
edge alone was tried and reverted: it removed 324 triangles corpus-wide with no
visible change, which is not enough to justify the rule.

## OPEN: per-face shading (the u16 normals)

Characters export one flat colour per material — the **mid shade (index 6) of
that material's 12-step ramp**, which runs dark→bright (e.g. Spider-Man's red
(64,0,8) → (248,8,32)). The engine instead picks a shade per face from the
lighting, so the export reads flatter and duller than the game (user report).
Matching it needs the u16 normal block, which is **not decoded**. What IS
established:

- The face record's `n0/n1/n2` really do index the per-sub-object u16 arrays:
  **the maximum index used equals `normCount−1` for every sub-object**.
- The values are **per-frame** (0 of 159 identical between frames 0 and 2000).
- **Index → direction is an exact function**: on the deck (26 vertices but only
  8 normals) each index groups faces with *zero* geometric spread — e.g. index 0
  = (0,0,1), index 3 = (0,0,−1).
- The top 3 bits are an **antipodal code**: `c` and `7−c` are exactly opposite
  directions (0↔7 = ±z, 1↔6 = ±x, 5↔2 the ±(0,∓0.45,∓0.89) pair).
- **Refuted encodings**: 5/5/5 signed in all six axis orders (best mean dot
  0.21), byte-pair spherical in four conventions (best −0.12), signed-byte xy
  with derived z (−0.06). None is the scheme.
- A **2,180-entry empirical `u16 → direction` map** can be harvested from
  flat-shaded faces alone, if a table-driven decode is ever preferred to
  cracking the encoding.

Note that even a decoded normal is only half of it: the shade-selection rule and
the light direction are equally unknown, and this repo does not invent lighting
rigs (the PSX precedent exposes only rigs the binaries name).

## SHIPPED (2026-08-26): animation export — all 221 clips, as MORPH TARGETS

The engine is a pure **morph player**: each frame stores the complete posed
vertex set and the renderer draws whichever frame the clip's tick→frame remap
names — and glTF expresses exactly that, so the export is morph targets.

**A skinned rig was tried first and rejected on measurement.** A bone-per-vertex
rig (172 bones) works and plays everywhere, but 172 bones for a humanoid + board
is not a usable rig. Reducing it needs vertices that move rigidly together, and
they do not: even the solid **deck's own vertices drift 6 units apart** across
the pool, and only 0.9% of vertex pairs hold a constant distance. Fitting rigid
bones costs (model ~101 units tall): **128 bones → 1.5% worst error, 64 → 2.2%
(RMS 0.68, below the s8 quantization noise), 30 → 9.1%, 6 → 63%.** A
humanoid-sane ~20 bones is unreachable, so the model is genuinely hand-animated
per vertex and morph targets are the honest representation.

- **Targets are the clip's distinct POSES**, keyed by pose rather than by frame:
  a hold reuses one target, and a frame whose pose IS the base contributes none.
  That matters mechanically — an all-zero target is dropped on write and would
  silently shift every later target's index, corrupting the weights.
- **Base mesh = pool frame 0**, the same neutral pose the static export writes,
  so a target is the plain difference from it and the static export is untouched.
- **Weights are one-hot per tick** (all-zero shows the base). LINEAR, at 1/60 s.
- **51 clips are motionless** — every frame of them IS the neutral pose, i.e. the
  port ships those animations as static placeholders. They export as that pose
  with no animation, byte-identical to the static export. The remaining **166
  clips animate, 4,826 targets total, mean 29 per clip.**
- **One GLB per clip**, because a weights track carries one value per target per
  key: all 217 clips in one document would mean 4,826 targets and a weights
  array in the gigabytes. Per clip it is ~29 targets and a few hundred KB.
- Verified exactly: evaluating the exported targets and weights reproduces the
  ROM's pose for **every tick at 0.000000 error**.
- Morph deltas are keyed by base-vertex geometry, so the writer emits
  **averaged per-vertex normals** rather than per-face ones — with face normals
  two distinct vertices (69 and 94, which separate by 70 units mid-clip) collide
  on one key. After averaging the only remaining collision is a pair that is
  identical in all 4,772 frames, for which sharing is exact; the exporter
  verifies that and declines to morph rather than tear if it ever fails.

Facts shared by both representations:
- **The 3 per-frame anchor bytes are the pose's AABB centre** (measured 200/200
  sampled frames) — a render/cull pivot for the 64×64 sprite, **not root
  motion**. Applying them as translation would double the motion; the exporter
  deliberately ignores them.
- **The tick→frame remap is honoured tick by tick**: 73 of the 217 non-empty
  clips hold or reorder frames, so a frame range misplays them.
- 4 clips are authored-empty (65, 66, 84, 85); 51 resolve to a single distinct
  frame (the pane's "Hide single-frame poses" filter catches those).
- **60 ticks/s is an explicit export policy**, not measured runtime (GBA video
  runs 59.7275 Hz).

Opt-in via `mesh --gba-animations` / `--gba-animation <n>`, or the GUI
Animations pane (which also fixed a latent gap: neither GBA kind had a scanner
arm, so carved levels and characters never appeared in the Mesh tab at all).
Every output is Khronos-clean; an authored-empty or out-of-range selection falls
back to the static export, byte-identical and SHA-pinned.

## SHIPPED (2026-08-26): the cart embeds a real `tricks.bin` — 105 clips NAMED

**The GBA port carries the same Neversoft trick-table bytecode the PS1 discs
ship** (`docs/formats/psx-tricks-bin.md`), re-encoded by Vicarious Visions —
found by tracing opcode `0x01` into the very clip table `GbaSkaterModel`
documents. Verdict: **PROVEN**.

- **Container**: base `0x0842A9E0`, 20,509 bytes. Header = 8×s16 with `[7]==0`
  (the PS1 shape); sections 0/1 are per-skater (15 entries each), 4/5/6 global,
  each addressing 8-byte record lists `{u8 kind, 3 bytes, s16 scriptOffset,
  u16 flags}`; 2/3 hold script-offset arrays whose length is **not** structurally
  bounded (an open limit — it does not affect naming).
- **The opcode-width table is READ FROM THE ROM**, not assumed: the
  `Trick_Skip` dispatcher (`ldr r0,[r0]; mov pc,r0` preceded by `cmp rX,#0x5A`,
  unique in the ROM) leads to a jump table whose case bodies state each width.
  **13 widths differ from the PS1 retail table** — `0x01` is 2 bytes here vs 3
  there, `0x39` counts u8 not u16 — so the PS1 table desynchronises within a few
  records. This is exactly why my first byte-sweep read `0x200|clip`: the record
  is `01 <u8 clip>` and the `0x02` was the *next* opcode.
- **Everything is content-located**: the base is the literal-pool word that both
  satisfies the header identity AND has a `ldr [pc]` site (the identity alone
  matches three places); the extent is the furthest terminator reachable from
  the bounded record lists. Later VV carts have no `0x5A`-bounded dispatcher, so
  the locator declines them.
- **Census**: 174 tricks, 146 distinct names, clips referenced ≤ 200 of 221.
  **105 clips are uniquely owned and get their real name**; 116 keep `anim_N`.
- **Oracles that cannot pass by accident**: (a) names stating a flip count match
  the deck's measured rotation — Triple Kickflip 1127° → 3, Double Hardflip
  608° → 2, Kickflip 369° → 1, grinds/grabs ≈ 0 — and the ±1 controls collapse;
  (b) mirror pairs roll in opposite directions 7/8 (shuffled: 47%); (c) the 16
  clips two names share are **real skating identities the extractor was never
  told** — BS Boardslide ≡ FS Lipslide (136), BS Smith ≡ FS Feeble (58), BS
  Crooked ≡ FS Overcrook (57); (d) 11/11 uppercase/lowercase twins are explained
  by a prologue `0x01` naming the twin's own clip.
- **The UPPERCASE list is the special-variant animation set**, not a duplicate:
  KICKFLIP plays clip 149 where Kickflip plays 20. Both are uniquely owned, so
  both are named and no arbitrary choice arises. **But casing is the only thing
  separating those eight pairs and consumers compare names case-insensitively**
  — the GUI pane dedupes rows by display name that way and was silently hiding
  8 clips (it reported 209 of 217 matching, which is how the defect surfaced),
  while the exporter suffixed one `KICKFLIP_2` as if it were a copy. Such names
  now carry their clip (`Kickflip (20)` / `KICKFLIP (149)`): factual, and it
  claims nothing beyond which clip each one is.
- Six named flip tricks measure 0° — `{540 Flip}`, `{Shove It Rewind}`,
  `Varial`, `{Darkslide}`, `{Ho Ho Handplant}`, `One Foot Invert`. All six are
  single-distinct-frame clips: **the port ships those animations as static
  placeholders**, so this is a fact about the cart, not a mapping error.

## RESOLVED (2026-08-28): "diagonal textures reproject wavy" — the projection folds

A user report, and it is not an export defect. The art transform's Jacobian
determinant with respect to world (x, y), taking `z = h(x, y)`, is

```
du/dx = -16          du/dy = +16
dv/dx = 8 - 16·hx    dv/dy = 8 - 16·hy
det   = 256·(hx + hy - 1)
```

so flat ground covers 256 art px per world unit², the determinant **passes
through zero where the surface rises at 45° in the combined view direction**, and
**changes sign past that**. A face at that slope projects to no art area at all,
so the strip of art covering it stretches without bound — which is exactly what
"wavy" looks like. It is a property of the engine's single baked view, not of any
approximation this tool makes.

**Measured over all nine levels before shipping anything**, as the worst distance
in ART PIXELS between the exact projection of a point inside a sub-quad and what
the two affine triangles interpolate there:

| level | cells | folded | mean err, near side | mean err, past the fold | worst |
|---|---|---|---|---|---|
| Hangar | 407 | 74 | 0.83 | 13.21 | 46.40 |
| School II | 1623 | 131 | 0.62 | 13.29 | 34.05 |
| Marseille | 1771 | 162 | 0.30 | 9.87 | 20.75 |
| Warehouse | 585 | 49 | 0.33 | 5.71 | 20.75 |
| NY City | 1708 | 189 | 0.68 | 16.80 | 104.80 |
| Skate Street | 781 | 72 | 1.10 | 4.46 | 25.60 |
| Rooftops | 332 | 39 | 36.30 | 75.04 | 268.80 |
| Wind Tunnel | 81 | 13 | 0.39 | 1.48 | 1.88 |
| pool | 80 | 17 | 2.17 | 6.88 | 48.00 |

On the near side of the fold the affine two-triangle mapping is **sub-pixel** on
the six large levels — there is nothing there to fix. Past it the error is one to
two orders of magnitude larger.

**Two fixes were tested against that measurement and REJECTED:**

- **The other diagonal is worse**, about 2× on every level (Hangar 46.40 → 75.81,
  NY City 104.80 → 198.63). The split the writer already uses is the better one.
- **Doubling the subdivision does not help, and sometimes hurts** — School II
  34.05 → 44.80, pool 48.00 → 96.00. Refinement making an error *worse* is the
  signature of a fold rather than an approximation error: a sharper sample of a
  singular map is a sharper singularity.

**Shipped instead**: `GbaLevelArtProjection.IsGrazing` — threshold-free, because
flat ground gives a negative determinant so "the sign has flipped" *is* the
criterion — and `GbaLevelGeometryWriter` emits those quads into a separate
`__grazed` primitive. They are kept, because they are real geometry, and
separated so the stretch reads as a marked class rather than a decode bug.
Triangle totals, materials and textures are unchanged; all nine levels have some,
which is what you would expect of a property of the view rather than of one
level's authoring.

Rooftops is the one level whose *near-side* error is also large (36.30 px). That
is a separate, still-open defect — see the facade-below-art residual noted above.

**F4, the "sample the object from four angles" idea, is OPEN — not refused.**
An earlier draft of this section called it "not derivable" on the grounds that
DISPCNT is `0x1C42` (mode 2, two affine backgrounds) and the cart stores one
image's worth of tiles per level, so there is no second *baked view*. That is true
and beside the point, and the verdict was **withdrawn** after user correction.

The real proposal is different and better: the single baked image already contains
the same geometry at **several orientations**. The Hangar has quarter-pipes facing
toward the camera and away from it; the face the view grazes on one instance is
squarely visible on another. So the art usually **does** exist — what is missing is
anything in the data tying the two instances together.

That makes this a **visual/structural inference** problem, not a data-recovery one,
and it needs its own oracle before any of it ships:

- Group cells by collision shape + material (the shape byte is already the D4
  symmetry index, so mirrored instances are *stated*, not guessed).
- For a grazed face, find a non-grazed instance of the same shape class and borrow
  its art strip through the appropriate D4 transform.
- The oracle has to be a **held-out instance**: take a face that IS well projected,
  pretend it is grazed, synthesise it from a different instance, and compare against
  the art it actually has. Anything that cannot beat "copy the nearest visible
  neighbour" is not earning its place.

Until that exists the grazed faces stay **marked, not synthesised** — the
`__grazed` primitive is the honest interim, not the answer.

## OPEN (2026-08-27): rails are NOT in the collision grid — the entity table at `+0x150`

A user report ("rails are visibly present in the texture but unmodeled") is
confirmed and its cause identified. The collision heightfield is a **3-world-unit
cell grid**; School II's handrails are pipes a few centimetres across, so they
cannot be represented there at all. Overlaying the collision lattice on the art
shows the staircase handrails crossing cells that carry only the generic ground
material — the grid genuinely does not know about them. (A separate check ruled
out under-sampling as the cause: raising the per-cell sampling from 5 to 33
recovers at most 1.30 world units of missed peak height, on 253 cells of one
material, and 0.000 on most materials. Rails are absent, not aliased.)

**What was found instead.** Level-record field `+0x150` — previously unidentified
— points at a per-level table: `{u32 count, count × 16-byte records}`. The count
is exact: 13 of the 14 tables end precisely where the next begins.

**Count the RAW level records, not the rendered ones.** `GbaLevelImages.FindLevels`
deduplicates by `(objectList, elementLibrary)` because it renders art and variants
of a level share theirs — but each variant carries its OWN entity table. The ROM's
table holds **14 records / 510 entities** (`62,79,97,54,79,71,33,9,7` plus
`2,6,2,2,7`); counting from the deduplicated nine loses 19 records, and with them a
whole id band. *The 9/491 figure recorded here on 2026-08-27 was that mistake, and
this supersedes it.*

Records are eight 16-bit fields. Measured over all 14 records, 510 entities:

- Fields 0 and 1 are **world X and Y at 48 raw units per collision cell**:
  all 510 land inside their own level's grid, whose dimensions differ wildly
  (9×15 up to 56×35), with the maximum always just under the grid edge.
- Field 2 is **signed** (20 records are negative), so it is a coordinate, not a size.
- Fields 3, 4 and 5 are **never** ≤ 0 — whatever they are, they are magnitudes.
- Field 7 is **a multiple of 0x1000 in 510 of 510** records and takes only five
  values — 0x0000, 0x2000, 0x3000, 0x8000, 0xC000 — i.e. a quantized orientation.
- Field 6 is an id banded on **decimal thousands**, bands 0 through 7, max 7400.
  (Six bands over the deduplicated levels; the variant records add a 7000 band.)
- **110 records are cubes** — fields 3/4/5 all equal — 92 at 48 raw units, which is
  exactly one collision cell, and 18 at 36.
- 45 of the 167 sub-1000 records carry field 7 = 0x8000 or 0xC000, against nearly
  every record above that band.

**What is NOT established**: the roles of fields 2, 3, 4 and 5, and therefore what
one record's geometry actually is. Two readings survive for 3/4/5 — a box size, or
a second point — and the obvious oracle *failed*: testing "the object's base rests
on the collision surface" across four raw-unit scales × three anchors
(z = base / centre / top) never beat its own shuffled-ground control by more
than 1.5×, topping out at 15% of entities within 0.25 world units.

**A near-miss worth recording, because it is the trap this repo keeps hitting.**
Drawing each id ≥ 1000 pair as a line between the two records puts a magenta
segment straight down School II's staircase handrail, along its whole length —
exactly the picture you would want. It is **not** proof: the staircase has two
parallel handrails, so joining one endpoint of each produces the same convincing
line. Across the whole level the same rendering also throws long segments across
open ground where nothing exists. A coherent picture on the object you were
looking for is not evidence when a wrong pairing would draw the same picture.

**Shipped as inspection only** (2026-08-28): `Core/Formats/Gba/GbaLevelEntityTable.cs`
reads the table, `gba-level-entities` writes schema-v1 JSON with
`fieldInterpretationStatus: "notDecoded"` and `geometryApplicationStatus:
"notApplied"`, and `GbaLevelEntityTableTests` pins every structural fact above so a
later decode has something to be checked against rather than fitted to. The record
fields past the first two are named `Field2`..`Field7` deliberately: naming one
`Height` or `Yaw` would smuggle in the claim.

**Next step**: read the field roles out of the ROM's own consumer rather than
fitting them — locate the code that loads record `+0x150` (a BizHawk read-watch
on the table address is the cheapest route, as it was for the art transform) and
transcribe the walk. Do not emit rail geometry from a fitted layout.

## SOLVED (2026-09-04): the entity table is trick GAPS and collectibles — read from the engine

This closes the "next step" above by the route it named: a read watch, not a fit.

A BizHawk read watch on Hangar's table (`0x084E0FE4`) fires once, at `0x08014342`,
inside the walk at **`0x08014304`**. The walk reads the count, allocates one
pointer per record, and per 16-byte record does `ldr r0,[r7,#0x0C]` and dispatches
on the SIGN of that word, stepping `r7` by 0x10. So **the last four bytes are ONE
type word** — the recorded reading of "field 6 = banded id, field 7 = quantized
orientation" is superseded; field 7's "multiple of 0x1000, five values" shape was
the type's flag nibble all along.

`0x080147C4` copies the record into the object and settles every field's role:
type→+4, X→+8, Y→+0x0A, field2→+0x0C, fields 3/4/5→+0x10/+0x12/+0x14.

**Negative type = a trick gap.** `0x0801033C` masks with `0x3FFFFFFF` and searches
a table of `{u32 flags, i16 id, u16 score, char* name}` — id -2 a category header,
-1 the terminator. That table is THPS2's gap list: **215 entries, 41 category
headers, 174 named gaps** under AIR GAPS, GRIND GAPS, MANUAL GAPS, LIP GAPS, LINES
and OTHER GAPS. **All 388 gap records across the 14 level records resolve in it,
nothing left over** — "[STAGE RAIL 2 RAIL]", "[PLANTER 2 BENCH]", "[STEEP RAIL
LINE]". Bit 30 is not part of the id (the mask drops it): 152 ids appear under both
the `0x8…` and `0xC…` spellings, which is what the earlier "id pairs" observation
was seeing.

**The other 122 records are collectibles**, and their per-level shape says so:
types 0-4 appear exactly five times in each level (S-K-A-T-E), one level-specific
type appears five times more, type `0x10` once, and eight `0x2…`/`0x3…` types once
each. They are the cubes — fields 3/4/5 all 48, exactly one collision cell.

**No field is a height.** `0x0801D96C` takes the object's X and Y, calls the height
query at `0x08023168`, and stores the result as the object's Z. The engine puts an
entity on the collision surface. That is why the "the object's base rests on the
surface" oracle could never beat its control: there was nothing stored to test.

Shipped: `Core/Formats/Gba/GbaGapTable.cs` (located by its own shape, not an
address), `GbaLevelEntity.Type`/`IsGap`/`GapId`, and the inspector now reports each
record's gap name, score and category. `GbaGapTableTests` pins all of it.

### Rails are still not FOUND, and now for a second measured reason

The entity table is gaps and collectibles, so it is not where rails live. A second
check closes the collision side properly: each cell record is 32 bytes of which the
surface reader uses six, so the spare bytes were tested against the 143 GRIND GAP
positions — a grind gap sits on a rail, so a "grindable" marker would show up
there. **No byte value separates grind-gap cells from the level-wide
distribution.** All that separates them is being non-flat: 23.8% of grind-gap cells
carry the flat `(shape 0, accessor 0)` record against 70.9% level-wide, which only
says gaps are near structures.

So rails are absent from the collision grid (established 2026-08-27), from its cell
records, and from the entity table. What THPS2 does give is **where** they are: the
GRIND GAPS volumes, named, 143 records over 65 distinct gaps.

## SURVEYED (2026-08-30, historical): how far the THPS2 implementation reached

This section records the pre-decode baseline. Its “THPS2-only today” conclusion
was superseded on 2026-08-31 by the THPS3 and THPS4-through-Sk8land decodes below;
the negative skater-format result remains current.

Question asked: how generalizable is the THPS2 work across the rest of the GBA
corpus on the same engine (THPS2 → Sk8land). Answer: **the level stack is THPS2-only
today, and the asset container changed at least twice inside that range.**

### Measured, every locator against every cart

| cart | code | levels | carve | collision | skater | tricks | screens |
|---|---|---|---|---|---|---|---|
| THPS2 | ATHE | 9 | 26 | 14/14 | yes | 174 | 13 |
| THPS3 | AT3E | 0 | 0 | – | no | 0 | 0 |
| THPS4 | AT6E | 0 | 0 | – | no | 0 | 0 |
| THUG | BTOE | 0 | 0 | – | no | 0 | 0 |
| THUG2 | B2TE | 0 | 0 | – | no | 0 | 0 |
| Sk8land | BH9E | 0 | 0 | – | no | 0 | 0 |
| DHJ | BXSE | 0 | 0 | – | no | 0 | 0 |

Every content locator we have returns zero past THPS2. That is a real result and not
a bug in the sweep: the same probes rediscover THPS2's own tables from shape alone
(see the self-check below).

### But the later carts DO carry per-level data — three different containers

**A stride-agnostic search for constant-stride arrays of pointers-to-strings** (a
level record names its level, so a level table shows up as such a run) finds, in
every cart from THPS3 to Sk8land, **per-level gap tables**: a run of records each
opening `[Air Gaps]` and listing that level's named gaps. Stride 0x28 in THPS3,
0x2C in THPS4, 0x24 in THUG/THUG2/Sk8land, against THPS2's 0xC. So levels exist as
structured data throughout; they are simply not in THPS2's record.

**A stride-agnostic search for THPS2's art SHAPE** — runs of consecutive ROM
pointers of which several target decodable BIOS-LZ77 streams, which is what
THPS2's `+0x2C..+0x3C` block (tile pool, metatile table, plane 0, plane 1, palette)
looks like — separates the line into three:

- **THPS2** — `repeating cluster stride 0x15C ×13` and `0x4C ×13`. That is the
  level-record table (14 records) and the character table (15 records), recovered
  from shape alone with no knowledge of either. **This is the control that makes the
  negatives above credible.**
- **THPS3** — 547 LZ77 targets (more than THPS2's 445) but **no repeating art-record
  stride at all**. Its container is neither THPS2's nor the later carts'.
- **THPS4 / THUG / THUG2 / Sk8land** — all four share a **0x1C-stride record holding
  five consecutive LZ77 pointers** plus a trailing raw pointer. Runs of 8, 10, 7 and
  12 records. This was initially mistaken for the successor to THPS2's art block;
  loader tracing and the real colour surface below prove it is instead the
  **foreground/skater occlusion-mask container**.
- **Downhill Jam** — **zero** pointer clusters targeting LZ77, and only 94
  string-pointer sites in the whole 16 MB cart. A different container entirely,
  consistent with the earlier note that it stores assets largely uncompressed.

### What this means for reuse

Reusable across the line as-is: the **BIOS-LZ77 decoder** (`GbaBiosLz77`), the
**THUMB interpreter** (`GbaThumbCpu`, it executes whatever ARM7 code it is pointed
at), and **GAX audio**, which already ships for all seven.

NOT reusable, and each blocked on its own locator: the level table, the collision
grid (`+0x13C/+0x140/+0x144`), the art origin (`+0x64/+0x68`), the entity table
(`+0x150`), the skater model, and the trick table. Every one of those is an offset
inside a record shape that exists only in THPS2.

**The cheapest next step is THPS4→Sk8land, not THPS3.** Four carts share one record
shape, so identifying its five fields once buys level art on four cartridges. The
lead is the 0x1C run at THPS4 `0x0BDAA4`, THUG `0x0CE314`, THUG2 `0x0E2F20`,
Sk8land `0x0FD190`. Note what is NOT yet true: none of those payloads is 512 bytes,
so the five fields are **not** simply THPS2's five with a palette among them — the
field roles are unidentified and must be read, not assumed. THPS3 needs its own
locator, and DHJ its own container RE.

## MEASURED (2026-08-30): the THPS4→Sk8land level-art record, four of six fields

Following the survey's own recommendation. The 0x1C run is a **level-art table** and
it is contiguous — the survey's "runs of 8/10/7/1" were one table each, broken only
where a record stores its assets **uncompressed** instead of LZ77. Read with a loose
gate (six in-ROM pointers + a small word) the tables are:

| cart | table | records | of which fully LZ77 |
|---|---|---|---|
| THPS4 | `0x0BDAA4` | 8 | 5 |
| THUG | `0x0CE318` | 10 | 7 |
| THUG2 | `0x0E2F24` | 7 | 3 |
| Sk8land | `0x0FD194` | 12 | 7 |

The record is `{ptr f0, ptr f1, ptr f2, ptr f3, ptr f4, ptr raw, u32 flags}`. The
uncompressed records corroborate the field roles for free: whether a field is stored
LZ77 or raw, **f0 always begins `FF FF`, f1 always `40 60` or `60 60`, f3 always
`00 00`** — the same signature in the same slot across all four carts.

### Field roles

**Proven by index closure.** For every one of the 20+ fully-LZ77 records, in all four
carts, exactly one ordered triple closes: `f2 → f3 → f4`, where every u16 in f2 is a
valid index into f3's 8-byte entries and every u16 in f3 is a valid index into f4's
32-byte entries. The closure is not merely satisfied but **tight — the largest index
is always exactly count − 1** (804 tiles/max 803; 873/872; 624/623; 724/723; …),
which is what rules out a coincidentally-loose bound.

**Confirmed by looking.** f4 rendered as 4bpp and as 8bpp is noise. Rendered as
**1-bit 16×16 elements — 32 bytes = 16 rows of LSB-first u16** — it is unmistakable
isometric line art: 45° edges, dithered half-tone shading, solid fills. That is
THPS2's element system at a new size (THPS2: 24×24 1-bit; here: 16×16), and it makes
the arithmetic close: f3's 4 elements are a 2×2 **32×32-pixel** block, so one f2 u16
covers 32×32 px, which is exactly what the object records' own bboxes assert.

- **f4** = 1-bit 16×16 element pool, 32 bytes each.
- **f3** = metatile table, 8 bytes = 4 element indices (2×2 → 32×32 px).
- **f2** = pool of per-object metatile grids, one u16 per 32×32 px.
- **f1** = object table, 12 bytes per record (below).
- **f0** = u16 array of object indices, `0xFFFF` = empty.

### The object record (12 bytes), byte ranges measured over every object

`[0] 0-96  [1] 0-96  [2] 32-128  [3] 32-128  [4] 1-4  [5] 0-1  [6] 0-4  [7] 0  [8..9] u16  [10..11] u16`

`[0..3]` is a bbox in pixels inside a 128×128 box, always on a 32-px grid;
`[4] == (x1-x0)/32` is the grid width in 32-px cells, and the height is
`(y1-y0)/32` — **not** `[5]`, which is a 0/1 flag. `[8..9]` is a **u16 BYTE offset
into f2**: `offset/2 + w*h <= f2cells` holds for **100% of objects in 20/20 records**
(1780/1780, 1290/1290, 305/305, …), where a random u16 would usually overflow.
`[10..11]` tops out near the object count and is unidentified.

`f0`'s non-`FFFF` values are exactly the object indices `0..n-1` where `n =
f1.Length/12` — **the maximum is `n-1` in every record of every cart** — and each
index appears **at most once** (the non-`FFFF` count equals the distinct count in
every record). So f0 enumerates objects; it is not a per-cell stamp.

### SOLVED (2026-08-30, same day): placement, read out of the ROM's loader

The four models below were all refuted, and the remedy was the one this project's
record keeps recommending: **read the consumer instead of fitting the data.**

Route in: the BIOS LZ77 entry is a thunk in a SWI table (THUG2 `0x080564D8`); its
only caller is a decompress-by-type dispatcher whose wrapper is `Decompress(dst, src)`
at `0x080527E0`; and of that wrapper's 21 callers, **five are consecutive in one
function** — the level-art loader at `0x0803FBC8`. It states, in order:

- the RAM globals it fills — art record, elements, grids, metatiles, map, objects;
- that the **object table is 12 bytes per record** (it divides the decompressed size
  by 12, then allocates `n * 12`);
- that raw-vs-compressed is chosen **per field from the flags word's own bytes**:
  `+0x18` map, `+0x19` objects, `+0x1A` metatiles, elements always compressed. Sk8land
  gates the grid pool on `+0x1B` as well, so that one is measured per ROM rather than
  tabled per game;
- and `(param2 + 0x20) >> 6`, where `param2` is the loader's second argument.

Its caller at `0x0801606A` supplies both arguments and thereby spells the parent
**level record**: `levelTable + index * 0x44`, the occlusion pointer at `+0x24`, and
`param2 = u16[+0x00] * 8`. So the level's **pixel size is stated** (the u16 pair,
scaled by 8) and the **map is that size in 64-pixel cells** — the loader's own
`(pixelWidth + 32) / 64`.

That closes it, and self-validates: `mapWidth * mapHeight == the map's cell count`
**exactly, for all 37 records across the four cartridges**, which is what identifies
the occlusion pointer's offset inside the level record with no per-game table (0x24 on
THUG/THUG2/Sk8land, 0x38 on THPS4 — each the unique offset satisfying the identity).

The last piece was the map's own reading: it holds **run starts**, not one object per
cell. Its non-empty entries are strictly increasing from 0 to `objectCount - 1`, so
cell `c` owns every object up to the next non-empty cell's value, which partitions the
object table exactly. That is why "each object appears at most once" was true and the
rectangle-footprint model was nevertheless wrong.

This one-bit reconstruction remains useful, but its silhouettes and screen-sized
placement identify it as an **occlusion mask**, not visible art. It now ships under
the explicit API `RenderOcclusionMask`; `Render` remains only a compatibility alias.

### Full-colour later-cart tile surface — SOLVED 2026-08-31

The visible art was in the already-bound **parent record**, immediately before the
occlusion pointer. THUG2's constructor at `0x080257D4` consumes:

```
+0x00  u16 tilesWide, u16 tilesHigh       (8x8 tiles)
+0x04  u16 totalTiles, u16 fourBppTiles
+0x08  ptr mixed raw tile pack
+0x0C  ptr raw metatile table             (4 x u16 per 2x2 tile block)
+0x10  ptr row-RLE map plane 0
+0x14  ptr row-RLE map plane 1
+0x18  ptr optional map plane 2
+0x1C  ptr optional map plane 3
+0x20  ptr raw 256 x BGR555 palette
```

The mixed pack is `fourBppTiles*32` bytes of packed 4bpp tiles followed by
`(totalTiles-fourBppTiles)*64` bytes of direct 8bpp tiles, then one little-endian
u16 remap id per 4bpp tile, alignment to the next 4-byte boundary, and 16 bytes for
every remap id. The remap turns each local 4-bit pixel into a global palette index.
The 4bpp rows are deliberately stored **right-to-left**, unlike an ordinary GBA
tile: the runtime ARM expander loaded at IWRAM `0x0300026C` reads each 32-bit row
from its most-significant nibble down to its least-significant nibble and writes
those eight expanded bytes to VRAM in that order. Therefore a displayed row reads
source byte 3 high/low, byte 2 high/low, byte 1 high/low, byte 0 high/low. The first
offline renderer used the conventional byte 0 low/high order, horizontally mirroring
every 4bpp tile and causing a visible eight-pixel sawtooth/shear across THPS4 through
Sk8land; the renderer now follows the engine order. The direct 8bpp tiles are copied
to VRAM unchanged. As an independent content oracle, the mean RGB discontinuity at
the internal seams of every used THPS4 College metatile drops from **83.69** with the
conventional order to **43.17** with the engine order (207,680 compared opaque-pixel
pairs); fresh full-size renders of the first level in all four cartridges are free of
the recurring eight-pixel shear.
There is no sentinel: even-count THUG/THUG2 begin their first coherent ascending
16-byte remap immediately after the ids, while odd-count THPS4/Sk8land have one
zero pad halfword. Metatile references use low
14 bits for the tile index and bits 14/15 for horizontal/vertical flip. Index zero
is the semantic blank for both maps and tiles even when its backing bytes are dirty.

The map reader at `0x08019F40`, with row codec `0x0801A078`, establishes its own
container rather than requiring a guessed stream length:

```
u16 width, height
u32 rowOffsetWords[height]       // relative to the following stream base
u16 rowStreams[]
```

For each row, top command bits 0/1 mean one literal word; 2 repeats the following
u16 `command & 0x3FFF` times; 3 copies that many following literal u16s. Every row
expands to its stated width. Plane 0 is exactly half the record's tile dimensions;
overlay planes may carry one clipped guard row/column. The maximum decoded map
entry closes the raw metatile table exactly, and every low-14-bit tile reference is
within `totalTiles`, across all **37/37** records.

`GbaLaterLevelArt.RenderColourSurface` now composites these painter-ordered planes;
`TryGetPalette` exposes the colour source. The Levels view and `gba-level` main
`level_NN.png` output use it, while the old silhouette is separately named
`level_NN_occlusion.png`. Corpus result: **THPS4 8/8, THUG 10/10, THUG2 7/7,
Sk8land 12/12** full-colour surfaces and palettes. Visual proof reconstructs whole,
coherent College, New Jersey, Boston and Sk8land training levels at the parent
record's exact dimensions, not merely recognizable fragments.

### The four placement models that were refuted first

1. **f1 as a cumulative directory into f0** — refuted: the offset chain is
   non-contiguous (THPS4[0] 53 consecutive of 1780) and never closes on f0's length.
2. **f0 as a placement grid where each object fills its own w×h rectangle** —
   refuted, and refuted *by construction* once each object was shown to appear once.
   Scored 42/880, 56/842, 5/75; the "best" widths tie in blocks, the signature of no
   signal.
3. **Map width from bbox abutment across cell borders** — no peak: scores sit at
   0.78–0.96 for hundreds of widths because the base rate of `y1==128` is itself high.
4. **Map width from ink continuity across the seam** (the strongest oracle available,
   since the art now decodes) — no peak either: best scores 0.03–0.29 with no width
   agreeing between records of the same cart, and **several records score exactly
   0.000 at every width**, i.e. array-adjacent cells share no ink at all.

Model 4's uniform zero was misleading in an instructive way. f0's ordering **is**
spatial, but its entries are run starts rather than per-cell stamps, so comparing "the
object at cell c" with "the object at cell c+W" compared the wrong pair — and the ink
test, being the most specific of the four, failed the hardest on the wrong pairing.
**A specific oracle fails loudly on a wrong model; that is a reason to doubt the
model, not only the search.**

The lesson stands regardless: none of these four would have produced the answer, and
the loader gave it in one sitting.

## SHIPPED (2026-08-31): THPS4-through-Sk8land 3D collision

The four later isometric carts retain a real parametric collision world beside
their tile art. Their parent level records point to it at `+0x34` (THPS4),
`+0x40` (THUG/THUG2), and `+0x44` (Sk8land). The pointed complex closes without
a title/address table:

```
+0x00  u32 width, height
+0x08  ptr u16 cellRecordIndex[width*height]  // begins at header + 0x30
+0x0C  ptr cellRecord[]                       // aligned after the grid
+0x10  ptr heightObject[]                     // immediately after records
...    seven additional valid ROM pointers
```

Cell records are dense and are 12 bytes in THPS4, 20 bytes thereafter. Both
revisions store signed 20.12 base height at `+0`, height-object index at `+4`,
material/classification at `+6`; shape is byte `+0x0A` in THPS4 and `+0x0C`
afterward. Shapes 0–8 are the square/D4 transforms and 9–12 are the four exact
45-degree transforms used by the later dispatcher.

Each height object is 40 bytes and opens with three valid THUMB function pointers.
Slot zero evaluates the surface. Composite objects consult loader-published EWRAM
words and copied object banks. The interpreter now permits only the observed bank
globals (`0x02000910` THPS4, `0x0200D0D0` THUG), the exact relocated-function
destinations/values (`0x02007BE4`→`0x0805003D` THUG2,
`0x0200820C`→`0x0804E3FD` Sk8land, each required to exist as that exact ROM
`{destination,function}` pair), and THPS4's two byte-sized static
scratch reads (`0x0200085C/5E = 0`). Every other EWRAM address fails closed. It also
implements the BIOS integer divide/square-root paths used here; unsupported
execution cannot silently flatten a cell.

The units did not change: one raw unit is 1/4096 world unit and a cell spans
`0x3000` = 3 world units. The 30-unit kill-wall split has a measured gap over the
complete corpus: highest live sample `122879/4096 = 29.9997559`; lowest wall sample
`124927/4096 = 30.4997559`. The renderer and mesh writer classify from the evaluated
surface, never a raw base word.

| cart | levels | grid cells | dense cell records | referenced height-object slots | first mesh triangles |
|---|---:|---:|---:|---:|---:|
| THPS4 | 8 | 14,965 | 5,912 | 662 | 54,637 |
| THUG | 10 | 15,440 | 6,001 | 505 | 51,219 |
| THUG2 | 7 | 12,849 | 5,930 | 643 | 50,523 |
| Sk8land | 12 | 24,925 | 7,306 | 745 | 19,570 |

`GbaLaterCollisionSurfaceTests` pins every level's exact
`width x height / record count / surface count`, executes every referenced height
object over every cell, hashes the complete 3x3 raw-height corpus per cart, and pins
one mesh count plus one rendered collision RGBA SHA-256 per cart. In total this is
37 levels, 68,179 grid cells, 25,149 cell records and 2,555 per-level referenced
height-object slots; no referenced function is skipped.

This is reachable rather than a research-only decoder: carved later levels bind
back to their parent records, the Levels view exposes `CollisionHeightfield`, the
common GBA level mesh route exports the sampled surface, and `gba-level` writes
`level_NN_collision.png` alongside visible `level_NN.png`, palette, and explicitly
named occlusion mask. Later art/collision **UV registration is not yet exact**:
no stored art origin equivalent to THPS2 `+0x64/+0x68` has been found, so the mesh
centres the collision projection on the art as a preview. Crucially, that approximate
projection never culls collision quads; the geometry remains complete.

### 3D rider/model audit

The THPS2 skater locator was run against every later retail cart. None closes as
THPS2's model-header + clip/remap + roster complex; this is pinned as a format
negative, not misreported as “no 3D.” Current model status is:

| cart | 3D model status |
|---|---|
| THPS2 | Shared 266-face skater mesh, 4,772 full-pose morph frames, 221 clips and 15 character palettes export. |
| THPS3 | THPS2 complex absent; its rider/model container remains unidentified. |
| THPS4 | THPS2 complex absent; rider/model container remains unidentified. |
| THUG | THPS2 complex absent; rider/model container remains unidentified. |
| THUG2 | A loose header-like byte sequence fails full-complex closure; rider/model container remains unidentified. |
| Sk8land | THPS2 complex absent; rider/model container remains unidentified. |
| Downhill Jam | Separate Visual Impact format: 24 structurally closed rider variants plus a 94-clip, 13-part pose directory. A selected pose is assembled with the engine's transform and exports to GLB; packed normals and palette/ramp binding remain open. |

Downhill Jam's model banks are **not usable static meshes in isolation**.  Each
contains 13 runs of part-local vertices (8 bytes: `s16 x,y,z; u16 packedNormal`)
and 13 authored face runs (4 bytes: `u8 v0,v1,v2,shade`); face indices address the
complete transformed vertex buffer.  Overlaying the raw runs at their local
origins produces the misleading starburst seen in the first proof render.

The missing assembly step is now code-proven.  A BizHawk read watchpoint on the
live model-19 vertex bank (`0x08EB7A9C`) landed in the ARM routine copied to IWRAM
`0x030045BC`; its byte-identical ROM source is `0x080009DC`.  The routine consumes
one `0x50`-byte pose frame: a 2-byte header followed by 13 records of
`{s8 tx, s8 ty, u8 tz, u8 ax, u8 ay, u8 az}`.  Angles are 256 steps/turn.  For
each part it applies X rotation, the engine's handed Y stage (Z flips at B=0), Z
rotation, then the independent `(tx,ty,-tz)` origin.  The face consumer at
`0x08000C0C` multiplies each face byte by the 8-byte transformed-vertex stride,
confirming global rather than group-local indices.  `ApplyPose` preserves that
rotation order and handedness but evaluates the byte angles with floating-point
trigonometry; the original renderer uses a 512-scale integer sine table, so this
is a faithful model-space assembly rather than a claim of bit-exact projection.

The pose directory is found structurally at ROM `0x00E71808`: zero, frame stride
`0x50`, table offset `0x10`, group count 13, clip count 94, then monotone relative
clip offsets.  The runtime-verified pointer `0x08EA4520` is clip 79 frame 0.  The
shipping `gba-dhj-model` command defaults to that coherent pose and exposes
`--clip`/`--frame`; its GLB retains all 110 faces of the live model (two connector
triangles that collapsed in the raw overlay become valid after assembly).
`GbaDhjModelTests` pins the 24-model census, exact live banks/hash, the unique
animation directory, decoded pose bytes, anatomical part-origin ordering, GLB
bounds and face count.

## SHIPPED (2026-08-31): Downhill Jam perspective courses (`gba-level` / `gba-dhj-level`)

Downhill Jam's course is a separate Visual Impact polygon engine, not the later
Vicarious Visions isometric format.  The live loader at Thumb `0x080066EC` closes
the complete package rather than a projected frame buffer.  In the first course,
resource ID `0xED` loads at ROM `0x00998BA4` (bus `0x08998BA4`); the paired texture
is resource `0xEC`.  Subsequent course/texture IDs advance by two.

The course header is self-relative and has this structurally validated layout:

| header | section |
|---:|---|
| `+00` | 6-byte vertices `{s16 x,y,z}` |
| `+04` | 14-byte indexed faces `{u16 v0,v1,v2, uv0,uv1,uv2, material}` |
| `+08` | `u32 chunkCount`, then `chunkCount+1` centre records `{s32 y,z,x}` |
| `+0C` | count of 16-byte placed-object records |
| `+10` | first road edge: `u16 count`, then 6-byte signed XYZ points |
| `+14` | second road edge, or `0xCDCD` on the final bonus/test course |
| `+18` | collision-polyline pool |
| `+1C` | 16-byte placed-object bank |
| `+20` | `(chunkCount+1)` 0x30-byte streaming/chunk records, ending at `+00` |

Chunk fields `+00/+02` are inclusive vertex bounds and `+04/+06` are half-open
face ranges.  The section differences close the complete vertex/face banks; all
faces reference bounded vertices and all chunk ranges cover the banks exactly.
The ARM face consumer at `0x0800072C` confirms the record layout: material low six
bits select a texture page, 63 selects a flat palette fill, and the flat palette
index is `material >> 9`.  The paired texture resource has a 240-colour BGR555
palette and 128x128 indexed pages.  Page zero is sampled every other texel by the
engine into 64x64 and its authored UVs use that 64-unit range; all other pages and
UVs use 128.  Palette index zero is the magenta transparency key.

All four non-`FFFFFFFF` chunk fields `+10/+14/+18/+1C` are packed collision-list
references: the low 24 bits are a halfword offset from the `+18` pool and the high
byte is a nearby point/segment cursor.  Each list is `u16 pointCount` followed by
`pointCount` records `{s16 meta,s16 x,s16 y,s16 z}`.  Consumers at `0x08015134`,
`0x080153E0` and `0x080154B4` use the XYZ fields at stride eight and connect points
sequentially.  The unique sorted lists abut exactly through the pool, apart from a
permitted final two-byte alignment pad before the object bank.

The US retail-ROM census is pinned across all 11 packages:

- chunk counts: `510,702,470,440,530,495,634,440,640,630,629`
- vertices: `11761,14091,8624,10452,7517,4812,13251,4695,13408,7952,10905`
- faces: `14219,16764,11642,12304,11089,6952,15568,6794,16629,10645,12236`
- texture pages: `12,10,10,12,13,10,20,16,14,14,2`
- unique collision lists: `97,97,44,51,66,42,56,39,57,58,13`
- first/second edge counts: `511/511,681/681,471/471,441/441,531/531,496/496,661/635,441/441,631/631,631/631,630/0`

`GbaDhjCourse` discovers packages by this closure without retail offsets, and
`GbaDhjCourseGeometryWriter` exports every non-degenerate visual triangle with
exact palette/texture materials; the parser retains the complete indexed face
bank, while the common mesh adapter deliberately omits authored zero-area
records. `gba-level` detects BXS ROMs and delegates to the same path as the
explicit `gba-dhj-level` command, producing `course_NN.glb` and
`course_NN_collision.glb`.

The collision GLB is deliberately a **viewer proxy**, not a claim that collision
was authored as triangles.  Every exact referenced polyline and each available
road edge is widened symmetrically to a one-source-unit ribbon so triangle-only
viewers display it.  A filled edge envelope is added only when both authored edge
arrays have exactly equal counts.  Course 6's `661/635` arrays are not ordinally
zipped, and course 10's absent second edge is not invented.  The 16-byte
placed-object bank is structurally bounded but its fields and referenced object
geometry remain undecoded/unexported.

A discarded lead remains useful: `0x087BA78C..0x087BB800` is exactly 4,212 bytes
(54 x 78) and resolves as a multi-glyph font atlas, not course data.  The earlier
occlusion-mask-only renders were therefore assets, not level extraction.

| DHJ geometry capability | status |
|---|---|
| 24 rider variants | Posed static GLB from any bounded clip/frame; all authored faces retained. |
| Rider animation | Pose frames decode, but animated GLB tracks are not emitted. |
| Rider appearance | 13 diagnostic group colours; packed normals and palette/ramp binding remain open. |
| Other 3D objects | The 16-byte placed-object bank closes, but its fields/object meshes remain unidentified. |
| Full course viewing | Complete indexed banks parse for all 11 packages; all non-degenerate perspective triangles and texture/palette materials export. |
| Course collision | Exact sequential collision/edge paths export as documented viewer ribbons; equal edge arrays also get a filled viewer proxy. |

## MEASURED (2026-09-01): the THPS3/THPS4 riders ARE real-time 3D, on a library
## THPS2 also ships

The rider hunt on THPS3-through-Sk8land had stalled at two *output* anchors, one
transform stage downstream of any geometry. Walking each one back closes the
question and, unexpectedly, ties three carts together.

### The renderers

**THPS3.** Every frame: ROM `0x0800CED0` calls `0x08029514` with the skater object,
which reads `[obj+0x08]` as an upload descriptor and calls the wrapper `0x080205C8`;
that loads dest `[desc+0x0C]` = `0x06010AC0` (OBJ tile 86) and src `[desc+0x08]`,
then indirect-calls the pointer in `[0x020012D0]`. Behind it is an IWRAM ARM 3D
library (ROM image `0x087FAD34`): vertex transform `0x087FCC90`, backface cull plus
a 192-bucket depth sort `0x087FCBDC`, bucket walk `0x087FCEC4`, triangle rasterizers
`0x087FCFC4` / `0x087FD2C4`. **THPS4 is the same library relocated** (transform at
`0x087EEAF4`), driven by wrapper ROM `0x0803171C` through descriptor EWRAM
`0x02031688` to OBJ destination `0x060109A0`.

**The transform is a 3x3 integer matrix.** Read it directly:

```text
ldrsb sb/sl/fp,[r3],[r3,#1],[r3,#2]   signed-byte translation
ldm   r0!,{r4,r5,r6}                  4 vertices packed as 3 signed bytes each
mul   r7,[r2+0x00],x ; mla [r2+0x04],y ; mla [r2+0x08],z ; add sb ; asr #24
mul   r7,[r2+0x14],z ; mla [r2+0x10],y ; mla [r2+0x0C],x ; add sl
mul   r7,[r2+0x18],  ; mla [r2+0x1C]   ; mla [r2+0x20]   ; add fp
```

so the matrix is nine words at `[r2]..[r2+0x20]` and a model vertex is **three
signed bytes**. Pre-rendering is refuted by measurement on both carts: THPS4's
4096-byte raster appears nowhere in ROM, and 104 de-swizzled raster rows searched
whole-ROM yield one chance hit.

### The library is shared, and it dates back to THPS2

An exact 52-byte signature of that transform occurs **twice in THPS2**
(`0x080001B0`, `0x080009E8`), once in THPS3 (`0x087FCC90`), once in THPS4
(`0x087EEAF4`), and **not at all** in THUG, THUG2, Sk8land or DHJ. Those three
later carts nonetheless carry ordinary ARM code in the same quantity as THPS3/THPS4
(52 `bx lr`, 3 `stmfd sp!,{lr}`, 10 `stmfd sp!,{r4..lr}` each, against THPS3's
54/3/7), so their 3D library is an **evolved build of the same thing, not an absent
one** — which is a static lead for the three carts that have no runtime capture at
all, and it does not need an emulator.

### A refuted negative worth remembering

A structural sweep concluded THPS3/THPS4 contain no rotation, on the grounds that a
"complete 2x2 multiply grid (two coefficient registers x two coordinate registers)"
fires 9 times in DHJ and only once in each of THPS3/THPS4 — and that single hit is a
palette fade. The sweep was careful, corroborated against runtime IWRAM captures,
and **wrong**, because the premise does not survive this codegen: the transform
reloads *every* coefficient into `r3` (`mul r7,r3,lr` / `mla r7,r3,r8,r7`), so two
distinct coefficient registers never coexist and the grid never forms. The
disassembly above settles it. **A structural detector's negative is only ever as
strong as its premise; when a negative contradicts a positive walk, disassemble.**

That sweep's positive results stand and correct an earlier claim here: six of the
seven carts share a byte-identical 32-bit Q30 quarter-sine table (1024 entries,
amplitude 2^30, period 4096) at THPS2 `0x08751F18` / THPS3 `0x080AFA58` / THPS4
`0x080AF460` / THUG `0x080CF578` / THUG2 `0x080E3C94` / Sk8land `0x080FE1B0`, and it
is **DHJ that lacks it**. An earlier pass that found "only DHJ has a sine table"
had simply guessed the wrong (length, amplitude) pairs, and the inference drawn from
it — that the later carts therefore had no runtime 3D — was doubly wrong.

### Corrections to previously recorded THPS3 anchors

- `0x08049AE8` is **not** the copy routine; it is a `bx r3` interworking veneer. The
  real target is whatever `[0x020012D0]` holds, which is `0x03004678` in every dump.
- "R3 = 3 at the final upload" was a misreading: R3 is that routine pointer. R2 =
  `0x1C0` is right, and is the OBJ tile-row skip for a 1D-mapped 64x64 8bpp sprite.
- The source buffer is IWRAM **`0x030057E0`**, not EWRAM `0x020194C8`; the latter
  appears in no descriptor in any retained dump.
- The rider's caller is **`0x0802951A`**, not `0x08020A86` — that one is a UI tween.

### THPS3's rider container IS closed (2026-09-01)

A 6-entry directory at ROM `0x08161CA4`, stride `0x14`, and it is the only table of
that shape in the 8 MB ROM. Fields: `w0` mesh, `w1` pose-bank start, `w2` bank end /
per-frame table, `w3` animation clip table (0 = none), `w4` bank compression flag.
`w4` is proven from code, not inferred: `0x08015646` pushes it as the stacked argument
of `0x0802069C`, it lands at `[sp+0x18]`, and that is the exact condition at
`0x080207A8` gating the LZ77 decompress — every `w4==1` bank starts with the BIOS
`0x10` header and record 0 (`w4==0`) is raw.

The mesh header, read out of the constructor at `0x080201A4`:
`{u32 frameStride, u8 part0Verts, u8 part1Verts, u8 part0Faces, u8 part1Faces,
u32 selfPtr == addr+0x0C}`.

Three independent closures, each **exact on all six records** (re-measured directly
against the ROM rather than taken on report):

| rec | stride | verts | faces | selfPtr | face bank ends at `w1` | stride identity |
|---|---:|---|---|---|---|---|
| 0 | 360 | 115+24 = 139 | 215+28 = 243 | ok | ok | animated |
| 1 | 424 | 115+24 = 139 | 215+28 = 243 | ok | ok | static |
| 2 | 412 | 112+24 = 136 | 207+28 = 235 | ok | ok | static |
| 3 | 388 | 103+24 = 127 | 202+28 = 230 | ok | ok | static |
| 4 | 328 | 108+0 = 108 | 196+0 = 196 | ok | ok | static |
| 5 | 28 | 8+0 = 8 | 12+0 = 12 | ok | ok | static |

`frameStride == 12 + 3*ceil4(v0)` when animated, `4 + 3*ceil4(v0) + 3*ceil4(v1)` when
static; the two forms cannot collide. `(w1 - w0 - 12) / 12 == faces`, so the 12-byte
face bank ends **exactly** where the pose bank begins. Face indices are tight per
part — part 0 spans exactly `[0, v0-1]` and part 1 exactly `[v0, v0+v1-1]`, both ends
touched, over all 1,159 faces.

Record 0 is the animated rider and its raw bank closes arithmetically:
`3*24 + 5024*360 = 1,808,712 = w2 - w1` exactly — **5,024 pose frames** of a
139-vertex, 243-face model. Records 1-5 LZ77-decompress to exactly their declared
size, itself an exact multiple of the stride (25/25/28/1/1 frames).

Vertices are three signed bytes, four per three words, confirmed from the transform's
own loads at `0x087FCC90`.

**Closed the next day (see the SHIPPED section below):** the clip table at
`0x08163124` is `{u16 tickStart, u16 tickCount}` into a tick→frame remap, and
record 0's 17,016-byte `w2` region IS that remap. Read as frame ranges, entry 13 =
`(6322, 23)` exceeded the 5,024-frame bank; read as a tick range it names frames
3899..3920 then 1275, and the table continues past `(0,0)` authored-empty entries to
239 clips. THPS4's rider is an `S3D` version-6 model at `0x080C8550` and is not
closed; `S3D\x06` is THPS4-only, while an `S3D\x0B` header family with the same word
shape appears in THUG, THUG2 and Sk8land (an unverified lead noted by the 2026-09-02
audit).

## SHIPPED (2026-09-02): the THPS3 rider

`GbaThps3RiderModel` + `GbaThps3RiderGeometryWriter` / `GbaThps3RiderAnimatedWriter`,
carved as `models/00_rider.chr.gba` and routed through `mesh`, the Meshes &
Characters tab and the Animations pane like the THPS2 skater (`GbaRiderClips` is the
shared clip catalogue). Pinned by `GbaThps3RiderModelTests`.

- **Clip table = THPS2's grammar.** The remap after the bank has 8,507 entries (the
  region is 17,016 bytes: 8,507 u16 plus 2 bytes of alignment), every entry is a
  frame below 5,024, every clip's tick range is inside it, and the furthest tick
  aligned to 4 bytes equals the region exactly — the same closure that fixes the
  THPS2 clip count. 239 clips, 7 authored-empty, 7,207 of 8,507 ticks referenced;
  the remap holds each frame for two ticks, so the authored cadence is 30 poses/s.
- **Faces are textured.** `{u8 v0,v1,v2,0; u8 u0,v0,u1,v1,u2,v2; u8 material; u8
  flag}`, indices global (part 0 exactly `[0,114]`, deck exactly `[115,138]`). The
  library's textured rasterizer (`0x087FCFC4`) packs `(v & 0x3F) << 6 | u` and does
  `ldrb [r3, idx]`: a **64×64 8bpp page** whose base the bucket walk (`0x087FCEC4`)
  receives in `r3`; the setup shifts each byte by 22, so a byte is a **6.2 fixed-point
  texel** (max 253 = 63.25). When `r3 <= 0xFF` the walk takes the flat rasterizer
  (`0x087FD2C4`) with colour `r3 + material`; the flag byte is read by neither, nor
  by the cull/sort (`0x087FCBDC`). Material takes 14 values (max 22), flag 1..8.
- **The page is NOT located.** The live IWRAM render descriptor (`0x03004718`) holds
  the faces (`0x08169B8C`, copied to EWRAM `0x02009900`), the pool base
  (`0x0816A738`), the current frame's vertices (`0x081A6BF4` = frame 686 + 12) and
  the deck (`0x0816A6F0`) — no page pointer. No 4 KB window in EWRAM/IWRAM/VRAM
  scores above 0.90 on the sprite's 78-index set, the only whole-ROM window above
  0.9 (`0x7FE070`) is zero-fill, and the eight 4,096-byte LZ77 streams are sprites.
  The export carries the UVs (`TEXCOORD_0 = byte/256`) and diagnostic materials.
- **Deck translation proven.** The 24 deck vertices are stored once ahead of the
  pool; the EWRAM copy at `0x0200A484` equals them plus frame 686's header bytes 4–6
  (`0,0,-9`) on all 24. Bytes 0–2 match the pose AABB centre on only 28/296 frames
  and bytes 8–10 (`0,1,-2` at 686, nonzero on 4,942 frames) do not move that copy;
  a rotation-convention search over the deck/feet geometry did not separate from a
  no-rotation baseline (2.70 vs 2.88), so both stay undecoded and unapplied.
- **Static records 1–5** LZ77-decompress to 25/25/28/1/1 whole frames of the static
  layout `{u32, part0, part1}`; their role is not established and they do not export.
- **Census:** static 243 triangles / 14 materials; `--gba-animations` writes 232
  files (180 animating, 52 whose every frame is the base pose), 5,295 keys, 35 MB in
  40 s; the Khronos validator reports 0 errors / 0 warnings on all 232.

## CLOSED (2026-09-01): three Downhill Jam questions

**The final pose clip is bounded.** The four spare bytes per clip are not a trailing
playback value, as recorded — they are a **prefix stating that clip's frame count**,
and the directory offsets point past it. Measured on the shipped US ROM: the u32 at
`ClipOffsets[i] - 4` equals clip i's derived frame count for **93/93** bounded clips,
while reading it as a trailer of clip i matches only **11/93** (chance) and matches
the *next* clip's count 92/92. Clip 0's copy sits at `0xE71990`, exactly where the
94-entry offset table ends, with no preceding clip to have trailed it — which
refutes the trailer reading outright. The final clip's prefix at `0xEAB214` states
25, and `0xEAB218 + 25*0x50 = 0xEAB9E8` lands byte-exactly on the first `JBOG`.
(`JBOG` is real and structural: 24 records, the tag is `GOBJ` stored little-endian,
`+0x04` is a constant `0x20`, `+0x08`/`+0x0C` are the vertex/face counts, and every
rider model in the ROM sits at `+0x38` of one.)

**The stored per-vertex u16 is a texture coordinate, not a normal.** Byte `+6` is U
and byte `+7` is V into a 32x32 8bpp page. Three independent proofs: the rider
transform copies the field **verbatim without rotating it** (a normal on a rigid part
would have to rotate), the level renderer injects the same u16 *per corner* from a
14-byte face record, and the sole consumer — the rasterizer — splits it into low and
high bytes, builds affine screen-space gradients and fetches `texbase[V*stride + U]`.
Geometry agrees: model 19 group 0 is the skateboard deck, a flat 6-vertex plane with
one geometric normal, yet its six stored values are all distinct and vary linearly
with position (V tracks length x = -59,-46,51,67 -> 0,4,27,31; U tracks width
y = -13,0,+10 -> 19,25,31, both centreline apex vertices taking the exact midpoint
25). 44 candidate normal decodes score 74.54 degrees mean error against a shuffled
control of 77.44 — no fit at all.

**The placed-object record is decoded.** 16 bytes:
`{s16 X, s16 Y, s16 Z, u8 Type, u8 runtimeFlags, u16 runtimeCounter, 6 pad}`, of
which only `+0x00..+0x06` are authored. The missing link was the index: **chunk
record `+0x20` and `+0x24` are s32 object indices into this bank** (-1 = none),
1,395 references across all 11 courses with zero out of range. Positions are world
XYZ in the vertex bank's own space (the engine subtracts the camera's X/Y/Z from
exactly those three halfwords and hands them to the same projection routine the
course triangles use); all 1,344 objects lie inside their own course's vertex AABB,
and the median distance to the nearest centre-line point is 71.2 units against a
control median of 1,607-8,613. There is **no along-track distance field** — the
ordering is carried by the referencing chunk index, not by anything in the record.

## MEASURED (2026-09-03): three follow-ups after the THPS3 rider shipped

### The rider texture page is a RENDER-JOB field, and it is built at load

Both carts state the page. An IWRAM **render job** holds
`{u32 rasterBuffer, u32 count, u32 pageBase, face records…}`: THPS3 at
`0x03006E88` = `{0x030057E0, 0x7E, 0x03004800, …}` and THPS4 at `0x03006EDC` =
`{…, 0x41, 0x030033E4, …}` — the same struct at almost the same IWRAM address in
both. The face records that follow are the ROM's own 12-byte faces with **byte 3
overwritten by the depth-sort link** (`0xFF` live vs `0x00` in ROM), which is the
`orr r7, r7, fp, lsl #24` in the cull/sort at `0x087FCBDC` and independently
confirms both the face grammar and why ROM byte 3 is always zero: it is scratch.

Rendered through the live OBJ palette both pages are unmistakable skin atlases —
THPS3 face/white shirt/jeans/red board, THPS4 face/plaid shirt/graphic tee/skull.
Each is 4,096 bytes of 8bpp indices into OBJ palette entries 128-255, arranged as
16 ramps of 8 shades.

**They are not stored art.** Neither page, nor the page minus the 128 palette
offset, occurs in the ROM raw or inside ANY BIOS-LZ77 stream, in linear or 8×8
tile order, whole, by 32×32 quadrant, or **as a single 8×8 tile: 0 of 64 tiles
per cart are found verbatim anywhere** (THPS3 445 streams, THPS4 53). The OBJ
palette entries 128-255 are likewise absent. A "4bpp shades plus a per-tile ramp"
reading — the scheme the level art uses — is refuted too: a page tile carries 2-9
distinct ramps (median 4), not one. So the loader composites and index-remaps it,
and the next experiment is a write watch on `0x03004800`-`0x030057FF` (THPS3) or
`0x030033E4`-`0x030043E3` (THPS4), plus a store watch on the job's `pageBase`
field, to find the compositor and what it reads. Until then the export carries the
authored UVs with diagnostic materials.

### THPS4's `S3D` v6 rider is THPS3's mesh in a section-table wrapper — the poses are not

Header `S3D\x06` at `0x080C8550` followed by words that are S3D-relative section
offsets/counts: `[3]` = 202 clips at `[7]` (`+0x1C308E`, `{u16 tickStart, u16
tickCount}` — entries 1–4 are THPS3's own `(62,10) (100,31) (156,21) (177,36)`),
`[6]` = the tick→frame remap (`+0x1B84AC`, u16, values ≤ 5,843), `[2]` = 22,001 =
exactly the remap's length INCLUDING the 744-byte zero pad that `[5]` points into
(`(0x28B5DE − 0x2809FC)/2`), `[8]` = 0x4C = the face bank (267 twelve-byte faces
of THPS3's exact grammar; face 0 is THPS3's face 0 byte for byte bar the flag), `[11]`
= 0xCD0 = its end, then three static vertex blocks — 24 verts at 0xCD0, THPS3's
24-vertex deck byte-identical at `[12]` = 0xD18, and 20 more (two 8-vertex boxes)
at `[18]` = 0xD60 — with `[9]` = 0xD9C. The pose stream at `[4]` (`+0x18185D`, an
ODD offset) runs 224,335 bytes for 5,844 frames: **38.4 bytes per frame**, so THPS4
does not store per-frame vertex sets; it is a compact (per-part transform or delta)
encoding that needs the renderer walk. No THPS3 frame occurs raw in THPS4. The
string table just before the S3D (`0x0C84C8`: "Bluntslide", "Nose Bluntslide",
"Smith", "Tailslide", "Feeble", "Crooked", "5050", "5-0", "Nosegrind" …) is
referenced from EWRAM `0x02000510` — a trick-name source for THPS4's clips.

### The later carts' art origin is not a stored pair near the level record

A silhouette fit (intersection-over-union between the collision mesh's projected
footprint and the art's drawn region, every integer origin at once by FFT;
`TestOutput/gba-origin/origin_iou.py`) recovers THPS2's stored Hangar origin to
(−7, −3) px, biased by the rim of art drawn past the collision floor — coverage
alone saturates, and the lower-silhouette cue lands 40 px off at 35σ because of
that same rim. Applied to all 46 THPS3–Sk8land levels (median IoU 0.56), a field
search over every 2-byte alignment of the parent record, every struct it points
at and every struct those point at, in s16/u16/s32/24.8 and ×2/×4/×8/×16/×48
scalings, finds NO pair within 40 px of the fit on more than 2 of 9 levels (the
same search recovers THPS2's `+0x64/+0x68` from its fit exactly). THPS4's parent
record tail is `{ptr?, ptr small-struct, ptr shared, ptr collision complex, ptr
art record, u16 pair, u16 pair}`, the collision header is `{w, h, 10 ptrs}`, and
the art record's sixth pointer is a list of `{u16 type, s16, s16, s16, s16}`
records — none carries the origin. Exact registration therefore needs THPS2's
route: the engine's world→screen code (skater world position at the collision
query chained to the OAM position), not a data fit. The fitted origins are kept
under `TestOutput/gba-origin/iou_results.json` as search keys only.

## OPEN DEFECT (2026-09-03): THPS4's water climbs the pier walls

Reported from `gba-level` output for THPS4 level 05 (parent record `0x080B0E4C`,
4096x2400, the marina). Along the pier walls the sea is drawn as a 16-pixel
STAIRCASE climbing the wall face, above the waterline, over wood that should be
solid. Reproduced exactly: a fresh render is byte-identical to the reported PNG,
and a Python reimplementation of `RenderColourSurface` reproduces the shipped
image to 0 of 9,830,400 differing pixels, so the analysis below is of the shipped
path itself.

**Ruled out, each by measurement:**

- *Plane order.* The stepped pixels are painted by plane 0 (the ground map) with
  water metatiles 5-12; across the whole level the overlay plane paints just 17
  sea-coloured pixels. Water is drawn first and the overlay second, as intended.
- *Overlay alignment.* Scanning the overlay against the ground over every shift in
  {-16,-8,0,+8,+16} squared, the best (-8,-8) leaves 35,716 sea pixels in the test
  window against 35,796 at zero offset — 0.2%, noise. The overlay is where it belongs,
  and its own boundary metatiles are clean isometric wedges that DO smooth part of
  the waterline.
- *The blank-cell skips.* Metatile 0 and tile 0 are genuinely all-zero in this cart
  (all four of metatile 0's tile refs are 0; tile 0's 32 bytes are zero), so
  skipping them is correct here.
- *The row-RLE decode.* Every row consumes exactly to its declared width. Rows
  legitimately SHARE stream offsets (110 distinct offsets over 150 rows, one shared
  by 15), so "row ends where the next begins" is not a valid check and its
  mismatches are deduplication, not corruption.
- *The 4bpp path*, already pixel-pinned by the corpus hashes.

**What the data says:** the ground map itself places water metatiles at those
cells and the overlay is empty there. The level record's only unread pointers are
`+0x30`, a BGR555 palette shared by all eight levels, and `+0x2C`, a per-level
table whose first entry is `{count 8, 3, then 1,2,3…14}` — the water metatiles are
an ANIMATION SET, 8 frames, which the engine presumably cycles. Neither is a third
map.

**Not settled:** whether the stepped waterline is authentic art or an upstream
decode error. The cart's own occlusion mask marks 5,673 of the 11,560 stepped-water
pixels as foreground scenery against 0 of 120,000 open-sea control pixels, which is
suggestive — but it is NOT proof, because the occlusion asset's registration to the
colour art is exactly the unproven art-origin problem recorded above, so the two
images may be offset by an unknown amount. Settling this needs an emulator capture
of level 05; the retained AT6E captures never reach it (their most water-like frame
is a road bridge).

## SHIPPED (2026-09-03/04): every remaining rider — THPS4's `S3D` v6 and THUG / THUG2 / Sk8land's v11

This closes step 1 below and **supersedes** the "the poses are not [closed]" half
of the v6 section above: THPS4's pose stream is not a compact transform encoding.
Its 19-word header states four per-part vertex and face counts as BYTES inside
words 4 and 5, and 38.4 bytes/frame is the AVERAGE over a stream whose animated
part is one small piece; read per part, the frame stride is exact. Six models
carve (`models/NN_{rider,model}.chr.gba`) and the rider's 202 clips export.

**The v11 generation is located by closure, not by its tag.** Header = 37 u32 =
`0x94`, stated in `w[3]`, every offset record-relative: `{tag, frameStride,
frameCount, headerSize, staticEnd, faceCount[7], 0, vertexCount[7], 0,
staticVertexOffset[7], 0, frameOffset[7], 0}`. Faces are the family's 12-byte
record with the material moved to byte 3 (THPS3/THPS4 keep it at byte 10), and
indices are **part-local**. Static blocks chain from the face bank's end at
`3·ceil4(v)` each and must land exactly on `staticEnd`; a frame is a 4-byte
header then, per part, either the animated part's `3·ceil4(v)` bytes or an 8-byte
`{translation, 5 undecoded}` record, summing to the stated stride; clips are
`{u16 frameStart, u16 frameCount}` and, unlike the earlier carts, index frames
DIRECTLY — no tick→frame remap — forming an exact contiguous partition, so the
table self-terminates.

With the tag test removed and the header size left free, a 4-byte-aligned scan of
THUG, THUG2, Sk8land, THPS3 and Downhill Jam (48 MiB, ~94,000 candidates past the
pre-gate) accepts **exactly the 17 tagged records and nothing else**, both ways.
The discriminating rung is the per-part index closure: before it the ladder
stands at 111 accepts / 94 false positives, after it 17 / 0. Note the rung is
`max == count-1`, deliberately weaker than "every index used" — THUG's
`0x0869A3EC` and its Sk8land twin leave six of 173 vertices unreferenced, and the
stronger form rejects them.

Census: THUG 9 models, THUG2 4, Sk8land 4. THUG's and Sk8land's riders are the
same record byte for byte (4 parts, 218 verts, 300 faces, 5,816 frames, stride
352, 202 clips, 2,052,136 bytes); THUG2's is its own 7-part rig (245/365/4,968/
388/193). All nine THUG models convert with 0 glTF validator errors.

### The validation that could not pass by accident: it is a shopping cart

The rider's part 3 (49 vertices, 34 faces, the only user of colours 142/143)
renders as an unmistakable **shopping cart** — a fan-triangulated basket, a
wheeled frame, four diamond wheels and a handle rail — and THUG2 ships one too
across its parts 5 and 6. Clip 200 poses the skater sitting in it. A garbled
decode does not produce that, so the whole ladder (part split, part-local
indices, static-block chaining, per-frame rigid records) is confirmed by
recognition rather than by counts alone.

The cart is parked: its translation is `(-1,-3,0)` on 5,683 of 5,816 frames and
lifts to `z = 21` only over frames 5711-5815, which are exactly clips 197-201.
**No field gates its drawing** — the frame header's fourth byte is 0 on every
frame, and the rigid record's byte 7 reads 15 inside the riding clips exactly as
it does outside them. Per-part visibility is runtime state here as it is on PS1,
so the export keeps the geometry and the parked cart overlaps the skater in the
other clips. Pinned by `GbaS3dModelTests`.

## MEASURED (2026-09-04): the page compositor, its part table, and why the page is not in ROM

The write watch proposed above was run (BizHawk 2.6.3, `TestOutput/gba-page/`).
It found the compositor, and the answer explains every earlier negative.

**The page is an atlas, not the render target.** They are separate 4,096-byte
buffers and could be confused: IWRAM `0x03004800` is the texture page, while the
skater the player sees is rendered into VRAM `0x06010AC0` (OAM object 13, tile
86). Rendering VRAM in GBA tile order shows the finished textured skater;
rendering the IWRAM page in tile order is noise and in LINEAR order is the atlas.
They agree on 44 of 4,096 bytes, so the atlas really is a texture, not a frame.

**The page is assembled by an IWRAM blit at `0x03000710`** (ARM), whose whole body
is `dst[y][x] = paletteBase + src[y][x]`:

```
03000710  push {r4-r7,lr}          ; blit(r0=src, r1=page, r2=stride, r3=x,
03000714  ldr  ip,[sp,#0x14]       ;      [sp+0]=y, [sp+4]=w, [sp+8]=h, [sp+12]=base)
0300071C  mla  r2, r7, ip, r3      ; dest = page + stride*y + x
03000754  ldrb r3,[r0,r2]
03000758  add  r3, r6, r3          ; <- the per-part palette base
0300075C  strb r3,[r1,r2]
```

**That `add` is why the assembled page is not in the ROM.** Each part carries a
different base (observed 0x8C, 0xA4, 0xBC, 0xC4, 0xEC, 0xF4), so no page row is
any ROM run plus one constant — confirmed by searching every 64-byte page row's
difference signature (offset-invariant) against the whole ROM: 0 matches.

**The part table is in ROM at `0x0816815C`, stride 0x14**, and is a clean atlas
partition — `{u32 x, u32 y, u32 w, u32 h, u32 slot}`:

```
0816815C   0, 0,21,21   slot 2      08168198  21,11,11,10  slot 7
08168170  21, 0,11,11   slot 3      081681AC  32,11,11,10  slot 4
08168184  32, 0,11,11   slot 2      081681C0   0,21,43,21   slot 1
```

The records the live trace captured at the call site match these word for word.
The fifth word is a small index, not a pointer, so the art address is computed
from it plus a per-character base — that binding is the one piece still open.

**The art streams are in ROM at `0x0832xxxx`-`0x0835xxxx`** and are decoded one
part at a time into stack scratch, then blitted. The caller is `0x0802D0A4`;
`0x0802D09A` calls the cart's own decompressor with `r0` = scratch, `r1` = the
stream. Traced stream headers: `0x00004400`, `0x0001BC10`, `0x00007C10`,
`0x00003C00`, `0x00038810` — the BIOS header SHAPE (`{u8 type<<4 | flags, u24
decompressed size}`) but the cart's own dispatcher at **`0x08044464`**, which
takes the top nibble of byte 0, bounds it at 8 and jumps through a 9-entry table
at `0x08044494`. Case 0 is a raw DMA copy (`0x84000000 | ((size-4)>>2)` into
`0x040000D4`), which is why the fill was invisible to write watches; cases 1-3
and 8 call thunks `0x0804968C`-`0x080496A0`.

Also ruled out, extending the earlier search: the page is not the output of ANY
BIOS codec — all 5,750 candidate LZ77/Huffman/RLE headers in the ROM were decoded
and searched, not just LZ77 — and it is not present in EWRAM at capture time.

### The parts are ORDINARY BIOS LZ77, and the rebuild is verified (2026-09-04)

**There is no bespoke codec.** The dispatcher's cases are BIOS SVC thunks —
`0x08049694` is SVC `0x11` (LZ77UnCompWram), `0x08049690` SVC `0x12`,
`0x0804968C` SVC `0x13` (Huffman), `0x080496A0`/`0x0804969C` SVC `0x14`/`0x15`
(RLE), `0x08049688`-`0x08049680` SVC `0x16`-`0x18` (the diff filters). Case 0 is
the raw DMA copy.

So the art is findable, and it was found: the four part rectangles captured off
the running game (their source bytes read out of the blit's scratch) all appear as
**plain BIOS LZ77 streams in the ROM**, three at exactly the addresses the trace
recorded — `0x0834CAE0`, `0x0834DDB8`, `0x0835CB70`. The earlier search failed
because it looked for the ASSEMBLED page, which the per-part palette offset
guarantees can never be in the ROM.

**The layout table is indexed by PART ID, which is the record's own index** — its
fifth word is something else, and reading that word as the id is what made the
first rebuild attempt score zero. The eleven records at `0x0816815C` tile the
64×64 atlas exactly: `(0,0,21,21) (21,0,11,11) (32,0,11,11) (21,11,11,10)
(32,11,11,10) (0,21,43,21) (0,42,5,11) (0,53,5,11) (5,42,16,22) (21,42,43,22)
(43,0,21,42)`. The pairing is proven by the trace: `r5` stepped
`0x0816815C+0x14*i` while `r1` walked the part list's ids 0,1,2,3,4,5,8.

**Per-character part lists** start at `0x081674A8`, stride 12:
`{u32 partId, u32 artPointer, u32 palettePointer}`, terminated by part id 11 with
null pointers. Eleven such lists sit consecutively; characters share most parts and
differ in a few (the head). The palette is the block immediately BEFORE the art —
n BGR555 entries then four zero bytes — so a part carries its own colours, and two
parts with byte-identical palettes get the same base.

**Verified by reconstruction.** In the retained frame-8400 capture the page sits at
IWRAM `0x030047D0` (it is not at a fixed address — the frame-633 build put it at
`0x030048F8`), and with that base three parts of list `0x081674A8` reproduce the
captured page **byte for byte** as `art + constant`. Every wrong base and every
wrong id mapping scores zero, so this is a decode rather than a fit; the three that
match are the parts this character shares with that list, which is also why the
other five do not.

### The palette base, and what the layout record's fifth word is

Reading the caller's prologue settles both. `0x0802D012` takes the part id, scales
it by 20 and indexes the layout table; `0x0802D020` loads the record's FIFTH word
and uses it two ways — as an index into a second array at **`0x08168138`**, and as
the COUNT of words to add up. `0x0802D02A` seeds the accumulator with **128**. So:

```
paletteBase = 128 + sum(paletteSizes[0 .. fifthWord-1])
paletteSizes @ 0x08168138 = 12, 24, 24, 8, 8, 4, 28, 8, 12, ...
```

The fifth word is a **prefix index into the palette-size array**, not an id — which
is why two parts that share a palette (0 and 2, both fifth = 2) get the same base,
and why the bases are not a hash: identical palettes can sum identically while
sitting at different bases.

Checked against all four traced blits: part 5 → 140, parts 0 and 2 → 164, part 10 →
208, every one exact. (The 208 blit is part 10, whose rectangle is the 21×42 one
the trace actually carried; attributing it to part 8 was the last error here.)

**Everything needed to rebuild a page statically is now in hand:** the layout table
(record index = part id), the size array and the 128 seed for the base, the
per-character part list, and LZ77 art with its own palette in front of it. Page
pixel = `base + art[j*w + i]`, and OBJ palette entries `base .. base+n-1` are that
part's colours. What is still runtime-selected is which part list a given character
uses. **SHIPPED** as `Core/Formats/Gba/GbaRiderTexturePage.cs`: the THPS3 rider now
exports wearing its own skin.

### The parts come in TWO storage forms, and the header says which

A part is either a BIOS LZ77 stream expanding to one byte per texel (header type
`0x10`), or the dispatcher's RAW case (type `0x00`) carrying **two texels per byte,
high nibble first**, `size - 4` bytes at `art + 4`. The nibble order is measured,
not chosen: against the captured page, high-first reproduces every row of all five
raw parts of one character and low-first reproduces one row in eleven. With both
forms decoded, all eight of that character's parts reconstruct byte for byte.

### THPS4 does the same thing with its own writer (next step)

THPS4's page is written from ROM `0x080045A4` (the hit lands at `0x0800460C`
inside its unrolled body), called from `0x0803DAF6`, with the page base in `r8` =
`0x030033E4` — the address the render job states. It is the same shape: `dst =
base + src`, the caller carries the identical prefix-sum loop, and `r0` at the
write held 164 and 174, palette bases in the same range. Two differences to
transcribe: the seed is `0xA0` (160, not 128), and the copy is
transparency-aware — it skips a source byte of 0 instead of writing it, so index 0
is a hole rather than a colour. The writer walks 64 bytes per row (`cmp r2,#0x3F`),
so THPS4's parts look like full-width strips rather than THPS3's rectangles. Its
layout and size tables still need locating; the THPS3 layout shape is NOT present
in THPS4, THUG, THUG2 or Sk8land (a scan for a non-overlapping 20-byte-record
partition of a 64x64 page finds none), so each later cart needs its own trap.

**A BizHawk 2.6.3 gotcha that invalidates earlier negatives:** this build appears
to keep only ONE memory-write callback live. Thirteen watches registered fine
(distinct GUIDs) yet every hit came from the last one, and a single watch at an
address that had reported nothing then fired immediately. Never conclude "nothing
writes here" from a multi-watch run. IO reads through the System Bus are likewise
junk (`memory.read_u32_le(0x040000D8)` returned `0x22802280`).

### THPS4's rider page is SOLVED and shipped (2026-09-05)

Read out of the walker at `0x0803D20C` and its three part callers, then checked
against the data. **The tables:** a nine-entry slot table at `0x080C5568`, each
entry pointing at an array of 36-byte option records `{u32 id, u32 parts*, u32
decals*, u32, -1, u32, u32, 0, 0}` that ends on a first word of `0xFFFFFFFF`
(12/14/15/27/4/5/6/15/36 options); both lists are 12-byte `{u8 partId, 3, u32
art, u32 palette}` entries ending on part id 7 — the parts list carries body
parts 0-4, the decals list parts 8-11. A part-5 deck-art table of 190 entries sits
at `0x080C55A4`. **The art:** every one of the 202 distinct streams is a BIOS RLE
stream (`0x30`) expanding to exactly 4,096 bytes — a whole transparent-keyed page,
not a rectangle — which is why the THPS3 layout shape is absent. **The palette
rule** is the prefix sum THPS3 has, seeded at `0xA0`: sizes `24,8,16,16,8,24,72`
at `0x080C8334`, parts 0 and 6 short-circuiting to the seed, so parts 0-5 tile OBJ
entries 160-255 *exactly*. The closure that ties the size table to the art: every
part's highest texel index equals its own size (24/8/16/16/8) across all 202
streams. **The fence-post is in the code:** `subs r2, r4, #1` before the blit, so
texel k lands on `base + k - 1` and the window is consumed exactly; the palette
upload DMAs `size` words from `palette + 2` (the block is `{u16 0x7C1F, size ×
BGR555, u16}`). Decal parts 8-11 take a fixed add of 3 (or `0xCF` for part 11)
with no palette upload, so they are read but not painted.

**Verified by the rider's own coordinates:** with slot 8's first outfit plus deck
entry 0, ≥97% of the rider's authored texels land on painted page texels, while
a page carrying only its first part leaves it mostly in holes. Shipped as
`GbaThps4RiderTexturePage` + `GbaBiosRle`; the THPS4 rider now exports textured.
Which outfit and deck a character wears is runtime state, so the first of each is
a stated choice.

### THUG, THUG2 and Sk8land pages are THPS4's mechanism, and all three ship (2026-09-05)

The skip-zero page writer's eight-group instruction shape (`ldrb; cmp #0; beq;
adds; strb` ×8 then `adds r2,#8; cmp r2,#0x3f; ble`) occurs exactly once in each
of THPS4, THUG, THUG2 and Sk8land and nowhere in THPS2, THPS3 or Downhill Jam —
found by byte-pattern search. In the three later carts the standalone copy
(THUG `0x08025048`, THUG2 `0x08033E08`, Sk8land `0x0802E39C`) is DEAD: no BL, no
pool word, no IWRAM-image reference reaches it. The live compositor is the
*apply* routine immediately before it (THUG `0x08024F7C`, THUG2 `0x08033D3C`,
Sk8land `0x0802E2CC`): alloc 4,096, decompress `entry[+4]` through the cart's
dispatcher (THUG `0x080421B0`, THUG2 `0x080527E0`, Sk8land `0x08050FCC`), then the
inlined writer storing `src + base - 1`. Its *compose* caller walks a job of
12-byte `{u32 partId, u32 art, u32 pal}` entries and takes the base from an
explicit per-part **base table** that is the 160-seeded prefix sum of a **size
table** — precomputed where THPS4 sums at run time:

| cart | sizes | bases | slots | pro slot | decks |
|---|---|---|---|---|---|
| THUG (BTOE) | `0x0805D1C4` = 24,8,16,16,8,24 | `0x0805D1EC` = 160,184,192,208,224,232,… | `0x0805F368` ×10 | 9 (27 options) | `0x0805F390` ×28 (entry 17 is the EWRAM custom deck) |
| THUG2 (B2TE) | `0x08072BF4` = same | `0x08072C1C` = same | `0x08073DE8` ×9 | 8 (11) | `0x08073E0C` ×10 |
| Sk8land (BH9E) | `0x0806AF3C` = 16,8,16,16,16,24 | `0x0806AF64` = 160,176,184,200,216,232,… | `0x0806D674` ×10 | 9 (9) | `0x0806D69C` ×8 |

Options are 32-byte records `{parts*, decals*, flags, 0xFFFFFFFF, …}` whose
array ends on a record with fourth word `0xFFFFFFFE`; lists end on part id 10.
Pro *k* is the pro slot's option *k* (THUG's roster decoder `0x08026758` writes
`{kind 1, sel[0]=sel[1]=k}`) with deck entry *k* appended last. Every reachable
art stream is a BIOS RLE stream expanding to exactly 4,096 bytes — THUG 166,
THUG2 83, Sk8land 162 distinct — and a pro's page paints 3,898-4,041 texels with
every non-zero texel inside its part's window. Rendered, the pages are faces,
arms, shirts, jeans and legible deck brands ("almost", "BOOTLEG"); the per-material
palette-region purity of the rider's authored UVs is 0.94-0.98 against 0.51-0.83
for transposed/flipped/row-shuffled pages, and THUG's own 16-point material sample
table at `0x0805D214` lands 11 of 13 rider materials inside their UV footprints
(permutation control max 6). Shipped as `GbaS3DRiderTexturePage`, one profile
per cart selected on the game code and accepted only when its closure holds on
the image. Not read out: the decal lists' fixed-add rule (THUG2/Sk8land), the
two 72-colour `flags = 0xFFFFFFFF` options, and a live capture for any of the
three.

**Corrections to the THPS4 write-up above, from an adversarial re-derivation:**
per-stream maximum texel is `<= size` (186/186; a label shuffle holds for ~130)
with equality only part-wide; the palette block holds one colour per texel value
used, padded to 4, with the art immediately after, so the `size`-word upload
pads a few unreferenced entries from the RLE header for 21 streams; the option
record's fourth word is `-1` in 132 of 134 and words 7/8 vary by slot; a pro's
faithful default is slot-8 option `2k` (outfit byte `g[0x6D2+k]`, toggled to
`2k+1` — the 36 options are 18 pros × 2); and OBJ entries 4-7, which the decal
parts 8-10 index, are the level palette's `0x0000, 0x6B5A, 0xCA52, 0xB18C`
(black and greys) uploaded as one 160-entry block from `0x082EAE80` by every
level, so decals are now painted from it.

### THPS2 rails are IN THE CARTRIDGE, and the grid does know about them (2026-09-05)

The 2026-08-27 conclusion — rails absent from the grid, its records and the
entity table — was reached by testing the record's spare BYTES. They are not
bytes: the material vtable at `0x08745028` has FIVE slots per material
`{height, slot1, slot2, slot3, slot4}`, the collision query dispatches through
slots 1-4 as well as 0 (seven sites at `0x08023262`..`0x08023BE4`), and **slot
3/4 are per-material special-surface handlers**. Materials 25-29, 32 duplicate
ordinary materials' height functions and add the pair `(0x0800AB85, 0x0800AD49)`;
33 and 34 wrap them. That pair is the **rail handler**, and it reads a table:

- the cell record's word 1 bit 20 selects whether the u32 at `+0x18` (set) or
  `+0x1C` (clear) is the **rail-set index** (11,464 of 11,465 corpus cells clear);
- a rail set is a 64-byte record at `0x0874E024 + index*64` holding up to four
  16-byte placements `{u32 axis ∈ 0x10/0x20/0x40/0x80, u32 flags (bit 1 mirrors
  the along-axis), u32 offset, u32 profile*}` walked until a null profile;
- a profile is `{u32 start, u32 end, u32 cross, u8 id, 3, u32 c3, c2, c1, c0}` and
  the rail's height is `c0 + c1·t/S + c2·(t/S)² + c3·(t/S)³` with `S = 0x3000`,
  each product divided through `0x08037950` (the divide-by-cell hook), `t` being
  the along-axis in-cell coordinate plus the placement's offset — a six-cell
  handrail is the same profile placed in six cells with offsets stepping by
  `0x3000`. Axis `0x10/0x20` run along the second shape-transformed coordinate
  with the cross position as-is / mirrored (`0x2FFE - cross`), `0x40/0x80` along
  the first. The dispatcher `0x08023810` applies the record's D4 shape to the
  in-cell offset first, exactly as the height query does.
- On a match (cross within threshold, `start ≤ t < end`, height within
  threshold) the handler snaps the skater's cross position and height to the line
  and writes the profile's id byte to `0x030039FC`; on no match it tail-calls the
  base material's generic slot-3 function.

Census: 83 set records (82 non-empty), 67 profiles at `0x0874F4E4`..`0x0874FDA4`,
`c3 = 0` in all, `c2 ≠ 0` in one; 522 of 11,465 corpus cells are rail cells
(Hangar 66 of 589 — the halfpipe copings — School II 15 of 1,800).

**What the control says, and what it does not.** Grind-gap records come in
PAIRS: flag `0x8000` is the start volume and `0xC000` the end (196 + 192 records,
136 clean pairs), so the rail lies on the segment BETWEEN them, not under either
record — which is why the earlier "under the record" test found nothing. Along
those segments rail cells run at 12.9% against a 4.55% population, 27-28% on the
Hangar and Skate Heaven — enriched, not separated. The reason is structural, not
a decode error: slot 3 is a per-material grind/lip query and most materials
(1-24, 30, 31) carry their OWN handlers that derive a grindable edge from the
cell's shape (ledges, copings); the placed-rail table is one contributor. School
II's staircase handrails are on cells of materials 0/11/16, which is why the
handrails the user reported are still not drawn.

**Shipped:** `GbaRailTable` + `GbaRailGeometryWriter` draw the PLACED rails on the
THPS2 collision GLB as thin bars behind a default-ON `gba-rails` group. The
grindable edges the other handlers imply are the next step: execute each
material's slot-3 handler through `GbaThumbCpu` over a fine sample of the cell
and read back where it returns a line, exactly as the height functions are run
today.

### THPS3 through Sk8land share ONE rail system, and all five ship rails (2026-09-05)

THPS2's placement/profile tables do not exist in the later carts (a shape scan
re-finds THPS2's own and nothing else). What they have instead is read out of
the engine and closes exactly. A cell record's **u16 at `+8`** — THPS3's
"detail" word, unnamed in the later parser — is an index into a pool of 8-byte
`{rail*, next*}` list nodes, or `0xFFFF` for none; the pool is the collision
header's `+0x1C` pointer on THPS4-Sk8land and the level record's `+0x48` on
THPS3. The walker (THPS4 `0x0800D5D4`, THPS3 `0x080082C8`, THUG `0x0803F37A`,
THUG2 `0x0804F41A`, Sk8land `0x0804D79A`) computes the cell from the skater's
position, walks the list, gates each rail on a runtime enable byte indexed by
`flags >> 8`, and calls the rail's own **snap handler** through a `bx r4` thunk
with a tolerance (`0x6C0` to acquire, `0x300` to hold). A **rail is 48 bytes**:
`{snapHandler, tangentHandler, u32 flags, P0.xyz, P1.xyz, C.xyz}` in signed
20.12 world units (`0x3000` per cell).

The handler pairs, read from THPS4's code and confirmed by geometry in every cart:

| pair | THPS3 | THPS4 | THUG | THUG2 | Sk8land | invariant |
|---|---|---|---|---|---|---|
| line P0-P1 (C = midpoint residue) | 1806 | 1861 | 2267 | 2061 | 2451 | C == mid 1805 / 1825 / 2267 / 2061 / 2451 |
| quarter-ellipse arc about corner C | 423 | 268 | 217 | 277 | 461 | C == corner 422 / 227 / 217 / 276 / 434 |
| ground-following line (z from the height query) | 23 | 10 | 4 | 16 | 162 | |
| gated line (flags 4) | 12 | 0 | 12 | 15 | 16 | |
| point at C (flags 5, the hydrant gaps) | 0 | 0 | 0 | 58 | 52 | |
| arc variant | 6 | 0 | 1 | 0 | 11 | |

Snap-handler addresses (THUMB bit set as stored): THPS3 line `0x08006251` arc
`0x08006559` ground `0x080069B9` gated `0x08006C19` variant `0x08006749`; THPS4
`0x0800B5A5` / `0x0800B8AD` / `0x0800BCC9`; THUG `0x0802EC39` / `0x0802EF79` /
`0x0802F459` / `0x0802F6B9` / `0x0802F1BD`; THUG2 `0x0803DAED` / `0x0803DE2D` /
`0x0803E321` / `0x0803E5E5`, point `0x0803E5A1`; Sk8land `0x08039931` /
`0x08039C79` / `0x0803A179` / `0x0803A451`, point `0x0803A405`, variant
`0x08039EC1`.

**Closure, re-derived independently of the agent that found it:** in every
level of all five carts the node pool is exactly `maxIndex + 1` contiguous
nodes, all of which the cells' lists walk; every rail pointer lands in ROM;
every endpoint lies inside its grid (2,270 / 2,139 / 2,501 / 2,427 / 3,153
rails over 9 / 9 / 11 / 8 / 15 headers, including a few unreferenced test
grids). The control: GRIND-gap trigger volumes from each cart's own gap table
sit a median 0.12-0.31 world units from a rail polyline (84-96% within half a
cell) against 2.1-4.1 units for random points (22-39%). The same cell record's
u16 at `+6`, which the shipped parser calls the material, is likewise an index
into the header's `+0x18` pool of trigger-volume nodes (28/32-byte volumes) —
noted, not yet decoded.

**Shipped** as `GbaLaterRailNetwork` + `GbaLaterRailGeometryWriter`: lines,
arcs (the quarter ellipse), ground lines (sampled from the collision surface),
and point posts, on by default; rails with a non-zero enable index or the gated
pair go behind a default-off "conditional" group. An arc record whose centre is
not a corner is drawn as its chord and counted. Not read out: the enable
tables' meaning per index, and the arc variant's exact curve (drawn as an arc
where its centre is a corner).

### THPS3 and THPS4 store their art origins, and now register exactly (2026-09-05)

The silhouette fit was the wrong instrument; the field was in the loader.
**THPS3:** `0x0800DC0C`-`0x0800DC2E` reads `0x080B1840 + level*0x240 + {0x238,
0x23C}` — a `0x240`-byte record per level, right after the nine `0x70` level
records, opening with the level's id word (`0x16F`-`0x175`, then `0x177` for Training; `0x176` is the unused Foundry-extra) — into
`0x0200015C/0x02000160`, and the sprite projection (`0x08001BF4`, `0x08001C08`
and six more sites) computes `screenX = ((wy - wx) + ox - camX) >> 8`,
`screenY = (((wx + wy) >> 1) - z + oy - camY) >> 8`: THPS2's transform, with the
origin in 20.12 (px = raw / 256). Origins: Foundry (768,1000), Suburbia
(2400,856), Rio (1727,152), Airport (1775,320), L.A. (2016,0), Tokyo
(1776,1000), The Zone (2560,999), Training (767,999); level 8's record is zero
and the game draws it with Foundry's. Live-cell corners land in-canvas
96.5-100% through the stored origin against 86% through (0,0).
**THPS4:** the loader `0x0801D64A` reads `0x080B1360 + slot*0x1624 + {0x161C,
0x1620}` (slot = the parent's index in the `0x3C` table at `0x080B0D98`) into
`0x02000540/0x02000544` for six projection sites; slots 1-6 are exactly THPS3's
levels 2-7 origins, the ported levels. **THUG, THUG2 and Sk8land:** the
projection idiom occurs nowhere in their THUMB code (the same scans recover
THPS3's and THPS4's sites), so their origin is in the IWRAM-copied ARM blob or
runtime state, and they stay centred. Shipped in `GbaLevelArtProjection`; the
writer now registers THPS3 and THPS4 exactly and culls their undrawn quads.

### GAX audio reaches the Audio tab (2026-09-05)

`GbaGaxCatalog` (Core) presents a ROM as songs-then-samples with the CLI's own
stems, resolves a song's hardware rate without rendering, and renders any row;
the Audio tab gates `.gba` on `GbaGaxCatalog.IsSupported`, lists the rows as
children of the ROM, previews one, and converts a ROM to `<stem>/song_NN.wav` +
`bank_NN_sample_NNN.wav`. Pinned to agree byte for byte with `gba-audio` /
`gba-music` on all seven carts (160/101/113/79/81/109/155 samples).

## SHIPPED (2026-09-06): the Downhill Jam riders wear their skins

Each rider model is paired with a **skin** in the cart's own resource table, and
that pairing is positional: the 341-entry table at `0x087395E8` holds
`{u32 kind (1 raw / 0x12345678 compressed), u32 size, u32 rel, 0}` with data at
`table + rel - 4` (resolver `0x08004244`), model *k* is resource `0x10E + 2k` —
the `JBOG` record whose `+0x38` is the model header the parser already finds —
and its skin is the next entry, `0x10F + 2k`: `{u32 0x01234567, LZSS stream}`.
The stream is the ordinary Okumura LZSS the PRE archives use (the cart's own ARM
decoder is at `0x08000FC0`) and expands to exactly `0x600` bytes: 256 BGR555
palette entries then a 32x32 8bpp page. All 24 close within 3 bytes of pad;
**byte-shuffled payloads close 0 of 24**, so the closure is a real gate. Skin
`0x135` (model 19) reproduces the frame-4800 capture's page at IWRAM
`0x03005AF4` byte for byte once the loader's marker, 128, is added to every
texel — the loader at `0x0801AB04` does exactly that and uploads the colours to
BG palette 128 upward.

**The shade byte is read out of the engine, not fitted.** The ARM face consumer
at `0x08000C0C` tests bit 7 and computes a palette index *only when it is set*:
`(shade & 0x1F) | (bit6 ? 0x20 : 0)`, plus the 128 base, with `shade & 0xE0`
passed alongside as the mode. Bit 7 clear draws through the page. **The shipped
rule was inverted**, which is why every face had been exporting as a diagnostic
group colour. Census over all 24 models: 151 textured faces, 2,423 flat.

**A skin owns 48 colours and no more.** Slots 48-255 of the decoded palette are a
grey ramp stepping one level per eight entries that is **byte-identical in all 24
files**, and the live hardware palette holds unrelated banked colours where they
would land (176 begins another 16-colour bank, opening on the same green key).
The engine's 6-bit flat index can nonetheless reach 62, which 36 faces across
models 4, 5 and 9 do; those are exported as `_flat_NN_unbound` with a neutral
colour, because the colour they draw is not in this file. Pins live in
`GbaDhjSkinTests`.

**Create-a-skater bodies keep their placeholders.** Models 0-9 are the pros, one
skin each and only slot 0 — the green key the rasterizer skips — left pure;
models 10-17 share one skin and 18-23 another, each with nine pure-key slots.
Comparing model 19's stored palette against the live capture, **16** of its 48
slots differ and they collapse onto **7** distinct live colours in pairs and
triples, i.e. the profile fills a small set of customization channels (hue in
the placeholder, two shades per channel) at load. That is runtime state, and the cart
stores no default for it: sweeping every 48-entry window in ROM for one
reproducing those 16 live slots returns **0** matches, and the best window
anywhere holds 5 of the 7 colours, which is chance. So the export ships the
cartridge's own placeholders rather than one captured player's outfit; the pros,
whose palettes are complete, render as recognizable skaters.

## SHIPPED (2026-09-06): Downhill Jam's front-end art — 68 full-screen images

The recorded position was that only THPS2 ships extractable front-end art and
"the later carts moved most art off BIOS LZ77 to a different packaging". For
Downhill Jam that packaging is now open, and it is not a container at all: the
art is **numbered content in the cart's own resource table**, the same directory
the rider skins come out of. Expanding the table is the whole method — no sweep,
no signature.

Of the 341 entries, 210 are raw and 131 compressed, and every compressed one
opens with the same `0x01234567`. Nothing states an expanded size (the fourth
record word is zero in all 341), so a stream runs until **its own stored payload**
is exhausted; decoding to a fixed cap instead walks into the neighbouring
resource and returns megabytes of garbage, which is what a first census did.
Bounded properly, 68 entries expand to a 512-byte BGR555 palette followed by
240x160 indices: both studio logos, the Activision logo, the legal screen, the
title card, nine character portraits, the level-select and FINISH cards, the
world map, the create-a-skater screens, and cross-promotional ads for Ford
Racing and The Berenstain Bears. Palette index 0 is the transparency key exactly
as in the skins — the portraits are three-quarters index 0 and its stored colour
varies from file to file, so painting it produces the magenta/green/white
backgrounds a first render showed.

**Where a padded image starts was got wrong by eye first.** Thirty files carry
extra bytes (16 in 24 of them, 1 in six). Rendering one of them with the extras
taken as a *header* produced a crisp, plausible mountain scene while the forward
reading looked washed out, and that judgement was accepted for a while. It was
wrong: scoring both readings by horizontal continuity — the same test that picks
the `.fnt` nibble order and the THPS2 image pixel order — puts the forward
reading ahead on **28 of the 30** discriminating files, the two exceptions being
sparse portraits where the measure has almost nothing to work with. Re-rendered
forward, all 68 are clean, and the header reading visibly shears a strip off the
right edge of every padded file. The extras are trailing pad.

Shipped as `GbaDhjResources` (the table and its expansion), `GbaDhjImages` (the
screens) and `GbaScreenArt` — one seam both packagings reach, so a cart is never
reported as having no art because the wrong scanner was asked. Routed through
`gba-image` and the desktop Texture tab. THPS2 is unchanged at 13 screens / 123
decks / 15 portraits / 14 venue photos; THPS3 through Sk8land still yield none
and their container remains the open item.

## SHIPPED (2026-09-06): the later carts' front-end art — every cart in the line now yields some

With Downhill Jam's art open, THPS3 through Sk8land were the last five carts
reporting nothing. The recorded position — that they "moved most art off BIOS
LZ77 to a different packaging" and that cracking it "is its own research arc" —
was half right: the packaging did change, but not into anything new. **They pack
a menu backdrop exactly the way they pack a level**, in the same parent record
of a tile pool, a 2x2 metatile table, row-RLE metatile map planes and a
256-colour palette that `GbaLaterLevelArt` has been compositing since
2026-08-31. A menu screen is a very small level, and the shipped compositor
draws it unchanged.

So no decode was needed at all — only a way to find the records the level table
does not point at. A candidate is a record whose tile dimensions are sane, whose
tile counts are consistent and whose four asset pointers land in the ROM; the
compositor is the real gate, since it returns null on any inconsistency between
map, metatile table and tile pool. **What separates a screen from a level is the
GBA's own screen height**: every front-end record is exactly 160 pixels tall,
and may be wider than the display when it scrolls.

Census: THPS3 1 (736x160), THPS4 1 (240x160), THUG 3 (1200x160 + two 240x160),
THUG2 1 (1200x160), Sk8land 1 (1856x160). They are self-evidencing — Sk8land's
is a Los Angeles street with legible shop signage (VANS, a STOP sign, "SPACE
AVAILABLE CALL 555-6301"), THPS3's is a skate shop with legible brand logos
(billabong, globe, CIRCA) over a wall of decks, THPS4's is the Vicarious Visions
logo, THUG's is a blue city skyline, THUG2's a skull-and-globe menu plate. A
scan costs about 1.4 s per cart.

`GbaLaterScreenArt` holds the scan and `GbaLaterLevelArt.RenderColourRecord`
composites any record of the shape, whether or not the level table owns it.
With `GbaScreenArt` in front, **all seven cartridges now yield front-end art**:
13 / 1 / 1 / 3 / 1 / 1 / 68. A front-end asset authored taller than the screen
would be missed by the height gate, and that is the honest limit of the census.

## SHIPPED (2026-09-06): Downhill Jam's destructible props — read out of the dispatcher

The recorded lead said the cart's placed objects are sprites "in resources
`0x11`-`0x17`" with a palette in `0x2C`. Rendering that directly **refuted every
plain reading** — 4bpp 8x8 tiles at every palette bank, 8bpp tiles, linear 4bpp
and linear 8bpp all come out as noise. The answer was in the code the lead
already named.

`0x0801BE60` is the object dispatcher: `ldrb r0,[r7,#6]` takes the type byte
from the 16-byte placed-object record, bounds it at 54, and jumps through a
55-entry table at `0x0801BE94` (30 distinct handlers; the unused types share one
arm). A handler is a short prologue that **states its own geometry**:
`movs rX,#size` at its first halfword and `movs r0,#resource` at `+0x0C`, then
`bl 0x08004244` — the resource resolver. Afterwards it does `ldrh r1,[r7,#8]`,
`asr #2`, `lsl #10` and adds that to the resolved pointer, so **frames are 1,024
bytes apart**; at the stated size of 32 that is exactly one byte per pixel. The
earlier readings failed because they were 4bpp and tile-ordered; the data is
linear 8bpp.

Five types bind this way — 50-54 to resources `0x13`-`0x17`, each 4,096 bytes =
four 32x32 frames, palette from `0x2C` with index 0 the key. They are a **trash
can, a traffic cone, a barricade, a fire hydrant and a mailbox, each with the
frames of its own destruction**. The recognition is the validation, and the
census carries a second one no mis-framed reading could satisfy: drawn area
falls monotonically across all four frames of all five props
(596/590/495/301, 371/197/122/48, 395/346/217/121, 313/235/120/44,
217/179/100/36).

`GbaDhjSprites` reads the size and the resource id **out of the instruction
stream** rather than tabling them, and gates on the resource's length agreeing
with `4 * size * size`. The other object types load their art from a pointer the
level fills in at run time instead of from a numbered resource, so they are not
claimed. Routed through `gba-image` into a `props/` folder.

## FIXED (2026-09-06): 19 THPS3 gate cells stood open when a fresh game closes them

The collision evaluator hooks three THPS3 accessors that consult live gameplay
state, and all three returned a flat zero for "an empty scene". Read at
`0x08010CBC`, one of them is not that simple. `Thps3ObjectIdExists(record, id)`
tests whether a counter at `0x02000070` lies strictly inside the object's own
`[lo, hi)` window — two tables the record points at, indexed by
`((id >> 1) & 0xFF) * 4` — and then compares that verdict against `1 & ~id`
before returning. **The id's low bit states which answer the caller wants.** In
an empty scene the counter is zero, so the window is never satisfied and the
function returns `id & 1`, not zero. Its sibling `0x08010D00` returns the raw
verdict and really is zero, which is why only one of the three moved.

The fix is one line, and the census confirms the recorded prediction exactly:
**Suburbia gains 15 omitted cells and Airport 4** — the 19 cells the round-2
finding named, split the way it named them (15/4), reached here by reading the
function rather than by taking the claim. Those gates now read closed, as they
are on a fresh game, instead of standing open as playfield floor. Nothing else
in the census moves: the runtime-dependent object and cell counts, the retained
per-level maxima and seven of the nine levels are unchanged.

## OPEN (2026-09-06): the later carts' S-K-A-T-E and C-O-M-B-O letters are not extracted

Reported by the user, and the cartridges say so themselves. Goal text in THUG2:
"Collect the S-K-A-T-E letters I've hidden around the level" and "see if you can
find all of the C-O-M-B-O letters in one trick". String census over the line —
`S-K-A-T-E` / `C-O-M-B-O`: THPS2 2/0, THPS3 1/0, THPS4 1/1, THUG 2/2, THUG2 9/9
(plus 3 x "COMBO LETTER"), Sk8land 2/2, DHJ 0/0. So every cart from THPS4 on
ships both letter words; THPS2 and THPS3 ship SKATE only.

**What ships today.** THPS2 places its entity table and groups the markers by the
gap table's categories, with every non-gap record flattened into one
`COLLECTIBLES` group. That flattening loses real structure: the type word's bits
28-29 are a class selector (the engine masks with `0xCFFFFFFF` at `0x0801D830`),
and the census splits THPS2's collectibles into **three** classes — one with ids
0-4 appearing exactly once per level, one at `0x20000000 | 0..4` also once per
level, and one at `0x30000005..7`. Hangar has 24 collectibles across those
classes. THPS3 through Sk8land place **nothing**: their levels export as surface
plus rails only.

**The later carts' table is located but not decoded.** The collision complex's
0x30-byte header carries ten pointers and only four are consumed — grid (+0x08),
records (+0x0C), surfaces (+0x10) and the rail node pool (+0x1C). **`+0x24` is a
per-level placement table** of 12-byte records `{u16 id, u16 set, u16 x, u16 y,
s16 z, u16 0}`, 40-60 records per level, every coordinate inside the level's own
grid and z signed about zero. Its shape is strikingly uniform: in **all seven**
THUG2 levels there are exactly **two sets each holding ids 0-9**, spread right
across the map, alongside a handful of higher ids (53 appears once in every set).
Ten items x two sets is the right shape for two five-letter words, or for one
ten-letter layout per difficulty tier.

**Not claimed:** which id range is SKATE and which is COMBO, what `set` selects,
and where the letter sprite art lives — the sibling unread pointers (`+0x14`,
`+0x18`, `+0x20`, `+0x28`, `+0x2C`) hold further structured level data but no
obvious tile blocks. Settle the id->letter mapping against the goal table that
owns the text before emitting anything, and do not label a marker "S" on the
strength of the count alone.

## SHIPPED (2026-09-06): the later carts' level objects

Chasing the user's question about SKATE and COMBO letters turned up the table
that places them. The collision complex's 0x30-byte header carries ten pointers;
the surface reader consumes three (cell grid, cell records, surface bank) and the
rail network a fourth at `+0x1C`. **`+0x24` is the level-object table** — 12-byte
records `{u16 type, u16 group, u16 x, u16 y, s16 z, u16 0}`, coordinates counting
48 units to a collision cell exactly as the THPS2 entity table does.

It is in all four cartridges and in every playable level of each: THPS4 761
objects over 8 levels, THUG 504 over 10, THUG2 359 over 7, Sk8land 169 over 12.
Every record of every level lands inside its own grid, which is the property the
walk terminates on. The control holds too: of the other eleven header slots, not
one walks a table as long as this one does.

**Ids 0-9 travel together.** Every level that places any of them places all ten —
`playable == lettersEverywhere` in the pins, across all four carts. That is the
right shape for the two five-letter words these games' goal text names ("Collect
the S-K-A-T-E letters", "all of the C-O-M-B-O letters"), but nothing in the table
says which id is which letter, so markers are named by the raw id and coloured by
a deterministic hue that means nothing on its own.

**The stored z is read and NOT applied.** These records carry a height where
THPS2's do not, but its unit does not settle: measured against the ground beneath
each object, the best-fitting scale differs by cartridge (THUG2 tightest at 128
raw/unit with median offset 0.12 and IQR 1.57 against a control IQR of 3.38;
Sk8land centres best at 64) and no scale puts the objects cleanly on the floor —
unsurprising, since collectibles hover and some sit on rails or rooftops. So a
marker takes the height this level's own collision surface has at the record's X
and Y, the same rule the THPS2 entity layer uses, and the record's z is carried
but unapplied. Fitting a scale here would be a fit, not a decode.

Shipped as `GbaLaterObjectTable` + `GbaLaterObjectMarkers` behind the default-OFF
`gba-level-objects` group, and `GbaLaterCollisionSurface.Grid` gained the
point-height query the marker layer needs. Six of the ten header pointers remain
unread.

## Next steps (current, in order)

1. **The rider texture pages** — all six Vicarious Visions carts ship textured.
   Left: the later carts' decal fixed-add rule, and a live capture of a THUG-line
   page to make those rebuilds live-verified as THPS3's is.
1b. **The rest of THPS2's rails** — the placed-rail table is drawn; the grindable
   edges the other materials' slot-3 handlers imply (ledges, copings, School II's
   handrails) need those handlers executed through `GbaThumbCpu`. The later
   carts' rails all ship; their trigger-volume pool (cell `+6`) is next.
2. **Exact THUG/THUG2/Sk8land art/collision registration.** THPS3 and THPS4 now
   register through their stored origins; the three later carts keep theirs
   outside THUMB code (the IWRAM-copied ARM blob is the next place to read) and
   stay centred, never using art alpha to remove real collision quads.
3. **THPS3 live-state collision contributions.** The parser labels every cell
   whose height accessor reads a live object/player manager and evaluates it in a
   deterministic empty-scene state. A runtime capture/import path could reproduce
   moving or optional geometry instead of only its authored base.
4. **Downhill Jam object types that take a runtime pointer.** Five of the 55
   bind a numbered sprite resource and now ship; the rest load their art from a
   pointer the level fills in at load, so binding them needs the course loader,
   not the dispatcher.
5. **Lower-priority THPS2 fidelity work.** Decode the skater u16 normal encoding,
   the 0x80 face flag and clipless sibling mesh; finish remaining HUD/font/sprite
   palette binding and the minority detail-plane residue.
6. **Later GAX fidelity comparison.** GAX 2/3 song/sample extraction is complete
   and non-silent, but byte-for-byte emulator comparison currently exists only for
   THPS2's v1.99 renderer.
