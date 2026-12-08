# Zodiac THPS4 LVC compression and GBA reuse

The supplied Zodiac THPS4 build's **16 LVC resources now decompress exactly**:
15,149,771 decoded bytes, with every compressed member consumed through its
last byte. The codec was recovered from static ARM instructions, rather than
guessed from the `0x70` header. `ZodiacLvc` implements it with bounds checks and
`zodiac-lvc` exposes single-file and whole-THSL.dat decompression.

## Reproduce and use

```powershell
NeversoftMultitool zodiac-lvc "path/to/THSL.dat" -o TestOutput/Zodiac/Lvc
NeversoftMultitool zodiac-lvc "path/to/modldata.lvc" -o TestOutput/Zodiac/Models
python tools/research/mobile-native/inspect_zodiac_lvc.py
python tools/research/mobile-native/inspect_zodiac_lvc.py --disassemble-codec
```

The CLI writes `.bin` payloads and `lvc-manifest.json`, including source and
decoded hashes, lengths, and archive offsets. All selected resources decode
before output begins. It preserves the original LVC/container and rejects
output paths that alias that source. A decoded `.bin` extension deliberately
does not assert that every resource has the same internal format.

The Python script is a separate decoder using the standard library. It reads
the imported catalog, validates every stream, and reports model and texture
bank structures. If the existing THPS4 GBA sample is present, it compares
actual bytes across platforms. The optional disassembly command requires
installed `capstone`; it only reads and disassembles application bytes.

## Source evidence

The source is Zodiac package
`d5251ad5971e2a030c99a8b3c5f94e7fe30d8b143cf2d08f495d7a1c27fbca60`
in `Sample/Builds/mobile-catalog.json`. Its `Tony Hawk 4.prc` ARMZ resource spans
`[0x138A, 0xB5756)` and gzip-decompresses to 2,032,060 bytes, SHA-256
`d5dfa574470175fb48d18cba5a0239ee919498694a1321536185512739f34dc7`.
Offsets below refer to that decompressed ARM image. The application was not run.

| ARM offset | Operation |
| --- | --- |
| `0xC44` | Decoder entry; first two arguments are source and destination |
| `0xC5C` | Read little-endian header via helper `0x23A4` |
| `0xC6C` | Shift header right eight bits to get output length |
| `0xC7C` | Read next opcode through byte helper `0x23F8` |
| `0xCA8` | Literal length = opcode AND `0x7F`, no added bias |
| `0xCEC` | Dispatch opcode `0x80` |
| `0xD58` | Dispatch opcode `0x81` |
| `0xDE4` | Dispatch opcode `0x82` |
| `0xEB0` | Dispatch opcode `0x83` |
| `0xFEC` | Dispatch opcode `0x84` |
| `0x11DC` | Backward source = destination base + produced bytes - distance |
| `0x121C` | Loop until produced bytes reach header length |
| `0x1234` | Return |

Every write goes through byte helper `0x2348`. Arithmetic sequences store the
current value, then increment; negative steps are sign-extended from 16 bits.
The 16-bit sequence truncates each increment back to 16 bits, while the 32-bit
sequence wraps as ARM word arithmetic. The backward-copy loop reads from the
evolving output and therefore supports overlap.

## Compression grammar

Header: `u8 0x70`, then a **little-endian 24-bit decoded byte length**. The
game's routine ignores the low header byte after shifting; the new standalone
reader accepts the observed type `0x70` only. There is no checksum or footer.

| Opcode | Operands after opcode | Output |
| --- | --- | --- |
| `00..7F` | `opcode` literal bytes | Copy exactly `opcode` bytes |
| `80` | `u16 BE count`, one byte | Repeat that byte `count` times |
| `81` | `u16 BE count`, two bytes | Repeat the two-byte pattern `count` times |
| `82` | `u16 BE count`, four bytes | Repeat the four-byte pattern `count` times |
| `83` | `u8 count`, `u16 LE initial`, `s16 LE step` | `count` little-endian 16-bit values, wrapping |
| `84` | `u8 count`, `u32 LE initial`, `s16 LE step` | `count` little-endian 32-bit values, wrapping |
| `85..FF` | `u16 LE distance` | Copy `opcode & 0x7F` bytes from output minus distance |

Zero-length literal/run commands consume input without emitting bytes, as in
the application, although no literal opcode zero occurs in the 16 supplied
streams. A zero backward distance or a distance beyond produced output is
rejected. Operand truncation, output overrun, trailing input, and a zero decoded
size are rejected. Allocation is bounded by the header's 24-bit size, at most
16,777,215 bytes. Cancellation is checked before allocation and between commands.

## Complete corpus closure

The SHA-256 of all decoded LVC payloads concatenated in THSL.dat directory order
is `c70ac9ed4511d55db531b332ddb733670e128f177aff15c4e3fd01d3a62f34ef`.
Both the independent Python decoder and the C# corpus regression use this order.

| Member | Compressed bytes | Decoded bytes | Decoded SHA-256 |
| --- | ---: | ---: | --- |
| `modldata.lvc` | 1,625,341 | 1,869,916 | `8b20e9e22a1c902f7e8836d9fd38aff03f049ed529659a4158a4033a1c888ea3` |
| `textures.lvc` | 291,997 | 396,316 | `fdba40745546448147b562d5d944658421f7f3adc0467bd603aee0e7fa80a391` |
| `sndefx.lvc` | 401,051 | 494,467 | `cbc67913c050f365e724a194905ff999c61f3f7af9e4477d94d4f51873f29b9c` |
| `peddata.lvc` | 198,733 | 347,456 | `4e90aa6733d9710af9dfb4b1220400bd6e88a6d1e5536dbced607c53fd33660f` |
| `cal_coll.lvc` | 1,524,300 | 1,890,992 | `10fcfcd37786ada9ec4dbb656341b56599e3035e37fa3cd1d95e278dc094d5dc` |
| `kona.lvc` | 1,486,068 | 1,855,300 | `c5847862cc805aea2d8534d85594a030e5c1e3de9e360908b8dea52309cd0111` |
| `london.lvc` | 1,357,797 | 1,853,732 | `aa7e5ce147539079d45d9d5e79338d15114d3bfa25d60032d0c82392262ce03a` |
| `cellblock.lvc` | 346,811 | 383,288 | `2b1db77a47f2d402a1394f2119d044e5375bc7e17f44c1e1b607927f9d98de1c` |
| `zone.lvc` | 622,771 | 874,972 | `e01d041511bbe6ee71037e26936e122689cbfd101e4c11b3bb4279a234c98004` |
| `zoo.lvc` | 1,192,624 | 1,486,600 | `180d9f886c55cb79d07b32ec94f4525667d6a0462b424e23854e39a29a1670fe` |
| `shipyard.lvc` | 1,357,977 | 1,824,700 | `512266f7098731c908655124762fbc8908d10a36eeaa6b867bcc8c99405c0c84` |
| `skatshop.lvc` | 304,136 | 387,096 | `620d45194a9cb555e124acc4cc3572be8e60f9ac4c6f1a9eb75b5ff429026562` |
| `alcatraz.lvc` | 961,606 | 1,271,440 | `4fb0c3ba652d195e5bb1f73ea6d7a290a72af80b2b223e1624e54154a22164cb` |
| `activio.lvc` | 13,787 | 34,388 | `29620a5db9ae06833bb0ea914e969aa92309ad4898e4046ec84fd677ef8b8c89` |
| `tnylogo.lvc` | 112,490 | 134,980 | `9c686750548114edece4a51f49f94a10a9135a3c4fc0bcde0efc7b3938c05ba1` |
| `gregland.lvc` | 18,171 | 44,128 | `ba2863ba0cb072a48dcc3b820195a60a818928825a56aaca503e8cbc03d9f305` |

Across these streams, observed special-command counts are 14,385 (`80`),
2,268 (`81`), 14,458 (`82`), 15,169 (`83`), and 370 (`84`). Thus every special
opcode is exercised by real files, in addition to literal and backward copies.

## Model bank: exact GBA payload reuse

Decoded `modldata.lvc` begins with six little-endian absolute offsets:
`0x18, 0x1C33D0, 0x1C4BD8, 0x1C53F8, 0x1C6AD0, 0x1C8628`.
The first offset is exactly the six-word table length. Model zero is an
uncompressed `S3D 06` payload; the remaining five are BIOS `0x10` LZ77 streams,
each with at most three zero alignment bytes after the compressed stream.

All six decoded payloads are **byte-for-byte identical** to the six models in
the existing THPS4 GBA sample, SHA-256
`29d60b5b066d01963ec165333e8ed1f514a0bd697a9c6f06704024eccd7ff139`,
whose model directory is at ROM offset `0xC198C`. This establishes reuse of
their face, vertex, frame, and clip data without assuming that the rest of the
Zodiac game is interchangeable with the GBA build.

| Model | Stored bytes in bank | Decoded bytes | Decoded SHA-256 |
| ---: | ---: | ---: | --- |
| 0 | 1,848,248 | 1,848,248 | `cb6f692b6515643585f983ff3ae8f178a42b8a5eb1963c6ced31e0f1589cf82b` |
| 1 | 6,152 | 14,120 | `f2e6ac1bec46b12eecb96bcfd18498a35b44d15f64e7a86d8fa7e8b034596cf9` |
| 2 | 2,080 | 2,760 | `955456f5b810dcc23d15fd1bca736e3ce5ae8bc6917cec096026cae94ffb3f86` |
| 3 | 5,848 | 13,300 | `9f03629c9c530ac744eab97b05dca8d4da0bf424500d7625b64ce40b792ba9a3` |
| 4 | 7,000 | 23,336 | `b4be25855b205aacc5dfa11a17690dfde2ba9efd90df49338edbc3c9fb599f9f` |
| 5 | 564 | 636 | `edad0a3ff81f475b21557be8c245cbffb2c607251dffa14238e98da86a55e3e0` |

`GbaThps4RiderModel.TryParsePayload` now validates a standalone payload and
`ZodiacModelBank.Parse` supplies these six bounded resources. The existing GBA
geometry and morph writers accept the same validated model objects directly;
no fabricated ROM or duplicate model parser is used. Model clip counts are
202, 1, 0, 1, 1, and 0, respectively: 205 authored clip records in total.
Zodiac's native rigid rotations and signed XYZ frame anchors are now applied to
these exact six payload revisions. The source proof and all-frame reference are
documented in [Zodiac model poses](mobile-zodiac-model-poses.md). Ordinary GBA
exports retain their existing policy. [Native outfit selection](mobile-zodiac-outfits.md)
now applies all 36 full-outfit masks, 190 explicit board bindings and the two
outfits that use model zero's extra 28 faces/20 vertices. Individual clothing
and decals, native animation cadence and scene projection remain separate work.

`zodiac-model THSL.dat -o output` exports all six static GLBs, their exact
decompressed `.s3d` payloads, and `zodiac-model-manifest.json`. The same command
accepts `modldata.lvc` or the decompressed bank; supply `--textures textures.lvc`
or its decoded bank for the companion art. With a whole THSL archive the art is
read automatically. `--index N` selects a model. `--clip N` exports a specific
morph animation and selects model zero unless `--index` is also given. For
example, `zodiac-model THSL.dat --index 0 --clip 0 --fps 30 -o output` exposes
that clip at 30 ticks/second. The default is 60 ticks/second, an explicit export
policy: matching GBA model bytes does **not** establish Zodiac's native cadence.
The manifest lists every clip's source tick range and the rendering limitations.
`--outfit 0..35` and `--board 0..189` choose explicit native table records for
model zero; both default to record 0. The corrected Hawk default draws 212
source-selected faces instead of all 239 ordinary variant faces together.

In Models, use **Select Archive** to open `THSL.dat` or browse its install
folder. The list shows **Tony Hawk** (outfit 0) and outfits 01–35. Preview,
model export and clip export use the selected outfit and board 0 from the
original model and texture banks. The gallery thumbnail uses the first pose of
startup clip 146 and frames the whole outfit. The Animations pane lists the
202 clips on rider model 0.
The native clock audit counts 205 clips across the whole model bank, including
one each on models 1, 3 and 4.
Export the retail rider's startup clip through the ordinary mesh command.
Omit `--zodiac-outfit` for Tony Hawk or select an original outfit index from
0 to 35. The same outfit and clip selectors work with `--format blend`.

```powershell
NeversoftMultitool mesh THSL.dat --zodiac-animation 146 --format glb -o output
NeversoftMultitool mesh THSL.dat --zodiac-animation 146 --zodiac-outfit 29 --format blend -o output
```

The selected clip starts at the frame named by its first tick and holds
each original frame until the next tick. Inspection and ordinary export
use 30 source ticks per second. Native preview stops at the last displayed
frame. The game varies its update cadence and can apply other playback modes.
The dedicated `zodiac-model` command still provides explicit outfit, board
and export cadence controls. Animated normals remain a separate shading
limitation, and the Windows pane and saved-file checks await the grouped build.

## Texture bank and remaining scene work

Decoded `textures.lvc` starts with word 48, agreeing with the filename-field
width. Beginning at offset four are 739 records of `{ASCII name[48], u32 LE
absoluteOffset}`. The first payload begins at `0x9620`, exactly `4 + 739*52`.
The last record, `LAST_LABEL`, points to EOF (`0x60C1C`). Every adjacent offset
strictly increases. This leaves 738 payload labels, paired as 369 palettes and
their corresponding `_comp_bin_start` resources.

346 art members use BIOS RLE type `0x30`, declaring 4,096 decoded bytes. Every
one of their complete palette-plus-encoded-art byte ranges also occurs in the
THPS4 GBA ROM. `ZodiacTextureBank` validates the paired labels, offsets and
sentinel, decodes these compatible pages through `GbaBiosRle`, and validates
their palette indices. `zodiac-model --texture-pages` exports all 346 as named
64x64 PNGs. Duplicate art explains why 346 matching pairs resolve to only 337
distinct first-match GBA offsets.

The GBA default-Hawk option maps exact bytes to `hawk_body` (part 0),
`hawk_shirt01` (part 3), `hawk_shorts01` (part 2), and `hawk_shoes01` (part 1).
Deck table entry zero maps exactly to `hawk_board01` (part 5). Those five parts
are explicitly selected for the CLI's rider preview and composited through the
shared GBA palette windows: sizes `[24, 8, 16, 16, 8, 24, 72]` starting at
palette index 160. GBA outfit zero has no decals. Corpus tests compare both
the final page indices and RGBA pixels to the existing GBA compositor. Faithful
Zodiac runtime outfit selection still needs its own application table mapping;
duplicate GBA art prevents treating the first byte match as a unique identity.

The 23 remaining decal members use type `0x50`, declaring 32,768 decoded bytes,
and differ from their GBA counterparts. The static ARM routine at
`[0x13E4, 0x14F0)` in the decompressed executable establishes their halfword RLE:
a set high bit repeats the following little-endian halfword `opcode & 0x7F`
times, with **no** additive bias; a clear high bit copies `(opcode & 0x7F)+1`
literal halfwords. All 23 streams close at the stated decoded size, leaving
zero to three alignment bytes. Some alignment bytes are nonzero. Directory-order
decoded SHA-256 is `e6f8ac2135890055b8bf809c1cd2c12055f07feed0c68f02a17373d2469cd92a`.

Subsequent static tracing establishes the representation as well:

- `0x2C2B0–0x2C2C4` reads the art stream's type byte and tests its high nibble
  against five. This path decompresses at `0x2C2EC` and calls `0x6E068` at
  `0x2C304`.
- The blitter at `0x6E068` reads halfwords with `(y*128+x)*2` addressing
  (`0x6E084–0x6E0A4`) and explicitly bounds both coordinates to 128
  (`0x6E0B8`, `0x6E0C4`). The exact transparent key is `0x7C1F`, loaded from
  literal pool `0x6E10C` and compared at `0x6E0AC`.
- Non-key pixels set a separate 64x64 coverage byte at `(y/2)*64+x/2`
  (`0x6E0D8–0x6E0E0`) and write a native 565 colour derived from the source
  555 halfword (`0x6E0E4–0x6E0F8`). A later page routine at `0x6E174` consults
  the indexed 64x64 page while iterating the corresponding 128x128 output.
- Independently, 20 of 23 decoded images contain exact 2x2 repeated halfwords.
  Subsampling them at a 128-pixel row pitch reproduces the transparency masks
  of the corresponding independently discovered 64x64 GBA RLE pages, at ROM
  offsets `0x2E3918–0x2E4A88`. The three changed designs are `decal_chest_8ball`,
  `decal_chest_element`, and `decal_chest_tao`; all render coherent images.

`tools/research/mobile-native/inspect_zodiac_overlays.py` reproduces the decoder,
hashes, GBA mask comparison, and optional 128x128 previews. `ZodiacHalfwordRle`
and `ZodiacTextureBank.DecodeImage` now decode these source-proven overlays;
`zodiac-model --texture-pages` therefore exports all 369 named images, comprising
346 indexed 64x64 pages and 23 direct-colour 128x128 overlays. These standalone
images preserve the source 555 colours. Full indexed outfits now have exact
native bindings; direct-colour decal blending and native 128x128 page
postprocessing remain separate work.

## Remaining model fidelity targets

For rider model zero, all following offsets are relative to its decompressed
S3D payload, rather than the compressed bank or ROM. The frame pool starts at
`0xD9C`, uses stride `0x134`, and contains 5,844 physical frames. Each frame's
leading four bytes are retained: the native reader subtracts the first three as
a signed XYZ anchor; the fourth byte remains opaque.
The head's rigid record is at frame-relative `0x124` and the deck's at `0x12C`;
their four raw rotation bytes begin at `0x128` and `0x130`, respectively.
The first such words are therefore at payload offsets `0xEC4` and `0xECC`.
Their static vertex blocks begin at `0xCD0` and `0xD18`. Header word 18 points
to a further 20-vertex block at `0xD60`; the 28 face records not claimed by the
part counts sit at `0xB80–0xCD0`. Native full outfits 28 and 29 select those
blocks as a replacement for rigid part 2; the source-gated export and all-frame
reference now apply this selection. The rigid transforms are established from Zodiac's
own matrix builder and renderer; see [Zodiac model poses](mobile-zodiac-model-poses.md).

## Scene tile surfaces

`ZodiacScene` now reads all twelve scene banks, and `zodiac-scene THSL.dat -o
output` renders their composed authored PNGs plus `zodiac-scene-manifest.json`.
The command also accepts one scene LVC or its decoded bank. `--planes` emits
each stored plane separately. These are baked two-dimensional surfaces: the
reader does not manufacture polygon scenes, world placements or sky bindings.

Open the game folder or `THSL.dat` in Levels to browse the eight parks.
The gallery samples each park's artwork at thumbnail size. Zooming the map
decodes the visible tiles at their original resolution. **Export image** writes
the complete park as a PNG. The skate shop and three splash images are
available through `zodiac-scene`.

The eleven-word header consists of seven absolute byte offsets followed by
`tilesWide`, `tilesHigh`, `fourBppTileCount`, and `totalTileCount`. The offsets
name the tile pool, metatile table, four possible map planes and final palette.
The pool begins exactly at `0x2C`; the palette is exactly 512 bytes at EOF.
For `cal_coll`, the offsets are `0x2C`, `0x192EE0`, `0x1C1790`, `0x1CCA74`,
`0x1CD2F8`, zero, `0x1CD8B0`; dimensions/counts are 480, 370, 28,529 and 34,574.

The pool uses the shared GBA grammar: 4bpp tile pixels followed by 8bpp tile
pixels, a u16 palette-remap id per 4bpp tile, word alignment, and 16-byte palette
remap records. Each little-endian u32 of 4bpp art supplies eight pixels, most
significant nibble first. There are two tile sizes: gameplay maps use 8x8;
`skatshop`, `activio`, `tnylogo` and `gregland` use 16x16. The reader determines
the unique size whose pixels, remap ids and highest referenced remap close
**exactly** at the metatile table; this holds for all twelve banks. It does not
select a size by filename.

Every metatile has four u32 references in row-major order. Bits 0–29 name a tile;
bits 30 and 31 flip it horizontally and vertically. This differs from GBA's
u16 reference storage and permits the larger Zodiac tile pools. Every reference
fits its declared pool. Each plane starts with u16 width/height and u32 row
offsets in halfwords relative to the stream following the table. RLE commands
retain the GBA top-two-bit grammar: 0/1 are a literal metatile id, 2 repeats the
following id `low14` times, and 3 copies `low14` literal ids. All rows close at
their stated width; every plane reaches its own aligned section end. Plane and
tile index zero are semantic blanks; palette index zero leaves the destination
unpainted. Planes composite in stored order.

| Scene | Tile size | Composed pixels | Tiles | 4bpp tiles | Metatiles | Planes |
| --- | ---: | --- | ---: | ---: | ---: | ---: |
| cal_coll | 8 | 3840x2960 | 34574 | 28529 | 11915 | 3 |
| kona | 8 | 3520x2336 | 34411 | 28025 | 10005 | 2 |
| london | 8 | 4800x3632 | 35219 | 32661 | 12440 | 3 |
| cellblock | 8 | 1664x1760 | 6614 | 3678 | 1704 | 2 |
| zone | 8 | 4096x3104 | 14657 | 8566 | 5448 | 2 |
| zoo | 8 | 4000x3200 | 25812 | 20289 | 9617 | 3 |
| shipyard | 8 | 4096x2400 | 38495 | 37322 | 11843 | 2 |
| skatshop | 16 | 480x960 | 1787 | 703 | 450 | 1 |
| alcatraz | 8 | 3584x2224 | 21918 | 17591 | 8254 | 2 |
| activio | 16 | 480x320 | 158 | 70 | 58 | 1 |
| tnylogo | 16 | 480x320 | 601 | 198 | 150 | 1 |
| gregland | 16 | 480x320 | 209 | 104 | 79 | 2 |

`tools/research/mobile-native/inspect_zodiac_scenes.py` independently reproduces
the layout, map decoding and pixel rendering. Alphabetical scene order followed
by stored plane order yields 814,070 decoded u16 map cells and aggregate SHA-256
`b2b92c9e51956f6d9092ee195669b642626a49e5bf3fbb3896f5185d6c6f638f`.
Independent full RGBA hashes used by corpus tests are
`f39f1c1855f703035091f0a5fe4b358bc1a801a306fdd286368c818cb98e9b55`
for the 480x320 Activision image and
`06c06e2a3b667c2fe3f4830c2b8aa32bcd6c5f682b215983a713fc80a29fe199`
for the 3840x2960 College surface. Both were visually inspected and show coherent
art without tile seams. Separate validated readers now handle
[native collision and projection](mobile-zodiac-projection.md),
[authored rider placement and occlusion](mobile-zodiac-actor-scene.md), and
[pedestrian sprites, clips and placement records](mobile-zodiac-pedestrians.md).

## Actual CLI validation

The coordinated net10 CLI build was exercised against the imported `THSL.dat`,
including the application's reflection-disabled JSON configuration:

```text
zodiac-model THSL.dat -o output/zodiac-model-complete-smoke --texture-pages
zodiac-scene THSL.dat -o output/zodiac-scene-smoke --planes
```

The model command produced six GLBs, six preserved S3D payloads, 369 texture PNGs
and valid JSON metadata. All six S3D hashes matched their manifest; all GLBs
passed independent header, chunk-length and JSON checks. Independent Python
decoders reproduced the RGBA pixels of **all 369 actual exported PNGs** exactly:
346 indexed pages and 23 direct-colour overlays. The indexed-page RGBA aggregate
in texture-directory order is
`478449e79a2d2adca43b95281895ca3192e31a2e77feb182364eb8751895e821`.
The earlier actual animated export (`--index 0 --clip 0 --fps 30`) also produced
a GLB with a morph animation and embedded rider texture; the existing GLB
renderer and GIF renderer successfully rendered representative frames. This
was the earlier translation-only export. The corrected native-pose validation
below supersedes its geometry result; timing remains an explicit export policy.

The scene command produced twelve composite PNGs, 24 separate plane PNGs and
valid JSON metadata. Independent reference parsing matched every decoded source
hash, tile count, plane size and all 24 decoded-map hashes. Independent rendering
then matched **all 36 exported PNG RGBA payloads** exactly. The actual College
export was visually inspected at a reduced preview size and showed continuous,
coherent level artwork. Reference pixel digests are retained locally in
`output/zodiac-scene-smoke-reference.json`; `inspect_zodiac_scenes.py` reproduces
the reference parser and renderer. These checks validate the authored surfaces,
not a reconstructed three-dimensional scene or runtime object ordering.

The subsequent native-pose correction was validated on all 5946 physical model
frames and 11688 rigid records. Six static and six animated actual GLBs then
matched 164667 independently reconstructed triangle corners/UVs, every raw
frame header and all four embedded Hawk texture images. The largest saved
position error was `3.814697265625e-6` GLB units; all 19 focused tests passed.
See [Zodiac model poses](mobile-zodiac-model-poses.md) for source offsets,
exact Q30 digests, application validation and the inspected animated preview.

The subsequent [native update-clock command](mobile-zodiac-animation-clock.md)
preserves explicit update counts and source-selected frames for all 205
nonempty clips. It supersedes an assumed fixed-rate clock for source-timed
inspection; the older morph export retains its explicitly requested export FPS.
