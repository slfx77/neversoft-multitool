# Zodiac pedestrian sprite bank

The Zodiac version keeps people and animals in `peddata.lvc`, separately from
the six S3D model payloads. The decoded bank is 347,456 bytes with SHA-256
`4e90aa6733d9710af9dfb4b1220400bd6e88a6d1e5536dbced607c53fd33660f`.
All interpretation here is tied to the verified ARMZ executable revision
`d5dfa574470175fb48d18cba5a0239ee919498694a1321536185512739f34dc7`.
The original executable is inspected statically and never executed.

The typed reader, native update clock and `zodiac-pedestrians` exporter pass
all thirteen core and command checks without skips. The independent original-file
command sweep passes all 242 cases, including one expected whole-plan rejection.

## Source inventory

`inspect_zodiac_pedestrian_bank.py` follows the 31 literal relocation loops at
`0x62368..0x62C20`. The loader reads `peddata.bin` into the allocation referenced
by ARM-relative global `0x193F54`, then adds that allocation base to each frame
table entry. The supplied LVC decodes to this exact file content.

| Item | Count |
| --- | ---: |
| Native frame tables | 31 |
| Frame references, including repeated frames | 934 |
| Distinct physical frames | 583 |
| Component records | 1,645 |
| Packed 8×8 tiles | 10,301 |
| Bytes accounted for | 347,456 |

A physical frame has an eight-byte header, eight bytes per component, then
32 bytes per 4bpp tile. Header bytes 0/1 supply the tile dimensions used by the
flip-origin adjustment; byte 2 is total tile count and byte 3 is component count.
The last header word is retained verbatim. It is zero except in 32 frames where
it is `0x80000000`; it is not interpreted as an invented animation flag.

A component begins with tile width, tile height, their product, and a stored
descending order byte. Its last four bytes are packed sprite attributes. Shape
and size fields redundantly agree with every declared tile dimension. The
component pixel spans follow consecutively after all component records. Native
`0x8CEF8` copies the literal tile bytes into its cache without decompression.

## Configurations and palette ownership

The relocation routine at `0x61E6C` visits 31 24-byte configurations. Each binds
a frame table at offset zero and a 12-byte animation-record table at offset four.
The integer at offset eight selects a palette bank. The last three words,
including the optional string pointer, are retained. Configuration address order differs from the
frame loader's order; their literal pointer association must be preserved.

The palette interpretation comes from constructor `0x8D340` and helper
`0x8D36C`, which places configuration field eight into attribute-two bits 12–15.
It is not derived from an assumed GBA companion palette. All supplied
configurations select banks 5 through 9.

For all nine level descriptors at `0xA39D0 + level*60`, field `+0x30` points to
the same 160-color palette at `0x92198`. The loader at `0x55D8` copies those
colors through `0x2E14` into sprite palette global `0x19AEC4`. The drawing pass
converts them to RGB565 at `0x7CC10`: the source red and blue channels swap into
framebuffer order, and the low green bit stays zero. Preview PNGs expand the
resulting RGB565 channels by bit replication. Pixel index zero is transparent.

The adjacent lazy loader at `0x62E10` reads `textures.bin`; it is a separate
texture route and is not this sprite bank's palette owner.

## Component placement and painting

`0x8CBFC` submits a selected frame and routes its explicit horizontal and
vertical transform flags to `0x8C7A0`, `0x8C884`, `0x8C970` or `0x8CA64`.
Components are submitted in physical order, stopping at stored order zero.
The queue reader at `0x78640` paints from the final submission back to the first.
Tiles within each component advance in rows, then columns, consuming 32 bytes
per tile. The indexed pixel path at `0x7AAF8` reads the low nibble first.

Horizontal flipping changes the initial component X to
`frameWidthTiles*8 - storedX`, then advances each tile by minus eight pixels and
reverses pixels within each tile. Vertical flipping applies the corresponding
Y equation. A guessed whole-sprite mirror about its visible bounds would lose
these authored offsets. Before tile traversal, packed X values at least 376
subtract 512 and packed Y values at least 208 subtract 256. These native
thresholds differ from generic signed field conversion.

The reference uses explicit origin zero and preserves the complete submitted
tile bounds. It does not clip to header dimensions, trim transparent edges or
infer a gameplay camera. It models the unscaled indexed path; device scaling,
lighting, scene occlusion and gameplay visibility are separate state.

`zodiac_pedestrian_raster_reference.py` compares procedural tile drawing against
independent whole-component Pillow assembly for all four explicit XY flip
combinations. All 2,332 views, 41,204 tile decisions and 3,580,384 pixels agree.
The first-frame contact sheet has been visually inspected for all 31 tables.

## Native animation and placements

The pedestrian clock uses 12-byte records and a separate update routine from
the S3D rider's five-mode clock. `0x7FF70` selects a record; `0x7FEDC` advances
its signed 8.8 cursor; `0x8D2F8` combines the integer tick with the record's
signed frame-table start. Original step, start, count, restart and draw flags
are preserved. Clip flags `0x10000000` select the horizontal submission route.
No wall-clock rate is inferred from these update units.

The collision header's field `+40` points to authored 36-byte placement records.
The loader at `0x118D0` selects the level's collision header and placement table;
its loop advances by 36 and terminates when the configuration pointer at `+32`
is zero. Constructor `0x15180` reads three signed coordinates at `+20`, shifts
them left by eight through `0x46D0`, and binds the exact configuration pointer.
Source mode and state filters are retained: the records are not a claim that
every pedestrian spawns simultaneously, nor that clip zero is each object's
final initial state.

## Export

```powershell
NeversoftMultitool zodiac-pedestrians "Tony Hawk 4.prc" THSL.dat -o output/zodiac-pedestrians
NeversoftMultitool zodiac-pedestrians "Tony Hawk 4.prc" THSL.dat --config 0 --clip 1 --updates 0,1,469,470,471 -o output/zodiac-pedestrian-clip
```

The default exports 1,166 images: every distinct physical frame in each
configuration with both authored horizontal orientations. Repeated source frame
references retain their exact table positions and share a PNG. `--config` alone
limits artwork to that configuration. `--clip` and `--updates` require each other
and an explicit configuration; `--step` optionally overrides the signed
16-bit increment. Zero step holds, and negative steps preserve native selection
semantics. An unavailable selected frame rejects the entire export plan.

The manifest retains all 31 configurations, 934 frame aliases, 236 clips,
583 physical frames, palette values, 107 authored placements and their raw
source bytes. Selected samples retain cursor fractions, endpoint flags and
frame-to-PNG associations. `peddata.bin` and `palette.bin` accompany the PNGs.
Tile metadata is in submission order; components paint in reverse order while
their tiles paint in forward rows and columns.

Both input streams stay open over bounded snapshots. Every output path and
adjacent source alias is checked before raster work. All PNGs and the complete
manifest are materialized before publication, with bounds of 16 million raster
pixels, 16 MiB of manifest data and 128 MiB of total encoded output. A second
complete alias check precedes the first write.

## Actual export validation

The frozen application at
`output/mobile-zodiac-pedestrians-smoke-bin/NeversoftMultitool.dll` passed the
independent `validate_zodiac_pedestrian_export.py --run` sweep: 242 invocations,
241 successful exports and one expected rejection of a complete plan containing
an unavailable frame. Every authored clip was exercised, with repeated updates,
endpoint transitions, fractional and zero steps, and an explicitly negative
step selecting an available frame outside its clip interval. All 2,374 complete
clock samples matched the independent native-update reference.

Across the full-bank and selected exports, all 1,645 PNGs, 2,565,576 pixels and
29,747 tile decisions matched the independent raster reference exactly. The
default full-bank export contributes 1,166 PNGs and 1,790,192 pixels. Every raw
configuration, clip, frame-table alias, component, palette and placement record
was compared with its original bytes, including all 107 placement records and
the complete decoded bank. All three adjacent original files retained their
SHA-256 hashes. The report is
`output/mobile-zodiac-pedestrian-smoke/validation.json`.

`render_zodiac_pedestrian_contact.py` builds
`output/mobile-zodiac-pedestrian-smoke/actual-contact.png` from the actual
exported PNGs. All 31 configurations were visually inspected there; people and
animals have coherent components and colors. The contact sheet uses explicit
2x nearest-neighbor display scaling. The 13 focused core and CLI tests also
passed without skips.

## Constructor selection for future scene composition

`inspect_zodiac_pedestrian_initials.py` records source evidence for the clip
selected if an authored placement is instantiated. Constructor call `0x151C8`
enters `0x14644`, which copies placement byte zero as its state and configuration
byte 17 as an availability mask. A non-null placement field `+28` supplies the
first path record's direction byte at `+4`; a null path uses direction two.
Call `0x146D8` then enters selector `0x14230`.

The selector maps unavailable state five to zero. For state zero with mask bit
zero clear, it selects the direction clip and explicitly sets its step to zero.
Otherwise, it selects `direction + 4 * popcount(enabled states below state)`.
The `0x142F0` veneer calls the ordinary clip selector at `0x7FF70`, resetting
the cursor to zero; `0x14300` reaches its signed-step setter at `0x7FF60`.
All 107 authored records resolve to bounded clips, and exactly one initializes
with a held step. Their raw path records, source addresses, state and mask,
selected clip and step are saved in
`output/mobile-zodiac-pedestrian-clock-reference/initial-selections.json`, beside
the exact constructor and selector disassembly excerpts.

These constructor selections provide explicit context for a future scene
composition pass. They do not apply the loader's spawn filters, advance paths
or claim that every authored record appears simultaneously. The current
artwork and explicit-clip command retains its existing selection contract.
