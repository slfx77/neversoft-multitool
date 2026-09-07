# Zodiac font and icon assets

The supplied THPS4 Zodiac package contains five compressed bitmap fonts and
one direct-color icon bank in `THSL.dat`. `ZodiacFontBank` and the
`zodiac-fonts` command export their physical glyphs, explicit source palettes,
character mappings and original bytes. The reader and command are integrated
and independently reviewed. All ten automated checks and the actual command's
43-file comparison passed; the combined Windows build also passes.

This format differs from the PS1 and Dreamcast layouts handled by `FntFile`.
The `.fnt` extension alone does not establish a Zodiac font, and these members
are not type-`0x70` LVC streams. Interpretation requires the exact native ARM
image and all six verified members. Original game code is inspected statically
and never executed.

## Exact source inventory

The original catalog variant is
`d5251ad5971e2a030c99a8b3c5f94e7fe30d8b143cf2d08f495d7a1c27fbca60`.
Its `Tony Hawk 4.prc` contains ARMZ resource 1 at offset 5,002, with 738,252
stored bytes. The decompressed ARM image is 2,032,060 bytes:

| Source | SHA-256 |
| --- | --- |
| PRC | `9688fd555fc5c497ff88752be28e69fb322c79841a38c037acb5059161b5404f` |
| ARMZ decoded image | `d5dfa574470175fb48d18cba5a0239ee919498694a1321536185512739f34dc7` |
| THSL.dat | `42a64b237715bb4769e54059b396749b137284b43caec1b635074540af2fc721` |

The source table retains member names, directory row indices, opaque directory
words, absolute member offsets, lengths and hashes. Names below are normalized
to lowercase for the API; original directory names remain in the reference.

| Member | Stored bytes | Second stream offset | Decoded metadata bytes | Decoded pixel bytes | Physical cells |
| --- | ---: | ---: | ---: | ---: | ---: |
| licensefont.fnt | 6,687 | 219 | 520 | 9,344 | 73 |
| monofont.fnt | 7,102 | 234 | 520 | 9,472 | 74 |
| smallfont.fnt | 7,211 | 248 | 520 | 9,728 | 76 |
| tinyfont.fnt | 5,019 | 205 | 520 | 7,296 | 57 |
| uifont.fnt | 7,364 | 241 | 520 | 9,856 | 77 |
| icons.fnt | 9,216 | — | — | 9,216 direct RGB565 | 18 |

| Member | SHA-256 |
| --- | --- |
| licensefont.fnt | `20b1ea1dd1dda308f0f44aa0ff1ca35af121af31c3eccc91fb063d6aaf4ae39a` |
| monofont.fnt | `cecb64f40788ff63f1bf4597c7e5b1c50c131848b394a47710c63d928422465c` |
| smallfont.fnt | `81d0bcb74401f0a006209e2f6fe66328f99d80dc15ba8f0166b92a344a67a60f` |
| tinyfont.fnt | `c3cb4a878008019e8457404a3a9a3ab7fc36922fd0306c7f6b00a278482214a6` |
| uifont.fnt | `43ee35f8933e08895a9611f689e2dd35ed014d71d767ebefd220de7e75fc9a45` |
| icons.fnt | `b2825f17d089fb0c734c3cd2d13a96f920565accb33cd3d32f2b7476b944c896` |

All 42,599 source bytes are accounted for. The five font files contain twenty
bytes of stream-offset prefixes, 1,127 bytes of metadata streams and 32,236
bytes of pixel streams. Both streams of every font close exactly; no trailing
padding is assumed. Decoding yields 2,600 metadata bytes and 45,696 packed
glyph bytes.

## Font container and native type40 compression

The first four bytes are a little-endian unsigned offset to the second
compressed stream. The metadata stream begins at offset four and ends at that
offset. The pixel stream occupies the remainder of the member. Native loader
`0x863D4..0x865A0` reads this split at `0x8643A..0x86442`, expands the pixel
stream first, then expands the metadata stream.

Each compressed stream starts with byte `0x40` followed by a three-byte
little-endian decoded length. The dispatcher at `0x8E51C`, case four at
`0x8E5DC`, reaches the ARM decoder through veneer `0x8E660 -> 0x14F0`.
The decoder at `0x14F0..0x15FC` has these exact rules:

| Opcode | Source consumption | Decoded output |
| --- | --- | --- |
| Bit seven clear | Opcode followed by literals | `opcode + 1` literal bytes |
| Bit seven set | Opcode and one value byte | `opcode & 127` copies of the value |

There is no extra three-byte repeat bias. A zero-length repeat consumes its
operand and produces no bytes. When a final run reaches the declared output
length, the original routine returns immediately: a literal consumes only the
bytes actually written; a repeat has already consumed its single operand.
The bounded reader preserves that behavior and then requires exact source-span
consumption. It rejects truncated operands, missing output, trailing bytes,
incorrect type bytes and oversized declared output. It does not infer padding
or repair truncated streams.

## Decoded metadata and glyphs

Every supplied metadata block is exactly 520 bytes:

| Offset | Size | Meaning verified by the native consumer |
| --- | ---: | --- |
| 0 | 1 | Packed byte stride per physical glyph: 128 |
| 1 | 1 | Physical glyph count |
| 2 | 1 | Source glyph width: 16 |
| 3 | 1 | Source glyph height: 16 |
| 4 | 4 | Opaque source bytes, `F0 01 F0 01` in all five members |
| 8 | 256 | Raw character-code to physical-glyph index table |
| 264 (`0x108`) | 256 | Original advance bytes |

The draw path at `0x85BC2..0x85BD8` and `0x85C2C..0x85C3C` selects
`pixelBase + characterMap[code] * glyphStride`, with dimensions from metadata
bytes two and three. Each physical image is 16 by 16 pixels, row-major,
4bpp, low nibble first. Its 128 bytes are retained independently of the
potentially many character codes referencing it. All original map entries
refer to a valid physical glyph.

The loader mutates its runtime advance table at `0x864DE..0x8655E` using
`min((rawAdvance >> 1) & 127, 8)`. The export retains both the original byte
and the resulting native advance for every code. The special space path
uses another right shift, so `NativeSpaceAdvance` is the converted advance
for code 32 divided by two. Icon replacement advances logical X by nine.

These logical advances are not pixel widths for a reconstructed text layout.
Glyph submission at `0x78548` and the queue's glyph path apply the engine's
separate logical coordinate scale, including doubling submitted coordinates
for the 16-pixel glyph path. The export therefore preserves physical cells
and native metrics separately. It does not infer Unicode mappings, kerning,
line wrapping or layout from the raw byte table. Metadata bytes four through
seven remain opaque.

## Native text palettes and icon replacement

All nine native level descriptors at `0xA39D0 + level*60` point, through field
`+0x30`, to the same 160-color table at `0x92198`. The loader at `0x55D8`
copies those colors through `0x2E14` to global `0x19AEC4`; queue setup at
`0x78674..0x78690` converts the runtime palette through `0x7CC10`.

The text style's high nibble supplies the palette selector. The markup helper
at `0x861E0..0x86294` explicitly selects banks one through four; palette zero
is the default explicit export. The five supported text palettes are therefore
the first eighty source colors, in five groups of sixteen. Arbitrary runtime
palette replacement is not simulated.

The native conversion interprets source red in bits 0–4, green in bits 5–9
and blue in bits 10–14. It writes RGB565 as
`(red << 11) | (green << 6) | blue`. The low bit of the six-bit green field
remains zero. PNG channels expand the resulting RGB565 values by bit
replication; maximum converted green is 251, not 255. Source bit fifteen is
retained in metadata but does not affect this conversion. Glyph pixel index
zero is transparent regardless of its stored color; exported transparent
glyph pixels are RGBA `(0,0,0,0)`.

The ten native font selectors come from the pointer table at `0x186ED4`.
Selectors zero through four name small, mono, tiny, UI and license fonts;
selectors five through nine repeat that sequence. Font loading wraps the low
nibble modulo ten, but icon lookup indexes the ten-entry family table directly.
The API retains the verified selectors zero through nine without inventing
behavior for larger icon selectors.

The family table at `0x186E84` contains the ten verified words
`[2,2,0,2,0,2,2,0,2,0]`.
Lookup at `0x865DC..0x86644` scans fifteen code words at
`0x186EFC + family*60` and reads the corresponding icon index in the following
fifteen-word row. It returns the first matching index plus one. Only families
zero and two belong to this table:

| Family | Code words in source order | Physical icon indices |
| --- | --- | --- |
| 0 | 38, 40, 41, 42, 64, 94, 96, 170, 171, 256, 187, 188, 189, 190, 191 | 6, 11, 12, 7, 5, 4, 10, 8, 9, 0, 13, 14, 15, 16, 17 |
| 2 | 170, 171, 176, 177, 178, 179, 180, 181, 182, 183, 187, 188, 189, 190, 191 | 8, 9, 3, 1, 2, 0, 6, 7, 10, 11, 13, 14, 15, 16, 17 |

Code 256 remains an original unsigned table value, even though an ordinary
byte code cannot select it. The union of these mappings references all
eighteen icons. Subsequent ARM words are unrelated data and are not treated as
additional mapping families.

## Direct-color icons

`icons.fnt` is eighteen consecutive 16 by 16 images, each containing 256
little-endian RGB565 halfwords. There is no header, palette or compression.
Loader `0x8667C..0x866B8` reads the member directly. The font draw branch at
`0x85BF6..0x85C04` computes `iconsBase + (lookupResult - 1)*512`, and submits
literal dimensions 16 by 16 and flags `0x2B` through `0x7848C`.

The queue's direct halfword path at `0x7AAF8` treats `0xF81F` as transparent;
the comparison appears at `0x7ADBC..0x7AE04` with literal `0x7B250`.
These pixels are already RGB565 and do not undergo the font palette's
RGB555 conversion. Thus opaque icon white can retain green 255. Transparent
icon pixels export as RGBA `(0,0,0,0)`.

## Reader and command contract

`ZodiacFontBank.Load(prc, members, token)` accepts exactly six case-insensitive
basename keys. It snapshots caller arrays, bounds actual dictionary enumeration,
rejects duplicate or missing names, then checks every member's exact size and
SHA-256 and the decoded ARM SHA-256 before reading native pointers. The PRC
bound is 16 MiB; each member has a 64 KiB preliminary bound and a much smaller
exact supported size. Type40 decoded limits are 520 bytes for metadata and
255 times 128 bytes for a physical glyph bank.

`Fonts` retains whole source members, both stored and decoded streams,
header and opaque bytes, all character codes and advances, and every physical
glyph span. `FontSelectors`, `IconMappings`, `Palettes` and `ArmSources`
retain their native bytes, offsets and hashes. `IconSource` and `Icons` retain
the entire icon member and its physical spans. Offsets are relative to the
declared carrier: member, decoded stream or ARM image. The command separately
records the absolute THSL member offsets.

The reader owns its source buffers and exposes read-only collections.
`SourceBytes.Data` returns a copy; rendering returns fresh output pixels.
There are no rendering property getters. Cancellation is checked during
loading, decompression, glyph selection and pixel work.

`RenderGlyph`, `RenderFontAtlas`, `RenderIcon` and `RenderIconAtlas` return
RGBA pixels plus physical source-cell rectangles. A font atlas uses sixteen
columns, one atlas per explicit palette zero through four. The icon atlas uses
six columns. Unused cells are transparent. This packing is an export
convention, not a native sheet or a text-layout claim.

The command accepts the original PRC and its THSL carrier:

```text
zodiac-fonts "Tony Hawk 4.prc" "THSL.dat" -o "font-export"
```

It plans six original members under `source/`, ten decoded stream files,
twenty-five font atlas PNGs, one icon atlas PNG and a versioned
`zodiac-fonts-manifest.json`: 43 files. The manifest records complete typed
assets, source identities, atlas rectangles, RGBA and PNG hashes, and explicit
raster and packing policies. The command holds both source streams, protects
bounded adjacent originals, checks every output alias before rendering,
encodes all results before first publication and writes through the shared
source-preserving output helper. This does not claim a transaction across
later operating-system write failures.

## Independent reference and validation status

Run the source reference from the repository root:

```text
python tools/research/mobile-native/zodiac_font_reference.py
```

It reads the catalog's original PRC and THSL bytes, verifies both original
hashes before and after, disassembles the exact ARM and Thumb ranges above,
and writes `output/mobile-zodiac-font-research/reference.json` with stream
token boundaries, all decoded metadata, glyph hashes, source selectors,
palette values and physical icon hashes. The reference decodes all ten
compressed streams to exact input and output boundaries and independently
replays their tokens. Nibble expansion is checked against separate row and
column addressing.

The completed reference covers all 357 physical glyphs in five palettes:
1,785 images and 456,960 RGBA pixels. The eighteen icons add 4,608 pixels.
All source bytes remain unchanged. The UI font contact sheet and icon contact
sheet were visually inspected. Independent static reviews confirmed the
type40 token and terminal-run behavior, metadata mutation, glyph and icon
pointer arithmetic, raw mappings, palette conversion and transparency keys.

The separate atlas reference,
`tools/research/mobile-jamdat/zodiac_font_export_reference.py`, agrees on the
source-byte decoding and prepares all 26 atlas images: 496,128 total pixels,
of which 461,568 belong to physical glyphs or icons and 34,560 are transparent
packing cells. `validate_zodiac_font_export.py` ran the actual production
command against the isolated `output/mobile-zodiac-fonts-smoke-bin` build.
All **43 output files** pass the independent comparison: every original and
decoded binary, all **26 full atlases**, **1,803 individual glyph/icon crops**,
and every unused transparent cell. The complete typed `assets` JSON also
matches, including **463 exact source byte records**, all 1,280 character-map
and advance rows, five palettes, ten font selectors, two icon maps and fifteen
ARM source ranges. All three adjacent original files remain unchanged.

The actual report is `output/mobile-zodiac-font-cli-validation.json`;
`output/mobile-zodiac-font-cli-contact.png` shows the five actual font banks
and eighteen icons. Visual inspection confirms coherent source glyphs and
button/icon art. The CLI and core suite passed **10/10 tests with no skips**;
the net10 build completed with zero errors and 24 warnings. The combined
Windows pedestrian/font build passed with zero errors and eight warnings in
1:41.82; its log is `output/mobile-zodiac-pedestrians-fonts-windows-build.log`.
