# Mobile implementation checkpoint

The [authored-asset export target](mobile-parity.md) is verified for the supplied
valid official mobile corpus. Source constraints and explicit rendering policies
remain documented below. All comparisons use retained originals and independent
references; no game bytecode or native game executable was run.

## Verified implementation

- Project 8 selected pose composition: 43 tests and 101 actual exports pass.
  The independent reference covers 140,096 selections and 528 native images.
  All 88 packages have complete prerecorded-video resource accounting.
  See [pose rendering](mobile-p8-pose-rendering.md) and [video audit](mobile-p8-video-audit.md).
- Project 8 authored path animation: all 29 checks and 90 actual cases pass.
  Every integer-millisecond state of eight unique paths matches the independent
  reference: 824,807 states across 1,107 ordinary segments. All 440 resource
  locations have identical resolved path/clip semantics where deduplicated.
  All 540 actual timed PNGs, ordered body plans, native positions and full
  metadata match; all 88 original JARs are unchanged. See
  [authored animation](mobile-p8-animation.md).
- Zodiac rotations and signed frame anchors: 19 tests and twelve actual GLBs
  pass, including 164,667 independently evaluated triangle corners and UVs.
  See [native pose evidence](mobile-zodiac-model-poses.md).
- Zodiac full-outfit/board selection: 21 tests and all 232 actual exports pass.
  All 36 outfits, 190 boards and six alternate-body animated exports match
  original face masks, texture tables, posed corners, UVs and image bytes.
  There are 49,250 triangles, 242,796 checked corners and 1,379,472 retained frame
  headers. Static positions are exact; maximum animated residual is 7.6294e-6
  export units. See [outfit evidence](mobile-zodiac-outfits.md).
- `PgSceneData`: all eight tests pass, covering complete data/pixel hashes for
  76 packages, 900 areas and 61,839 placements. CLI/test and Windows builds pass.
- PG source loading and the first native views: all 76 actual typed exports and
  96 rendered views pass, retaining 6,367 original resource routes. An additional
  21 actual cached exports match all 420 generated terrain images exactly.
  The first views retain 4,638 source draw calls and 1,898,496 checked pixels;
  219 differences are confined to the declared direct-triangle edge policy.
- PG rendering is now enabled for all 76 audited originals. All 3,600 independent
  native views pass: 189,297 ordered calls and 193,932,960 pixels, including 984
  pixel-exact cached-terrain views. Direct-triangle differences are confined to
  the documented one-pixel edge policy. Actual CLI exports of all 900 areas also
  pass: 53,758 exact draw calls, 48,483,240 checked pixels and 420 exact generated
  images. All source resources, output inventories and adjacent originals match.
- PG typed body assets: all 27 checks pass, including full data/pixel hashes
  across 76 originals. The new `pg-body` command retains 30,280 poses, 5,232
  clips, 44,684 keys, 2,432 atlases and 12,076 physical cells. All 76 actual
  exports pass: 15,268 files, 14,508 PNGs and 5,845,019 pixels match independent
  references, including all typed data and retained resource bytes. All 152
  adjacent originals are unchanged. See [body data](mobile-pg-body.md).
- Zodiac native rail projection: all 6,417 points and eight actual scene-linked
  overlays pass independent integer, SVG and image comparisons. Existing native
  blocks, coverage masks, profiles and object records are unchanged. See
  [projection evidence](mobile-zodiac-projection.md).
- Zodiac authored actor scenes: all 12 checks and 65 actual command invocations
  pass. All 79 states and 460 PNGs match independent source/pixel references,
  including every one of 75 authored gameplay starts, native painter order,
  rigid-part rounding and literal occlusion lookahead bytes. All adjacent
  originals remain unchanged. See [actor scenes](mobile-zodiac-actor-scene.md).
- Zodiac update clock: all four core checks pass, covering 21,365 explicit
  state examples and 60,474 independently computed integer-update states for
  all 205 clips. All five native clock modes and the initial rider selection
  are preserved without inferred FPS. `zodiac-animation` passes all six command
  checks and 260 actual invocations: 256 valid exports and four complete-plan
  rejections. All 2,032 clock samples and 776,940 saved triangle corners, UVs
  and facet normals match exactly across 1,204 GLBs. Originals are unchanged.
  See [native clock](mobile-zodiac-animation-clock.md).
- PG joint evaluation: all 189,504 selected states across 76 originals match
  independent positions, interpolation decisions and component order. All 304
  source-undefined endpoint cases reject explicitly. The focused suite passes
  after correcting one synthetic fraction-bit order expectation.
- PG ordered body rendering: all 2,432 native viewport views, 129,821,184 pixels
  and 44,680 cached orientations match independent references across all 76
  originals. Selected-pose and authored-action commands have landed; the
  combined renderer/command suite passes all 33 checks without skips.
  All 228 actual selected-pose exports match 4,104 component decisions and
  4,257,187 pixels. All 77 actual timeline cases match 459 PNGs and complete
  clock, placement, source and render metadata across all 76 originals.
  Both sweeps preserve all 152 source/companion files. The Windows build passes
  with eight warnings and zero errors.
- `dhj-animation`: 20 targeted checks and 104 actual pose exports pass across
  all 13 ordinary model/action bindings. Those bindings are byte-identical in
  all 13 supplied packages. All 21,840 saved triangles and authored UV/normal
  corners match the reference within the documented position tolerance;
  48 coincident triangles are explicitly recorded as omitted. Original JARs and
  all 516 retained content files are unchanged. See [DHJ animation](mobile-dhj-animation.md).
- SMAF: the bounded parser, full scheduler, portable FM renderer, Audio-tab
  preview/export, generic `audio` and dedicated `smaf-render` are integrated.
  All 46 targeted checks and ten actual CLI exports pass. Five scores match
  5,063,058 stereo PCM frames including releases; complete metadata and all
  4,711 scheduled commands match independent sources. See [SMAF](mobile-smaf.md)
  and its explicit [portable FM numerical policy](mobile-smaf-fm.md).

The combined PG/Zodiac core suite passes all 25 checks without skips. All eleven
PG scene command checks also pass after correcting one handset fixture's cache-mode
expectation. The subsequent P8 timeline and PG body suites pass 29 and 27 checks.
The later Zodiac actor suite passes all 12 checks and its Windows build has
eight warnings and zero errors. The combined PG joint/Zodiac clock suite passes
40 checks, with its single corrected synthetic case passing on rerun. Latest
CLI/test builds have warnings and zero errors. The Zodiac animation command and
four PG reader checks pass together (10/10, no skips). The subsequent Windows
build including both clock cores and the animation command has eight warnings
and zero errors.

## Final native asset integration

PG body assets, selected joint evaluation, ordered rendering and authored
action timelines pass complete corpus and actual command comparisons across
all 76 originals. Zodiac actor scenes and clock-linked 3D exports are verified.
Its separate pedestrian bank now exports all 583 physical frames, 236 animation
records and 107 authored placements. All thirteen core and command checks pass.
The original-package sweep passes 242 invocations: 241 successful exports and
one expected whole-plan rejection, covering all 236 clips, 1,645 PNGs,
2,565,576 pixels, 29,747 tile decisions and 2,374 exact clock states. All three
adjacent originals remain unchanged. See [pedestrians](mobile-zodiac-pedestrians.md).

The auxiliary font audit verifies all nine N-Gage fonts through the existing
exporter: 285 glyphs and 199,168 full-atlas pixels match independent references.
The new `zodiac-fonts` command exports five fonts in all five authored text
palettes, eighteen icons, complete raw/decoded sources and native character
maps. All ten font core and command checks pass without skips. The actual
command comparison matches all 43 outputs, 26 atlases, 1,803 physical crops,
496,128 pixels and 463 complete source byte records. All three adjacent originals
remain unchanged. See [fonts and icons](mobile-zodiac-fonts.md).

The final native batches pass all 23 tests without skips: thirteen pedestrian
checks and ten font checks. Their net10 builds have warnings and zero errors.
The combined Windows build, including both commands, passes with eight warnings
and zero errors in 1:41.82 (`mobile-zodiac-pedestrians-fonts-windows-build.log`).

## Source limits and fidelity policies

The [PG source-profile audit](mobile-pg-scene-profiles.md) retains all 76 native
canvas/projection/cache bindings. Fifty-five packages draw point-chain triangles
directly; 21 generate cached indexed triangles. Independent cached references
cover 420 images and 136,961 pixels. Fresh selected-area caches require 14,896
nonempty images across 900 areas, including the one preload-all profile.
All 152 point chains occur in layer three. Alternate image slots 6-11 contain no
nonempty images, but their typed records remain preserved. Whole-renderer
source variations and production comparisons are complete. PG body animation
and authored path clocks are verified across all supplied variants, including
three packed angle widths, 30,280 poses and 44,684 keys.

DHJ animation export preserves distinct rider/prop tick clocks, divisor 32,
inclusive clip endpoints and loop overshoot discard. Independent native-state
fixtures and actual exports pass. [DHJ animation and video evidence](mobile-dhj-animation.md) records
the complete resource/API census and residual footer/MPEG qualifications.

The complete PG resource audit closes prerecorded-video applicability for the
supplied originals; see [source accounting](mobile-pg-animation.md#prerecorded-video-applicability).
The [independent asset audit](mobile-asset-audit-notes.md) distinguishes damaged
or absent source data from explicit rendering policy and desktop workflow
limits. Seven inconsistent THPS4 BOX files and two quarantined JARs remain
preserved; unavailable Underground 2 J2ME is not replaced with Level Pack.
