# THPS2 generic sprite exports

`gbc-generic-sprites` exports the ten proven menu/HUD frames and their original
artwork, palette and selector sources. The default output contains200 preview
contexts: five menu icons with a fixed palette and five HUD templates across13
characters and three clothing choices. The existing skater sprite command
retains its own source catalog.

```powershell
NeversoftMultitool gbc-generic-sprites path/to/thps2.gbc -o TestOutput/generic-sprites
NeversoftMultitool gbc-generic-sprites path/to/thps2.gbc --context 199 -o TestOutput/generic-last
```

Context indices follow the original frame ordering and the independent fixture:

| Contexts | Source frame | Palette selection |
|---|---:|---|
| 0–38 | 0 | character0..12, then clothing0..2 |
| 39–77 | 1, empty | character0..12, then clothing0..2 |
| 78–82 | 3,4,6,7,8 | one fixed menu palette each |
| 83–121 | 9 | character0..12, then clothing0..2 |
| 122–160 | 10 | character0..12, then clothing0..2 |
| 161–199 | 11 | character0..12, then clothing0..2 |

Each context exports `sprite.png`, `palette-rgb555.bin`, `tile-upload.bin` and
`normalized-oam.bin`. Its manifest record retains the source frame/family,
palette choices, signed source bounds, explicit preview placement and upload
destination. Menu character/clothing fields are null. Image byte hashes and
decoded RGBA hashes are separate from palette, tile and OAM hashes.

The default903 files include102 unique original cartridge ranges and one
manifest. Selecting a context produces107 files, retaining all catalog source
metadata and original ranges while exporting only the selected preview assets.
Sources include the original draw helper, frame pointers/pieces, object
initializers, frame programs, transfer/compression selectors and palette
expression inputs. The manifest keeps the10 frame records and39 HUD palette
expressions with their exact owners.

The preview places each object at OAM coordinates `(8-left,16-top)` and crops
its complete signed source box. These coordinates include the hardware sprite
bias; the source geometry origin is separately derived from `(-left,-top)`.
Frame1 has no pieces and keeps a zero source extent. Its artificial transparent
1×1 preview has null placement coordinates, and its artifact kind explicitly
identifies empty geometry.

These are potential source-selected frames. HUD objects initially have draw
enable clear; this export does not infer controller visibility, game positions,
scheduling, live palette changes or native framebuffer timing. Runtime text at
C402 and other generic frames remain outside the artwork catalog.

All content is materialized and every destination validated before publication,
with an8MiB/2048-file bound and adjacent source protection. Individual output
writes are transactional. A final-path conflict or original-file alias rejects
the complete prepared batch before earlier files are published.

[The ownership audit](THPS2-GENERIC-ART.md) records original source bindings and
retained palette/art comparisons. The compact fixture includes ten original
geometry helper calls,2934 instructions and200 independently composed raster
expectations. All **19 coordinated Core/CLI/app checks pass** with zero failures
or skips in12.986s. The actual CLI validation uses the immutable
`TestOutput/gbc-generic-build` executable, SHA256
`2fa751fbbbdb7fd5810604b36ae95216683759fb5de7bedf73381bd3754f0ec6`.

`validate_thps2_generic_sprites_cli.py` independently redecodes the menu upload,
rebuilds all39 palette expressions and ten normalized OAM layouts, and composes
all200 source rasters without calling the C# catalog. It then compares every
actual source/raw/PNG file, decoded pixel, context placement and full
frame/palette/selector ownership record. This adds no new original-helper or
native emulator calls and makes no native framebuffer claim.

All **six positive actual exports and three rejection cases pass**. The default
exports903 files/604,567 bytes for200 contexts and48,167 RGBA pixels. Selected
contexts0,2,39,78,199 each export107 files, covering the first HUD frame,
clothing choice2, empty geometry, the fixed menu palette and the last HUD
context. Across the six exports, **205 contexts,1,438 files,1,150,766 bytes,
49,832 RGBA pixels and10,319 opaque pixels** match. Every export retains all102
original source ranges, totaling2,630 source bytes.

Invalid contexts `-1` and `200` reject without a partial output directory. A
byte-identical source alias at the manifest destination rejects while retaining
the existing file exactly. The cartridge, frozen golden/reference, verifier
inputs and immutable executable remain unmodified; independent report review
rechecked their recorded hashes and all aggregate counts/preservation flags.
The report is `TestOutput/gbc-generic-sprites-cli-01/verification.json`,
11,018 bytes, SHA256
`21dc8329a7d6301ed74238e0a2f126e671651618f3ac902b4591a58c16d506db`.

```powershell
python -B tools/research/gbc/validate_thps2_generic_sprites_cli.py --cli TestOutput/gbc-generic-build/bin/NeversoftMultitool/debug_net10.0/NeversoftMultitool.dll --expected-cli-sha256 2fa751fbbbdb7fd5810604b36ae95216683759fb5de7bedf73381bd3754f0ec6 --output TestOutput/gbc-generic-sprites-cli-new
```
