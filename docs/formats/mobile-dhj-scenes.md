# Downhill Jam J2ME authored scenes

`dhj-scene <Contents> -o <output>` exports all ten imported tracks, including
all 1,118 authored model placements, verified textures and source-frame-zero
poses. `--track data/3d/cn_01.track` selects one track. Each track produces
`scene.glb`, a separate `sky.glb`, and a complete source manifest `scene.json`.
This builds on [the MBAC/MTRA model exporters](mobile-mascot-models.md) and
[the independent Mascot Capsule audit](mobile-mascot-capsule.md).

For ordinary model export, `mesh level "<install or JAR>"` lists the track stems.
`mesh level "<install or JAR>" cn_01 --format blend -o "<directory>"` writes the
course and its camera-centered sky as separate editable Blender scenes. Use
`--format glb` or `both` for the corresponding GLBs.

The Windows Levels browser uses the same track list and export paths for an
original JAR or an extracted install. In the October 14, 2007 retail build,
`tut`, `r_02`, `r_03`, `sf_02`, and `sf_03` pass the static preview's material
checks. The remaining five courses need original additive blending or
lighting behavior before native preview.

## Source bindings and coordinates

The original reference package SHA-256 is
`1e3351f3dbe14b5def750b977a2b6df78b2a114b1ace68cf976dc82994ee4c04`.
All 13 supplied JAR variants have identical relevant loader classes. The
command verifies the original `bi`, `bu`, `ct`, `am`, `f`, `bk`, `af` and `da`
class hashes before applying their semantics, and retains them in every
manifest. Resource bytes still receive normal bounded parsing.

`bi` case 100 reads the header's second unsigned pair as the **starting cell**,
not a cell-size field. `bi` case 20 reads local model placements. `bu` resets
cloned instance translation/rotation/scale to identity. Native `bk.c(III)V`
case zero computes each rotation product with its individual fixed-point
`>> 12`. `af.a(IIII)V` temporarily adds the relative cell offset times 4096
in X/Z, draws, and restores the local translation.

The exported origin is the authored starting cell, with fixed 4096-unit X/Z
spacing and unchanged Y. `DhjTrackTransforms` preserves the native integer
sine table and product truncation. These bases are baked into positions and
normals so generic TRS decomposition cannot discard their small shear.
Every instance retains its exact 16-value row matrix, raw rotation/translation,
cell, source byte offset, binding index and flags. All authored placements are
included, including flagged or cullable entries.

`ct` constructs models with their same-stem MTRA when present. The snapshot
uses action zero at source frame zero and the corresponding dynamic pattern
mask. Complete action keys, bone records and opaque footers remain available.
The source-frame-to-time caller state is not inferred here.

The sky uses a distinct native constructor: `f` constructs `Figure` directly,
without an action table, and suppresses affine translation during drawing.
It therefore uses its static stored-bone pose even if a same-stem MTRA exists.
The separate sky GLB carries the common `neversoftSky` camera-centered tag and
its original texture binding. No world position is invented for it.

The native preview converts MBAC's clockwise fronts to the renderer's
counter-clockwise indices. The tutorial and `r_02` spawn positions each sit
90 units above their starting ramp in positive Y. The authored normals checked
in `r_02` face opposite the cross product of the stored index order, and both
sky meshes use that same order from inside. The native renderer derives flat
normals after conversion when a model does not supply normals. Windows
offscreen renders of `tut` and `r_02` show the course surface and its authored sky
after the winding correction.

## Portable materials and source preservation

Textures come directly from track bindings. Embedded PNG pixels use the
original indexed BMP palette; index zero is keyed only for primitives that
request it. Nearest/clamp sampling and raw UV/texture-size normalization follow
the proven default renderer path, without a vertex half-texel offset. Source
double-sided, lighting and blend flags remain in every polygon record. Native
lighting/specular and add/subtract equations retain the model exporter's
explicit portable-preview limitations.

The combined world document preserves authored normals without averaging
coincident positions. Models without normals use generated local face normals
transformed by the same native basis. Saved triangle counts are read back
from the GLB. Discarded coincident triangles retain source polygon, corner and
vertex indices; unexplained triangle loss rejects the output plan.

The manifest includes complete collision/auxiliary definitions and placements,
paths and navigation as metadata. The visual GLB contains the drawable model
bindings. Complete MBAC formats, patterns, UVs, bones and opaque footers are
preserved even for unplaced definitions. Model, action, texture, track, class
and output hashes make the snapshot reproducible. JSON uses source generation
with reflection disabled.

All outputs are checked against the complete input inventory before the first
write and use the transactional source-protection helper. Limits include four
MiB per resource, 32 MiB resources per track, 4,096 placements, two million
source/expanded vertices, a separate two-million-record aggregate transformed
source vertex/polygon work budget, 100,000 action keys and a 512 MiB complete
output plan. Hidden patterns still consume the complete source-work budget.
Parsing, placement conversion, preflight and output observe cancellation.

## Independent validation

Original-JAR reference scripts are under
`tools/research/mobile-later-j2me/`: `inspect_dhj_tracks.py`,
`inspect_dhj_transforms.py` and `build_dhj_scene_reference.py`. The last script
generates independent NumPy/OBJ references for all ten track indices. No game
executable runs. The references contain 188,906 submitted world triangles:

| Track | Placements | Submitted triangles |
|---|---:|---:|
| cn_01 | 100 | 19,014 |
| cn_02 | 105 | 19,061 |
| cn_03 | 97 | 19,481 |
| r_01 | 113 | 9,814 |
| r_02 | 120 | 15,481 |
| r_03 | 147 | 24,536 |
| sf_01 | 122 | 15,601 |
| sf_02 | 92 | 19,176 |
| sf_03 | 186 | 38,797 |
| tut | 36 | 7,945 |

`tools/research/mobile-native/make_dhj_scene_goldens.py` packages independent
OBJ positions/normals and all placement bindings for the corpus test. Position
tolerance is 0.02 original units: the largest world coordinate is 110,080,
where float32 spacing is 0.0078125, and the reference retains float64 pose
arithmetic. Normal tolerance remains 0.002. Synthetic tests distinguish local
and cell translation, a nonzero frame-zero action, shared resource caching,
static sky behavior, malformed resources, cancellation and whole-plan source
protection.

After building the production command, check actual saved scenes with:

```text
python tools/research/mobile-native/validate_dhj_scene_export.py output/mobile-dhj-scenes-smoke --run --json output/mobile-dhj-scenes-validation.json
```

The validator compares every raw track/model/action field and hash, authored
binding and matrix, saved triangle and winding, normalized UV, normal, embedded
texture pixel, sampler/material policy and explicit omitted index. It checks
the separate static sky independently. Production test and actual-export
results are recorded after coordinated validation.

The coordinated CLI/test build succeeded and all 60 focused DHJ/MIDI/P8/THAW
tests passed with no skips, including all seven scene tests. The production
CLI then exported and independently validated all ten scene/sky/JSON triplets.
Every one of the 1,118 placement bindings and all raw track/model/action fields
matched the original-JAR reference. The saved world scenes contain **188,773
triangles**, with all **133 omissions** independently identified as coincident
source corners. The separate skies contain **834 triangles**.

The actual report is `output/mobile-dhj-scenes-validation.json`. Maximum world
position error was **0.00390620 original units**, below the 0.02 float32
tolerance. Normalized UV error was zero; maximum normalized-normal error was
**0.0000001185**, below 0.002. Original BMP palette pixels, index-zero keying,
nearest/clamp samplers, flags, world matrices and camera-centered sky tags all
matched. The textured Great Wall overview was rendered from the saved GLB and
visually inspected at `output/mobile-dhj-scenes-smoke/cn_01/scene-contact.png`.
A closer saved-GLB inspection at `cn_01/scene-detail.png` shows the correctly
joined masonry, tower, foliage cutout and finish sign. The reproducible
`render_dhj_scene_detail.py` helper filters only the in-memory inspection view;
its sidecar lists the selected placements and the complete scene is unchanged.
