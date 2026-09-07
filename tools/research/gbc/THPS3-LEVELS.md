# THPS3 GBC gameplay backgrounds and collision source map

This investigation uses the supplied 1 MiB cartridge with SHA-256
`1320a14ccfcd0e36a578620ea943da13655f85ed2a99f31eb96bd43b7bde57ec`.
It follows the native loader and consumers using the verified SM83 disassembler.
It does not execute the game or declare complete gameplay scene support.

```powershell
python tools/research/gbc/thps3_levels.py "path/to/Tony Hawk's Pro Skater 3 (USA, Europe).zip"
```

Pillow is needed for the research PNGs. Outputs and instruction excerpts go to
`TestOutput/gbc-thps3/levels/`. `levels.json` preserves every stream's descriptor
location, ROM bank, CPU address, physical offset, exclusive end, stored/decoded
hashes and decoder counters. Both independent decompressor transcriptions agree
on all 72 bounded compressed streams. Each of the 54 map streams expands to
4,096 bytes. The 18 tile streams expand to the exact native upload count.

## Selector and descriptor evidence

The level menu at `001:5D46..5D56` wraps its index at nine. Helper `001:5F87`
selects 18-byte records at `001:7709`. Their first bytes, in menu order, are
`1,2,4,6,3,8,0,7,5`. `001:5CCE` stores the selected value at `DB47`.
`001:5D99..5DB0` consumes each record's following u16 ASCII name pointer.

`000:2AE5` uses `DB47` to select one of nine fixed-bank u16 pointers at
`2C4C..2C5D`. Their records start with the same level selector. It is stored
at `C9B3` and passed to `000:2E68`. Helper `000:35FD..360F` computes
`3610 + selector*40`. This establishes nine gameplay descriptors at
`3610..3777`; it is independent of the nine 15-byte title/menu bitmaps at `0500`.

| Offset in 40-byte record | Meaning and native consumer |
|---|---|
| `+0` u16 | Total tile count, copied to `C9A7/8`; upload counter `2F99..3007` |
| `+2` u16 | Height in 16-pixel metatiles, copied to `C9A9/AA`; vertical clamp `2F12..2F3E` |
| `+4` u16 | Width in 16-pixel metatiles, copied to `C9AB/AC`; row multiply `3462` and horizontal clamp `2EED` |
| `+6` bank/u16 | 64-byte RGB555 palette; `3008..301C` converts 32 colors through `0AAE` |
| `+9`, `+12` bank/u16 | Compressed tile pools for VRAM banks 0 and 1; `2F99` |
| `+15`, `+18` bank/u16 | Compressed low and high visual-map bytes for cells 0..4095; WRAM banks 2/3 |
| `+21`, `+24` bank/u16 | Compressed low and high visual-map bytes for cells 4096..8191; WRAM banks 4/5 |
| `+27`, `+30` bank/u16 | Compressed collision-map byte indices; WRAM banks 6/7 |
| `+33` bank/u16 | Visual metatile dictionary; copied to `C9AD..C9AF`, consumer `3355` |
| `+36` bank/u16 | Collision metatile dictionary; copied to `C9B0..C9B2`, consumers `33DB`, `347E` |
| `+39` byte | Zero in these records; not consumed by the traced level loader |

`2F83` selects the ROM bank, switches to the requested WRAM bank, and calls
`0E2A` with destination `D000`. The six map buffers occupy separate complete
4 KiB WRAM banks. Logical row-major extent is width*height, at most 8,192
metatiles. Bytes after that extent remain preserved as decoded padding.

## Visual map layout and required dictionary extents

The visual map uses an 11-bit dictionary index (`335C..336F`). High-byte bit 5
flips a complete 16x16 metatile horizontally; bit 6 flips it vertically. The
native transformations at `33B1` and `338C` both reorder the four cells and
XOR the corresponding CGB tile attribute bit. Each dictionary record is four
`tile byte, CGB attribute byte` pairs ordered top-left, top-right, bottom-left,
bottom-right. `3289/3330` split these bytes into the tile and attribute buffers;
`323D/32E4` send them to VRAM banks 0 and 1 respectively.

The first tile pool contains 256 tiles. `2F99` uploads its first 128 to VRAM0
`9000..97FF` and the next 128 to `8800..8FFF`. The second pool has the remaining
87..128 tiles, uploaded to VRAM1 starting at `9000`. Tile bytes therefore use
the same unsigned source ordinal as the earlier bitmap decoder, while hardware
uses signed tile addressing. Every referenced tile is checked against its
actual uploaded pool; blank external VRAM does not supply missing assets.

| ID | ROM name | Pixel dimensions | Tiles | Visual dictionary required physical range | Collision dictionary required physical range |
|---|---|---|---:|---|---|
| 0 | RIO | 1568x1008 | 381 | `01C000..01DA18` (835 records) | `01DA18..01E130` (227) |
| 1 | THE FOUNDRY | 2176x800 | 343 | `01E130..01F238` (545) | `01F238..01F658` (132) |
| 2 | CANADA | 1392x1056 | 380 | `020000..022F88` (1521) | `01F658..01FE28` (250) |
| 3 | THE AIRPORT | 2048x1024 | 384 | `024000..025C38` (903) | `022F88..0236A0` (227) |
| 4 | SUBURBIA | 2048x1024 | 383 | `025C38..026BA0` (493) | `0236A0..023C58` (183) |
| 5 | TOKYO | 3120x672 | 369 | `028000..0299F0` (830) | `026BA0..026F98` (127) |
| 6 | SKATER'S ISLAND | 3120x672 | 348 | `0299F0..02BB10` (1060) | `026F98..027518` (176) |
| 7 | LOS ANGELES | 2048x1024 | 382 | `02C000..02D300` (608) | `027518..0279D8` (152) |
| 8 | PARIS | 3840x544 | 384 | `02D300..02E690` (626) | `0279D8..027E10` (135) |

All range ends are exclusive. Counts are **required prefixes** derived from the
maximum index present in the logical map, plus one. Adjacent independent
descriptor pointers often corroborate their ends, but the final unreferenced
allocation after a dictionary is not declared absent. Reports also list holes
inside the required prefix. No pointer-subtraction heuristic defines the count.

Static background PNGs use authored palettes and the unmodified initial grids.
They exclude sprite composition, HUD, palette effects and subsequent map writes.
The source at `34DA..354B` copies rectangular regions in both visual and
collision maps, so these images must not be treated as all dynamic scene states.

## Collision fields and pixel masks

`33F9` divides pixel BC (x) and DE (y) by 16, multiplies y by map width, and
selects WRAM6/7. `33DB` reads that byte index and multiplies it by eight to select
the collision dictionary record. `347E` clamps coordinates, then uses x/y bit 3
to choose one of four u16 words at offsets `0,2,4,6`. These form four 8x8 cells.

Bank `002:6695` compares the selected word's high byte to the current plane in
`D7D0 & 3`. The low byte selects shape/class behavior: value 8 sets `D7CC`;
`36..3B` hex set `D7D1`; values `>=3C` set `D7CD` after subtracting `3B`.
Names such as rail, wall or special trigger are not assigned to those values.

For the shape-test path, `002:66C3..66E7` indexes `3AB4 + shape*16`. It combines
each row's two tile planes with OR, tests a bit from `80,40,20,10,08,04,02,01`
selected by x&7, and advances y while searching. The full caller at `6619..6694`
also treats values 0, 1, 9 and values at least `10` hex specially. Consequently,
a nonzero mask pixel alone is not a complete collision simulator.

[THPS3-COLLISION.md](THPS3-COLLISION.md) now records the exact plane/class
filtering, sticky flags, vertical search and larger span families. Its natural
runtime verifier matches 16 raw words, 16 slope-mask returns covering all eight
row positions, and five complete vertical-search returns. That evidence is
limited to the observed planes/classes and does not expand the production
catalog into a complete collision simulator.

The game itself has a diagnostic map route: `3554..35BC` toggles `C9B4`, uploads
62 tiles from `3AB4`, uses the palette at `35BD`, and makes `3355` select the
collision dictionary. `collision-native-diagnostic.png` follows that source
representation exactly. Its colors visualize plane values; it is not an
invented solid/empty collision classification. It currently has no native
frame comparison.

## Conditional placements and outstanding objects

The level setup records selected through `2C4C` have a fixed 33-byte prefix,
then zero or more six-byte records terminated by an `FF` first byte. `2B3E`
consumes these records and `2BCA` allocates them only if `D4B7 != 0`.
There are six records each for IDs 0,1,2,3,4,7, and none for 5,6,8: 36 total.

The six bytes are retained as selector byte, variant byte, stored u16 x, stored
u16 y. `1D9F` stores the passed x/y values in the allocated object's position
fields; `2BCA` also stores variant and selector in separate object fields.
No full semantic names are assigned. The same setup consumes other banked
scripts via the two nine-entry tables at `2C16` and `2C31`, and the sprite and
animation content those scripts create remains an outstanding route. The menu's
18-byte records also own thumbnail/palette pointers, distinct from gameplay
backgrounds and the nine earlier bitmaps.

## Native comparison required before broader support claims

At exact execution address `000:2EE7`, all eight streams have been consumed,
tiles uploaded and descriptor pointers copied. Record `C9A7..C9B3`, ROM mirror
`FF8B`, WRAM bank `FF70`, VRAM bank `FF4F`, all six WRAM banks 2..7, both VRAM
banks, and engine palette `C600..C67F`. Expected WRAM and VRAM slices are given
above and retained byte-for-byte by the research script. `FF70` should be 1 and
`FF4F` 0. `FF8B` should equal the final collision stream's bank.

After `301D` draws, compare background VRAM against the static expanded map at
camera position `C9B7..C9BA`; screenshot pixels may include live objects/HUD.
Observe calls to `347E/6695` and compare returned shape/plane values with the
source collision grid before attaching higher-level collision semantics.

The first exact capture now passes: natural menu progression loaded THE FOUNDRY
(selector 1) at frame 2475 in `TestOutput/gbc-bizhawk/thps3-gameplay-01`. All six
WRAM buffers, all 5,488 uploaded tile bytes, 128 engine-palette bytes, 13 runtime
descriptor/selector bytes and three bank mirrors agree: **30,208 bytes, zero
differences**. The report is `level_01_native-load-verification.json`. Reproduce:

```powershell
python tools/research/gbc/thps3_levels.py "path/to/game.gbc" --native-load TestOutput/gbc-bizhawk/thps3-gameplay-01/watch_000001_frame_002475
```

The remaining eight selectors now also pass controlled native loads. Each run
uses `--thps3-level-selector` to change A once at `2E68`, then independently
captures the loaded buffers at `2EE7`. The intervention, original A=1, target,
frame, one application and unchanged original files are recorded in each run.
Selectors `0,2,3,4,5,6,7,8` use this intervention; selector 1 remains natural.
The nine comparisons cover **276,144 bytes with zero differences**.

At frame 2700, a separate post-draw comparison also matches **3,496 background
tile/attribute pairs** across all nine levels. It reads native camera x/y at
`C9B7..C9BA` and map selector `FF9E`, compares the engine's 21x19 tile ring, and
excludes overscan coordinates outside logical map dimensions. Foundry, Tokyo,
Skater's Island and Paris each compare 399 pairs; the other five compare 380.
Instantaneous LCDC is deliberately not used to identify this map: the engine
switches to the HUD map during part of the frame.

`native-verification.json` combines the load and post-draw results. Repeat
`--native-load <watch_stem>` and `--native-background <frame_stem>` for each
capture. Natural captures are under `thps3-gameplay-01`; controlled captures are
under `thps3-level-selector-00` and `02..08`. This validates buffers and map
expansion, not complete screenshot composition or movement/collision behavior.
The controlled runs retain the natural menu selection's spawn/object state;
they do not establish complete gameplay correctness for substituted levels.

## Typed catalog and focused checks

`Core/Formats/Gbc/GbcThps3LevelCatalog.cs` exposes the nine initial backgrounds,
source-native collision diagnostic, raw logical maps, complete decoded map
buffers including padding, required dictionary prefixes, palette and conditional
placement records. It retains ROM bank/CPU/physical provenance and copies input
and returned buffers to prevent mutation. The source hash gates the profile.

`GbcThps3LevelCatalogTests` compares all 18 rasters and all 72 streams against
the independent Python reference, plus dictionary extents, raw-map hashes,
placement records, input isolation and cancellation. Regenerate metadata:

```powershell
python tools/research/gbc/thps3_levels.py "path/to/game.gbc" --golden tests/NeversoftMultitool.Tests/GoldenFiles/GbcThps3Levels.json
```

This research tool remains while native coverage, object scripts and the higher
level collision behavior are unresolved. The earlier bitmap catalog is a
separate subset; neither catalog implies all cartridge graphics are supported.

## CLI export

`gbc-levels <verified-game.gbc> -o <directory>` exports the bounded subset as
228 files. Each `level_00..level_08` directory contains `background.png`, the
distinct `collision-diagnostic.png`, eight stored and eight decoded streams,
the native descriptor and palette, visual/collision dictionary required prefixes,
the native setup record including conditional placements, and logical row-major
visual u16 little-endian and collision u8 maps. Complete decoded map buffers
retain padding beyond the logical dimensions.

`shared/` contains the native 62 collision-mask tiles and diagnostic palette.
`gbc-levels-manifest.json` includes all level metadata, bank/CPU/physical source
locations, explicit subset/dictionary/collision policies, raster hashes and an
artifact list with byte counts and SHA-256 hashes. It does not imply complete
objects, collision simulation, animation or live scene composition.

All destinations are checked before rendering/publication, and the complete
output batch is materialized with a 32 MiB bound. Original input and adjacent
source aliases are protected; each file uses the shared transactional writer.
`GbcLevelsCommandTests` verifies real independent golden exports, the final-path
conflict case, adjacent-original protection, unknown source hashes and
cancellation before input access. Build and runtime command registration are
coordinated by the main task.
