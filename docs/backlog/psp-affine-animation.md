# Remix native affine animation fidelity

Updated 2026-09-05. **Partial: native-aware source-key playback implemented;
portable affine export and full cinematic runtime fidelity remain open.**
The authenticated CUT owner, camera/OBA, and runtime-neutral-bind paths are already implemented.
The remaining problem is not a missing fixed-axis correction or an unknown source rig.

## Proven discrepancy

`SkaRemixRawEndpointRuntimeTests` pins the shipped executable's fraction-zero/one branches,
interior NLERP, and direct quaternion-to-matrix consumer. Exact and held endpoints keep raw
Q components; interior interpolation normalizes the result. Non-unit endpoints can therefore
produce real scale/shear and a discontinuity relative to the normalized interior.

Peach Bam's chest frame-zero packet `0000D2D302` has squared Q length 4145/4096. Its raw matrix
stretches the perpendicular plane by 2.392578125%. Normalizing this one bone alone moves a real
weighted vertex approximately 0.394318378 native units. The test independently pins the exact
Peach CUT SKA/SKE/skin, matrix and positions; AU5's superficially similar SKE is not interchangeable.

`PspCutAnimationPlacement` still exports portable normalized Q/T with explicit unit scale. Its adaptive
SLERP bake and normalized-reference vertex tests do not measure or eliminate this discrepancy.
Denser unit-quaternion sampling cannot represent shear.

## Native-aware path

Authenticated Remix CUT imports additionally retain a version-1
`animation.extras.neversoftPspNativePose` descriptor. It contains raw conjugated Q/T,
original integer ticks, the segment window, exact emitted node indices and source parents,
body OBA, and the head's ordered neck chain/neutral inverse/dummy dependencies. Joint mapping
is carried through SceneBuilder by source slots, never recovered from names. Original
joint slots, weights, hierarchy and IBMs are unchanged.

`PspNativePoseAnimation` and the browser's `psp-native-pose.js` evaluate complete local
matrices before hierarchy and skin accumulation. Endpoints and final holds retain raw Q;
interiors use strict-negative-dot second-key sign alignment and scalar float32
`a + (b-a)*alpha` followed by normalization. Original XYZ/sign metadata preserves OBA's tiny
components and negative identity; compressed zero XYZ retains its separate positive-identity
shortcut. Native W reconstruction uses left-associated `1-x*x-y*y-z*z` arithmetic.

The explicitly named `remix_segment_float32` clock clamps local double time, rounds
`startTime+localTime` to float32, clamps it to the segment, then multiplies by 60f before
comparison with source integer ticks. Tick 63's rounded seconds can multiply back below 63;
neither seconds-based brackets nor epsilon endpoint snapping are equivalent. Compressed Q
and both OBA tracks select the last key before the first authored tick; compressed T selects
the first. Empty compressed Q is identity; empty T or OBA Q is rejected.

The actual CPU renderer uses these locals once per frame before joint accumulation. The
browser applies them after its ordinary mixer, including seeks, and restores matrix/TRS and
matrix-auto-update state when changing clips or unloading. Pause freezes the native pose.
Native clips frame from posed skinned bounds; their cached frustum culling is disabled during
native playback and restored on switch/unload, so actor-world motion cannot invalidate it.
Malformed browser metadata emits an explicit portable-fallback warning; CPU metadata errors
fail the render. Ordinary third-party glTF consumers use the labeled portable channels.

Blender manifests retain the descriptor with source bone-slot mapping and explicit skeleton
index. Saved actions retain it as data and label their FCurves
`portable_normalized_endpoint_approximation`; no executable frame handler is embedded and
native affine Blender playback is **not** claimed.
The existing Blender edit-bone gate also rejects non-rigid neutral binds: Voltraman's
`72d43c57` Megabeast owner fails at `bone_B8B1ED6E` (scale approximately 0.916692, 1, 0.916692),
before action creation. Its native-aware GLB remains valid. An affine Blender implementation
must handle both this bind representation and dynamic endpoints; payload retention does not
remove either limitation.

This is direct source-key evaluation, not proof of game-identical floating-point matrix
products, cinematic visibility/transitions, shared dynamic clock correction, or the alternate
compressed preexpanded cache (whose negative-dot branch is materially different). Those need
separate runtime evidence and remain open.

## Verification snapshot

The full targeted run passes 637 tests without failures/skips, including all 4,629 owned
clip constructions/evaluation samples (1,757 heads), retained source ticks for those clips,
and 689 physical OBA streams. The final focused rerun passes 65 tests (59 native-animation
and six video-probe cases), with no failures; its two omitted explicit corpus cases already
pass in the full run. Native coverage includes the final descriptor, CPU renderer, browser
lifecycle/bounds and raw provenance. The independent raw chest/weighted-vertex
witness now exercises the production native evaluator. Real exported body/head skinning is
checked through `GlbModelLoader.Load`, not only its test-only portable curve helper.

The broader regression exposed timing-sensitive PowerShell video-probe fixtures: a standalone
helper took 6.2 seconds to start, exceeding the old five-second readiness limit. Pipe-ordering
and early-close tests now have separate startup allowance; cancellation still must clean up
within six seconds after the ready signal, and stalled-tree tests exercise the unchanged
production ten-second deadline. All byte-count and recorded-parent/child exit assertions remain.
Earlier failed reports are retained alongside reruns, not treated as passing results.
The final default non-GBA rerun passes **4,735 tests**, with **1,127 explicit cases not run
and 24 skips**, zero failures (5,886 discovered). All six video-probe cases pass in both
the focused and default reruns. This default run is not a substitute for the explicit
637-test corpus gate above.

Browser/C# comparison samples two real descriptors at 11 times each, including native float
neighbors and a double local time. All 8,800 body matrix components agree exactly after
float32 serialization recovery; the maximum difference across 4,400 head components is
0.0000152587890625. Independent synthetic tests separately cover noncommuting neck/dummy
composition and non-rigid inverse-bind arithmetic.

Fresh CLI outputs contain 14 GLBs / 20,426 triangles / 184 native-aware clips (six head clips),
all Khronos-clean with no errors, warnings, infos or hints. Fourteen CPU stills render. A
headless Edge 152 run loads the GUI-deployed viewer assets with real GLTFLoader/WebGL, checks native
activation, posed framing, pause/seek, clip switching and unload for Peach body/head and
Megabeast, and captures six screenshots with zero JavaScript exceptions. This is not an
in-game appearance comparison or a Windows WebView2-host integration claim.

Five Voltraman Blender files reopen with all 140 actions' descriptors, source bone-slot mapping,
fake-user persistence, packed images and portable-fidelity labels intact. The sixth, Megabeast,
is the documented non-rigid-bind rejection above. CLI/test and Windows GUI builds succeed;
the deployed viewer, native module and Blender importer hashes match their source files.
The final deployed-asset browser rerun is retained in `browser-final-v2` (three models,
six screenshots, zero JavaScript exceptions); its owned browser exits after cleanup.
Evidence is retained under `TestOutput/psp-native-pose-1788619911717`.

## Representation boundary

Core glTF animation uses strictly increasing timestamps and STEP, LINEAR, or CUBICSPLINE
samplers. Rotation output is normalized, including after cubic evaluation. See the
[Khronos animation sampler contract](https://registry.khronos.org/glTF/specs/2.0/glTF-2.0.html#animation-sampler)
and [interpolation rules](https://registry.khronos.org/glTF/specs/2.0/glTF-2.0.html#interpolation).

Mathematical consequence: finite continuous/STEP transform chains cannot encode an isolated
value different from its immediately-right limit over arbitrary real playback times. Adjacent
float32 timestamp pulses are a clock-specific approximation, not an exact answer for the
application's double-time browser mixer. Native fraction arithmetic and its exact-zero/one
regions must be derived explicitly. Last-key affine holds are a distinct, representable case.

## Implementation sequence and remaining work

1. Implemented: preserve an authenticated, serializable native pose description alongside portable animation:
   raw Q/T, endpoint/clock rules, original joint slots, OBA and exact parent-neck dependencies.
   Evaluate full local matrices before any Q/T decomposition. This is validated data, not scripts.
2. Implemented for CPU/browser: integrate native evaluation into explicit seek/playback, clip switching, bind
   restoration, CPU rendering, and browser rendering before world/palette accumulation. Keep
   portable fallback and native-aware fidelity labeled separately.
3. Add exporter-owned transform helpers without adding source joint slots or changing source
   names, hierarchy metadata, weights or IBMs. Pointwise, row-vector SVD `A = U D V^T` can use
   retained joint rotation `U` and parent helper `D V^T T`. Signed scales make rotations proper;
   singular matrices need factorization support, not inverse-based rejection. Stable factors
   across repeated singular values require tests. This solves spatial affine representation,
   not the endpoint timing discontinuity.
4. Implement genuine cubic tangent storage/export and CPU sampling before using the existing
   `CubicSpline` enum: `ModelAnimationChannel` currently has no tangent fields and the GLB writer
   treats every non-STEP interpolation as linear. No current producer requests cubic.

For a sign-aligned raw pair `a,b` and normalized time `u`, normalized
`p(u) = ((1-u)/|a| + u/|b|) * ((1-u)*a + u*b)` follows raw NLERP exactly in real arithmetic.
It is quadratic with unit endpoints and can be expressed by cubic Hermite tangents. With
`delta = b-a`, `d = 1/|b| - 1/|a|`, and interval duration `dt`, the outgoing tangent is
`(d*a + delta/|a|)/dt`, and incoming tangent is `(d*b + delta/|b|)/dt`.
This is a possible interior-curve improvement, not bit-identical PSP arithmetic, a solution
for arbitrary composed head curves, or a repair for non-unit endpoints.

Required verification: exact keys, immediate native-float neighbors, intervening browser-double
times, singleton/empty Q and last holds; the raw chest/weighted-vertex witness; noncommuting
body/head/dummy transforms; unchanged source binding; degenerate affine factors; static restore;
clip-switch behavior; and independent GLB validation of every produced artifact.
