# THPS1 GBC initial scrolling backgrounds

The exact 1 MiB THPS1 cartridge contains five source-owned initial scrolling
backgrounds. All five expand from original grids, chunk pointers, metatiles,
ordered graphics uploads and palettes. Native loader buffers and selected
framebuffer regions agree for every source level context.

SHA-256:
`a365aa4da19001f6894ce64ba1cf184e9144362353cdf3db3eae49ac8a8a347c`.
Addresses below are hexadecimal bank:CPU addresses or explicit ROM offsets.
Numeric level names follow C446 selectors; location-name bindings remain unproven.
Objects, HUD, collision, animation and movement are separate from these assets.

## Source selectors and layouts

Fixed `200A` stops level progression at selector 4; otherwise it increments
`C446`. `211B` uses that byte to select five script pointers at `2234`. The
28-byte scripts at `223E,225A,2276,2292,22AE` select the common transfer callback
`21BE`, per-level callback `21D7`, and map/palette setup through `2135`. The
final callback at `22CA` also uploads UI descriptor 6. Script bodies and all
selector proof slices are retained separately from background pixels.

`213C` maps the level selector through `220C` to scrolling map IDs 1..5. These
are entries in the separate eight-byte descriptor table at `007:4522`; they
are not IDs in the ordinary static bitmap table. Each descriptor contains:

| Byte offset | Meaning |
|---:|---|
| 0 | Grid height in 256-pixel chunks |
| 1 | Grid width in 256-pixel chunks |
| 2..3 | Grid CPU address, little endian |
| 4 | Grid ROM bank |
| 5..6 | Metatile dictionary CPU address, little endian |
| 7 | Metatile dictionary ROM bank |

The engine's BC coordinate is vertical; DE is horizontal. The outer grid is
row-major `y*width+x`. Its byte selects a three-byte far pointer from the
level's chunk table, whose address comes from `007:45A1 + 2*level`. The far
pointer stores a little-endian CPU address followed by ROM bank.

Each referenced chunk is 512 bytes: 256 low metatile-index bytes followed by
256 high bytes. The resulting 16x16 metatiles cover a 256x256-pixel chunk.
Each eight-byte dictionary record contains four **attribute, tile** pairs in
top-left, top-right, bottom-left, bottom-right order. This ordering and the axes
are checked against native buffers. Dictionary extents retain only the required
prefix through the maximum referenced metatile index.

| Native level | Map ID | Dimensions | Referenced background transfers | Palette ID |
|---:|---:|---:|---|---:|
| 0 | 1 | 512 x 6144 | 9, 10, 11, 20 | 4 |
| 1 | 2 | 512 x 6656 | 17, 18, 19, 129 | 5 |
| 2 | 3 | 512 x 8192 | 53, 54, 55, 56 | 6 |
| 3 | 4 | 512 x 8192 | 57, 58, 59, 60 | 8 |
| 4 | 5 | 512 x 10240 | 62, 63, 64, 65 | 30 |

All five contexts reference 32 chunks each. The four background transfers
provide 7,168 bytes per level. Ordered upload ownership also retains common
transfers 4, 5, 15, 16 and final UI transfer 6, even though those do not contribute
pixels to these full backgrounds. Signed tile addressing and CGB attributes
select the last source owner of each referenced tile.

## Raw and native full-bright palette

The per-level pair at `2211 + 2*level` selects a palette and native state byte.
Palette pointers are at `004:47B5`. Raw ROM palettes remain ordinary RGB555 data.
The game's full-bright fade/repack path `004:471A..4790` introduces an additional
bit: `SWAP; SLA; OR C` at `4770` also moves green bit 4 into red bit 1. Thus this
consumer produces `effectiveWord = rawWord | ((rawWord >> 8) & 2)`.

For example, raw `63F8` becomes native `63FA`. The catalog retains raw bytes
and effective bytes with distinct hashes. This transformation belongs to this
game consumer; the shared hardware RGB555 decoder is unchanged. All five
effective palettes match the 32 colors captured from native Gambatte BG palette
state after the fade completes.

## Native evidence and camera interpretation

Natural run `thps1-gameplay-02` pressed Start at frame 600, Right at 1200, then
A at 1500/1800/2100/2400, each for two frames. Fixed `0D52` was reached at frame
2437. Its initial WRAM bank-1 tile/attribute rings at D000/D400 matched 768
source-backed pairs; the remaining 256 positions lie outside the logical map.

The observed initial ring origin is
`x=(u16 C1FD-48)&~15`, `y=(u16 C1F7-48)&~15`, covering 32x32 tiles. A world tile
maps to ring position `(yTile&31)*32+(xTile&31)`. The complete live descriptor at
C1DB..C1E2 identifies the selected source map. C1D8 remains 1 across all five
captured contexts.

Later background ring checks use the current C1FD/C1F7 camera and compare both
WRAM rings and VRAM map 9800. The displayed framebuffer corresponds to the
previous camera: add signed C1FC to x and signed C1F6 to y. The end-of-frame
SCX/SCY/LCDC values belong to the HUD phase and do not describe all previously
drawn scanlines.

Framebuffer comparison excludes HUD rows 128..143 and all retained 8x16 OAM
bounding boxes. It excludes those boxes even when the final LCDC OBJ-enable bit
is clear, because the HUD changes that bit late in the frame. This conservative
mask avoids asserting a sprite compositor or interpreting transparent sprite
pixels as verified background coverage.

Controlled runs `thps1-level-selector-00` through `-04` write only C446 once at
the first `211B` execution, before native setup reads it. They preserve PC, SP,
all CPU registers, map/ROM bytes and every other WRAM byte. The probe retains
before/after states, exact `0D52` captures, and full snapshots at frames 2700 and
3000. Each process uses its own copied executable/config/ROM and exits within
the 3,000-frame and 120-second bounds; original and executed-ROM hashes match.

Across the natural run and five controlled runs, the durable validator passes:

- 4,864 initial WRAM tile/attribute pairs.
- 5,160 visible tile/attribute pairs in both WRAM and VRAM, including backing
  map data beneath the HUD.
- 276,113 unobscured framebuffer pixels across 14 post-load frames.
- 448 native palette colors, plus all 7,168 background upload bytes in every
  observed context.

Reports and artifact hashes are in
`TestOutput/gbc-thps1-levels/native-verification.json`. Controlled selection
proves the original setup/loader behavior for those authored contexts; it does
not claim natural progression through every stage or full gameplay correctness.

## Reproduction and production boundary

`thps1_levels.py` regenerates the five source rasters and raw map assets under
`TestOutput/gbc-thps1-levels`. `validate_thps1_levels.py` independently compares
retained native captures:

```powershell
python tools/research/gbc/thps1_levels.py
python tools/research/gbc/validate_thps1_levels.py --capture TestOutput/gbc-bizhawk/thps1-gameplay-02 --capture TestOutput/gbc-bizhawk/thps1-level-selector-00 --capture TestOutput/gbc-bizhawk/thps1-level-selector-01 --capture TestOutput/gbc-bizhawk/thps1-level-selector-02 --capture TestOutput/gbc-bizhawk/thps1-level-selector-03 --capture TestOutput/gbc-bizhawk/thps1-level-selector-04
```

To reproduce a native context with a fresh output name:

```powershell
python tools/research/gbc/run_bizhawk_probe.py "path/to/game.gbc" --output TestOutput/gbc-bizhawk/thps1-level-selector-04-new --frames 3000 --capture-every 3000 --thps1-level-selector 4 --timeout 120
```

`GbcThps1LevelCatalog` implements only the verified initial-background asset
contracts. It exposes immutable source records, required dictionary prefixes,
referenced chunk pointers/data, ordered upload ownership, raw/effective palettes,
scripts and selector evidence. Returned raw arrays are copies. The full five
rasters total 20,185,088 pixels; the tallest image is 512x10240. The generic
renderer retains its total 262,144-tile-cell bound with a 2,048-row ceiling.

`make_thps1_levels_golden.py` generates independent source hashes/rasters and
direct native WRAM/palette expectations. Four catalog tests cover all five
full rasters, 160 chunks, 45 ordered uploads, source evidence, 4,096 controlled
initial ring pairs and five native palettes, plus mutation/bounds/cancellation.
Those tests passed in the coordinated 149-test GBC suite.

`validate_thps1_level_export.py` checks actual `gbc-levels` exports against
ROM bytes and independently expanded images. Its `--references-only` mode also
writes the generic Windows-level-view golden at
`TestOutput/gbc-integration/thps1-level-ui-golden.json`. Full-map pixel hashes are
source-derived expectations; native framebuffer proof is the selected camera
coverage above, not every pixel of every complete map.

The actual production CLI export passed that independent verifier: 316 files,
five PNGs covering 20,185,088 pixels, 160 chunks, 45 ordered uploads, 60 selector
evidence records, 510 source ranges and 315 artifact hashes. The retained report
is `TestOutput/gbc-thps1-levels/production-export-verification.json`. The separate
Windows oracle also passed all five previews and PNG exports through direct,
folder and archive input routes (15 images, 60,555,264 pixels).
