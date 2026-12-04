# Downhill Jam native animation clocks and media inventory

The existing [MTRA pose exporter](mobile-mascot-models.md) evaluates explicit
source frames. This note records the remaining caller timing evidence for a
bounded timeline exporter. No game code executes during this research.

Run `tools/research/mobile-jamdat/inspect_dhj_animation_calls.py` from the
repository root. It verifies original package SHA-256 and ZIP CRCs, decodes
class files, retains relevant instructions and references, and compares model,
action and track hashes with their complete independent typed readers. The
report is `output/mobile-dhj-animation-audit/source-inventory.json`.

## Source clock semantics

All thirteen imported packages have identical animation/clock classes:

| Class | SHA-256 |
| --- | --- |
| `ct` | `bdd966fcfeefe6e8ec754b87d89343c66d25d17146dfd1d0eef4a532b68a4074` |
| `x` | `8580a5dff735956a8b1ae205c449dacdae4b3bd417b5bf42bf715ca0c040bf0c` |
| `af` | `6802336e6c22da8c2c03ae4bda54add8a4377838d07e63f0a2639d5cc0aaa8b5` |
| `bf` | `721a37cbac20b51adabc6db77cda41a2697eebd8786d9ef423918f19661ffa39` |
| `al` | `8d278c60ff7e3e2a23bea11c46486d629410d89661abffc5a2276f0378ad3826` |
| `az` | `9efc514e7aa29597d1ff324698b0824acfa771aa4f2421e0023d86a783a42dfb` |
| `i` | `aeda7f2b0f4023d7ef37780fa4b413b0f2c926e9433cc83224390249b0456d46` |

The authoritative `javap -p -c -s` listing for all 109 classes in reference
package `1e3351f3dbe14b5def750b977a2b6df78b2a114b1ace68cf976dc82994ee4c04`
is retained at `output/mobile-dhj-animation-audit/all.javap.txt`. CFR output
under `output/mobile-dhj-cfr` is useful for navigation but loses some initializers
and confuses identically named fields of different types.

Both `x` constructors set byte field `a:B` to **32** at bytecode offset 7.
This initializer is missing from the CFR rendering. The all-class audit finds
no other writes to that field. `ct.a(J)V` reads it at offsets 35 and 84.

An active `ct` instance initializes its clock origin from the first update if
the origin equals −1, then computes:

```text
frame = clipStart + int((suppliedClock - origin) / 32)
```

The division is Java signed integer division; the long quotient narrows to int.
`ct.a()V` supplies `frame << 16` to `Figure.setPosture(actionTable, 0, frame)`.
The supplied clock is not directly wall-clock milliseconds. Relevant callers:

| Caller | Clock supplied |
| --- | --- |
| `af.a(IIII)V` offset 241 | `30 * z.a:J` for a visited track prop |
| `bf.a(I)V` offset 138 | `80 * z.a:J` for a rider |
| `az.b()V` offset 909 | `80 * z.a:J` in an additional rider update branch |
| `af.b()V` through `i.a(J)V` | `30 * z.a:J` for that render queue |

`z.a:J` is the simulation tick counter. Tutorial `al.b()V` accumulates elapsed
time, caps the accumulator at 200 and steps while it is **greater than 40**.
Race `az.b()V` uses cap 225 and threshold **greater than 45**. Both subtract
their fixed step and increment the counter per update. Catch-up limits,
pausing and render visibility are runtime behavior, so the animation asset
timeline should retain the tick clock and caller identity explicitly.

The endpoint is inclusive. Only `frame > clipEnd` finishes a range. Mode 2
sets frame back to the range start and resets origin to the current supplied
clock, discarding overshoot. Other modes clamp to the range end, deactivate
the animation and reset origin to −1. This differs from modulo sampling.
For a range 0–6, rider updates at clock 0/80/160/240 produce frames 0/2/5/0;
the unvisited endpoint is not inserted. Prop updates at clock increments of 30
produce 0/0/1/2/3/4/5/6/0.

Range selection independently bounds each endpoint against the available action
frame count; its immediate current-frame clamp uses the raw supplied endpoints.
Mode selection resets origin and activates only if the action has frames.
Stopping freezes the existing frame. Clones copy the range/mode/origin/active
state, while their current frame starts at zero. These state details matter if
the exporter later supports sequences of caller operations.

The fourteen MTRA frame endpoints are 6, 15, 20, 29, 40, 975, 1005, 1050 and
1065. Rider tables have different lengths: Tony 975, Ammon 1005, Gunnar 1050,
Kyla/Mackenzie 1065. Thirty distinct constant caller range pairs are retained,
plus dynamic endpoint calls. A range appearing in one character branch must
not be assigned indiscriminately to every rider.

`dhj_animation_clock_reference.py` is an independent small state reference.
Its six fixtures assert 36 frame/origin/active snapshots, including a first
nonzero clock, inclusive endpoint, one-shot hold, repeated prop frames, skipped
rider frames and discarded large-update overshoot. The fixture artifact is
`output/mobile-dhj-animation-audit/clock-fixtures.json`.

The `dhj-animation` command accepts an explicit bounded sequence of
source ticks, caller and native range/mode, then uses the verified MTRA evaluator
for each selected frame. It retains repeated updates as separate numbered GLB
files and records the full clock/origin/active history in `animation.json`.
The caller is selected by the user, not inferred from the model name. Source
class revisions, original MBAC/MTRA/BMP bytes, exact typed source fields, pattern
masks and any coincident triangles omitted by the GLB writer remain auditable.
Output preflight covers the complete plan before the first file is written.

For example, this selects a rider clip and an ordered simulation-tick history;
`Contents` is the extracted imported package directory:

```text
NeversoftMultitool dhj-animation Contents --model data/3d/misc/tony.mbac --caller rider --ticks 0,1,2,13,14 --first 31 --last 60 --texture data/3d/misc/skaters_and_decks.bmp -o export/tony-animation
```

`prepare_dhj_animation_goldens.py` independently combines the source-clock state
reference with the existing NumPy MTRA evaluator for all thirteen ordinary
animated model/action bindings. Its 104 ordered updates contain 44 distinct
poses, including loop boundaries for all five rider and eight prop tables.
`DhjAnimationPoses.json` preserves every parsed source field, clock state and
posed vertex/normal; SHA-256 is
`c9647037f2313d937c85e946a37f9702c561a178ee137bae83b55f72f8beb01d`.
`validate_dhj_animation_export.py` compares actual CLI output
against this reference, including saved geometry, winding, UVs, authored normals,
materials and decoded texture pixels. All twenty focused tests pass, and the CLI
and final Windows builds complete with zero errors (22 and 4 warnings,
respectively). Actual export validation passes for all 104
selected poses: 21,840 saved triangles, 48 explicitly recorded coincident
omissions, maximum position error 0.002944 source units, exact UVs and no changed
authored-normal corners. Full model/action/timeline metadata and original source
bytes also match. The report is `output/mobile-dhj-animation-validation.json`.

All thirteen ordinary model/action pairs and seven timing classes are identical
across all thirteen supplied packages. The verifier retains all 169 variant
member/hash bindings and confirms the thirteen original JAR hashes and 516
reference `Contents` files are unchanged. This establishes the variant mapping
without treating duplicate byte-identical exports as additional unique assets.

Full gameplay state, camera culling, first-visible activation and clip-selection
transitions remain runtime limits. `misc/sprx.mtra` is deliberately excluded from
these thirteen ordinary timelines: its tutorial/race callers supply constant
clocks 40/45, so assigning the prop or rider tick clock would invent behavior.
Its source frames remain available through the existing explicit-frame MTRA
pose exporter.

## Editable rider rig

The internal rider document retains the authored point identities, one joint
per point, and the original MBAC affine transform for each of the 28 joints.
Each affine node parents the independently editable MTRA transform channels.
Those channels hold one pose per integer source frame. Exact repeated keys
are omitted and the final endpoint is retained. Select the tutorial or race
clock explicitly. The corresponding source-frame intervals are 16 ms and
18 ms. The gameplay tick history, including skipped frames and loop resets,
still uses `DhjAnimationTimeline`.

The original-data regression compares all five rigs at the existing
independent pose samples for both clocks, including the hold between keys.
It checks deformed positions and source forward-transformed normals.
The normal comparison uses the source joint matrix directly. Independent
GLB readback measures inverse-transpose transport against the original
MBAC forward normal rule. The Models tab and the default named mesh
export use the static rider document.

For animated GLB, select the original rider ID and simulation loop.

```text
NeversoftMultitool mesh skater <original-jar-or-install> tony --dhj-animation-loop race -o <output-directory>
```

This writes one STEP animation in `tony-race.glb`. The tutorial clock writes
`tony-tutorial.glb`. The GLB contains the original mesh, embedded atlas and skin
with editable joint transform tracks. The source point identities remain in
the internal model.

Choose `--format blend` to write `tony-race.blend` with editable pose-bone actions.
Choose `--format both` to write each format from the internal rig. Blender can be
selected with `--blender-helper <path>`. Blender export requires the direct-action
writer and a completed saved-file comparison of positions and corner normal
directions for every action. The writer tries equivalent factorizations to meet
its playback bounds. If the full comparison finds a deviation above the bound,
the export is published as Degraded and the command reports the measured worst
sample, including its action, time and vertex or corner. An incomplete comparison
or a canceled export leaves any previous output in place.

## Prerecorded-video applicability

All **6,691 original file records** at thirteen package locations are accounted
for, including **1,419 class files** and **1,170 animation/clock call sites**:

| Resource schema | Locations |
| --- | ---: |
| MBAC models | 3,328 |
| MTRA actions | 182 |
| Complete typed tracks | 130 |
| PNG images | 1,287 |
| Indexed BMP textures | 65 |
| AMR audio | 204 |
| Standard MIDI | 36 |
| Known recovered MPEG audio carrier | 1 |
| Java class files | 1,419 |
| 122-entry language tables | 13 |
| JAR manifests / timestamp text | 26 |

Model/action and track payloads match the complete independent typed corpus;
they provide geometry, bone keys, materials, navigation and placements rather
than an unresolved media bundle. Every language table ends exactly after 122
length-prefixed string records, matching `ao`'s `readUTF` loop. Standard images
and audio use the existing independently verified decoder paths.

All media API calls are retained in the report. Their MIME strings are
`audio/amr`, `audio/midi` or `audio/mpeg`; no `VideoControl`, `video/`, capture
or RTSP path is present. The only `ac` media implementation difference replaces
AMR/MIDI playback with the known MPEG track. This closes prerecorded-video
applicability for these supplied DHJ variants: no authored video stream or
video-consuming resource path remains in their inventory.

The twenty-byte MBAC/MTRA footers remain opaque and preserved. The known MPEG
carrier retains its 93-byte incomplete leading fragment and 3,974 trailing zero
bytes; its 1,650 complete frames occupy `[93,237693)` and have an exact PCM
reference in [mobile-audio.md](mobile-audio.md). Neither exception is relabeled
as decoded video. This is an inventory and source-use conclusion for the
thirteen supplied packages, not a claim about unrecovered platform variants.
