# Proving Ground J2ME scenes

`pg-scene <original.jar> -o <output>` exports all authored areas from every
one of the 76 audited original packages. Each selected area has separate
backdrop/layer PNGs, a composite and a complete ordered draw plan. `--area`
selects one area; `--camera-x` and `--camera-y` select native world coordinates.
`--data-only` retains complete typed data, source images, generated terrain
images and original resource bytes without rendering. Original package and
complete source-class hashes determine handset projection and renderer rules.

In NMT's Levels tab, open a Proving Ground JAR and select an area. Use
**Camera** to enter native X and Y coordinates and **Apply** to render that
view. **Reset** returns to the starting position. **Export image as PNG**
saves the area at the displayed camera position and native resolution.

The compiled renderer passes all 3,600 independent views: 189,297 ordered calls
and 193,932,960 pixels. All 984 cached-terrain views are pixel-exact; 12,276
direct-triangle differences lie within the declared one-pixel edge policy.
All 420 generated terrain images independently match their native integer
raster rule. Exports select authored uncollected placements with no rider or
moving-pickup offset. Animation and authored path clocks remain separate work.
See the [complete source-profile audit](mobile-pg-scene-profiles.md).

The independent `tools/research/mobile-later-j2me/pg_scene_census.py` reads all 76
original packages, verifies package hashes, every ZIP CRC and resource-bundle
boundary, and decodes their six-layer scene matrices, definitions and placements.
It does not execute Java. Its complete report is `output/mobile-pg-scene-census.json`.

There are 72 packages with twelve areas and four reduced packages with nine:
`5d860c0b…`, `983ce532…`, `9e539a05…`, and `eb7c7d1d…`. Across variants, this is
900 area records, 61,839 placements and 9,016 definition slots. These totals
include repeated assets across handset variants. Every scene resource and
definition block ends exactly at its declared boundary.

The census also follows both image-table calls in each selected-area loader,
joining twelve image-bank and offset-table slots per package. All 5,280 nonempty
scene-image records decode with exact record boundaries and retained encoded/
pixel hashes. Empty or repeated offset slots remain explicit. The later
all-profile renderer comparison above verifies native scene composition.

## Representative loader

Package `06fc12bbf51d9e2e53de2811ead2799ab3bfba98ca62d083dd725852fc50328e`
has its main engine in `p.class`. Static `javap -c -p` output and CFR 0.152
decompilation identify `p.p(int)` as the selected-area loader. `p.H()` loads the
shared definitions, per-layer projection scales, backdrop colors and visibility.
`z.H(int)`, `z.G(int)` and `z.d(int)` load raw bytes, signed shorts and signed
integers through the validated bundle routes. Resource IDs are specific to this
package:

| Resource | Meaning |
| --- | --- |
| 153 | Twelve rows of six big-endian signed resource IDs; −1 means an absent layer |
| 154 | One backdrop selector per area |
| 155 | Fourteen signed shorts: horizontal/vertical projection scales for backdrop and six layers |
| 156 | Six RGB bytes per backdrop: upper and lower colors |
| 157 | Six groups of indexed object definitions |
| 158 | Length-prefixed packed backdrop images |
| 175 / 176 | Twelve resource IDs each, routing paired image banks and image-offset tables |
| 177 | Seven source visibility values |
| 178 | Separate path/action data, not yet decoded by this scene census |

Other variants use different IDs and image organizations. The census finds a
single structurally valid matrix per package and retains 442 literal bytecode
binding call sites with complete class hashes. All five core tables have matching
call sites; builds with no backdrop image omit that empty resource load. These
initial bindings were followed by the complete loader/renderer equivalence
audit linked above. An additional 152 call sites bind the
two image routing tables in the same selected-area methods. Every image-offset
table has exactly the number of slots declared by its matching definition group.

## Object definitions and placements

Definitions begin with six big-endian 16-bit group offsets. Each group has an
unsigned-byte count, followed by that many absolute 16-bit record offsets and
its consecutive records. Some table entries retain literal zero; they occur
beside the three-cell repeat definitions and must not be given invented records.
Physical records carry flags 0, 1, 5, 8 or 16: single images, repeated rectangles,
three-cell slopes, colored point chains, or interactive images respectively.
Colors, signed slope values and every signed 16-bit point are retained.

A placement starts with flags and two raw unsigned 24-bit coordinates. The
low six flag bits index its layer's definition; bit 6 is the source hidden state.
Repeated definitions add two extents, each one byte or three bytes according to
placement bit 7. Record length is exactly
`7 + (definitionFlags & 1) * (2 + ((placementFlags & 128) >> 5))`.
The census preserves every original byte, offset, index and extent.

The representative renderer multiplies each packed coordinate by ten before
testing bit 23 and applying its sign mask. This instruction order is visible at
`p`'s Graphics-render method bytecode offsets 5459–5476 and 5538–5555; a renderer
must reproduce that order rather than silently redefining stored coordinates.
Projection uses per-layer scales, integer division, authored image anchors,
clipping and consecutive layer/placement order. Repeat rectangles, three-cell
slopes and colored point chains have separate draw paths. Saved gameplay state
can hide placements or replace selected pickup images; chosen export state must
be explicit.

## Source census and subsequent integration

The resource and placement census, full source-profile audits, image-bank/offset
bindings, authored layer order and projection validation are complete.
The area loader also replaces nine collectible-image slots using its constructor's
binding table (`dh` in the representative) and already-loaded global PNG assets.
All 76 constructors contain the same eighteen literal slot pairs, and all 684 PNG
bindings now resolve through explicit global-image assignments with class hashes,
method offsets, resource routes and decoded pixel hashes. Those authored bindings
are included alongside the raw image banks. Animation and path resources are
separate from this census. The typed report and selected authored renderer do
not simulate gameplay state.

`pg_scene_source_audit.py` retains complete selected-area loader instructions,
alias-preserving reference maps and explicit resource-call substitutions across
all 76 packages in `output/mobile-pg-scene-source-audit.json`. Its initial
25 normalized shapes were subsequently audited with their factored helpers and
image-cache variants. Identical shape hashes alone did not establish helper
behavior. In particular, the 21-package and 22-package leading
groups differ partly because the former inlines the colored point-chain bounds
helper that the latter calls separately.

## Native-view reference and typed reader

`pg_scene_render_reference.py` independently draws 96 native-size views for the
two manually inspected direct-triangle profiles, `06fc12bb…` (128×149) and
`1768d8c6…` (128×160). The report retains 4,638 ordered draw calls plus RGBA
hashes and PNGs under `output/mobile-pg-scene-render-reference`. Camera positions
include zero and signed nonzero selections. Java 32-bit shifts, the original
world-coordinate conversion, whole-width world culling, image anchors, repeat
clipping, collectible overrides and the vertical divisor used for both
point-chain axes are explicit. Pillow supplies triangle coverage, whose edge
behavior requires comparison with the production MIDP policy. No rider, moving
pickup offset or saved pickup state is selected.

The expanded source inspection identifies 21 handset profiles that cache their
point-chain triangles as indexed images. Their separate integer raster rule and
all remaining direct renderers are covered by `MobilePgSceneAllViews.json`.

`PgSceneData` and its structural tests have landed. All eight tests pass without skips,
including the complete 76-package data comparison. The CLI/test build passes
with 23 warnings and zero errors; the Windows build also passes with eight
warnings and zero errors.
`pg_scene_typed_reference.py` produces independent complete-data hashes for all
76 originals: 103,093 canonical records cover every typed field, original
record, decoded image pixel hash and retained resource hash. Production scene
command wiring now uses the completed renderer profiles and known originals.
