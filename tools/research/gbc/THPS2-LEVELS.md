# THPS2 GBC scrolling backgrounds

The verified 2 MiB cartridge has **seven source-owned scrolling backgrounds**.
All seven decode completely from ROM maps, chunk pointers, metatiles, ordered
tile uploads and palettes. Initial native map buffers and graphics uploads
match for all seven source selectors. Four natural gameplay frames also match
the source raster outside sprite bounding boxes and the HUD.

Cartridge SHA256:
`9b3505986288ff7f7648472e3caa555c044ec1f6b0e8f656f64811fd65b489a3`.
Addresses below use hexadecimal bank:CPU notation or explicit physical ROM
offsets. Numeric level IDs are preserved; names are not inferred from artwork.

## Selector and descriptor bounds

`006:4BE2` initializes the seven-item domain `0..6`. The menu consumer at
`006:4A9E..4ABC` reads the selected value from `C666+C653`, stores it in `C5F6`,
then reads two bytes from `006:4BBB + 2*globalLevel` into `C5F2` and `C5F5`.
The table is exactly 14 bytes: `0100000001010001010200020103`.

`C5F2` chooses one of two scrolling descriptor tables; `C5F5` is the stage
within that group. This is separate from the 45-record ordinary static map
table ending at `008:6A3D`.

| Global ID | Group / stage | Native map ID | Dimensions | Ordered graphics uploads | BG palette |
|---:|---:|---:|---:|---|---:|
| 0 | 1 / 0 | 1 | 3072 × 512 | 3, 4, 5, 6, 9 | 3 |
| 1 | 0 / 0 | 1 | 4096 × 512 | 16, 17, 18, 19, 9 | 9 |
| 2 | 1 / 1 | 2 | 2560 × 512 | 60, 61, 62, 63, 9 | 29 |
| 3 | 0 / 1 | 2 | 4096 × 512 | 34, 35, 36, 37, 9 | 13 |
| 4 | 1 / 2 | 3 | 3584 × 512 | 64, 65, 66, 67, 9 | 32 |
| 5 | 0 / 2 | 3 | 4096 × 512 | 56, 57, 58, 59, 9 | 23 |
| 6 | 1 / 3 | 4 | 4608 × 512 | 68, 69, 70, 71, 9 | 35 |

The scrolling descriptor groups are:

- Group 0: `008:6A3D..6A5D`, four eight-byte records.
- Group 1: `008:6A5D..6A85`, five eight-byte records.
- Both index-zero records are `0101000001000001`, with null grid and metatile
  addresses. They remain metadata; no image is inferred.
- The table at `008:6A85` belongs to destination selection, not another map.

An eight-byte descriptor stores `heightChunks, widthChunks, gridAddress16LE,
gridBank, metatileAddress16LE, metatileBank`. Native BC represents the vertical
coordinate, and DE the horizontal coordinate. `000:0D23` computes the chunk
grid index as `chunkY * widthChunks + chunkX`; `000:0D73` uses original BC low
times four for the WRAM row offset and original DE low shifted right three for
the column. Both the chunk grid and a chunk's metatiles are row-major. Earlier
axis assumptions from the THPS1 investigation must not be applied here.

## Chunks, metatiles and source ownership

`000:0A19` selects a chunk far-pointer table through `C5F5*2` and writes its
address to `C182/C183`. Group 0 roots are the three little-endian words at
`008:6AB5`; group 1 roots are the four words at `008:6ABB`.

| Global ID | Grid physical offset / bytes | Far-pointer physical offset / records | Metatile physical offset / prefix bytes |
|---:|---:|---:|---:|
| 0 | `22D27` / 24 | `22BE3` / 24 | `70000` / 6232 |
| 1 | `22D93` / 32 | `22AC3` / 32 | `68000` / 7520 |
| 2 | `22D3F` / 20 | `22C2B` / 20 | `38000` / 6200 |
| 3 | `22DB3` / 32 | `22B23` / 32 | `6C000` / 10752 |
| 4 | `22D53` / 28 | `22C67` / 28 | `30000` / 14784 |
| 5 | `22DD3` / 32 | `22B83` / 32 | `1BC000` / 10288 |
| 6 | `22D6F` / 36 | `22CBB` / 36 | `1C0000` / 10104 |

Each far pointer is `{address16LE, bank8}`. Its chunk is exactly 512 bytes:
256 low metatile-index bytes followed by 256 high bytes. The consumer at
`000:0CA0/0CAB` reads the two planes with `INC H` and `DEC H`. A chunk is
16 × 16 metatiles, or 256 × 256 pixels. There are 204 source chunk records
across the seven level contexts.

Metatiles are eight bytes: `{attribute,tile}` pairs for top-left, top-right,
bottom-left, bottom-right. The dictionary extent is the **referenced prefix**
through the maximum metatile index, not an inferred full allocation. Native
signed tile addressing uses `9000 + signed8(tile)*16`; attribute bit 3 selects
the VRAM bank, bits 0..2 the BG palette, and bits 5/6 horizontal/vertical flips.

`000:1C45` selects four transfer IDs from `000:1DD3` (group 0, three rows) or
`000:1DDF` (group 1, four rows). It skips zero selectors and calls `080C` in
source order, then submits common transfer 9. Each six-byte raw transfer
descriptor comes from the separately proven 119-record table at `007:71EC`.
The source renderer applies every upload in order and checks that all 16
bytes of every referenced tile have one complete final source owner. No
unowned tile is filled in by inference. Common transfer 9 is retained even
where it is not referenced by the authored background.

`000:1CB0` reads map IDs `1,2,3,4` at `000:1DEF`, then submits map mode 1,
destination selector 0 and tile-number addend 0. `000:1CCC` selects the palette
pair from `000:1DFA` (group 0) or `000:1E00` (group 1). BG palette pointers are
at `004:4728`, and each palette has 64 bytes. All OBJ selectors are 2, referring
to runtime `C136`, composed from character and clothing sources at
`000:1CEA..1D34`. This is not a proven static object palette asset.

## Palette policy

The level palette is the **raw ROM palette**, copied directly by the native
startup path. `004:4428` passes `C=81` to `004:4642`; bit 7 branches at `4663`
to the copy at `46FA`. All seven native PPU BG palettes at frame 3300 match
their corresponding raw 64-byte source palettes exactly.

The cartridge also has two fade paths with `SWAP A; SLA A; OR C` at physical
`105CD` and `106D9`. When those paths repack a full-brightness color, green bit 4
leaks into red bit 1, producing `word | ((word >> 8) & 2)`. That rule explains
the separate ordinary-screen frame-480 discrepancy documented in
[THPS12-GRAPHICS.md](THPS12-GRAPHICS.md). It is **not** applied to these level
rasters. The report retains hashes and changed-word indices for the separate
fade repack as metadata. Arbitrary live fades remain outside this catalog.

## Native validation

The natural run is retained at
`TestOutput/gbc-bizhawk/thps2-level-natural-03`. Navigation is Start at 1200,
A at 1500/1800, Down at 2100, and A at 2200/2500/2800/3100/3400; each lasts
eight frames. The first scrolling loader returns through `000:0C5F` at frame
3129. It selects global ID 0, group 1, stage 0 and map 1.

At this return, the initial fill's world origin is
`((cameraY-48)&~15, (cameraX-48)&~15)`. Native `C192` is vertical and `C198`
horizontal. A source world tile maps to ring cell
`(tileY % 32)*32 + tileX % 32`. All **1,024 tile/attribute pairs** in WRAM
`D000/D400` match the full source map exactly. Every ordered graphics upload
also matches the retained VRAM bytes.

The seven controlled runs are
`thps2-level-selector-00b`, `01`, `02`, `03`, `04`, `05`, `06`. Each uses a
fresh private emulator/config/ROM copy and exactly one logged callback at
`000:1C45`. It writes only the three source-domain selectors `C5F2`, `C5F5`,
`C5F6`, then unregisters. The original transfer and map loaders execute normally.
No ROM bytes, map data, graphics, camera, PC or SP are patched. This proves
native loader behavior for the source contexts; it does not claim natural
menu reachability or coherent gameplay state for all controlled selectors.

All seven controlled runs completed and preserved original ROM/config hashes.
Together with the natural run, they match **8,192 tile/attribute pairs**, all
**40 ordered uploads**, and seven later 64-byte raw palettes. Native ring bytes,
palette hashes, upload hashes, state hashes and intervention details are
retained in the report and focused golden fixture. The older selector-00 run
used an ineffective hook, applied no intervention, and failed its terminal
assertion; it is retained as failed evidence and excluded from the oracle.

Natural gameplay uses the preceding frame's camera:
`previousY=C192+signed8(C191)`, `previousX=C198+signed8(C197)`. Camera registers
are written before the next update. At frame end the HUD has reset scrolling
and disabled objects in LCDC, so these final register values do not describe
the earlier gameplay scanlines. The HUD begins at row 128. Conservative OAM
bounding boxes use all 40 retained 8×16 entries, regardless of the final HUD
object-enable bit.

| Frame | Previous Y / X | OAM-masked pixels in top 128 rows | Compared background pixels | Differences |
|---:|---:|---:|---:|---:|
| 3300 | 118 / 323 | 1024 | 19456 | 0 |
| 3600 | 113 / 928 | 1024 | 19456 | 0 |
| 3900 | 37 / 1053 | 1280 | 19200 | 0 |
| 4200 | 37 / 1172 | 1280 | 19200 | 0 |

These are **77,312 exact background pixels**. Golden tests compute production
pixels at these source coordinates and compare their unmasked RGBA hashes
against hashes taken from the native framebuffers. Captured palette values are
checked against source but are not substituted into rendering. Later complete
32×32 rings contain stale off-camera cells from incremental scrolling, so they
are not asserted to equal a newly centered full rectangle.

## Reproduction and retained scope

```powershell
python -B tools/research/gbc/thps2_levels.py
python -B tools/research/gbc/thps2_levels.py --compare-native
python -B tools/research/gbc/validate_thps2_level_export.py --export TestOutput/gbc-integration/thps2-level-export
# Optional explicit native oracle; use a fresh TestOutput child for each run:
python -B tools/research/gbc/thps2_levels.py --native-selector 3 --output TestOutput/gbc-bizhawk/thps2-level-selector-repeat-03
```

The default reads source only and emits seven full authored PNGs, expanded tile
and attribute bytes, raw palettes, and `TestOutput/gbc-thps2-levels/levels.json`.
`--compare-native` requires the retained cohort and checks exact parity. The
explicit native mode uses the shared launcher's prepare-only path, changes only
private Lua, launches one hidden child with a 180-second bound, and reaps only
that child. Source/config hashes and every selector intervention are recorded.

Production promotion is `GbcThps2LevelCatalog`; its independent golden is
`tests/NeversoftMultitool.Tests/GoldenFiles/GbcThps2Levels.json`. The source
renderer predates the first C# build. The catalog snapshots the exact-hash ROM,
exposes all selector/descriptor/source bounds and ordered uploads, returns
copies of raw data, and fails on incomplete tile ownership. Tests retain all
seven full raster hashes and actual native ring/framebuffer evidence.

The actual compiled CLI export at `TestOutput/gbc-integration/thps2-level-export`
passed the independent export validator: **306 files**, comprising 305
artifacts and the manifest; all seven PNGs and **13,369,344 RGBA pixels**;
204 chunks, 35 ordered uploads, ten selector tables, and both null-descriptor
metadata records. The verifier rebuilds expected membership, source ranges,
bytes and pixels from ROM and Python source logic, then checks every exported
artifact and its metadata. It never uses production manifest offsets to build
the expected source. Results are retained in
`TestOutput/gbc-integration/thps2-level-export-validation.json`. The small
independent Windows reference is `thps2-level-ui-golden.json` in that directory.

The whole explicit grid is rendered, including authored filler outside the
visible play area. Cropping it to inferred gameplay or collision bounds would
discard source data. Collision, geometry, actors, live animation, HUD, arbitrary
camera behavior and sprite composition remain unresolved here. The retained
research script is still a reproducible native comparison and an unfinished
entry point for those separate dependencies.
