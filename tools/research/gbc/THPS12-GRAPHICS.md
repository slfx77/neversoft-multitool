# THPS1 / THPS2 Game Boy Color graphics evidence

The research reads the hash-identified cartridges in the inventory. No original
code is executed by this script. All addresses below are hexadecimal bank:CPU
addresses unless a physical ROM offset is explicitly named. Run:

```powershell
python tools/research/gbc/thps12_graphics.py --thps1-captures TestOutput/gbc-bizhawk/thps1-boot-01
```

Python requires Pillow for diagnostic images. Generated reports and images go
under `TestOutput/gbc-thps12-graphics/`. The source-backed THPS1 background renderer
and THPS2 default-path decoder now live in Core with independent goldens. This
research workflow remains because dynamic selectors, remaining THPS2 map ownership,
scrolling maps, and sprite assembly are unfinished.

## Transfer descriptors

| Property | THPS1 | THPS2 |
|---|---|---|
| Six-byte table | `007:401C..4351`, 137 records | `007:71EC..74B5`, 119 records |
| Submission | `000:091E` | `000:080C` |
| Queue cursor | `C103/C104` | `C0A1/C0A2` |
| Consumer | `000:0ACA` | `000:09E9` |
| DMA service | `000:096D` | `000:085B` |

Each record is `{u8 count, u8 bankAndFlag, u16 source, u16 destination}`. The
submission code multiplies the byte selector by six and copies exactly six
bytes into the queue. A zero count terminates the queue. The extent is established
by the next table's separate consumer, not by scanning for pointer-like data.
THPS2's slot 44 has zero count within the selected table and is retained as such.

Count is measured in 16-byte DMA units. For tile destinations below `9800`, bit
7 of `bankAndFlag` chooses VRAM bank 1; otherwise bank 0. Bits 0..6 select the
ROM bank when nonzero. Native transfers split at 128 units. For map destinations
at or above `9800`, the native service uploads source + `400` to VRAM bank 1 as
attributes and source to VRAM bank 0 as tile numbers, in chunks up to 16 units.
The source and destination advance by `100` after each map chunk.

These transfers do not decompress pixels. A source in RAM, zero source bank,
or source crossing the selected `4000..7FFF` CPU window cannot be labeled a
ROM-backed graphics asset without further context. THPS2 has a special source
address zero path at `000:08CC..08FB` which uploads WRAM bank 2 at `D000` and
restores WRAM bank 1. Slots 42/43 and zero-count slot 44 are not independently
classified as artwork.

The grayscale `transfer-*.png` atlases are diagnostics: native 2bpp tiles, 16
tiles per row, fixed grayscale. Their arrangement and palette are not authored.

## THPS1 static maps and palettes

The static map table is exactly **58 records at `007:4352..4521`**. The consumer
at `000:0BA0` selects this base with an eight-byte index from `000:0D53`.
There are **53 ROM-backed rectangles** and **five null descriptors**, IDs
`0, 1, 23, 25, 26`. A null record is not evidence of a runtime-generated asset.

An early report incorrectly counted 67 records by extending to `456A`. This is
superseded: `000:0CAF` explicitly selects the distinct **nine-record scrolling
map table at `007:4522..4569`**. Those nine records must never be counted as
unresolved static maps. They start with page dimensions and use a different
assembly path at `000:0CA9`.

Static records contain:

```text
u8 fillTile
u16 mapAddress; u8 mapBank
u16 metatileAddress; u8 metatileBank
u8 dimensionIndex
```

The four dimension records at `007:4591..45A0` are ordered
`heightTiles, widthTiles, yTiles, xTiles`; the common shape is 18 by 20 tiles,
or 160 by 144 pixels. Record 3 is 32 by 32 tiles. A map stores all low metatile
index bytes, followed by all high bytes. Each selected eight-byte metatile
contains `{attribute, tile}` pairs for top-left, top-right, bottom-left, and
bottom-right. `000:0C4D..0C90` expands these. Tile IDs add the explicit byte
`C1E3`, supplied by register D to `000:0B34`, modulo 256.

Only the authored rectangle is an independent image. Although the native code
fills all 1,024 tile-number bytes at `D000`, attributes outside the active
rectangle at `D400` can retain previous state. The exporter does not invent a
256 by 256 image surrounding a 160 by 144 authored rectangle.

The palette pointer array at `004:47B5..4840` has 70 u16 entries. Its minimum
ROM target is `4841`; the `004:4710` consumer multiplies by two. There are 69
64-byte ROM sources and one pointer to runtime RAM at `C198` (index 2). The
native copy at `004:4791` copies all 64 bytes; `004:4718` visits all 32 RGB555
colors for fades. Native BG/OBJ palette state is `C118..C157`/`C158..C197`.
Colors use R in bits 0..4, G in 5..9, and B in 10..14. Production scales each
component with `(component * 255 + 15) / 31`, matching BizHawk's vivid policy.

## THPS1 source-bound backgrounds

The interpreter at `000:1B8B` reads an opcode byte which is a byte offset into
the u16 handler array at `000:1D69`. Relevant handlers are:

| Opcode | Handler | Parameters |
|---|---|---|
| `0E` | `000:1C0D` | count followed by transfer IDs; queues and commits |
| `10` | `000:1C22` | map ID, destination selector, tile-number addend, mode |
| `12` | `000:1C47` | three DMG palette bytes, BG palette ID, OBJ palette ID |
| `14` | `000:1C74` | palette copy/fade operation selector |
| `24` / `26` | `000:1CEE` / `000:1D0B` | native function address; conditional gate |

Palette ID `FF` preserves the previous ID. Native calls are recorded by the
research walker and never executed or assumed to have no side effects.
Repeated structural loops are not a timing model. The script roots are selected
by explicit `LD DE,<script>` and `CALL 1D35` sites in banks 0, 5, and 6.

The first fifteen static backgrounds have explicit script-selected map, transfer list,
and BG palette. Every referenced tile's complete 16-byte source is owned by a
selected transfer after destination and VRAM-bank overlap are applied. There
are no missing tile owners in these backgrounds:

| Map | Transfer IDs containing referenced tiles | BG palette | Physical map command |
|---|---|---|---|
| 3 | 83, 84 | 40 | `1ADD1` |
| 5 | 23, 24, 118 | 9 | `18D33` |
| 21 | 68 | 0 | `0250F` |
| 22 | 69 | 32 | `02607` |
| 29 | 133, 134 | 67 | `027A6` |
| 33 | 82, 111 | 37 | `18DDC` |
| 34 | 91, 114 | 44 | `193E1` |
| 46 | 101 | 55 | `1A2B3` |
| 47 | 103 | 57 | `1A72C` |
| 50, 51, 52 | 113 | 61 | `1AE10`, `1AE26`, `1AE3C` |
| 53 | 123, 124 | 64 | `19660` |
| 56 | 135 | 68 | `027BF` |
| 57 | 136 | 69 | `027D8` |

The subsequent native-selector investigation raises production coverage to
**52 of 53 ROM-backed maps**, represented by **103 source selection contexts**.
It resolves every static ROM map except ID 2. The five null records remain a
separate category. No scrolling-map records are included in these counts.

Three native arrays at `005:45A5`, `005:460B`, and `005:4635` are selected with
the same outer selector `C337` and inner selector `C41F`. Each array has 11
u16 pointers before its minimum pointed target. Each target contains five
records. `005:4478` reads four transfer IDs per inner record and skips zero
IDs; `005:44B3` reads one map ID and two palette IDs. All three indices are
correlated by those native consumers. `005:43AB` maps input 5 to inner 0 and
input 6 to inner 3, leaving a five-value inner domain. The outer pointer rows
resolve four distinct families:

| Outer selector | Static map IDs | BG palettes | Tile transfer owners |
|---|---|---|---|
| 0 | 16..20 | 20..24 | 39; 40/41; 42/43; 44; 45/46 |
| 1..8 | 6..10 | 10..14 | 26; 27; 28; 29/30; 31 |
| 9 | 11..15 | 15..19 | 32; 33/34; 35; 36; 37/38 |
| 10 | 4 in every inner slot | 7 | 21/22 |

The distinct mode-selection script array `006:4E04` contains four pointers;
`006:4A68..4A76` indexes it and tail-calls `1D35`, with the selection logic
wrapping at three. These scripts bind map 33 and additional maps 30/32/31 to
BG palettes 37/34/36/35 and tile-transfer pairs 82/111, 79/112, 81/110, 80/109.
The five-entry script array `006:544C` is selected by `006:532B` with a selector
that wraps at four. It supplies map 34 and maps 35..38, whose BG palettes are
44..48. Similarly, `006:5620` selects the three-entry `006:56AC` array with a
selector that wraps at two, supplying maps 53..55 and palettes 64..66.

Native script callbacks contain literal `LD BC,<mapID00>` followed by the
shared `LD D,0; CALL 0AF1` path. They bind these additional backgrounds:

| Native selector | Map | BG palette | Referenced transfer IDs |
|---|---|---|---|
| `006:514D` | 24 | 41 | 85,86 |
| `006:5EEE` | 39 | 50 | 96,108 |
| `006:57A0` | 40 | 50 | 96,108 |
| `006:663E` | 41 | 53 | 98,99 |
| `006:6643` | 42 | 53 | 98,99 |
| `006:69D0` | 43 | 53 | 98,99 |
| `006:69D5` | 44 | 53 | 98,99 |
| `006:5FEB` | 48 | 58 | 104 |
| `006:6331` | 49 | 59 | 106 |

`005:7934` instead selects `C30B + 27`. The game maintains `C30B` as a boolean;
its two values select maps 27 and 28 with palette 33, using transfers 76 and
76/77 respectively. Script `006:69AD`, selected by the explicit DE arm at
`006:67C5`, binds map 45 to palette 54 and transfer 100. Script `006:65C9`,
selected by the DE arm at `006:6545`, supplies the native map-41 callback.

Production `GbcThps1ScreenCatalog` preserves every stated transfer, including
sprite transfers unused by the background. Its `SelectorContexts` retains all
103 source paths and their exact ROM evidence. It compares the entire selected
64-byte palette plus the original 16-byte content of every referenced tile
before combining equivalent contexts into one background. All 103 contexts
produce the same source content and RGBA for their respective map; there are
no materially different background variants hidden by that combination.
For example, map 33's initial context includes sprite transfer 25, whereas its
subsequent mode-selection context omits that transfer. Both contexts remain in
metadata. The primary transfer/palette API renders the common background layer
before live fade, text and sprite overlays. All original fifteen background
pixel goldens remain unchanged.

Map **2** remains unresolved. Its metatile rectangle is valid ROM data, but no
selector has been found among the bounded static-map native callbacks, literal
display-script commands, or correlated map arrays. This is not a claim that it
is unused; its tile and palette ownership must be established before rendering.
Production exposes its original descriptor and map data and rejects rendering.

The native display uses signed tile addressing: tile 0 begins at `9000`, tile
128 at `8800`. All ten captured THPS1 boot snapshots have LCDC `C7`, with its
tile-addressing bit clear. Source sprites remain a separate ownership problem.

## Runtime cross-check

The isolated BizHawk capture `TestOutput/gbc-bizhawk/thps1-boot-01` supplied ten
native VRAM/WRAM snapshots and framebuffers. Each has exactly one matching
authored 20 by 18 static map (720 tile-number and attribute bytes):

- Frame 120: map 29, BG palette 67. The ROM-derived legal-screen PNG has **zero
  differing RGBA bytes** from the emulator framebuffer.
- Frame 240: map 56, BG palette 68. The ROM-derived Neversoft-logo PNG likewise
  has **zero differing RGBA bytes**.
- Frame 360: map 56, with fade-to-black palette 0 rather than authored palette 68;
  its tile destination has already been replaced by transfer 136 for the next
  screen. This transition is not represented as a standalone authored bitmap.
- Frame 480: map 57 during a palette fade.
- Frame 600: map 5, the title background, during a palette fade.
- Frames 720 through 1200: map 33, BG palette 37 and OBJ palette 39. The native
  mode-select screen differs from the static background only in its live arrow
  sprites (888 differing RGBA channels at frame 720).

The comparison is against the original framebuffer, not an invented reference
image. Production pixel goldens use the independent Python source decoder.

## THPS2 default-path LZSS

`000:3502` selects one of **17 four-byte records at `007:74B6..74F9`**;
`74FA..7FFF` is all `FF`. Records are
`{u8 requestedOutputIn16Bytes, u8 bank, u16 address}`. The initializer saves the
first source u16 as `C631/C632`, advances past it, and selects the requested
output end. The decoder at `000:3408` terminates on that requested end, not on
the stored header word. The header is preserved as metadata; it is not enforced
as a size or checksum.

The `C62A=0` initializer at `000:32C8` clears a 2,048-byte history ring in WRAM
bank 3 and starts its write cursor at `7EE`. Output goes to WRAM bank 2 at
`D000`. Flags are consumed least-significant bit first: one means literal;
zero means a two-byte backreference. A copy uses:

```text
historySource = (((second & F0) << 4) | first) & 7FF
length = (second & 0F) + 3
```

Copies update the ring progressively, so overlap is significant. The decoder
checks its end only after a complete token and can emit up to 17 bytes beyond
the requested size. Slot 12 requests 608 bytes and actually produces 609.
The native per-call work counter is a byte and returns after a token when its
value is at least `F0`; it is not a frame counter. Source reads stay inside the
selected ROM window. Core preserves complete native output and consumed size.

All 17 descriptor selections match two independent Python transcriptions:
direct token rules and the native BC flag-sentinel/work-counter control flow.
Together they require 52 native work calls. Core tests pin each decoded hash,
header, consumed count and overshoot, plus synthetic overlapping copies, seeded
history, high-bit masking, flag reload, truncation, bounds and cancellation.

`006:4813` selects slot `C273 + 4`, binding slots 4..16 to the 13 skater-selection
entries. Diagnostic art includes portraits, Tony Hawk logo tiles, and secret-code
letters. Slots 1/2 point to the same **uncompressed** menu-tile sources as raw
transfers 21/22 in bank 14. The static-map investigation below proves those bytes
are native 2bpp artwork. No compressed-selector consumer has been established
for slots 1/2; their accidental decoder output remains unclassified. The earlier
description of those source bytes as apparent code was an unsupported inference.
The alternate `C62A=1` path at `000:332C..3407` uses history at bank-2 `D800`,
a different fixed output end and work budget. It is not covered by the current
default-path production codec.

## THPS2 static map and palette census

Run the bounded follow-up independently of the THPS1 workflow:

```powershell
python -B tools/research/gbc/thps2_screens.py
```

It writes `TestOutput/gbc-thps2-screens/screens.json`, source excerpts and 36
authored-layer PNGs under `screens/`. The hash-gated ROM is read from the imported
sample. The original ZIPs and production code are unchanged by this workflow.

The static table is **45 records at `008:68D5..6A3C`**: 44 ROM-backed maps and
null descriptor 0. `000:0AAF` selects the base, and `000:0C60` multiplies the
selector by eight. The separate `000:0BAB` scrolling consumer chooses
`008:6A3D..6A5C` (four records) or `008:6A5D..6A84` (five records) according to
`C5F2`. Neither scrolling table belongs to the static-map count.

Static descriptors retain the THPS1 pointer layout, but the first byte is
**discarded** by THPS2 at `000:0AB3..0AB5`; it does not fill the surrounding map.
The six dimension records at `008:6A9D..6AB4` are bounded by the separately
selected `6AB5` table at `000:0A28`. Their byte order is
`heightTiles,widthTiles,yTiles,xTiles`:

| Index | Dimensions | Origin |
|---|---|---|
| 0 | 32 by 32 tiles | 0,0 |
| 1,2 | 20 by 18 tiles | 0,0 |
| 3 | 20 by 32 tiles | 0,0 |
| 4 | 10 by 10 tiles | 5,5 |
| 5 | 4 by 12 tiles | 0,0 |

The map contains all low metatile-index bytes followed by all high bytes. The
same eight-byte metatile layout stores four `{attribute,tile}` corners in
top-left, top-right, bottom-left, bottom-right order. Native `000:0B27..0B92`
expands these into `D000` tile numbers and `D400` attributes, adding `C181` to
each tile ID modulo 256. `000:0A43` supplies that addend from D and records the
map ID from B, destination selector from C, and mode from A. Modes 0 and 2 use
static expansion; mode 2 leaves the result in WRAM for subsequent native edits
and transfer. An authored rectangle is therefore a distinct source layer from
the complete displayed interface.

The palette array at `004:4728..477B` contains **42 u16 pointers**. Its first ROM
target is `477C`; `004:46FE` doubles the selector and `004:470A` copies 64 bytes.
There are 41 ROM sources and one runtime source at `C136`, index 2. Native
BG/OBJ working arrays are `C0B6..C0F5` and `C0F6..C135`; selectors are `C0B4`
and `C0B5`. These addresses are independently established by the upload routines
at `000:058E/059E` and display-script palette command at `000:181F`.

The display interpreter `000:175C` dispatches through `196E`. Transfer, map,
palette and native-call opcodes retain their THPS1 meanings. THPS2 opcode `1E`
has five bytes of parameters, opcode `2A` supplies four camera-coordinate bytes,
and opcode `2C` supplies one compressed-selector byte to `000:3502`.
The research retains 35 scripts tied to literal `LD DE; CALL/JP 190A` sites or
the selected arrays at `000:1E44/1E4A`. Unknown native callbacks invalidate
inherited source ownership. The independently inspected wait callbacks
`000:213B` and `004:5C0D` only update `C652` and return flags, so transfer
ownership survives them.

## THPS2 source-bound authored layers

The current census resolves **36 of 44 ROM-backed static maps**. Every tile in
each rendered layer has a complete 16-byte owner after ordered transfer overlap;
the report retains all selected transfers, source metadata and the complete
64-byte palette. The remaining IDs are **1,3,4,5,6,9,14,20**. Their raw maps are
preserved without inferred graphics or palette owners. This is not evidence
that those assets are unused.

| Maps | BG palette | Referenced tile owners / source path |
|---|---|---|
| 2 | 0 | Script `000:2005`, raw transfers 2,33. |
| 7,8 | 10 | Script `006:4530`, raw 21,22 and compressed slot 0 through transfer 20; slot 3 through transfer 23 is also retained. |
| 10 | 19 | Script `006:6654`, raw transfers 29,30,31. |
| 11 | 14 | Script `000:20CD`, raw transfers 38,39. |
| 12 | 15 | Same script, raw transfer 40. |
| 13 | 16 | Same script, raw transfer 41. |
| 15,16,17,42,43,44 | 20 | Script `004:5B4F`, retained raw transfer 8. |
| 18 | 21 | Native map selector `006:6E4C`; script `006:6E1D` transfers and palette. |
| 19 | 26 | Native map selector `006:69E0`; script `006:6974` transfers and palette. |
| 21..27 | 27 | Native `006:745D` selects `C5F6+21`; script `006:7412` uses raw transfers 74,75. |
| 28 | 30 | Script `006:4730`, raw transfer 78. |
| 29 | 33 | Script `006:5698`, raw transfer 82. |
| 30 | 34 | Script `006:5E27`, raw transfers 83,84. |
| 31 | 36 | Script `006:4CC3`, raw transfers 79,80. |
| 32,41 | 39 | Script `004:5DA5`; transfer 100 supplies map 32 and transfer 86 supplies map 41. |
| 33..40 | 40 | Correlated native transfer/map selectors, followed by attribute replacement described below. |

The level ID path is explicit: `006:4BE2` fills `C666` with values 0..6,
`006:4AA4` copies the selected entry to `C5F6`, and `006:745D` adds 21 before
submitting the map. Maps 18,19,21..27 are rendered as the authored templates
**before** native text, score/progress, and widget edits. Maps 7 and 8 are
separate rectangles; map 8 later overlays its central area on map 7. Their
initial compressed source operations are retained individually, including the
OBJ transfer that is unused by these background pixels. No complete live menu
or arbitrary portrait selection is claimed by these template PNGs.

Maps 33..40 require an explicit source modification. `004:5C97..5CAF` wraps
`C653` through 0..7. `004:5E8A` uses that byte to read two transfer IDs from
`004:5EB0..5EBF`, and `004:5EC0` uses the same byte plus 33 to submit the map.
The script `004:5E68` then calls `004:5ED7`, which replaces all 360 authored
attributes with **04**, and selects BG palette 40. The original metatile
attributes are all 00. Rendering them unchanged would select the wrong colors.
The report therefore preserves both the raw metatile attributes and
`attributeOverride:4`, with the exact native modifier bytes. This family cannot
be promoted through an API that silently discards the override.

## THPS2 boot comparison and separate high-color path

All five ordinary captured boot images have exactly 720 source-derived tile
and attribute bytes and complete tile-transfer ranges matching ROM:

- Frame 120 uses map 11, palette 14; all 23,040 RGBA pixels equal the source PNG.
- Frames 240 and 360 use map 12, palette 15; both equal the source PNG exactly.
- Frames 480 and 600 use map 13. Frame 480 is at full brightness, but the native
  fade/repack path changes three palette words (`5294→5296`, `6F74→6F76`,
  `5680→5682`). The unmasked `SWAP A; SLA A` green packing at `004:45CD` and
  `004:46D9` injects green bit 4 into red bit 1: the complete effective palette
  equals `raw | ((raw >> 8) & 2)` per word. Frame 600 is also faded.
  Substituting only the independently captured native `bgpData_` array makes
  both complete framebuffer hashes equal. Source tile bytes still match their
  entire transfer-41 range. Raw-authored catalog colors and goldens remain
  unchanged; frame 480's difference is not an unfinished fade.

Native raw palette arrays are extracted from the original BizHawk text states,
including `bgpData_` and `objpData_`, and compared separately from WRAM staging
arrays. Those captured colors are diagnostic state, not replacement ROM assets.

Frames 720 through 1200 use a different renderer. Script `006:419A` calls
`000:356A`, which selects bank **19 hexadecimal** and calls `019:4000`.
`000:3579` disables interrupts and the following routine streams palette words
to `FF69` against LCD scanline timing, with SP initially pointing to `019:434F`.
The stale static-map selector 13 does not identify those frames. A single
ordinary 64-byte BG palette is insufficient for this high-color image path;
its scanline palette and image extents require a separate model. The completed
[dedicated high-color research](THPS2-HIGHCOLOR.md) now resolves that model,
including all 132 source chunks and exact matches to all five retained title
captures. The ordinary static-map selector remains irrelevant to this path.

Useful next watches are `000:0A43` (A=mode, B=map, C=destination, D=addend),
`000:080C` (A=raw transfer), `000:3502` (A=compressed selector),
`000:181F` (HL=five palette parameters), and bank-qualified `004:5ED7`
(attribute replacement). No production THPS2 screen catalog is added by this
bounded research pass.

Next useful execution watches are THPS1 `091E` (A=transfer ID), `0B34`
(A=mode, B=map ID, C=destination, D=tile addend), `1C4E` (HL=five palette
parameters), and THPS2 `3502` (A=compressed selector), `080C` and `09E9`.
No source table or live dump is classified as a mesh, animation, level collision
or video format by this graphics evidence.
