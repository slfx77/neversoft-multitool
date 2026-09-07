# Proving Ground J2ME rider assets and selected animation

This work covers the rider omitted from the authored environment scene view. Original JARs are parsed and Java bytecode is inspected; the original programs are never executed. The `pg-body` command exports the verified assets and typed metadata. `pg-pose-render` assembles an explicit selected clip phase from the original body cells.

## Source and resource inventory

`pg_body_source_inventory.py` finds exactly one nine-resource body loader in each of the 76 supplied packages. There are 11 complete normalized loader bodies and 36 complete layer-four drawing branches before resolving factored evaluators and drawing helpers. Every route retains its original class hash, method, instruction offsets and full bytecode. The existing complete PG class-set identities remain the intended runtime gate; a class-name or resource-number match alone is insufficient.

Let `B` be the first hierarchy resource. The loader calls resources in order `B, B+1, B+3, B+2, B+4, B+5, B+6, B+7, B+8`:

| Resource | Meaning | Verified layout |
| --- | --- | --- |
| B | Joint hierarchy | 25 signed `(parent, mirroredJoint)` byte pairs. |
| B+1 | Maximum joint lengths | Big-endian unsigned word for each independent root; one unsigned byte otherwise. Two roots make 27 bytes. |
| B+2 | Component lookup | 24 big-endian word offsets, then 18 components: part, flags, direction pair, optional bend pair for bit 0, optional extent pair for bit 1. |
| B+3 | Sprite selection metrics | Twelve groups selected by even lookup offsets; signed count followed by seven-byte variants: rotation count, physical cell count, big-endian length, signed bend, unsigned extent, signed mirror flag. |
| B+4 | Packed poses | 23 explicit joints and two mirrored joints; 5-, 6- or 8-bit angles plus 102 radial bits. Frame strides are 28, 31 or 36 bytes. |
| B+5 | Clip offsets | Big-endian unsigned words; clip IDs start at zero. |
| B+6 | Clips | Fixed five-byte header: flags/mode, key count, signed duration in 50 ms units, signed little-endian speed coefficient. Keys contain pose ID, phase, and twelve packed selector bytes except the final nonlooping key. |
| B+7 | Packed atlases and cells | Per variant: four inclusive crop bytes per physical cell, big-endian encoded length, then the packed indexed image. Native cell stride is atlas width divided by physical cell count, rounded down. |
| B+8 | Draw order | Order count and component count, indexed component-order rows, then per-clip lists of `(keyIndex, orderIndex)` byte pairs. |

The 12-part/18-component body schema, two independent roots, seven-byte metrics, fixed clip header and zero-based clip IDs differ from Project 8. Rotation count must be preserved independently of physical cell count; it is not always four times the cell count. The odd lookup offsets are retained even though this loader selects the even entries only.

## Independent typed and image reference

`pg_body_census.py` checks the nine resource routes, every record boundary, every referenced pose and every inclusive crop, and decodes each image independently. It writes complete typed references to `output/mobile-pg-body-reference/<original-sha256>.json` and a compact census with original archive offsets and raw/typed hashes to `output/mobile-pg-body-census.json`.

All 76 originals close without missing atlases or trailing bytes:

| Item | Count |
| --- | ---: |
| 8-bit angles / 36-byte frames | 65 packages |
| 5-bit angles / 28-byte frames | 8 packages |
| 6-bit angles / 31-byte frames | 3 packages |
| Poses | 30,280 |
| Clips / clip references | 5,232 |
| Keys | 44,684 |
| Nonempty atlases | 2,432 |
| Physical cells | 12,076 |
| Atlas pixels | 4,006,574 |
| Cropped pixels | 1,838,445 |
| Variants with a nonzero mirror flag | 732 |

Seventy-two packages contain 401 poses and 69 clips; four contain 352 poses and 66 clips. These content families do not map one-to-one to platform API owners. All authored clips use mode zero or two. Every package has nonmonotonic authored key sequences, which must remain in source order. Normal-family offsets are 3,961, 5,831, 6,169 and 7,119; reduced-family offsets are 3,961, 5,262 and 6,212. These are not repaired or sorted into a new timeline.

## Selected state and integration boundary

The inspected `06fc12bb…` rider branch in `p.a(Graphics,int)` is at `output/mobile-pg-scene-research/06fc12bb/p.java:1400`. It first checks the rider-visible field, then computes `((clock-start)<<8)/(end-start)<<8` with Java signed integer arithmetic. It selects the current clip and mirror bit four. The renderer selects body order using fraction bit 128, interpolates joints, selects each component's closest metric variant and physical angular cell, then draws 18 components in the selected order. The native drawing paths include MIDP transformed regions, Nokia transforms and precomputed rotation caches; their complete source audit retains the exact class and helper identities described below.

For this representative, clip selection is `p.c(int,int)` at line 4201. Its base duration is the signed header byte multiplied by 50. The following signed little-endian coefficient adjusts duration using the original speed state (`ei[2]`) with Java shifts and integer overflow. Path position and mirror selection come from the authored graph node in `p.n(int)` at line 4193. A selected-pose interface should accept an explicit clip/phase/mirror and source position/camera first. A timed interface must also retain the speed state and exact start/end clock values; it must not silently treat the unadjusted duration as the complete gameplay clock.

`PgBodyFile` and `pg-body` export raw resources, typed joint/clip/order data, atlases and cells. The version-one `body.json` manifest includes complete class-profile and source-method provenance. Source identity, aggregate encoded/decoded limits, cancellation and output/source alias preflight apply before writing. Selected-pose evaluation and ordered composition reject undefined phase intervals and unaudited mode one explicitly. The authored action clock and graph integration are documented separately in [mobile-pg-animation.md](mobile-pg-animation.md).

## Integration validation

The CLI/test build passed with zero errors and 22 warnings; all 27 targeted checks passed without skips (8.658 seconds). These include the independent complete typed hashes for all 76 originals and synthetic tests for all three frame widths, both roots, signed PG header fields, nonmonotonic keys, native floor-division crops, shared pixel limits, malformed resources and destination preflight. The combined Windows build passed with zero errors and eight warnings.

`pg_body_cli_smoke.py` subsequently exported every original through the frozen application at `output/mobile-pg-body-smoke-bin/NeversoftMultitool.dll`. All 15,268 output files passed validation: 14,508 PNGs totaling 5,845,019 RGBA pixels; the nine exact resources per package; and all versioned manifests. Complete canonical typed JSON matched the independent reference, including 30,280 poses, 5,232 clips and 44,684 keys. All 152 adjacent original files retained their hashes. The report is `output/mobile-pg-body-cli-smoke/verification.json`.

The large `15ad…` part-seven atlas was visually inspected. Its magenta palette-zero pixels retain RGBA `(255,0,255,0)` and the skateboard ink remains opaque; an image viewer that ignores alpha can show magenta, but the exported PNG preserves source transparency.

## Selected-joint reference

`pg_pose_joint_reference.py` evaluates the source-selected key interval and component order using PG's own integer rounding. It contains four actual joint/clip data streams across the 76 originals and 9,786 valid reference samples, covering every clip at keys, midpoints, endpoints and wrapped boundaries in both mirror states. Each stream has the same undefined loop interval in clip 24 at phase 65,535; requested phase −1 wraps to the same value. These intervals are recorded as undefined, not replaced with a pose.

PG's math differs materially from P8: signed angle/radius products truncate toward zero at Q8 conversion; the trigonometric polynomial uses rounded intermediate shifts; polar coordinates add two before shifting by two; Cartesian endpoints add 512 before shifting by ten; and endpoint differences add 128 and shift by eight before multiplication by the interpolation fraction. The independent review against both monolithic and factored source representatives found no mismatch in these operations, source-order key search, fraction-bit order selection or mirrored hierarchy handling. Selected-pose rendering uses the complete original class gates and the ordered cell/raster comparison below.

`PgPoseEvaluator` and `PgPoseMath` now implement the selected-phase core. All 37 evaluator checks passed, including 189,504 selected samples across all 76 original packages and 304 deliberately rejected undefined intervals. The compact `MobilePgPoseJoints.json` golden hashes every selected key, fraction, component order, joint position and interpolation decision using the independent reference. The only initial synthetic expectation error concerned fraction 256: bit 128 is clear, so the selected component-order key stays at one. The expectation was corrected without changing the evaluator.

`pg_pose_evaluation_audit.py` retains eight complete evaluator templates and every reachable integer math helper, including original class hashes and branch targets. Normalization changes local identities and the encoding of signed `wide iinc` only; it preserves the actual increment, branches and arithmetic. The compact 5-/6-bit pairs differ at the verified frame stride, angle width and radial-start constants. The two framework profiles retain external math-class identities rather than assuming all helpers live beside the renderer.

## Ordered body composition reference

`pg_body_drawing_audit.py` retains complete component loops and reachable drawing helpers, including the two framework profiles' abstract-to-concrete draw dispatch. `pg_body_draw_bindings.py` proves both body projection expressions and the special component-five/eight foot offsets. These are body-specific bindings: a 208×208 canvas can use a body numerator of 176, and the four reduced body profiles use a zero foot offset instead of −25. The `5d86…`/`eb7c…` profiles add screen Y two for component ten and one for the other components. The `0d80…` source obtains its horizontal center from `Displayable.getWidth()/2`.

The original drawing paths comprise 50 MIDP transformed-region packages, five Nokia packages with preflipped cell caches, twelve packages with separate cached rotations, and nine packages with concatenated rotation sheets. All retain inclusive source crops, floor-division cell stride, independent rotation/cell counts, variant mirror flags and the unrotated logical cell halves used for the draw anchor. The concatenated sheets use palette-zero padding and clip to the logical cell height; their padding must not be inferred from an arbitrary visible pixel. All nine supplied sheet families use transparent palette zero.

`pg_pose_body_reference.py` generated 2,432 native viewport PNGs across all 76 originals: 43,776 ordered component decisions and 129,821,184 viewport pixels. It also generated 44,680 transformed/cache images totaling 7,229,640 pixels; each rotation was checked against separate procedural row/column equations. The report is `output/mobile-pg-body-pose-reference/reference-all.json`. Native views from `06fc…` and the larger `15ad…` handset were visually inspected.

The ordered-cell renderer now passes every native reference view and every cache orientation exactly. The combined selected/timed renderer build passed with zero errors and 24 warnings, and all 33 focused/corpus checks passed without skips (3.306 seconds). The compact golden retains complete ordered-decision hashes, world bounds and native RGBA hashes. Cache comparisons composite transparent pixels before hashing; source caches can retain magenta RGB beneath alpha zero, while a transparent output canvas retains zero RGB there.

`pg-pose-render original.jar --clip 7 --phase 32768 --mirror --viewport -o output` writes `pose.png` and a version-one `pose.json`. Omitting `--viewport` keeps the complete sprite bounds and records their original canvas X/Y. `--player-x`, `--player-y`, `--camera-x` and `--camera-y` take explicit source world coordinates. The manifest retains the original nine resource hashes/offsets, both selected source poses, clip/order/joint decisions, every body selection and exact class/method provenance. It does not simulate camera tracking, visibility, gameplay decisions, backdrop or HUD.

Plans own one validated RGBA snapshot per unique referenced physical cell. `RetainedCellPixels` and `RetainedCellBytes` include cells outside the selected viewport and count repeated draws once, allowing timed exports to enforce their aggregate memory limit. Source mutation after planning cannot change the rendered image. Source inventory, crop/cache dimensions, selected pixel memory, output dimensions, raster work and manifest bytes are bounded; cancellation is checked throughout. The CLI holds a bounded original read stream through publication, checks its hash against the parsed snapshot, preflights both destinations and pre-encodes both outputs before publishing either file.

The actual `pg_pose_render_cli_smoke.py` sweep passed all 76 originals through the frozen application at `output/mobile-pg-render-animation-smoke-bin/NeversoftMultitool.dll`. Three states per original produced 228 images and 228 manifests: 4,104 exact ordered component records and 4,257,187 exact RGBA pixels. The cases include both complete bounds and native viewport crops, reflection, and opposite signed player/camera states. Every selected joint decision, source pose/clip field, original resource hash/offset, drawing helper identity, retained-cell count and complete output inventory matched the independent reference. All 152 adjacent originals retained their hashes. The report is `output/mobile-pg-pose-render-cli-smoke/verification.json` (158.63 seconds). Actual full-bounds `15ad…`/clip zero, cached-sheet `10adc…`/clip 28, and the mirrored 352×416 handset view were visually inspected.
