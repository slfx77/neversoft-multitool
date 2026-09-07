# Downhill Jam Mascot Capsule resources

The thirteen supplied Downhill Jam J2ME packages share exactly 256 distinct
MBAC models and fourteen distinct MTRA animation tables. The 3,510 preserved
locations are duplicates of those 270 payloads. An independent static reader
accounts for every geometry/action field through a final opaque twenty-byte
footer. `mascot-model` now exports all 256 static models with exact raw
manifests and explicit texture bindings. Explicit MTRA source-frame pose export
and all ten [textured track scenes](mobile-dhj-scenes.md) are independently
verified; full animation timeline export remains separate work.

## Reproduction and source evidence

Run `python tools/research/mobile-later-j2me/inspect_mascot_capsule.py` from the
repository root. It verifies each original JAR's SHA-256 against its variant
identity, reads each model/action through ZIP CRC validation, compares it with
the imported copy, and writes `output/mobile-mascot-capsule.json`. That report
contains every source location, original hash, typed-data hash, offset, raw
transform and animation key. No game code is executed.

The public [J2ME-Loader binary reader](https://github.com/nikita36078/J2ME-Loader/blob/master/app/src/main/java/com/mascotcapsule/micro3d/v3/Loader.java)
is a primary implementation reference. Its author is Yury Kharchenko and its
license is Apache-2.0. The reference was inspected on 2026-09-05. The independent
reader is restricted to the supplied profiles, validates parent/index/count
bounds, and requires the twenty-byte footer to begin exactly where decoding
ends. The footer is retained without a checksum or semantic claim.

In the representative `1e3351f3…` package, `ct.class` constructs a `Figure` from
`stem + ".mbac"` and an optional `ActionTable` from the same stem plus `.mtra`.
It selects action zero and passes an integer frame shifted left sixteen bits to
`setPosture`. Its frame range/loop mode comes from callers. `am.class` constructs
the referenced BMP texture array and `ct` passes that array to `setTexture`.
`f.class` uses the same Figure/texture route for background geometry, explicitly
zeroing the three affine translations before rendering. The track loader
`bi.class` supplies the model-to-texture indices; filenames alone do not encode
those bindings. Static CFR output and authoritative `javap` listings are saved
under `output/mobile-dhj-cfr` and `output/mobile-dhj-bytecode`.

## Observed MBAC layout

All models begin `4D 42 05 00`, followed by vertex format 2, normal format 0 or
2, polygon format 3 and bone format 1. Nine little-endian u16 values declare
vertices, textured triangles, textured quads, bones, coloured triangles,
coloured quads, textures, patterns and palette colours. The supplied profiles
have no coloured polygons, one texture slot and one or seven patterns.

Each pattern declares coloured and textured triangle/quad counts. Their sums
must cover the corresponding polygon lists exactly. Vertices use a least-bit
first stream: each eight-bit chunk header selects signed component widths
8/10/13/16 with its high two bits and a vertex count of low-six-bits plus one.
Normal format 2 stores signed seven-bit X/Y plus a Z sign, or an axis escape;
Z is reconstructed from the radius-64 hemisphere. Section padding is retained
and is zero throughout the corpus.

Polygons have explicit material, vertex-index and UV bit widths, followed by
triangles and quads. Preserve original quad order; the reference triangulates
`(a,b,c)` and `(c,b,d)`. Pattern and texture assignment follows declared counts.
Material flags in this corpus include double-sided, colour-key, lighting,
additive and subtractive cases; a generic opaque material is insufficient.

Each bone owns a contiguous vertex run and a signed parent index, followed by
twelve signed sixteen-bit affine components. Matrix basis entries have a 1/4096
scale; translations are unscaled. Parents precede children and all runs cover
the vertex list exactly. The 256 models contain 35,326 vertices and 37,740
original polygons, with 4–1,052 vertices and 1–28 bones per model.

## Observed MTRA layout and transforms

All actions begin `4D 54 05 00`, little-endian action/bone counts, eight declared
transform-type counts and a retained u32 data-size field. Each action has a
frame count, one typed bone action per bone, and a frame/pattern-mask table.
The supplied files have one action each, 6–1,065 frames and 47,987 total keys.
Every declared transform-type count matches its decoded records. All key lists
are nonempty, strictly ordered and within their action's declared frame range.

Types 0/1 store an affine/identity transform. Types 2–6 select combinations of
translation, scale, rotation-axis and roll tracks, including constant fields.
Track records contain u16 frame indices and signed components. Rotation axes
are direction vectors, not Euler angles. Roll uses pi/2048 radians per unit.
The [action evaluator](https://github.com/nikita36078/J2ME-Loader/blob/master/app/src/main/java/com/mascotcapsule/micro3d/v3/Action.java)
linearly interpolates components, aligns the Z axis, applies roll, then scale.
The [native transform implementation](https://github.com/nikita36078/J2ME-Loader/blob/master/app/src/main/cpp/micro3d/src/utils.cpp)
composes parent × stored bone × action transform and applies it to the bone's
vertex run. Playback rate and caller-selected clip ranges require the game
call sites; they are not inferred from the resource frame count.

## Track resource and placement tables

`python tools/research/mobile-later-j2me/inspect_dhj_tracks.py` independently
reads the `bi.class` loader's serialized stages through exact EOF for all ten
distinct tracks at 130 original JAR locations. The report retains the six
relevant loader/binding/transform class hashes for every package. All track
model and texture references resolve to original members.

Track fields use little-endian integers and bounded zero-terminated resource
names rooted at `data/3d/`. The header retains grid dimensions, the starting
cell and starting local position/rotation. Texture names precede the sky model and its texture index,
then the numbered model table with texture indices and constructor arguments.
Collision and auxiliary triangle sets precede the occupied cells. Each cell
contains ordered model placements, collision placements and auxiliary records;
translation uses signed sixteen-bit X/Z and signed thirty-two-bit Y, followed
by three signed rotation components. Path-to-cell references and navigation
nodes with ordered links finish the file.

The ten tracks contain 565 occupied cells and 1,118 model placements, addressing
244 distinct model filenames including skies. Every grid address, vertex
index, placed-resource index, path-cell reference and navigation link is
bounded. Unused six-short collision records and fields without complete caller
semantics remain raw, rather than being assigned invented meanings. Exact
rotation follows `bk.c(III)V` case zero: each fixed-point product is shifted
individually. `af.a(IIII)V` temporarily adds relative-cell X/Z offsets at
4,096 units per cell and restores the object after drawing; absolute world
placement therefore adds `(cellX*4096, 0, cellY*4096)` to the stored translation.
The three view-axis signs in `bk.a(int[])` belong to camera conversion and are
not applied again to these world placements. The twelve remaining loose models include rider/menu assets whose
bindings come from other callers.

`inspect_dhj_transforms.py` reconstructs the 1,025-entry sine table from literal
`da.class` bytecode and checks every entry against rounded quarter-wave sine.
All thirteen packages have the same table and placement/transform classes.
The independent report covers 159 distinct rotations and all 1,118 placement
matrices. The track audit also confirms that the native numeric model/texture
registry has no conflicting filename aliases in these ten tracks.

The production core passes every raw field in all 256 MBAC models, fourteen
MTRA tables (47,987 keys), and ten tracks. Fifty-six composed action poses
match the independent double-precision reference within 0.01 source position
units and 0.002 raw normal units. The evaluator uses `atan2` to retain small
near-vertical axis tilts; `audit_mtra_precision.py` records why normalized-Z
`acos` was insufficient. No tolerance was enlarged for that correction.

Actual static exports retain 45,352 triangles, all raw UVs and all authored
normal directions, with a worst independent position difference of 0.00005884
source units. The generic GLB adapter omits 29 triangles with coincident
corners; each omission and original polygon is explicitly retained in the
manifest. A textured Tony export independently matches all 418 triangles,
palette pixels and nearest/clamp sampling. See [static model export](mobile-mascot-models.md)
for its commands and portable lighting/blending limits.

All 56 explicit MTRA CLI poses also match the independent reference, including
authored collapsed scales whose exports contain no mesh. Track composition now
preserves all 1,118 placements with their exact native fixed-point matrices,
frame-zero actions and separately tagged static skies. The [scene reference](mobile-dhj-scenes.md)
records actual saved-file geometry, texture, normal and metadata comparisons.

Remaining work includes animation timeline export, material-rendering fidelity
and remaining caller bindings.
