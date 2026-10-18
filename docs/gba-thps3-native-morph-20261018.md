# THPS3 GBA native rider morph preview

The existing GBA adapter now admits the original THPS3 rider document and sends
its prepared texture page and full morph clip directly to the existing Shared
native presenter. No intermediate GLB, new viewer, decoder, timer or Shared API
is introduced. Shared remains pinned to `9dc5490d`.

Admission requires the complete single mesh/node/clip shape, opaque unlit
materials and one prepared clamp-to-edge PNG page. Original corner order,
material values, sampler filtering, all targets, keys and weights are retained.
Unsupported source or rendering extensions keep the compatibility path. THPS2
admission and preview behavior remain covered by the unchanged regression cases.
The first part-list texture page is the parser's prepared appearance; this does
not reconstruct runtime-selected character equipment or outfits. Timing remains
the existing assumed 60 Hz linear policy, with that provenance explicit.

Release/Full portable/tests and Windows builds pass with 625 and 293 warnings,
zero errors and no changed-file findings. All 18 affected cases pass, including
eight new cases and existing real THPS2/THPS3 fixtures. Six source/PE/PDB
occurrences and test deployment match the final source. Five initial test-only
brace findings were repaired without changing runtime, case identities or
literal expectations; initial evidence remains preserved.

A real THPS3 ROM produced three 384-pixel native offscreen samples from clip 13,
keys 0, 11 and 22. All use one fixed camera: 243 triangles, 14 materials, one
prepared texture page, 23 morph targets and 23 keys. The actual images are
nonempty, distinct and visually inspected. Native work, compiler and normal
coordinator lease closed without intervention. No GUI was launched.

Evidence and the actual transparent PNGs are in canonical Shared
`TestOutput/nmt-gba-thps3-native-20261017`; `visual-review.html` presents them on a
checkerboard. `consumer-qualification.json`, `source-correspondence.json` and
`visual-probe/results-r1/receipt.json` bind the actual tested payloads. This is
native scene evidence, not animated GLB/Blender validation, verified game-clock
behavior, interactive GUI acceptance or archive/source-retirement coverage.
Those gates and platform/release readiness remain open.
