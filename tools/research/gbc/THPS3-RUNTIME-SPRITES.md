# THPS3 balance sprites and runtime text

This research resolves source ownership beyond the five groups in the frozen
production sprite catalog. It does not change that catalog, its raster counts,
or the CLI/Texture goldens. Reproduce with:

```powershell
python -B tools/research/gbc/thps3_runtime_sprites.py ROM --output TestOutput/gbc-thps3-runtime-sprites --capture TestOutput/gbc-bizhawk/thps3-gameplay-01 --capture TestOutput/gbc-bizhawk/thps3-balance-01 --instructions
```

The exact ROM hash remains
`1320a14ccfcd0e36a578620ea943da13655f85ed2a99f31eb96bd43b7bde57ec`.
`runtime-sprites.json` retains original-source bytes/hashes, independent
rasters, native state and proof boundaries. Its directory contains 36 raw and
PNG artifacts, including all three balance frames in four orientations, two
font atlases in four styles, and five explicit countdown text examples.

## Group 5: one shared upload, three source frames

Level setup `00:2628` calls `02:76FA`. That initializer creates group 5 actors
with source frame selectors 2, 0 and 1. Helper `02:7754..776C` assigns their
original tile bases `7E`, `76`, `76` and VRAM-bank attribute `08`; frame 1's
actor additionally receives object flip bit `20` at `02:7723`.

`02:772E..7740` selects VRAM bank 1, sets source bank `32`, source pointer
`7F56`, destination `8760`, and calls fixed decoder wrapper `0E17`. The source
uses the established `0E2A` back-reference codec. Two independent decoder
forms agree on exactly **86 stored bytes → 160 decoded bytes**. Original
`0E17` instructions also produce the same complete upload in 2,452 instructions,
restore the caller bank, and consume precisely those 86 bytes. No external
decoded history is required.

| Source frame | Template | Initial tile base | Decoded upload slice | Isolated canvas / origin |
|---|---|---|---|---|
| 0 | `02:788E`, 4 pieces | `76` | `[0,128)` | 32×16 / `(0,16)` |
| 1 | `02:78A2`, 3 pieces | `76` | `[0,96)` | 24×16 / `(0,16)` |
| 2 | `02:78B3`, 1 piece | `7E` | `[128,160)` | 8×16 / `(12,16)` |

Palette `02:7872` is the existing 19-byte two-palette group record. The
templates' zero artwork pointers are intentional: group 5 bypasses `1B5C`'s
per-frame artwork loader because the initializer supplies this shared upload.
The frame-1 actor's source flip is a caller property; the isolated frame's
default raster remains unflipped, with the transform available explicitly.

Natural controller call sites `02:49EC`, `02:4B95` and `02:644C` activate the
balance display through `02:776D`. It assigns the existing `D790` task to
`02:77A3` through fixed scheduler helper `14B0`. The original display task
positions and enables the three source actors relative to the player, uses
signed `D7C7` for the indicator offset, clamps its magnitude to 28 and indexes
the 29-byte vertical-offset table `02:7832..784E`. Disable routine `02:777C`
returns the task to idle and clears visibility on all three actors. These
source paths establish actual caller ownership; the controlled capture below
does not claim a naturally reached balance state.

## Group 6: bounded text compositor and source fonts

Level setup `00:2632` calls `02:7419`, creates group 6 and copies exactly 32
bytes from `02:7463` to `D74B`. The initial template contains eight 8×16 pieces
at X `0,8,...,56`, all at Y 16, with no header artwork pointer. Text generation
`02:75D5..766A` updates the piece count and right bound to the current extent.
The mutable template remains a runtime resource, not one immutable ROM frame.

Two zero-terminated text buffers occupy `D706..D725` and `D726..D745`.
Fixed `3A18` measures widths using the 64-byte table `3A55..3A94`. The next
byte is the independently referenced `TOTAL` string at `3A95`. The bounded
font repertoire is therefore **64 source slots for ASCII 20..5F**: space,
digits, uppercase letters and the intervening punctuation. Width zero uses
the native space/unsupported-glyph advance of three pixels; nonzero widths
advance by width minus one. A nonempty measured width receives one extra
pixel. This is a source-slot repertoire, not a promise of meaningful visible
art in every punctuation slot. Both 64-glyph sheets retain all original data.

`02:7679` shortens a line until its measured width is at most 64: it replaces
the first remaining uppercase vowel `A/E/I/O/U` with an apostrophe, repeating
as needed; after vowels are exhausted it deletes the final byte repeatedly.
These operations mutate the input buffer. The promoted interface should
return both original and effective strings plus the shortening operations.
For bounded production inputs, accept **0..31 bytes per line**, no embedded
NUL, and only bytes `20..5F`. Reject both-empty input: native zero piece count
wraps the clearing/upload counters, so this research does not claim a safe
empty sprite. One empty line with a nonempty other line is proven.

The greater line width determines `ceil(width/8)` pieces, from 1 through 8.
Each line is centered separately within that extent. Fixed printer `3903`
selects source bank `2D` and two raw sheets:

- `2D:6A5F..6E5E`: 64 glyphs × 16 bytes, first text row.
- `2D:6E5F..725E`: 64 glyphs × 16 bytes, second text row.

Both sheets use standard 8×8 2bpp glyph data. The printer composes them into
sequential 8×16 OBJ pieces in `D300`, including its original partial-byte mask
and spill behavior. Upload `02:763E..766A` alternates the actor's tile base
between `56` and `66` and copies exactly `pieceCount*32` bytes to VRAM bank 1
at `8560` or `8660`. A retained text frame must bind to the actor's selected
VRAM range; a buffer awaiting a later display batch is not a displayed-frame
claim.

Palette selector `02:76A6` indexes four six-byte rows at `02:76E2..76F9`.
Following code begins at `76FA`. The routine copies two opaque RGB triples,
prepends one palette count and a black first opaque color, and stores the
10-byte group palette at `D76B`. It invalidates palette-cache tag `0C` in
eight two-byte records at `D400` so the native allocator reloads the colors.
The independent model matches all four cache transitions. Source style 0 is
used on initialization; trick paths `02:688E`, `68DF`, `69A6` select styles
0/1, 2 and 3. Native countdown routine `01:4231..42AB` copies `GET READY`,
digits `3/2/1`, spaces and `SKATE!` from fixed ROM strings, then calls banked
wrapper `2A0E` with style 2. Dynamic score/trick strings remain controller
outputs, not an invented finite catalog of authored text frames.

## Instruction and native comparisons

The standalone source model matches original instructions for 70 text cases
and four palette cases, totaling **132,143 instructions**. Cases cover every
source glyph slot, two rows, spaces, one-empty-line behavior, long vowel
substitution and truncation, alignment, original partial-byte masks, template
updates and complete uploaded artwork. The instruction harness executes the
original ROM routines, with a local implementation of SM83 restart dispatch;
it does not emulate PPU cycles or interrupts. The shared instruction runner
and source models are unchanged.

Retained natural `thps3-gameplay-01` and private `thps3-balance-01` together
provide 28 exact text compositions: line widths, effective strings, full
32-byte template, `D300` bytes, selected VRAM bytes and palette cache all
agree. Their balance upload is also byte-identical in all 28 initialized
snapshots. Of those, 22 have a completed display batch matching hardware OAM.
Source palette colors and **6,024 actual opaque framebuffer pixels** agree:
4,614 text pixels and 1,410 balance pixels. Pixel comparison honors actual
hardware OAM order and the ten-OBJ scanline selection; overlap is resolved
before checking the source owner's color.

The private balance probe runs an isolated hidden BizHawk process. It changes
only the six source-defined writes that `14B0` would perform to activate the
existing task at `D790`: countdown, ROM bank, two saved-SP bytes and two entry
bytes. It audits all six before/after values and the entire 88-byte task
context, once at frame 2700. The prior continuation is the source idle-loop
return `00:1510`; the new entry is `02:77A3`. Original ROM/config hashes remain
unchanged. Natural positioning, palette allocation, assembly and display
code produce the observed frames. All three balance frames match at frames
2720, 2730, 2740, 2750 and 2760, including 630/555/225 opaque pixels by frame.

These five snapshots also provide the first retained **five-object** native
evidence for the existing rectangle sort and per-object span reversal.
Five other snapshots have a preceding hardware OAM batch and are explicitly
excluded from framebuffer parity. At frame 2710, VBlank interrupts the display
copy itself: the saved return PC is `16BF`, and the second OAM shadow is only
partly updated. That exact register/return-PC evidence is retained and also
excluded from framebuffer parity. No palette fade or arbitrary mismatch is
silently replaced with source colors.

## Promotion boundary

Group 5 can become a sixth ordinary sprite context with three source-bound
frames once the root coordinates the catalog/Texture count change. Its art
metadata must retain the single compressed upload, decoded length/hash and
each frame's exact decoded slice. The normal default frame renderer and raw
source-copy membership rules can remain unchanged. The independent report
provides all twelve orientation goldens and native proof for focused tests.

Group 6 needs a separate immutable font/compositor API, for example:

- `Fonts`: two sheets, each with 64 source glyph records and exact source bytes.
- `Styles`: four source palette rows, with the constructed opaque palette explicit.
- `ReadTemplate`, `ReadWidths`, `ReadFontSource(row)`, `ReadGlyphSource(row, codepoint)`, `ReadStyleSource(style)`.
- `ComposeText(firstLine, secondLine, style)` returning original/effective lines,
  shortening events, widths, piece count, template, art and source palette.
- `RenderText(...)` returning the isolated raster and explicit origin/anchor;
  no live world position, pending-upload state or gameplay timing inferred.

Font atlases/glyphs and explicit composed text are useful exportable assets.
They must not be represented as a fabricated single source frame under
group 6's runtime pointer. The original research did not edit C# production
files. The subsequent coordinated promotion now adds group 5 to the sprite
catalog and exports its shared upload separately from the three decoded slices.
See `THPS3-SPRITES.md` for the promotion's inventory and verification status.
Group 6 remains a runtime inspection record in that catalog; the separate text
API owns font atlases and explicit text composition.
