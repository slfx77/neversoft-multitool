# Proving Ground J2ME authored action timing

The next PG export selects an authored graph area/node, a speed stat from one
through five, and an ordered history of path-clock milliseconds. It retains
native action and clip timing, motion interpolation and reflection. Gameplay
input, branch selection, camera recovery and slow-motion state remain explicit
runtime inputs. This work parses originals and inspects static Java bytecode;
the games are never executed.

The source-bound graph reader and timeline core have landed. The CLI/test build
passed with zero errors and 24 warnings; all 37 focused core checks passed,
including the complete native graph and timing corpus. The timed sprite command
and selected-pose renderer have also landed. Their combined CLI/test build passed
with zero errors and 24 warnings; all 33 focused checks passed with no skips,
including the 15 timed-export tests. The complete actual CLI comparison passed.
The combined Windows build also passed with zero errors and eight warnings in
1:40.15, completing this integration check.

## Wall-clock transport

`tools/research/mobile-jamdat/pg_run_clock_audit.py` statically checks all 76
original `run()` methods and retains their complete bodies and exact instruction
slices in `output/mobile-pg-run-clock-audit.json`. Every caller computes
`long delta = (long)(int)(now - previous)` and updates `previous` before filtering.
It admits only `0 <= delta < 500` and forwards that delta unchanged as the first
long argument of `(JIJJ)V`. Additional state, input and pause guards can skip an
otherwise admitted update. Eleven variants also set a long-gap flag at 3,000 ms.

Pacing differs: 68 variants call `Thread.sleep(5)`, two sleep for 10 ms, one sleeps
for 100 ms, two yield, and three have no pacing call. These are scheduling hints,
not authored frame rates. Downstream action-clock holds and scaling are retained
by the separate controller audit; the export therefore requests explicit path
milliseconds instead of silently treating wall time as action time.

## Source-bound graph

`tools/research/mobile-jamdat/pg_animation_graph_reference.py` identifies exactly
one graph loader in every supplied PG package. Its literal resource call, class
hash, complete method, normalized method and member aliases are retained in
`output/mobile-pg-animation-graph-census.json`. There are three complete loader
bodies: 39 packages use 647 instructions, 35 use 656, and the two framework
packages use 657 with a separately factored unsigned-byte reader.

The representative `06fc12bb…` calls resource 178 from `p.R()`, beginning at
bytecode offset seven; static CFR source is
`output/mobile-pg-scene-research/06fc12bb/p.java:4043`. The `1768d8c6…` resource is
191, and the framework loader in `o.y()` selects 192. Resource numbers are
derived from those calls, not inferred from a filename or signature.

All counts and words below are big-endian. Counts are unsigned words. Original
record offsets, lengths and bytes remain attached to every typed record.

| Table | Native layout |
| --- | --- |
| Clip list | Count, then unsigned clip-ID bytes. IDs bind to the body clip-offset table. |
| Motion keys | Count, then unsigned phase word and signed X/Y words. |
| Actions | Count and variable records. First byte splits kind (low nibble) and flags (high nibble). Exact eight byte slots, two short slots and four integer slots are retained. |
| Indexed links | Count and unsigned bytes, expanded into native short slots. |
| Nodes | Count, then packed link/mirror word, signed X/Y words, unsigned action byte. Packed bits 0–9 are link start, 10–13 link count, 14–15 mirror code. Native reserved slots remain zero. |
| Graph areas | Count, then unsigned node-start word, node-count byte and scene byte. The native fourth integer remains zero. |
| Routes | Count and two unsigned words per record. The first selects an area start; the second word is retained without inventing a runtime consumer. |

Kinds 0, 1, 4, 5 and 6 contain signed byte clip-list start/count and a packed
motion word: low eleven bits are the key start; the upper five are key count.
Kinds 4/5 first contain a signed short, initialized to minus one for other
kinds. Flag 16 adds two unsigned timing words. Kind 2 contains two signed
32-bit words; kinds 4/5 also contain those words when their short is not minus
one. Kind 3 contains two unsigned target words which the native loader then
narrows to signed bytes; both original words and narrowed values are retained.
The native switch default consumes no extra payload.

The full-family payload SHA-256 is
`24764fe2462fca6493614f2e39cba0a7cee8a2787052d494a99f78a5655f5f73`:
90 clip IDs, 593 motion keys, 83 actions, 466 indexed links, 905 nodes, 13 areas
and five routes. The reduced-family payload SHA-256 is
`cacce59d39b819799cdda5f6be92b6f99df37423c08b9f16b2e9942e1b8adb8f`:
84 clip IDs, 517 keys, 80 actions, 308 links, 650 nodes, ten areas and four
routes. It contains three kind-seven default records; no node references them.

Across all 76 originals this closes 6,816 clip-list entries, 44,764 motion keys,
6,296 actions, 34,784 indexed links, 67,760 nodes, 976 graph areas and 376 routes.
Every node/action/link/route reference is checked. All graph bytes are consumed.
The extra graph areas include authored tutorial routing; their scene selectors
bind to the previously decoded 900 scene locations.

## Native duration and selected phase

`pg_animation_source_audit.py` retains every package's clip controller, cumulative
action-duration helper, node/action controllers, graph-advance function, selected
phase block and clock writes. The complete report is
`output/mobile-pg-animation-source-audit.json`. Four duration bodies differ by
member ownership, local slots, an overwritten temporary assignment and equivalent
Java `value << 6` versus `value * 64`. The seven graph-advance bodies retain their
control differences; they are not treated as interchangeable gameplay programs.

Let `units` be the signed clip-header byte, `coefficient` the signed little-endian
header word, and `speed` the explicit native stat. Arithmetic below wraps after
each Java int32 operation; right shifts are arithmetic.

```text
base = units * 50
factor = (coefficient * (speed - 1) << 6) >> 10
clipDuration = base + ((factor * base) >> 16)
clipStart = selected start clock
clipEnd = clipStart + clipDuration
requestedPhase = (((clock - clipStart) << 8) / (clipEnd - clipStart)) << 8
```

Mode zero wraps the requested phase to 16 bits; mode two clamps to 0…65535.
Division truncates toward zero. Mode one remains unsupported. No FPS is inferred
from the duration units, the update loop or device pacing.

The action's motion duration uses a different accumulation. For every clip in
the authored list, in order:

```text
actionDuration += base
actionDuration += (factor * actionDuration) >> 16
```

The adjustment applies to the running total. It is not the sum of individually
adjusted clip durations. They differ in 188 action/speed combinations across the
two payload families. Both durations must remain visible in exported metadata.

The graph-advance condition is strictly `clock > clipEnd`. Each invocation
advances at most one clip and uses the previous end as the next start. A large
clock jump can therefore leave the newly selected clip behind the current
clock; replacing the native conditional with a catch-up loop changes behavior.
The bounded export retains the entire supplied update history and rejects a
history that would require an unselected graph transition before publication.

Native gameplay can hold or scale the path clock, including camera-recovery
holds and the authored slow-motion interval. The audit records 216 writes to
that clock across the 76 packages. The proposed API accepts explicit path-clock
milliseconds; it does not claim that an arbitrary wall-clock delta reaches the
same state. The source defaults upgrade stats to one and the upgrade controls
bound them to five; the selected speed remains explicit.

## Motion and reflection

Node X/Y are signed words multiplied by ten. A nonzero mirror code selects
reflection bit four. For actions with motion keys:

```text
motionPhase = ((clock - actionStart) << 16) / actionDuration
```

The native ordered interval scan uses `phase >= left.phase && phase < right.phase`.
If no interval matches it retains the final key pair selected by that scan.
Positive phase spans interpolate each signed coordinate using int32 multiply
and division toward zero; a zero/nonpositive span selects the right coordinate.
The source order is preserved, including equal keys. Coordinates are multiplied
by ten before interpolation, as in the native expression.

Flag 32 divides the authored motion-key count into two equal tracks. At speed
greater than one it blends their computed coordinates with
`((5-speed)*ordinary + (speed-1)*fast) >> 2`. Reflection negates the resulting X
offset before adding it to node X; Y is added directly. Camera position and
visibility remain independently selected renderer state.

## Independent fixtures and staged integration

`pg_animation_timeline_reference.py` uses NumPy int32 vectors and an independent
ordered interval selection. It covers all 635 ordinary action/speed combinations
in both unique graph payloads, every integer millisecond through the final clip
endpoint: **1,343,234 states**. The fixture retains 3,820 selected records,
sparse histories, complete clip timing/header fields and all 1,555 unique node
positions/reflections. It asserts that equal graph payloads across all 76
locations also have identical complete resolved clip semantics.

The staged `MobilePgAnimationTimeline.json` is 4,535,210 bytes, SHA-256
`c000f5cefe514c9ae71c3e11b78b3adf65ed66a496da49367851296262482b03`.
Dense digests contain eleven explicit little-endian signed int32 fields per
millisecond; their schema is retained in the fixture. Selected field values
remain directly comparable JSON.

The selected-pose audit identifies clip 24 at normalized phase 65535 as an
undefined interpolation boundary. The native clock cannot reach that exact
phase: its final left shift makes every requested phase a multiple of 256, and
clip 24 uses mode zero, which preserves that quantization when wrapping. The
timed export therefore evaluates clip 24's real endpoints without repairing its
authored keys. An explicit phase request of 65535 remains invalid in the separate
selected-pose API.

`pg_animation_phase_reachability.py` independently checks every one of the
1,343,234 dense clock states against the original ordered clip keys. All 32,621
distinct clip/normalized-phase pairs across the two payload families have nonzero
selected denominators. The
complete interval ledger is retained in
`output/mobile-pg-animation-phase-reachability.json`.

## Timed sprites

The `pg-animation` command binds each timeline sample to the source-gated
PG pose renderer. For example, the full `06fc12bb…` original can select graph
area zero, node zero and speed one with:

```text
pg-animation original.jar --area 0 --node 0 --speed 1 --milliseconds 0,1,1575,3150 -o output
```

It emits numbered PNGs and `animation.json`, retaining the complete graph/body
metadata, source methods and resource hashes, exact update history, clip clocks,
world placement, reflection and ordered component decisions. Camera X/Y are
explicit options. Default output preserves full sprite bounds and their original
canvas origin; `--viewport` clips to the source handset dimensions.

The original stream remains open through parsing and publication, with a bounded
16 MiB source hash. All output aliases, render plans, cell snapshots, RGBA/PNG
encoding and manifest serialization are checked before the first publication.
Separate lower-only limits cap 4,096 updates, 16,777,216 output pixels,
16,777,216 retained cell pixels, 67,108,864 raster operations, 128 MiB encoded PNG
bytes and 64 MiB manifest bytes. Retained cells count even when viewport clipping
hides them. Cancellation is observed during preparation and publication.

`pg_animation_export_reference.py` has independently prepared **77 cases and
459 PNGs across all 76 originals**, covering both graph payloads, all five
ordinary action kinds and speed values, paired motion tracks, reflection, both
clip modes, one/two-clip actions and repeated update clocks. Every pose and
component decision is retained beside each reference PNG. The report is
`output/mobile-pg-animation-render-reference.json`; representative rendered
poses are in `output/mobile-pg-animation-contact.png`.

The actual `pg-animation` command passed all 77 cases and 459 PNGs using the
isolated production snapshot
`output/mobile-pg-render-animation-smoke-bin/NeversoftMultitool.dll`.
Every complete source profile, graph/body field, ordered clock history, motion,
reflection, joint/component decision, view/world bound and retained-cell count
matched the independent reference. Every decoded PNG size and RGBA hash matched.
All 152 original/adjacent files remained unchanged. The report is
`output/mobile-pg-animation-validation.json`; actual PNGs and manifests are in
`output/mobile-pg-animation-smoke/`. All 15 focused timed CLI tests also pass.

## Prerecorded-video applicability

`pg_video_resource_audit.py` closes every bundled and loose resource in all 76
originals. The report `output/mobile-pg-video-resource-audit.json` retains complete
source methods/field consumers for residual tables, all original entry hashes
and every media API call. Its size reflects retained static bytecode evidence;
it is a research artifact, not a runtime dependency.

The inventory covers 12,211 resources in 362 bundles. Previously decoded scene,
rider and graph roles cover the proprietary visual structures. The remaining
70 bitmap fonts have fully consumed glyph streams, palettes and character maps;
all 76 menu tables, 76 font registries, locale tables and gameplay integer/short
arrays are structurally consumed and linked to their native loaders/consumers.
The 76 loose browser-link tables are decoded as length-prefixed localized text,
with their optional per-language/shared URL rule retained. Localization tables,
routing tables, distribution metadata and loose images/audio also close.

The standard media roles are 4,344 bundled PNGs, 437 bundled MIDIs, five SMAF
scores and 20 OTA tone locations, plus 159 loose PNGs and 15 loose MIDIs. These
counts describe source locations; repeated content is not counted as a unique
performance. Separate image/audio validation covers their decoded content.

All 1,223 original classes have been inspected for media references. No
`VideoControl` or video MIME string occurs. Generic audio MIME lists, including
audio MPEG/SMAF alternatives, remain in the report without implying those
formats are present at every source location. Together with complete resource
role closure, the supplied PG collection has no prerecorded-video asset to
implement. This conclusion applies to these originals; it does not assert that
every historical or uncollected PG mobile edition lacked video.
