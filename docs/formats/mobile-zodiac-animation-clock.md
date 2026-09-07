# Zodiac animation clock and explicit native update timeline

This is a static-byte trace of the same audited ARM image as the
[native pose reader](mobile-zodiac-model-poses.md), SHA-256
`d5dfa574470175fb48d18cba5a0239ee919498694a1321536185512739f34dc7`.
It establishes source update units and all five clock-state branches. The
`zodiac-model --fps` option remains an explicit wall-clock export policy.
`ZodiacAnimationTimeline` samples the native update state without inferring FPS.
The `zodiac-animation` command exports those exact states and a static GLB for
each distinct selected physical frame.

Thumb constructor `0x7FA04` initializes the animation cursor at object `+0x14`
to zero, its step at `+0x18` to 128, and signed direction at `+0x26` to 1.
Update `0x7FBB4` uses an eight-fractional-bit cursor. Its ordinary advancing
states add `direction * step` and choose a stored tick using arithmetic shift
by eight. It applies the model's tick remap before calling the object's first
virtual method at `0x7FDC8–0x7FDD0`. The S3D subclass vtable `0x1876E8` points
that callback at `0x8ECE4`, which forwards the physical frame to `0x8F424`.

The rider's clip-selection caller at `0x18C20–0x18C4C` invokes selector
`0x7FDF8` through veneer `0xE480`, then resets step to 128 through `0x18480`.
Thus this path initially advances half a stored tick per update. That value is
state-dependent: `0x1923C` sets 157, `0x20C2C` sets 64, and other callers derive
the step dynamically. These are fixed-point steps per update, not FPS values.

Rider routines `0x60124` and `0x60164` call the animation update through veneer
`0xDEAC`. The surrounding scheduler at `0x51A20` chooses one or three iterations
according to a state byte, and calls those rider routines conditionally. These
updates need not coincide with display refreshes. The timeline takes explicit
update counts and a selected fixed step; gameplay selection, rate changes and
scheduler state are not simulated.

## Initial rider and native state transitions

The initialization call at `0x5F214–0x5F22C` selects clip 146 with start 0,
end −1 and turn −1. Caller `0x18AAC–0x18C4C` passes that clip index directly
to the native selector with mode 1 and resets the step to 128. The selector
uses the clip's literal four-byte table entry, replacing negative endpoints
with `tickCount − 1`. Its direction is +1, −1 or zero according to the ordered
endpoints. It starts at `start << 8` and immediately resolves the signed tick
remap. Clip 146 has first tick 7760 and 38 stored ticks; its initial physical
frame is **4128**. This does not change `zodiac-actor-scene`'s explicit frame
selection policy.

The switch at `0x7FBD8` contains signed halfword offsets. Its five exact target
addresses, after clearing the Thumb bit, establish these distinct rules:

| Mode | Target | Cursor behavior |
| --- | --- | --- |
| 0 | `0x7FDA2` | Hold the cursor; resolve the current frame |
| 1 | `0x7FBE2` | Add signed direction × step. At or beyond the directional endpoint, clamp if turn ≤ 0; otherwise swap end and turn and reverse, retaining fractional overshoot |
| 2 | `0x7FC5C` | Add signed direction × step. If integer tick ≥ clip count, reset the whole cursor to zero, discarding overshoot |
| 3 | `0x7FC86` | Add signed direction × step. Strictly beyond the directional endpoint, clamp, swap start/end and reverse |
| 4 | `0x7FCEC` | Derive the cursor from a separately supplied global counter and the retained counter-transition state |

All ordinary additions and products retain signed 32-bit wrap. Tick selection
uses arithmetic shift by eight, then adds the signed clip start before reading
the signed 16-bit remap. A native selection outside the retained remap/frame
pool is recorded as unavailable; it is not silently clamped to this clip.
An image or mesh command must reject the entire requested export if any sampled
physical frame is unavailable.

## Counter transition

Thumb setup `0x7FADC–0x7FB08` retains the current integer tick, requested target,
and global counter at ARM-relative `0x18DCB0`, then switches to mode 4. Its
direct division helper `0x6D99C` takes the denominator first and stores
`256 / step`. Ordinary wrappers `0x29A8` and `0x28E0` reverse their arguments
before calling that helper and return the signed quotient and remainder.

The update divides the wrapped counter delta **before** shifting left eight,
then applies the native remainder, reflection and branch-specific clamp. The
decreasing branch compares the remainder against the negative interval span;
the implementation preserves this asymmetric source behavior. A selected
counter equal to its origin can therefore clamp a decreasing interval to zero.
Zero-duration intervals and steps producing a zero divisor are rejected before
evaluation. Counter mode requires a literal counter at each requested sample;
update zero retains the initial cursor, and duplicate update indices require
identical counters.

The counter increments at `0x5CC8–0x5CE0` and `0x587F8–0x58810`; game-state
paths also reset it. It is not a proven wall-clock millisecond field.

## Independent reference and bounded reader

`tools/research/mobile-native/zodiac_animation_timeline_reference.py` retains
the exact native range hashes, initial selection, clip bytes and state samples.
Its independent mutable-state transcription is checked against a separate
closed-form forward-clamp solution for all **205 nonempty clips** in four
models, at five steps: 64, 128, 157, 256 and 513. Those checks cover **60,474
integer-update states**. Additional examples preserve all modes, reverse
direction, strict/equal endpoints, optional turns and counter transitions.
The two remaining models have no animation clips.

The production reader gates both the native PRC revision and exact model
payload, snapshots input data, and retains the complete raw remap and selected
clip bytes. Requests contain at most 4,096 samples within 65,536 native updates.
All four targeted core checks pass, including 21,365 retained state examples and
all 60,474 independent integer-update comparisons. The CLI/test build passes
with 24 warnings and zero errors. All six command tests also pass, including
late unavailable-frame rejection, protection of an adjacent original GLB,
counter transitions, non-rider diagnostic materials and valid empty geometry.

`tools/research/mobile-native/inspect_zodiac_animation_clock.py` reproduces the
bounded disassembly, code hashes and exact callback/veneer joins from the
original PRC. Its default report directory is
`output/mobile-zodiac-animation-clock`. No original executable is run.

## Command and saved geometry

```text
NeversoftMultitool zodiac-animation "Tony Hawk 4.prc" THSL.dat \
  --index 0 --clip 146 --updates 0,1,2,73,74,75 -o output/zodiac-initial-clock
NeversoftMultitool zodiac-animation "Tony Hawk 4.prc" THSL.dat \
  --index 0 --clip 146 --start 10 --counter-target 0 --counter-origin 100 \
  --updates 0,1,2 --counters 100,100,122 --outfit 29 --board 189 \
  -o output/zodiac-counter-clock
```

Model index, clip and nondecreasing update samples are explicit. Mode defaults
to 1 and step to 128; `--mode`, `--step`, `--start`, `--end` and `--turn`
retain the native selection arguments. A counter transition requires the
target, origin and one literal signed counter per sample. This is a selection
with a fixed step or explicit counter transition, not a scheduler simulation.

The output contains the original S3D payload, the selected rider texture page,
one `model_XX_frame_NNNNN.glb` per distinct physical frame, and
`zodiac-animation-manifest.json`. Ordered samples reference their saved frame.
The manifest retains all mutable clock fields, source selection arguments,
complete raw remap, four-byte clip and frame headers, source hashes and member
ranges, outfit/board bindings, selected faces and omitted face indices.

Each GLB applies the proven native Q30 rigid rotations and signed frame-anchor
subtraction, followed by the stated export conversion `2*(x,z,-y)`. Facet
normals are generated separately for each pose because S3D stores no normals.
This also avoids the animated `zodiac-model` export's base-pose normal policy.
The rider uses the explicit native outfit/board texture and face selection;
other models retain diagnostic materials until their texture bindings are
proven. An entirely collapsed pose is a valid empty GLB, with every omitted
source face recorded. No geometry or animation time is fabricated.

Both selected carriers are held while bounded snapshots are read. The exact
native/model/texture profiles gate interpretation. The command preflights every
destination against both source directories' adjacent originals, bounds source
work, materializes all GLBs and JSON within the output budget, then repeats the
whole-plan alias check before publishing any file. A single unavailable native
frame rejects the complete requested plan.

`tools/research/mobile-native/validate_zodiac_animation_export.py` independently
reads the original carrier bytes and checks complete native clock state, every
saved triangle corner/UV/facet normal, all selected face and appearance fields,
source headers, texture pixels and adjacent-original hashes. Its plan covers
all 205 nonempty clips, ordinary clock branches, optional turns, fractional
steps, signed counter wrap, repeated/sparse updates and both alternate outfits.

## Application validation

The command's CLI/test build passed with **24 warnings and zero errors**.
All **six command tests** passed without skips; the same focused run included
four passing PG reader tests. The frozen application at
`output/mobile-zodiac-animation-smoke-bin/NeversoftMultitool.dll` then passed
the independent verifier's **260 real CLI invocations**:

- **256 successful exports**, covering all 205 nonempty clips and the additional
  mode/turn/counter/appearance selections.
- **2,032 complete clock samples**, including four available native remap
  selections outside their selected clip; their status and source indices are
  preserved rather than normalized to a clip endpoint.
- **1,204 distinct-frame GLBs**, containing **258,980 triangles** and
  **776,940 saved triangle corners**. Positions, UVs and generated facet normals
  match the independent original-byte evaluator exactly; maximum position and
  normal errors are both zero. All **23 omitted source faces** match the
  independently evaluated degenerate-face rule.
- **1,080 embedded texture images** match original palette/page pixels exactly.
  Full selected-face, outfit/board, raw S3D, clip/remap/header and carrier/member
  metadata also match.
- **Four complete plans rejected** an unavailable later frame before creating
  any output directory. Three are reverse-loop selections of non-rider clips;
  the fourth deliberately takes a 256-tick reverse step outside the rider's
  full remap pool. All **three adjacent original files** retain their hashes.

The report is `output/mobile-zodiac-animation-smoke/validation.json`, with the
independent job/state plan and per-invocation logs alongside it. Actual sampled
poses contained no entirely empty GLB; that boundary is covered separately by
the synthetic command test.

`render_zodiac_animation.py` imports the saved GLBs into Blender for three
portable previews: the initial rider at physical frame 4128, the initial clip's
endpoint at frame 4165, and outfit 29/board 189 at frame 4128. All three were
rendered and visually inspected; the rider, rigid head/deck and alternate
appearance form coherent geometry. The PNGs are alongside the validation
report. Neutral viewer lighting and filtered texture sampling in these previews
are output policies, not native framebuffer comparisons.
