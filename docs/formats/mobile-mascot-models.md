# Mascot Capsule model and source-frame pose export

`mascot-model <MBAC file or extracted directory> -o <output>` exports a static
GLB and a JSON source manifest for each model. Directory exports preserve the
input-relative folders. The parser accepts the supplied Downhill Jam MBAC v5
profiles described in [the resource research](mobile-mascot-capsule.md).

The default pattern mask is zero, which selects the unconditional pattern.
`--pattern-mask <integer>` additionally selects pattern `i` with bit `1 << i`;
the first conditional pattern uses numeric mask 2. The manifest retains every source
polygon and pattern, including those omitted by the selected mask.

`--action <MTRA path> --action-index 0 --frame 42.5` binds one action file to one
model and exports that explicit pose. The action and model must have exactly
matching bone counts. Frames use the MTRA's inclusive source-frame domain;
fractional values inspect the action evaluator's interpolation. The command
does not infer a playback rate or convert seconds into source frames. With an
action, `--pattern-mask` supplies the initial mask; authored dynamic-pattern
keys replace that mask at their source-frame boundaries.

One model may receive an explicit `--texture <BMP path>`. This does not infer a
game binding from filenames. The supplied texture profile is an uncompressed,
bottom-up, eight-bit indexed BMP with a forty-byte DIB header. Palette index
zero is transparent only for a material with the source colour-key flag.
Other palette entries remain opaque even when they duplicate index zero's RGB.

## Geometry and material policy

Positions retain the original model coordinate system. A bone owns a contiguous
vertex run and inherits its parent's transform. Stored affine basis components
are divided by 4096; stored translations remain unscaled. The native column
matrix composition is `parent × storedBone`; the equivalent System.Numerics row
composition is `storedBone × parent`. No action, track placement or camera
transform is inferred in the default static export. An explicit MTRA pose uses
`parent × storedBone × action`, equivalently `action × storedBone × parent`
for row vectors. The posed export applies the source's resolved pattern mask
and uses the same material, texture and normal policies.

The exporter preserves triangle winding and splits a source quad into
`(a,b,c)` and `(c,b,d)`. Geometry is grouped by selected pattern and material
flags. Source normals are transformed and normalized and bypass the generic
exporter's coincident-position smoothing; missing normals receive a geometric
face normal and the existing portable smoothing policy. The manifest retains all original normal
components regardless of the portable rendering policy.

For an explicit texture, raw integer pixel UVs are divided by the texture
dimensions. Sampling is nearest with clamp-to-edge. There is no half-pixel
offset at the vertices: the default native shader interpolates raw UVs before
selecting the containing pixel. See the inspected `Texture.java`, `tex.vsh`
and `tex.fsh` references recorded in the companion research.

Double-sided and palette-key flags are represented in glTF. Half blending uses
alpha 0.5. Additive and subtractive materials use ordinary alpha blending as a
portable preview; native Light/Effect3D, specular and destination-dependent
blend equations are not reproduced. Every raw material flag remains in JSON.
This command provides individual MTRA poses, without an animation timeline or
a composed track.

## Bounds and source preservation

`MascotCapsuleModel.Parse` validates a maximum four-MiB file before allocating
decoded arrays. It bounds header counts, pattern totals, compressed vertex
chunks, normal escape codes, polygon bit widths and indices, prior-parent bone
references, contiguous vertex runs, and exact section consumption before the
twenty-byte footer. Section padding bits and the opaque footer are retained
without an integrity or semantic claim. Cancellation is checked before and
during decoding.

The CLI plans every GLB and JSON output before writing any of them. It rejects
case-insensitive destination collisions and aliases of selected or adjacent
original sources through `SourceSafeOutputFile`, then uses transactional file
writes. Explicit textures are included in source protection. Source inventory,
file count, individual payload size and total planned output size are bounded.
Manifests use `Utf8JsonWriter` and work when reflection-based JSON serialization
is disabled in the production application.

Each manifest includes the source and GLB SHA-256, exact byte/bit offsets,
header formats, complete vertex/normal/polygon arrays, UVs, bone vertex ranges
and raw affines, every pattern/material flag, selected mask, padding and footer.
An explicit texture adds its original hash, dimensions and palette-key policy.
An explicit action adds its original hash, selected action/source frame,
initial mask, complete typed bone tracks and pattern keys, declared counts and
data-size field, offsets and opaque footer. Its carrier joins source-protection
preflight, including when it lives outside the model directory.
Submitted and saved triangle counts are separate. The generic writer omits
triangles with coincident transformed corners; the manifest lists their source
polygon, corner and vertex indices, and the CLI rejects any unexplained count
difference. Their complete original polygon records remain in the manifest.

## Independent validation

The original-byte parser and NumPy float64 pose reference are independent of
the C# implementation. Run:

```text
python tools/research/mobile-later-j2me/inspect_mascot_capsule.py
python tools/research/mobile-later-j2me/mascot_pose_reference.py
python tools/research/mobile-native/make_mbac_goldens.py
```

`MascotCapsuleModelCorpusTests` compares all 256 original models with a complete
raw-field fingerprint and every static vertex/normal. Position tolerance is
0.01 source units and normal tolerance is 0.002 before glTF normalization.
The synthetic parser tests cover truncation at every byte, bitstream overruns,
counts, index/material/normal codes, parent ordering, run coverage, opaque
padding/footer preservation, pattern selection and cancellation. Texture tests
distinguish duplicate RGB values from the actual keyed palette index. CLI tests
cover real GLB/JSON output, source aliases, a malformed later batch member and
an ambiguous batch texture binding.

After a production CLI export, run
`tools/research/mobile-native/validate_mascot_model_export.py <output> --json <report>`.
It compares every manifest field against the independently decoded original
JAR, all selected GLB triangles and winding against NumPy poses, exact UVs and
identity model nodes. An explicit-texture check additionally compares embedded
PNG pixels with the original BMP indices and verifies sampler settings. Normal
differences are reported separately to expose any generic GLB smoothing.

The first production smoke exported all 256 models: 35,326 original vertices,
37,740 original polygons and 45,352 saved default-pattern triangles. Independent
checks matched every raw manifest field, triangle order/winding and UV; maximum
position error against NumPy float64 was 0.00005884 source units. The 29 omitted
triangles, across eight models, all have coincident corners. The resulting
report is `output/mobile-mascot-static-validation.json`.

An explicit `tony.mbac` plus `skaters_and_decks.bmp` smoke independently verified
all 418 triangles, exact normalized UVs, embedded PNG palette pixels and nearest
clamp sampling. A Blender render was visually inspected at
`output/mobile-mascot-tony-smoke/tony-contact.png`; it depicts the stored static
pose with the caller-selected texture, without an MTRA action.

That first smoke exposed generic smoothing changes at 2,462 authored-normal
corners (144 in Tony). The narrow `PreserveVertexNormals` option and saved-count
reporting correction passed all four memory/disk round-trip cases. The corrected
production rerun again passed every raw-field, geometry, UV, material and
omitted-index check across all 256 models, with **zero changed authored-normal
corners**. Corrected reports are `output/mobile-mascot-static-preserved-validation.json`
and `output/mobile-mascot-tony-preserved-validation.json`; the corrected Tony
render was visually inspected at `output/mobile-mascot-tony-preserved/tony-contact.png`.
Models without source normals retain the existing portable preview smoothing.
The coordinated focused batch passed 113 tests with no skips; CLI and Windows
builds both completed successfully.

The explicit-pose slice adds synthetic checks for parent/action order,
fractional translations, source-frame pattern changes, mismatched bone counts,
frame bounds, cancellation, full action manifests and external action-source
aliases. Its corpus test compares all 56 independently sampled posed documents,
including every visible position, normalized source normal and pattern group.
The coordinated Mascot/DHJ batch passed all 52 tests with no skips; CLI and
Windows builds both completed successfully.

The actual CLI exported and independently validated **all 14 original MTRA
bindings at all 56 sampled poses**, including zero, fractional, middle and
inclusive endpoint frames. Every action field/key/footer, selected mask, saved
triangle, UV and authored normal matched the independent reference. Maximum
position error was 0.00294358 source units, within the unchanged 0.01 tolerance;
UV error and changed authored-normal corners were both zero. The report is
`output/mobile-mascot-poses-validation.json`, reproducible with
`tools/research/mobile-native/validate_mascot_pose_export.py`.
Tony's explicitly textured source-frame 487.5 pose was also rendered in Blender
and visually inspected at
`output/mobile-mascot-poses-smoke/tony-frame-487p5-contact.png`.

Those samples contain 12,096 submitted triangles and 11,136 saved triangles.
Every one of the 960 omissions is independently explained by coincident posed
corners: 24 are the recurring six source degenerates in `cn_estn_0201_`, and
936 occur in `sprx` as its authored scale tracks collapse faces. The `sprx`
zero and endpoint frames produce valid empty JSON-only GLBs; fractional/middle
samples retain the source faces that have expanded. Empty poses preserve the
complete source manifest and explicit omitted indices. They do not receive
invented drawable geometry. A dedicated CLI regression covers a fully collapsed
authored pose.

The [DHJ authored scene exporter](mobile-dhj-scenes.md) binds these model and
action readers to the original track texture tables and fixed-point world
placements, with separate static sky exports.
