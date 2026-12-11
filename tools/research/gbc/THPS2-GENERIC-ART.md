# THPS2 generic sprite artwork ownership

The bounded audit closes **ten kind-0 templates** against source-selected
graphics and palettes. It preserves all **123 generic pointer records** and
also identifies the ROM inputs to the mutable kind-0/frame-12 text sprite.
Kind 1's complete artwork selectors remain open. This is source ownership
research, with passive comparisons against existing captures; it adds no
original instruction execution, emulator session, raster or production code.

Cartridge SHA256:
`9b3505986288ff7f7648472e3caa555c044ec1f6b0e8f656f64811fd65b489a3`.
Bank and CPU addresses are hexadecimal; frame, type and selector indices are
decimal unless explicitly prefixed with `0x`.

## Inventory

The existing structural census in `THPS2-SPRITES.md` owns the 31 pointers at
`08:4681` and the 92 pointers at `08:4943`. The new audit checks their retained
source bytes and piece records against the cartridge without rerunning the
complete skater census.

| Kind / frames | Current ownership |
|---|---|
| 0 / 3, 4, 6, 7, 8 | Menu graphics, palette, initializer and explicit frame selectors |
| 0 / 0, 1, 9, 10, 11 | Gameplay HUD graphics, palette expression, initializer and frame programs; frame 1 is empty |
| 0 / 2, 21 | Empty ROM templates without a complete selected context in this audit |
| 0 / 12 | Runtime `C402`; ROM prototypes and word-art sources identified below |
| 0 / 5, 13–20, 22–30 | ROM geometry; complete artwork/frame-selection context still open |
| 1 / 0–91 | ROM geometry; complete artwork/palette selector closure still open |

There are **122 ROM pointer records referencing 119 physical templates**, plus
the `C402` pointer. Classification is ten source-bound records, two other empty
records, 110 records requiring explicit VRAM and palette inputs, and one record
requiring runtime piece bytes. This does not say the open records lack authored
artwork or are unreachable.

The generic OAM assembler already supports supplied state for these objects.
Its 1,573 native opaque-pixel proof, including 236 generic bank-1 pixels, stays
separate from a ROM artwork binding. See `THPS2-OAM.md` for that evidence and
the hardware/compositor limitations.

## Five menu icons

Display script `06:4530` selects OBJ palette **11** at `06:454D`. At
`06:455F` it decodes compressed selector **3**, then submits transfer **23**.
The exact chain is:

| Source | Meaning |
|---|---|
| `07:74C2`, `3C 7A 0E 70` | Decode 960 bytes from `7A:700E` |
| `7A:700E..71FA` | 493 consumed compressed bytes |
| Transfer 23, `3C 7A 00 00 00 80` | Upload 960 decoded bytes to VRAM bank 0, `8000` |
| Palette 11 at `04:4A14` | Exact 64-byte OBJ palette source |
| `06:45C9..4611` | Create five objects of type 5 |
| `03:4B57`, `C0 00 00 03 00 00 00 00 00 00 00` | Kind 0, base frame 3, tile/palette addends zero |
| `06:4612`, `00 05 03 04 01` | Object frame offsets, giving frames **3, 8, 6, 7, 4** |

Every piece reads only the uploaded VRAM interval. The decoded hash is
`c4b08094679bba8e01596ad03d5af1ff6569d435a2a9199f0d49d777c0ecd809`.
The compression result is checked against the existing independently retained
screen-owner record. Frame **5** is absent from the five-entry selector and is
not promoted simply because its geometry also fits that upload.

The natural `frame_001500` snapshots from `thps2-level-natural-01`, `-02` and
`-03` contain the five selected objects in slots 8–12, with `C025/C026/C027 =
01/01/00`. All 960 VRAM bytes and all 64 OBJ palette bytes at
`C0F6..C135` match. This is the buffer consumed by the hardware upload helper
`00:059E..05AE`; source selection `04:464A..465C` also writes it. These are
retained data-plane comparisons. The separate gameplay base-palette buffer
at `C136..C175` differs during this menu state, and this audit does not
claim a new framebuffer or DMA-timing match.

## Two gameplay HUD animations

`05:74BB..750D` creates type **7** at `CABE` and type **1** at `CAE5` through
the common initializer `00:2D37`. The 26 initializer records are eleven bytes
each, selected by `03:4AEC`; the audit preserves their exact pointer and data
sources. Their relevant fields give:

| Type | Kind / base | Tile addend | Palette addend | Frame program | Selected template frames |
|---:|---|---:|---:|---:|---|
| 1 | 0 / 0 | 32 | 0 | 0 | 0, 1 |
| 7 | 0 / 9 | 32 | 3 | 1 | 9, 10, 11 |

Program 0 at `04:4010` is `02 00 02 01 FE`; program 1 at `04:4015` is
`02 00 02 01 02 02 02 01 FE`. Their ordered frame offsets are `0,1` and
`0,1,2,1`, respectively. The established frame-program consumer is
`00:2AA6..2BB3`; `FE` loops. These are potential authored frames. The objects
start with status `80`, so drawing still depends on later controller visibility.

The common gameplay upload helper `00:1C76..1CA1` submits transfer **7**,
`12 10 00 40 00 82`: **288 bytes from `10:4000` to VRAM bank 0, `8200`**.
All nonempty HUD pieces, after tile addend 32, remain inside these 18 tiles.
The skater's separate 512-byte upload at `8000` ends before this HUD allocation.

Palette builder `00:1CEA..1D36` supplies the existing character/clothing palette
expression: character skin at `04:516C + character*16`, shared slots at
`04:523C`, and clothing color replacement from `04:526C + character*8 +
clothing*2`. The existing 13-character, three-clothing domain is retained;
there is no new fourth clothing choice.

Natural stage-0 snapshots at frames 3300, 3600, 3900 and 4200 match all 288 HUD
bytes and both 64-byte palette buffers. They also match the separate common
transfer **11**: 512 bytes from `10:4120` to VRAM bank 1, `8000`. That latter
upload is a useful lead for kind-0 collectible frames 13–20. The variable
object-list type/frame selectors at `03:6A6B..6D4E` and the table `03:6D4F`
remain to be closed before assigning those frames an authored context.

## Mutable text frame 12

Kind 0/frame 12 points to `C402`, not a ROM frame. Initializer type **13** at
`03:4BAF` selects that frame with palette addend **5**. The producer
`03:60BD..6229`, called through fixed wrapper `00:2611`, chooses a ROM record,
copies its three-byte upload header to `C30F..C311`, and copies its count plus
five-byte pieces into `C402`.

The bounded ROM prototype domain is:

| Selector | Pointer table / selection | Bindings |
|---|---|---:|
| 0–20 except 13, 14, 20 | `03:624C`, 21 stored pointers | 18 |
| 13 | `03:64A3`, character 0–12 | 13 |
| 14 | `03:6677`, character 0–12 | 13 |
| 20 | `03:681A`, character 0–12 | 13 |
| `FE`, `FF` | Direct prototype `03:622A` | 2 |

The three unused general-table entries are **zero pointers**, bypassed by
explicit special cases; they are not empty prototype records. There are
**59 bindings, 57 physical prototypes, and 1,938 prototype bytes**. Selector
14's first two characters share a prototype, and `FE/FF` share `622A`.

Each prototype is `uploadUnits32:u8, artAddress:u16le, pieceCount:u8`, followed
by `pieceCount*5` bytes. Counts are 3–10. Every extent ends exactly at the next
prototype or pointer table; the final prototype ends exclusively at `03:6A34`.
Its upload is `uploadUnits32*32` bytes in **ROM bank `12`**. The 57 prototypes
reference 49 distinct `(source address, byte count)` artwork spans; preserving
bindings gives 10,464 referenced artwork bytes.

Fixed `00:2C36..2C81` waits for art/transfer work to clear, writes source bank
`12` into `C033`, builds the length from `C30F`, uses destination **`85A0`**,
copies `C310/C311` as the source address, and submits through `0762` with
VRAM-bank selector zero. Thus ROM word-art ownership is explicit. Prototype
pieces below tile 90 use the numeric/common allocations: transfer **10** from
`12:4000` to `8400` (352 bytes) and transfer **13** from `12:6560` to `8560`
(64 bytes). Pieces at tile 90 and above stay inside their own word upload.

The final frame still depends on mutable inputs. The producer appends score
digits based on the value at `C014`, optional multiplier glyph/digits from
`C007`, and extra pieces controlled by `C352`; `C006 = FF` also changes the
per-piece palette flags. These ROM prototypes can be cataloged separately,
but no final C402 frame should be exported from an invented default state.
An implementation should first prove the complete producer with bounded
explicit inputs, ordered C402 writes, appended-piece capacity and final count.
This audit does not claim that full controller or instruction proof.

## Reviewable implementation boundary

A generic asset catalog can preserve all pointer records and the 26 object
initializers, then expose the two source-bound families above with exact
graphics/palette/selector provenance. Empty templates need no pixel data.
All other ROM templates can continue through the existing supplied-VRAM OAM
route. A separate text-prototype catalog can own the 57 immutable records and
their raw bank-12 artwork, while keeping generated C402 state explicit.

The skater artwork service at `00:2502` assigns kinds **2–17**; its art tables
do not automatically bind kinds 0/1. Likewise, the high-color prompt at
`00:35F7` uses a separate four-byte OAM template at `3637`, outside these
five-byte generic tables.

Kind-1 next steps should start from initializer types and their native creators
in bank 6, following correlated transfer and palette selectors. Template shape,
tile-range coincidence or a captured image alone is insufficient to infer that
selector relationship.

## Retained audit

`thps2_generic_art_audit.py` completed **PASS** in 0.523 seconds. It validated
123 generic records, the two bound families, 59 text bindings, and 93 retained
WRAM snapshots. Three menu and four gameplay snapshots supply the exact data
comparisons above. ROM, prior censuses and every inspected capture remained
byte/hash/mtime-identical. No originals or compiled files were changed.

Output: `TestOutput/gbc-thps2-generic-art-audit-02/audit.json`, **521,132 bytes**,
SHA256 `cf6e5273a2569db3ae1f362a3a9f6d3ff492f96e6c4227ff81f5ee1183b19c49`.
The adjacent `source.txt` retains the relevant original instructions. Script
SHA256 at the run was
`237835445bdc715191cececd6762df3fa03e3172263c1d1cc582e7222e91017e`.
The report separately records source ownership, observed active object slots,
draw gates, and exact input provenance; it does not label intervened selector
captures as natural execution.

The initial `-01` report remains unchanged. The `-02` revision replaces its
ambiguous `targetPaletteBytes/currentPaletteBytes` labels with explicit
`paletteF6Bytes/palette136Bytes` and adds the original buffer consumers. The
adjacent `lineage.json` verifies that all asset, selector, source-byte and
capture comparison values are identical. This correction adds no native or
pixel evidence. Independent review also confirmed the ten menu/HUD source
bindings and the initial HUD visibility caveat.

## Bounded Core fixture

`make_thps2_generic_sprite_reference.py` then ran ten bounded original
`08:40A6` draw-helper calls: **2,934 instructions**, no native emulator calls.
Each normalized object retains the source initializer's frame base, tile
addend and palette addend. Original emitted OAM, remaining capacity and the
complete untouched tail agree with the independent `emit_object` model.

The independent Python CGB sprite compositor produces **200** expected asset
rasters: five fixed menu palettes plus five HUD frames in all 39 palette
contexts. They cover **48,167 RGBA pixels**, including **9,727 opaque pixels**
and 39 explicitly transparent 1×1 previews for empty frame 1. Full nonempty
source boxes are 40×16 for menu icons, 24×16 for frame 0 and 16×16 for frames
9–11; each scanline has at most five candidate pieces. No native clipping or
ten-candidate truncation occurs in these normalized asset previews.

Retained `TestOutput/gbc-thps2-generic-sprite-proof-01/proof.json` and portable
`tests/NeversoftMultitool.Tests/GoldenFiles/GbcThps2GenericSprites.json` are
identical **207,006-byte** files, SHA256
`0e6cb1b18163ab25bb2ddd014d80df19f3ccc03fba8c892f364b4b845b2345b2`.
Independent review checked all 102 ROM source ranges, every palette expression,
the ten original helper results and all 200 context assignments. No compiled
implementation supplied the fixture's expectations.

`GbcThps2GenericSpriteCatalog` and four focused facts implement this boundary.
The coordinated rebuild completed with **zero warnings/errors in 17.60 seconds**;
all **19 selected tests passed**, with zero failures/skips, in **12.986 seconds**.
That run includes all four catalog facts and eight generic CLI cases. The first
run had exposed a checked byte-to-signed-byte conversion error; the correction
reinterprets source offsets explicitly before range-checking normalized OAM
coordinates. No expected source or pixel data changed. Logs are
`TestOutput/gbc-integration/gbc-generic-build-02.log` and
`TestOutput/gbc-integration/gbc-generic-tests-02.log`.

Frames retain native frame
indices `0,1,3,4,6,7,8,9,10,11`, signed bounds and source-origin coordinates.
Rendering delegates to the shared CGB sprite plane before cropping the full
transparent source box. The catalog keeps the five menu frames in their single
fixed palette context and exposes the existing 39 HUD palette expressions.
It rejects the other generic frame indices, unsupported palette selections,
foreign source records and cancelled work.
