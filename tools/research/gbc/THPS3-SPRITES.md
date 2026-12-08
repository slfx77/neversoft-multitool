# THPS3 GBC sprite source and native evidence

This research covers the supplied cartridge SHA-256
`1320a14ccfcd0e36a578620ea943da13655f85ed2a99f31eb96bd43b7bde57ec`.
`thps3_sprites.py` enumerates structurally bounded frame tables and compares
source assembly, artwork and palettes with retained BizHawk captures. Gameplay
animation scheduling and complete actor composition remain separate work.

## Frame and artwork ownership

Fixed-ROM `378D` contains seven bank/u16-address roots. Each table entry is
another far pointer. Ends below are independently referenced source owners,
not a guess based on plausible pointer bytes.

| Group | Table | End owner | Pointers | Artwork |
| --- | --- | --- | ---: | --- |
| 0 | `0F:6893` | First frame's art at `7C46` | 1,681 | Sparse compressed |
| 1 | `20:4C95` | Group palette at `6048` | 1,681 | Sparse compressed |
| 2 | `0C:4054` | Group palette at `4066` | 6 | Raw |
| 3 | `0C:4156` | Group palette at `417D` | 13 | Raw |
| 4 | `0C:42A5` | Group palette at `42BD` | 8 | Raw |
| 5 | `02:7885` | First frame at `788E` | 3 | Separate initializer-owned shared `0E2A` upload |
| 6 | `02:78BE` | Code at `78C1` | 1 | Frame constructed at WRAM `D74B` |

There are 3,393 pointers: 3,392 ROM frames and one runtime frame. ROM frames
contain 29,781 pieces. A frame has four bounds bytes, a piece count, an artwork
far pointer, then three bytes per piece: X, Y and palette selector. Every piece
owns one 8x16 cell in the sequential artwork. Groups 0/1 provide 3,362 compressed
art records; groups 2..4 provide 27 raw records. Group 5's zero artwork pointer
does not own source bytes: its separate initializer provides the shared upload
and three slices documented below. Group 6's live frame is never treated as ROM data.

The `1D3F` decoder handles four flag groups per piece. Each flag covers eight
output bytes, least-significant bit first: zero emits zero; one consumes a
literal. A zero flag takes a fast eight-zero path. The native byte loop counter
wraps for 64 pieces and still executes 256 groups, producing 2,048 bytes.
Independent token and register-loop implementations agree for every record.
The original instructions also agree for all 3,362 source cases and 258
synthetic cases (every flag byte and both 64-piece extremes): 5,365,730 original
instructions, exact consumed input/output registers and unchanged canaries.
This is a decoder proof without an interrupt or cycle model.

The original `1898` assembler and `1D66` banked frame resolver separately match
all 3,392 ROM frames in all four orientations, plus sixty clipping/40-entry-limit
cases: 13,628 calls, 119,227 emitted pieces and 7,429,009 original instructions.
This includes the groups not yet captured naturally and preserves byte wrapping
instead of replacing it with an unbounded canvas rule.

## Object assembly and native upload timing

The `1544` renderer uses sixteen 27-byte objects at `D4BA`. Its draw count and
pointer list are at `D66A/D66B`; `D68B` records each object's OAM span. At `1898`,
object bytes 8/9 provide screen coordinates, 10/11 the frame selector, 12 the
group, 13 the tile base, 14 the bank/attribute flags, and 15/16 the palette slots.
The frame resolver is `1D66`.

Native coordinates include hardware biases X=8/Y=16 and byte wrapping. Flip X
uses `baseX + 24 - pieceX`; flip Y XORs piece Y with `10`, then sets the hardware
flip bit. Each piece advances the tile ID by two. The assembler clips X=0 or
X>=168 and Y=0 or Y>FFA2+15, and preserves the 40-entry OAM limit. The source
piece offsets and the isolated canvas anchor must remain available to consumers.

Shadow OAM uses the page selected by `FF92`. Routine `166B` copies it to the next
page before hardware DMA. With at least eleven pieces and at least two objects,
it reverses each object's piece span. With more than two objects it first orders
the spans using source frame bounds (`1774`, `16ED`, `1721`). Smaller batches copy
directly. Source-derived spans and the second shadow page are checked separately;
comparing hardware directly with the first page incorrectly labels reversed
pieces as stale. Hardware can also retain preceding positions: seven captures
still differ after this display-copy step. Likewise, the artwork producer can have prepared a new
frame in `D100` before its VRAM DMA executes. The ring at `C918..C91B` contains
eight-byte records: block count minus one, WRAM bank, ROM bank, VRAM bank, source
and destination. Consumer `0CB0..0CF6` wraps the cursor within the C9 page.
Pending source art is verified against `D100` and its exact queue record; it is
never substituted into captured VRAM for a displayed-frame claim.

## Palette ownership and pixels

The seven palette roots at `3778` select a count byte followed by nine bytes per
palette: three opaque RGB555 component triples. Native `0A9D/0B9C` expands them
and packs `r | g<<5 | b<<10`. Color zero is transparent for OBJ and does not have
an owner in these triple records. Its captured clear/fade value is not compared
as authored color.

Player object flag 08 instead selects the eighteen-byte cache at `D776`.
Loader `2AA2` uses the level selector `DB47` to index nine pointers at `3:4FCF`,
then adds character selector `D775` times eighteen. The tables are structurally
fifteen records each. Native default character 0/menu level 1 copies `3:50EF`.
Full source bytes and opaque palette colors match that native cache. A capture
with `D4B4=3` is undergoing a palette transition and is explicitly excluded
from comparisons against the full-brightness source colors.

## Retained native probes

Captures are under `TestOutput/gbc-bizhawk`:

- `thps3-gameplay-01`: four natural completed assembly contexts.
- `thps3-sprites-natural-01`: twenty-nine natural contexts with movement/jump
  input; groups 0/2 and runtime group 6, including pending artwork uploads.
- `thps3-sprite-flip-40-02` and `thps3-sprite-flip-60-01`: five completed contexts
  each. Private orientation-only inputs exercise vertical and combined flips.
- `thps3-sprite-group-1-01`, `thps3-sprite-group-3-01` and
  `thps3-sprite-group-4-01`: five contexts each, with thirty audited inputs at
  original consumer `1B5C`. Only the source group/frame and player-palette flag
  change; native artwork/palette consumers perform the actual loading. These
  source-domain cases validate each remaining authored group without asserting
  a natural actor or controller binding.

The controlled wrapper changes only bits 60 of the skater object's first byte
at the original `1898` entry. Each run audits thirty logged changes against
thirty actual target callbacks in frames 2700..2759. The assembler runs on
alternate frames in this interval. The earlier `flip-40-01` native run completed,
but its launcher incorrectly demanded sixty callbacks; that historical failure
is retained and excluded from the current report. Original ROM/config hashes
are preserved; private runtime/ROM/config copies and hidden windows are used.

The current report is `TestOutput/gbc-thps3-sprites/sprites.json`. It includes
all source records, per-object raw state, exact shadow/hardware OAM comparisons,
applied versus pending artwork, source palette bindings and visible-pixel
comparisons. All 58 first/second shadow contexts match, covering 657 pieces,
15,744 applied art bytes and 864 pending bytes. Hardware agrees in 51 contexts;
9,358 opaque pixels and 267 source palette colors match, including both flips
and groups 1/3/4.
These original retained contexts have at most two objects; the larger-batch rectangle sort
has source instruction evidence only so far. The structural frame count does not prove that every selector has
a natural actor or animation caller. Subsequent group 5 and font/compositor
proof, including the five-object native sort, is recorded in
`THPS3-RUNTIME-SPRITES.md` and the promotion section below.

## Original five-context raster fixture (retained baseline)

`--golden tests/NeversoftMultitool.Tests/GoldenFiles/GbcThps3Sprites.json`
generates the production reference directly from ROM and this independent
renderer. Five default group contexts own 3,389 renderable frames. Four
orientations for each, plus frame0 with all135 player palettes in groups0/1,
give13,826 rasters and10,645,696 pixels. The fixture retains layout/anchor,
palette and source-record hashes. Source X bytes are signed when unwrapped into
an isolated canvas; hardware rendering still wraps after adding the object
position. One isolated object preserves source OAM priority; it does not apply
the larger-batch display reversal or infer a gameplay appearance name.

## Original five-context CLI export (retained baseline)

`gbc-sprites` selects the five source-bound groups and 3,389 default-palette
frames. `--context 3 --frame 12` selects one source frame. `--clothing` accepts
only 0 for THPS3; it is a compatibility value and does not select a THPS3
appearance. Explicit paired player palette selectors remain a Core API option.

Every selection retains all seven groups' inspection metadata, 10,386 raw
source ranges (537,831 bytes), 3,389 decoded sequential-piece artwork records,
135 packed player palette variants and five packed default group palettes.
The raw eighteen-byte player colors and the bounded initial-group selector
sources are independently preserved. Packed transparent color-zero words are
generated placeholders, not authored clear or fade colors. Group 5 lacks an
art binding and group 6 uses runtime WRAM; neither receives a fabricated PNG.
Unbound actor/controller timelines remain outside the export.

`validate_thps3_sprite_export.py` derives the complete expected source inventory,
decompression, packed palettes, original anchors and pixels from ROM/Python
evidence. Its `--golden` mode writes `GbcThps3SpriteExport.json` for focused CLI
tests. Actual default and selected exports are checked by its `--export` mode.
`run_thps3_sprite_export_check.py` retains the exact CLI command, application and
ROM hashes, process logs and independent verification report outside the exported
file set. The default plan contains 17,305 files, including 3,389 PNGs with
2,609,584 pixels; the selected group-3/frame-12 plan contains 13,917 files and one
32-by-16 PNG. Total raw, decoded and packed binary bytes are 1,492,799 in either
selection.

The actual default export passed independent verification at
`TestOutput/gbc-integration/thps3-sprite-export`: all 17,305 files, 3,389 PNGs,
2,609,584 pixels and 17,304 artifact hashes matched. Its total size is 58,753,729
bytes. The source cartridge and compiled CLI hashes stayed unchanged. The exact
command, application hash, process logs and full verifier result are retained
under `TestOutput/gbc-thps3-sprites/production-runs/default.json` and
`default-verification.json`. The selected group-3/frame-12 export also passed:
13,917 files, one 512-pixel PNG, 13,916 artifact hashes and 54,932,609 total bytes.
It retained the same complete raw/art/palette inventory. Its command and verifier
records are `production-runs/group3-frame12.json` and
`production-runs/group3-frame12-verification.json`; both input hashes stayed fixed.

## Balance-frame promotion and font image integration

The current source fixture appends group 5's three balance frames after the
original 3,389 entries. The binding follows `THPS3-RUNTIME-SPRITES.md`: a single
initializer-owned stream at `32:7F56` consumes 86 bytes through decoder `0E2A`
and produces 160 bytes at VRAM bank 1, address `8760`. The per-frame artwork
pointer fields remain zero. Frames 0, 1 and 2 use decoded slices `[0,128)`,
`[0,96)` and `[128,160)` respectively. Metadata preserves the loader,
initializer, actor constructor, complete decoded upload and each slice.
Native tile bases `76/76/7E` and frame 1's initial flip `20` describe the
initializer; the isolated default renderer still uses flip zero.

The independent fixture now has six contexts, 3,392 default frames, 13,838
orientation/player-palette cases and 10,649,792 pixels. The CLI inventory
contains 10,391 exact raw regions (538,154 bytes), 3,392 decoded slices, the
complete 160-byte upload, 135 player palettes and six default group palettes.
Its binary artifacts total 1,493,554 bytes. Default export is 17,318 files,
including 3,392 PNGs and 2,610,608 pixels. Selection keeps all 13,925 non-PNG
artifacts; a one-frame export has 13,927 files including its manifest.

Texture appends eight 64-by-64 font atlases from the separate text catalog after
all sprite entries. Each atlas identifies its source sheet and palette style,
has kind `font`, and has no object anchor. The current THPS3 image reference has
3,412 entries: twelve backgrounds, 3,392 sprite frames and eight font atlases,
totaling 2,919,856 pixels. It retains the original bitmap and sprite indices.
The combined three-title reference has 9,162 images and 10,721,584 pixels.
Dynamic composed text is not enumerated as an authored frame or texture.

The coordinated cross-platform and Windows builds passed. The actual default
export at `TestOutput/gbc-integration/thps3-sprite-balance-default-01` passed
independent verification of all 17,318 files, 3,392 PNGs / 2,610,608 pixels,
17,317 artifact hashes and 59,320,195 total bytes. Cartridge and CLI hashes
remained unchanged. Its report is
`TestOutput/gbc-thps3-sprites/production-runs/balance-default-01-verification.json`.
The selected context-5/frame-1 export also passed: all 13,927 files,
13,926 artifact hashes, one 384-pixel PNG and 55,496,145 total bytes match.
It retains all 1,493,554 binary bytes and the complete source inventory.
Its report is `production-runs/balance-frame1-01-verification.json` beside
the default report; both original input hashes stayed unchanged.
The actual compiled Windows direct-cartridge, folder and archive routes also
passed: each lists, previews and exports all 3,412 images. Independent PNG
decoding matches all 10,236 files and 8,759,568 pixels. Every route checks
3,392 sprite anchors, 78,476 facade fields and 47,768 child-row fields, including
the nullable font sheet/style metadata. Cache identity, preview cancellation,
changed-source rejection and the archive's two invalid-cartridge rejections
also pass. Original cartridge, archive, reference, application and harness
hashes stay unchanged. These are compiled operation calls, without visible
GUI automation.

The reports are `ui-route-verification.json` and `png-verification.json` in
`TestOutput/gbc-integration/windows-thps3-images-02`. The exact command, inputs,
process output and verification hash are retained in
`TestOutput/gbc-integration/windows-image-runs/thps3-images-02.json`.
The completed 9,151-image baseline and its byte-exact input/golden chain remain
in `TestOutput/gbc-integration/reference-baseline-9151`; historical reports above
retain their original counts and hashes.
