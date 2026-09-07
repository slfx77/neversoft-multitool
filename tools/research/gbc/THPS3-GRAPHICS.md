# THPS3 GBC compressed bitmap sources

The production decoder is `GbcThps3Compression`; the source-bound image catalog
is `GbcThps3BitmapCatalog`. The current slice covers nine authored CGB bitmap
records. It does not cover the remaining level, sprite, animation or audio banks.

The supported original is exactly 1,048,576 bytes, SHA-256
`1320a14ccfcd0e36a578620ea943da13655f85ed2a99f31eb96bd43b7bde57ec`.
The catalog snapshots and verifies this identity and the cartridge header,
preserves every descriptor and stream range, and rejects references to tile
memory that the selected descriptor did not upload.

## Stream codec

Fixed-bank native source `0E2A..0EA3` consumes low-bit-first groups of eight
control bits. Zero copies one literal source byte. One reads a tag:

| Tag | Operation |
|---|---|
| `60..FF` hex | Copy two bytes from output distance `256 - tag`. |
| `00..4F` hex | Read a second byte. Distance is `((tag & 15) << 8) | second`; length is `3 + (tag >> 4)`. |
| `50..5F` hex | Same distance, followed by an extension byte; length is `8 + extension`. |
| Any long tag with zero distance | End the stream immediately, before reading an extension. |

Copies proceed forward and can overlap their own output. Source code checks
display status while writing some destinations, but those waits do not alter
decoded bytes. The routine never changes its source bank. The production API
therefore accepts a span bounded to one 16 KiB bank and reports exact consumed
bytes, leaving trailing carrier data unconsumed. Output is capped at 65,536
bytes, with tighter caller limits. References before the decoded output reject
explicitly rather than inventing an external memory history.

`thps3_graphics_reference.py` has two independent forms: an eight-bit token
decoder and a literal B-register/sentinel transcription of the source control
flow. They agree over 222 synthetic cases spanning every short-copy tag, all
long lengths, extension bounds, distance bounds and zero-distance termination.
All 36 catalog streams also agree: **13,560 consumed bytes produce 22,560 bytes**.
Token census: 7,146 literals, 962 short copies, 1,336 ordinary long copies and
484 extended long copies. C# focused tests separately cover truncation, output
bounds, external history, flag reload and cancellation.

## CGB descriptor and upload proof

Loader `000:0D08` computes `0500 + selector*15`. Each descriptor contains five
three-byte `(bank, little-endian CPU address)` fields:

1. VRAM bank 0 tile stream.
2. Tile index map stream.
3. VRAM bank 1 tile stream.
4. Attribute map stream.
5. Uncompressed 64-byte RGB555 palette.

`0D22` and `0D29` invoke the paired upload with VRAM bank zero and one selected.
`0D59` decompresses tiles into WRAM bank 7 at `D000`, divides their byte count by
16, and uploads each tile using `0F00`. Destination starts at `9000`; after a
tile reaches `9800`, `0D8A..0D8F` changes the high byte to `88`, so subsequent
tiles occupy `8800..8FFF`. This is signed background tile addressing. Source
tile ordinal 0..255 is consequently the map's unsigned tile byte.

`0D98` decompresses each map into the same temporary WRAM. `0DB1` selects 20
columns and 18 rows; `0F22` copies packed rows to hardware rows with stride 32.
`FF9E` selects map base `9800` or `9C00`. The two source maps are exactly 360
bytes each. Tile streams contain 3..256 complete 16-byte tiles. Every selected
map tile is present in its descriptor's own selected VRAM-bank source.

Palette consumer `0D34..0D42` passes 32 colors to `0AAE`. The latter splits each
little-endian RGB555 word into three five-bit channels for the engine's live
palette state. The catalog presents the original authored palette before fades
and later text/sprite overlays, using nearest-integer scaling to RGB888. GBC
palette index, bank, X/Y flip and priority attribute bits remain in the raw map.
Background color zero is opaque. Native hardware bitplane and attribute details
are documented in [Pan Docs tile data](https://github.com/gbdev/pandocs/blob/master/src/Tile_Data.md)
and [tile maps](https://github.com/gbdev/pandocs/blob/master/src/Tile_Maps.md).

## Authored records and consumers

Nine records occupy `0500..0586`. The distinct non-CGB fallback descriptor starts
at `0587` and is excluded from this CGB catalog.

| Index | Observed artwork | Source selector evidence |
|---|---|---|
| 0 | Legal screen | Startup byte table `001:6E93`, consumed at `001:6E5D`. |
| 1 | Activision O2 logo | Same startup table. |
| 2 | Hotgen logo | Same startup table. |
| 3, 4, 5 | Framed backgrounds | `001:6574` chooses 3/4/5 from state, then calls `001:73DD`. |
| 6 | Skatepark photograph | Authored record; runtime selector remains unresolved. |
| 7 | Framed background | Literal 7 at `001:75D5`. |
| 8 | Framed background | Literal 8 at `001:718C`. |

Names in this table describe the viewed artwork; production output names retain
stable source indices (`screen_00` through `screen_08`). Record 6 remains in the
catalog even though the current static consumer map has not found its selector.

## Verification and artifacts

```powershell
python tools/research/gbc/thps3_graphics_reference.py path/to/game.gbc --golden tests/NeversoftMultitool.Tests/GoldenFiles/GbcThps3Bitmaps.json
```

This writes source-derived images, decoded streams, exact hashes, token counts,
all 3,240 tile decisions and source excerpts under
`TestOutput/gbc-thps3/graphics`. All nine images were visually inspected through
`contact.png`. Corpus tests compare all nine RGBA hashes and all 36 compressed
and decoded ranges to the independent reference, plus mutation isolation.

Actual BizHawk boot trace `TestOutput/gbc-bizhawk/thps3-boot-01/trace.tsv` observes
selectors 0, 1 and 2 entering `0D08` at frames 30, 220 and 413. Independent
research images match its frames 120, 360 and 480 byte-for-byte: **69,120 pixels**
and **11,248 uploaded VRAM tile/map bytes**, with zero differences. The remaining
records were then checked through the controlled native selections below.

The production `gbc-bitmaps` export now passes
`tools/research/gbc/validate_thps3_bitmaps.py`: all 36 stored/decoded streams and
all nine RGBA images match the independent source transcription. The six
`TestOutput/gbc-bizhawk/thps3-selector-03` through `-08` captures explicitly
override A at the first `0D08` call to invoke each remaining authored record.
All nine production images and their uploaded tiles/maps/palettes match the
native loader (207,360 pixels, zero differences). Controlled selection proves
rendering; record 6's natural gameplay reachability remains unresolved.
The report is `TestOutput/gbc-integration/thps3-all-bitmap-verification.json`.

## Texture tab integration

The Texture tab recognizes `.gbc` in folder scans and its file picker. Loose and
archive-backed candidates require the exact supported source hash. The probe
labels the cartridge **THPS3 GBC bitmaps (12 screens)** with partial support, and
each child row is explicitly a THPS3 GBC bitmap. Count, preview and PNG export use
the common source-bound catalog as the command. That catalog also supports
THPS1 and THPS2; this document describes the THPS3 ordinary-record subset.
Three additional pictures use the separate [high-color route](THPS3-HIGHCOLOR.md).

Texture export groups the twelve PNGs under a `game.gbc-bitmaps` directory and
preserves source folders/container names when requested. It validates every
output name and protected-source alias, materializes all twelve PNGs, then begins
publication. The selected source file or containing archive stays open during
export, and adjacent originals are included in the bounded source inventory.
The separate `gbc-bitmaps` command retains the original streams and metadata.

`GbcThps3BitmapTextureIntegrationTests` checks the format probe, all twelve PNGs
against the independent image hashes, input preservation, late output conflicts,
protected-source collisions, path containment and cancellation. Root coordinates
the headless tests and Windows GUI build; these are distinct verification steps.
