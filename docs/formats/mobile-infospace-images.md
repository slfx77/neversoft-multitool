# Project 8 / Proving Ground J2ME packed images

The Texture tab and `j2me-images <original.jar|res.raw|bank.bin> -o <output>` decode the physical indexed-image banks used by the imported InfoSpace Project 8 and Proving Ground packages. JAR traversal opens the nested `res*.raw` archives. Each bank exports individual PNGs and `images.json`, preserving the bundle, resource ID, physical record offsets, encoded lengths, dimensions, palette size, encoding, transparency rule and source/pixel SHA-256 hashes.

Automatic texture discovery is limited to the archive reader's synthesized `resource_DDD_type_00.bin` names, with IDs 0–255, and requires the complete bank to decode. Arbitrary `.bin` files and platform compound extensions are not claimed. The explicit CLI also accepts an individual bank under another name. Other type-zero resources are counted and skipped during archive traversal. Existing GUI outputs are skipped; CLI writes use the shared transactional source protection. Nested output paths retain bundle and resource names to avoid flattening collisions.

## Primary evidence

No game classes were executed. The codec and call sites were examined using `javap -c -p` on the classes inside these imported packages:

| Game | SHA-256 directory / package | Relevant bytecode |
|---|---|---|
| Project 8 | `Sample/Builds/Tony Hawk's Project 8 (J2ME - Variants)/Variants/02d89f19a3f890f851ab06b1fe42b8be770e15b2dfe13305d8b767a2c730f4b6/original.jar` | `a.a(byte[], int)` reads the indexed image body; `a.a(int,int,int,int)` constructs the PNG palette/transparency chunks; `z` supplies resource access. |
| Proving Ground | `Sample/Builds/Tony Hawk's Proving Ground (J2ME - Variants)/Variants/06fc12bbf51d9e2e53de2811ead2799ab3bfba98ca62d083dd725852fc50328e/original.jar` | `p.a(byte[], int)` implements the same image codec; its PNG construction uses the same palette-zero transparency condition. |

Local disassembly outputs are `output/mobile-p8-a.javap.txt`, `output/mobile-p8-z.javap.txt` and `output/mobile-pg-classes.javap.txt`. These are reproducible inspection artifacts, not implementation dependencies. Bytecode class names are variant-specific.

## Verified layout

A bank is a concatenation of `u16be bodyLength` followed by exactly that many image-body bytes. The exported offset points to the length field; `encodedLength` counts the body only. The body is:

| Offset | Field |
|---|---|
| 0 | `u16be width` |
| 2 | `u16be height` |
| 4 | `u8 paletteCountMinusOne` |
| 5 | `paletteCount * 3` RGB888 bytes |
| After palette | Encoded pixel indices, as below |

For exactly two colors, each input byte contains two runs: its high nibble repeats palette index 1, then its low nibble repeats index 0. Zero-length runs are allowed. There is no mode byte in this case.

For other palette sizes, index width is 1, 2, 4 or 8 bits for at most 2, 4, 16 or 256 colors. A mode byte follows the palette. Mode zero selects RLE: for fewer than 8 index bits, the high bits hold the index and the remaining low bits hold `runLengthMinusOne`; for 8-bit indices, separate unsigned bytes hold index and `runLengthMinusOne`. A nonzero mode selects densely packed indices, least-significant bits first, continuing across row boundaries without row padding.

The game emits a single-entry PNG transparency table only when palette index 0 is exactly RGB `FF00FF`. Only index 0 becomes transparent; another palette entry with the same RGB stays opaque. The decoder preserves the RGB components of transparent pixels.

The reader requires exact record lengths, complete pixel coverage, valid palette indices and runs, and exact bank EOF. It caps encoded banks at 64 MiB and 4,096 records, dimensions at 2,048 per axis, individual images at 1,048,576 pixels and the complete bank at 16,777,216 decoded pixels. Truncated pixels, excess run lengths and trailing bytes fail rather than producing partial images. Invalid standalone CLI inputs return failure without writing output. The largest observed bank has 56 records.

## Corpus and validation

`python tools/research/mobile-later-j2me/packed_image_census.py` performs an independent read-only Python decode of every candidate resource in the imported packages and emits per-image pixel hashes. It found:

| Game | Packages with banks | Banks | Physical images |
|---|---:|---:|---:|
| Project 8 | 88 / 88 | 551 | 6,899 |
| Proving Ground | 76 / 76 | 310 | 5,528 |
| Total | 164 / 164 | 861 | 12,427 |

Encoding counts are 5,569 two-color nibble runs, 1,034 packed 2-bit images, 2,051 2-bit RLE images, 3,650 4-bit RLE images, 99 8-bit RLE images and 24 packed 4-bit images. The largest observed image contains 16,240 pixels (112 × 145). Every imported variant has at least one verified bank; no missing-bank variants were inferred or silently substituted.

The regression test decodes the same corpus with C# and compares all 12,427 RGBA hashes to the independent census through one deterministic digest. Keys are `packageSha256/bundlePath/resourceId:D3/physicalOffset:D6`, sorted ordinally; each line is `key`, a tab and lowercase RGBA SHA-256, joined by newlines without a final newline. The resulting UTF-8 manifest SHA-256 is `6bc4363bb16cc67d70f66ab4b53eb8ddba3115a212f3260887d0216ab22b0093`. Focused tests cover both run formats, packed bit order across rows, unsigned 8-bit counts, transparency, invalid bounds, physical metadata and JAR-to-resource CLI export. The coordinated CLI/test and Windows builds passed; the 253-test mobile run passed 252 tests with one unavailable-symlink skip, including the complete packed-image corpus test.

The actual reflection-disabled CLI was also exercised after replacing reflection-based manifest serialization with `Utf8JsonWriter`. Project 8 package `02d89…` exported 87 images from three banks in 2.70 seconds; Proving Ground package `06fc12…` exported 72 images from four banks in 4.78 seconds. Both exited successfully. All 159 exported PNGs were decoded independently with Pillow and matched the census RGBA hashes; every source and pixel hash in the exported manifests also matched. Results and logs are under `TestOutput/mobile-packed-p8-smoke` and `TestOutput/mobile-packed-pg-smoke`. Representative images were inspected, including their transparent palette-zero pixels.

## Remaining composition and scene work

These are physical image records. Logical frame mappings, empty logical records, aliases, animation timing and multi-part sprite composition remain separate. In the representative Project 8 package, resource 106 identifies image-bank IDs `[96,97,99,-1,-1,-1,98,100,-1,-1]`; resource 107 identifies companion offset-table IDs `[101,102,104,-1,-1,-1,103,105,-1,-1]`. Bank 99 has 21 physical images for 39 logical table entries; some companion tables contain only empty logical records. The export reports physical offsets and does not invent images for missing entries. Resource 75 embeds related image bodies among character-frame and part records and is not claimed as a simple bank.

For subsequent scene work, Project 8 resource 92 selects level blobs 76–80. `a.g(int)` reads the level header (a big-endian width multiplied by 50, then byte fields including an environment selector); resource 91 lists five optional object layers per level, using `-1` for absent layers, and `a.h(int)` loads those layers. Full level geometry, tile/backdrop placement and object semantics still require source-backed parsing before a scene renderer is added. Proving Ground scene composition must be checked against its own call sites even though the physical image codec matches.
