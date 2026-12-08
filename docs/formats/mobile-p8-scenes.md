# Project 8 J2ME authored scenes

The scene reader supports **all 88 imported Project 8 J2ME packages**: the original 67-package family, ten reduced packed layouts and eleven individual-image layouts. Seventeen reduced packages use a separate cached-slope raster path. The reduced families and their exact routing evidence are documented in [mobile-p8-remaining-layouts.md](mobile-p8-remaining-layouts.md). Proving Ground shares the packed-image codec, but its level/pose layouts are not claimed by this scene implementation.

`p8-scene original.jar -o output/p8` exports five static authored-scene overviews, individual visual layers, decoded logical images, source-defined procedural slope tiles when present, and a `scene.json` per level. `--level 0` selects one level. A crop such as `--level 0 --x 0 --y 0 --width 128 --height 160` retains native decoded sprite pixels; `--scale` chooses an integer sample step. Overviews automatically choose an integer step to keep both axes at most 2,048 pixels. Image filenames in the manifest are relative to the command's output root.

`p8-scene original.jar --events-only --level 0 -o output/p8` writes one
`route-events.json` for the selected level. Omit `--level` for all five levels.
The report records each event's offset, route span, and payload within the
original level resource. Type 4 choices expose their set bits and authored
selector tags. Type 5 redirects expose their destination distance. Unqualified
payloads keep their original bytes. Crop options apply to image exports.

This is a static scene export. Skater poses, moving entities, gameplay events and camera tracking are not simulated. Camera-zero coordinates independently project each authored layer; cropping that projection does not simulate a moving parallax camera. Backdrop colors extend beyond the native viewport for the overview. Integer triangle coverage is the tool's rasterizer, so native MIDP triangle-edge equality is not asserted. Source event payloads and path coordinates remain available for later implementation.

## Primary evidence

The reader and renderer were recovered from the original package's Java resource loaders and graphics methods, using static `javap` disassembly and [CFR 0.152](https://www.benf.org/other/cfr/). The game classes were never executed. The official CFR download's published MD5 is `8a85ada8cec494121246805a5562b82b`.

Two reference packages are:

| Package SHA-256 / variant directory | Native viewport | Projection literal |
| --- | --- | --- |
| `02d89f19a3f890f851ab06b1fe42b8be770e15b2dfe13305d8b767a2c730f4b6` | 128 × 160 | 12000 |
| `08741d4d76f42185ee2b7df8057ea059adca018bdd923416c7a5f3a57acd2312` | 176 × 220 | 8727 |

Both reside below `Sample/Builds/Tony Hawk's Project 8 (J2ME - Variants)/Variants/<sha>/original.jar`. Research artifacts include `output/mobile-p8-cfr/a.java`, `output/mobile-p8-176-cfr/a.java`, `output/mobile-p8-a.javap.txt`, and `output/mobile-p8-scenes-research.json`.

`P8CanvasMetrics` parses the Java class file without executing bytecode. It identifies the unique graphics method with descriptor `(Ljavax/microedition/lcdui/Graphics;IIII)V`, checks the exact stack-producing instruction sequences of its two backdrop `fillRect` calls, and reads the projection literal from the exact horizon-divisor expression. Unrelated literals, inserted arithmetic, missing reserved constant-pool slots, inconsistent dimensions and truncated classes are rejected. The reader uses the actual projection literal: it cannot safely be inferred from the viewport. For example, 208-pixel builds retain 8727, 130/132-pixel builds retain 12000, and the 320 × 240 build retains 6400. `p8_canvas_audit.py` independently checks the class files of all 88 supported packages.

## Resource map

Resource IDs are global across the original JAR's `res.raw`, `res0.raw`, `res2.raw`, etc. archives. All integers below are big-endian. The original layout is recognized using the consecutive five-level ID table and its companion reference/scale table lengths; `base` is 76 in the reference package. The table below describes that original layout; twenty-one reduced variants use the separately documented relative-ID maps plus exact renderer-class hash checks.

| Relative ID | Purpose |
| --- | --- |
| `base-3`, `base-2` | u16 path-template offsets and path-template bytes |
| `base+0..4` | Five level headers and traversal strips |
| `base+15` | 25 s32 placement-resource references, five layers per level; -1 means absent |
| `base+16` | Five s32 consecutive level-resource references |
| `base+17` | Six pairs of s16 projection scales; pair zero belongs to the backdrop |
| `base+18` | Six RGB bytes per environment: upper and lower backdrop color |
| `base+19` | Object-definition group offsets and records |
| `base+30`, `base+31` | Ten s32 image-bank and logical-offset-table references |
| `base+32` | Six layer-state bytes; five authored layer-enable flags follow byte zero |
| `base+33` | Environment-to-layer repeating-sprite pattern tables |

Image offset tables are u16 offsets into the packed banks described in [mobile-infospace-images.md](mobile-infospace-images.md). Each positive extent must contain one complete length-prefixed image. **Equal adjacent offsets identify a missing logical image**, not an alias to another image. Those slots remain in metadata with `missing: true`. For cached-slope revisions, `generatedSlopeImages` separately records native procedural tiles, including definition resource/offset, angle, color and RGBA hash; `cachedSlopeCellSize` retains the actual class-profile constant. Original missing slots are never rewritten as encoded images. A null entire bank and an explicitly missing slot have the native cache accessor's zero-width behavior; out-of-range references into a present logical bank are rejected.

The source retains an alternate-plane branch selecting cache slot `+5`, but it has a literal `0 / 0` projection in the inspected renderers. Camera/path initialization sets the front-plane flag true; only five-byte interval records can change it, and the supported 440 levels have none. Across all 88 packages, alternate slots 6 and 7 contain respectively 4,180 and 3,432 explicitly empty entries; slots 5, 8 and 9 are absent. There are **no populated alternate-plane images** in these supported families, and no usable authored transition into that branch. Missing alternate slots are still exported in metadata. The individual-image layouts retain both negative references and actual empty resources in their metadata.

The object-definition resource begins with five u16 group offsets. A group has u8 count followed by absolute u16 definition offsets. Offset zero means an absent definition. Each definition starts with flags: bit 0 describes a rectangle and RGB color; bit 1 adds a signed angle byte multiplied by five; bit 2 describes a three-piece cap/repeating-middle object with unsigned run and signed rise bytes. Bit 2 is **not animation**. Native drawing uses logical image `id+1` for the left cap, `id` for repeated middle, and `id+2` for the right cap. Run zero is treated as one by the source.

Placement records contain u8 identifier, u16 X, u16 Y. Coordinates are multiplied by ten. The identifier's low seven bits select the definition. Rectangles add width and height, each one byte or two bytes according to identifier bit 7, also multiplied by ten. Non-rectangles retain no width/height fields. Point images use a bottom-center anchor; rectangles tile their logical image or use their authored color when that logical image is missing. Only source-proven binary transparency is used.

Layer projection is `viewportCenter + (coordinate << 8) / ((projectionLiteral * layerScale) >> 8)` at camera zero. Decorations use the environment's display layer to project rectangles from its source layer. A pattern consists of u16 period fraction, u8 part count, then `(imageID, unsigned X fraction, signed Y fraction)` triples. Its pixel period is `periodFraction * viewportWidth >> 8`. Repeats retain the original rectangle's starting position; sloping definitions apply the source's fixed-point tangent adjustment.

The backdrop's first fill subtracts an inset field (`u:I` in the 128-pixel reference, `q:I` in the 176-pixel reference). Static bytecode inspection finds its only assignment in the canvas class is zero during level loading. The caller draws the scene with `(0,0,W,H)` before applying any graphics translation; subsequent translations draw the HUD and are reversed. Thus a zero-camera scene has a half-height horizon and zero inset. Temporary random camera shake and all later HUD drawing are excluded from this authored-scene state; the command does not claim to recreate an entire gameplay screenshot.

## Traversal metadata

A level begins with u16 route length multiplied by fifty, u8 strip count and u8 environment index. Each strip has four u16 section boundaries covering segments, five-byte intervals and variable events. Boundaries must be contiguous and consume the entire resource.

Segments encode a shape byte and flags byte. Flags select repeated templates, explicit length, reuse of previous route/world endpoints, X mirroring, and compact signed endpoint deltas. Template coordinates and explicit positions use factors of ten; route progress and segment lengths use factors of fifty. Shape 2 adds a signed angle and signed offset. Event kinds 0/1/4 have length `5 + byte[4]`, kinds 2/3 length 5, kind 5 length 6, and other kinds length 4. Event payload bytes remain hexadecimal metadata with their source offset and record kind.

In the original Infusio 01.01.01 package (`085129bd`), Java `a.class` loads the route into
`q:[B` in `g(I)V`. Its `c(I)I` dispatch at bytecode offset 8 independently confirms the
record lengths. The route evaluator `a(IIIIIIZZ)I` reads type 4 as a route choice. After
selecting the `E`, `M` or `H` payload section, it reads the first byte as a mask and
enumerates its set-bit indices in ascending order (offsets 801 to 1286). The same method
reads a type 5 payload as a big-endian route distance in units of 50 (offsets 1893 to
1959). The 52 catalogued packages contain 10,244 events in 260 levels. The corpus includes
7,176 type 4 records and no type 5 records. The manifest continues to export the full
source bytes. The remaining event fields and variant-specific game behavior need further
checks.

**Route length is distance along a traversal path. It is not the level's horizontal extent.** Overview bounds come from the projected authored drawing primitives, including sprite extents and decorations. Original world coordinates, path endpoints, route distances, and source-resource offsets are preserved separately.

## Bounds and validation

The parser limits each resource to 2 MiB, aggregate retained resource bytes to 16 MiB, total decoded image pixels across all ten bank slots to 16,777,216, and logical offsets to 4,096 per bank. The renderer allows at most 100,000 drawing primitives and 67,108,864 sampled raster visits per level; output axes are at most 2,048 pixels. Rendering retains one level's five RGBA layers, backdrop and composite at a time. All selected view plans, raster budgets and destination/source aliases are checked before the first output is written. Output writes use the existing transactional source-safe helper, including its documented conservative equal-content alias check.

Independent Python census of all 88 imported P8 packages found:

| Measure | Count |
| --- | ---: |
| Supported packages / unhandled imported layouts | 88 / 0 |
| Levels | 440 |
| Traversal strips / segments | 1,496 / 72,424 |
| Events / interval records | 17,336 / 0 |
| Placement records | 35,455 |
| Logical image slots / populated slots | 16,128 / 6,899 |
| Decoded encoded-image pixels | 9,671,168 |
| Additional procedural tiles / pixels | 51 / 19,188 |
| Largest retained source / decoded pixels including procedural tiles | 214,243 bytes / 318,393 pixels |

The reference 128 × 160 package has 448 placements, 17 strips, 823 segments, and 197 events across five levels. All supported packages use the same slope angles: -15°, -30°, and +30°. Census output is `output/mobile-p8-scene-census.json`; it includes each package and canvas-class hash.

Reproduce that census with `python tools/research/mobile-later-j2me/p8_scene_census.py`. Each package also receives a canonical typed-data hash from the independent `p8_scene_reference.py`, covering all definitions, scales, environments, logical-image metadata/pixel hashes, placements, path endpoints and event payloads. For the 128 × 160 reference package that hash is `0e74288c73c3a6d66cb8e03de5d21b9fdedf289442dac1ae21fb2e6178b63d0f`. Sort the 88 `package<TAB>typedSha256` rows ordinally and join with LF without a final LF: their SHA-256 is `52751859f05ebf5d9ec44ce5864d5257c4cf94a0a96f3e8d32d4da40fb40da75` (the original 67-package subset remains `5fe972e129a137e4d602bf018273a839cfa4934d944f2c590c9fb8ca183e7b1e`). Supplying an exported directory to `p8_scene_reference.py` compares every typed field of the actual scene manifests. `p8_scene_render_reference.py` independently renders the source sprites and authored draw operations using NumPy and Pillow, with explicit tolerance confined to one native pixel of triangle edges.

Regression coverage includes exact opcode argument validation, both unnumbered and numbered resource archives, point anchoring, rectangle transparency/color fallback, cap placement, slope interiors, integer overview sampling, malformed sections/references, shared decoded-pixel limits, invalid crops, duplicate canvas entries, source-alias preflight and source-generated JSON. The all-67 corpus assertion includes the independent canonical typed-data aggregate hash, rather than counts alone. The coordinated combined run passed all **133 tests with zero skips**, including that corpus assertion and the corrected synthetic JAR fixtures. Negative CLI tests first prove a normal control export succeeds, so their rejection checks reach the intended crop and source-alias preflight gates.

Actual reflection-disabled CLI exports succeeded for both reference packages: each produced five level scenes, 448 placements, and 87 populated logical-image PNGs in 7.91 seconds (128 × 160) and 7.22 seconds (176 × 220). All ten complete manifests matched independent typed reconstruction. All 70 backdrop/layer/composite PNGs matched the separate NumPy/Pillow renderer outside the documented triangle-edge convention; there were 698 and 678 edge-pixel differences respectively, counting both isolated geometry layers and composites. All 174 logical-image PNGs separately matched their independently decoded RGBA hashes. Output is under `TestOutput/mobile-p8-128-scenes/` and `TestOutput/mobile-p8-176-scenes/`.

A native-resolution 128 × 160 crop at projected `(64,79)` produced seven PNG layers/composites with **exact** independent RGBA equality, including zero triangle-edge differences. A third source family, the 320 × 240 package with retained projection 6400, also exported level zero and passed complete typed-data, 87 logical-image PNG and seven scene-layer checks. The overview and native crop were visually inspected; slopes, repeated foliage, transparent sprite areas and finish markers were coherent. Detailed checks are `output/mobile-p8-*-scene-reference.json` and `output/mobile-p8-native-crop-reference.json`.

All four reduced-layout packages subsequently exported successfully in 4.52–5.04 seconds each. Their twenty complete manifests and all 296 logical-image PNGs matched independent typed data and RGBA hashes. Their 140 scene PNGs matched outside the same triangle-edge allowance, with 730 counted edge differences per package across geometry layers/composites and no differences elsewhere. A 128 × 149 overview was visually inspected. The reduced-layout note records package identities, source-class gates, exact counts and all cached-slope revisions and their individual-image indirection; detailed smoke results are `output/mobile-p8-reduced-scene-smoke.json`.

The six packed/cached-slope profiles then passed all 150 coordinated focused tests with zero skips, including the complete 77-package typed aggregate and eighteen independently hashed generated tiles. CLI and Windows builds completed with zero errors. All thirty actual scene exports matched complete independent metadata; all 444 encoded PNGs, eighteen generated tiles and 210 scene PNGs matched exact RGBA with zero pixel differences. Native-size crops at 352 × 416 and 128 × 128 also matched exactly and were visually inspected. See `output/mobile-p8-cached-scene-smoke.json` and `output/mobile-p8-cached-native-crops.json`.

The final eleven individual-image layouts passed the coordinated CLI/Windows builds and all focused P8 tests without skips, including the complete 88-package typed aggregate, all 51 procedural hashes and malformed-image/preflight controls. All eleven actual exports matched every field of 55 complete manifests and exact RGBA for 330 encoded images, 33 generated tiles and 385 scene PNGs. Native slope crops at cell sizes 12, 16 and 22 added 21 exact scene-image comparisons; there were zero pixel differences in any cached-slope comparison. All three native crops and the 96 × 65-derived overview were visually inspected. Reports are `output/mobile-p8-individual-scene-smoke.json` and `output/mobile-p8-individual-native-slopes.json`; the reduced-layout note gives the reproducible sweep command. All 88 imported P8 layouts now have verified static-scene extraction; skater pose assembly remains separate.
