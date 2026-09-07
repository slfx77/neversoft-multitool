# Project 8 J2ME authored path-segment animation

`p8-animation` exports a selected authored path segment at explicit native path
milliseconds. It extends the verified [selected-phase body renderer](mobile-p8-pose-rendering.md)
with native timing, repetition, reflection and authored player placement. The
selected level, strip and segment remain explicit; gameplay branches are not
automatically chosen.

```text
NeversoftMultitool p8-animation original.jar --level 0 --strip 0 --segment 0 --milliseconds 0,1,800,1600 -o export/p8-animation
```

This writes ordered `frame_0000.png` files and `animation.json`. Times are
relative to the selected segment, nondecreasing, and include either endpoint.
Repeated requested times remain separate records. The manifest retains the
absolute path clock, original segment/clip fields, every original typed pose,
clip, path and body record, all thirteen resource hashes/routes, source class
profiles, and each full ordered body-render plan. Camera coordinates are explicit
`--camera-x`/`--camera-y` options, initially zero. Full sprite content bounds
preserve canvas X/Y origins; `--viewport` crops to the authored handset canvas.

## Source timing and placement

`p8_animation_source_audit.py` reads every original JAR and statically decodes
`a.class`. All 88 packages and 46 class revisions contain one equivalent complete
57-instruction guarded phase/evaluator/draw block. Its normalized SHA-256 is
`609a5a2f1e987d9111cb18cd0bea04f06f7b2b0904f5749cbe596f025ebc8896`.
Normalization preserves arithmetic, field alias relationships, branch identity
and the phase local; it only renames obfuscated own-class references and
equivalent constant/local encodings. Exact source offsets and field roles remain
in `output/mobile-p8-animation-source-audit.json`.

The draw caller computes:

```text
elapsed = D - segmentStart
unwrappedPhase = (((elapsed << 8) * repetitions) / duration) << 8
requestedPhase = repetitions == 1 ? unwrappedPhase : unwrappedPhase & 65535
```

These are Java signed int32 operations, including overflow and division toward
zero. The two separate shifts matter: the native clock quantizes phase before
the final shift, so direct floating-point division into a 16-bit phase changes
the authored pose. The selected evaluator then wraps mode 0 or clamps mode 2.
A single clamped endpoint receives 65,536 and clamps to 65,535; repeated clips
wrap their endpoint to zero. No fixed playback rate is introduced.

The controller resolves the default duration as the clip's duration byte times
50 milliseconds times repetition count. The optional path duration replaces
that total. Signed displacement, repetitions, X reflection, initial position,
extra displacement and duration/start overrides already close through the
complete [typed path reader](mobile-p8-poses-research.md).

The selected ordinary segment's native player position is:

```text
x = startX + (endX - startX) * elapsed / duration
y = startY + (endY - startY) * elapsed / duration
```

This also preserves signed int32 multiplication and truncation. Reflection is
already applied when the authored endpoint is resolved; the renderer separately
reflects the evaluated joints from the same original flag. All 88 variants have
the same normalized 30-instruction placement expression, SHA-256
`5e4e8a1f8db7bfb2c818df26768ee9bdd1bbab630363137705539fc3e09508bd`.
Sixty-five variants contain it in the main resolver; 23 use a helper. The
complete containing methods and their field identities are retained.

## Native clock and explicit state limits

An independent peer audit, `p8_run_clock_audit.py`, verifies every original
`run()` loop. Each computes `delta = (long)(int)(now - previous)`, advances
`previous` before filtering, and forwards the unscaled delta only when
`0 <= delta < 500`. State/input/pause guards can skip an admitted update.
Scheduling differs: 80 variants sleep 5 ms, two sleep 30 ms, three yield, one
has no pacing, one sleeps 100 ms, and one uses an adaptive sleep. Some set a
separate long-gap flag. These pacing differences do not define an animation FPS.
Exact opcode assertions and sleep-helper proof are retained in
`output/mobile-p8-run-clock-audit.json`.

The later gameplay updater can scale elapsed time, pause on events, increment
the path clock past a hold, skip timed records or jump elsewhere. The source
audit retains all 616 writes to `D`, two controller bodies, five resolver bodies,
39 gameplay updater bodies and twelve run-loop bodies. It does not treat those
different runtime paths as one inferred playback sequence. Exported samples
explicitly select the native path clock after those gameplay decisions.

Path kinds 0/1/2 remain complete typed source metadata. Hidden records, time skips
and ragdoll state are rejected as ordinary clip selections. Ragdoll integration
depends on previous joint/velocity state, so assigning it an authored clip would
invent an animation. Camera tracking, backdrop and HUD are also outside this
selected animation export.

Mode 1 has no authored imported clip and remains rejected. Native clip 28 retains
its original nonmonotonic/duplicate keys; at a selected normalized phase 65,535
the source interpolation denominator is zero. A timed export containing that
undefined request rejects the complete output plan before publishing any frame.
The tool does not sort keys or substitute a different phase.

## Bounds and original-source protection

The original carrier is limited to 16 MiB. A `FileShare.Read` handle is retained
from before parsing through publication; hashing observes cancellation between
bounded chunks and uses that held source. On Windows, other writers cannot
replace or modify the opened original while the export is active. Existing
pose/body parser bounds and exact class-profile gates also apply.

A selected history contains at most 4,096 samples, with an inclusive source
duration of at most 51,000 ms and absolute path time below four million ms.
Original player endpoints are bounded to one million world units per axis;
render requests retain the existing body-renderer bounds. Complete plans must
fit 16,777,216 retained RGBA pixels and 67,108,864 raster visits. The manifest is
bounded to 64 MiB, and test limits can only lower these ceilings.

All plans and aggregate budgets are checked before allocating the first image.
Every image and the manifest are prepared, and the entire output set is checked
for aliases against the JAR and bounded neighboring original files before the
first transactional installation. Undefined late poses, final-manifest aliases,
oversized sources and output-budget failures preserve earlier output files.
Parsing, hashing, sampling, planning, rasterization and publication observe
cancellation.

## Independent references and validation

`p8_animation_timeline_reference.py` uses NumPy vector int32 arithmetic, distinct
from the scalar production sampler. It checks every integer millisecond of all
1,107 ordinary segments in the eight unique level-path payloads: **824,807
states**, including endpoints. Canonical expected records contain elapsed and
absolute time, unwrapped/requested/normalized phase, player X/Y and reflection.
Every record contributes to an independently generated binary digest; selected
rows and complete segment fields remain directly comparable as JSON.

All 440 path locations across 88 packages are bound back to their original
payloads. Deduplication also asserts complete resolved level/strip/segment
equality and every referenced clip's binding, duration, mode, displacement, keys
and selectors. A matching path hash alone is insufficient. The 5,572,363-byte
golden `P8AnimationTimeline.json` has SHA-256
`8ce1861b2ff0746d4b870aa8e739a064d0a872c11cab13851553492ca06c887f`.

All 29 focused checks pass without skips, including the exhaustive corpus,
signed truncation/overflow, repeats, reflection, replacement durations, native
phase endpoints, bounded source snapshots, cancellation and late output failures.
The initial CLI/test build passes with zero errors. The independent timed sprite
reference covers 90 cases and 540 PNGs across all 88 packages, all eight paths,
repetitions 1–4, modes 0/2 and the duration-override branch. Actual command
verification is in progress using `p8_animation_export_reference.py`; the final
Windows integration check is coordinated with the next shared batch.
