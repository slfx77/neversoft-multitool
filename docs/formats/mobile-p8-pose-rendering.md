# Project 8 J2ME selected-phase body assembly

The selected-phase reader, evaluator, renderer and `p8-pose-render` command are implemented and validated across all 88 imported P8 packages through 46 exact `a.class` hashes. This route assembles one chosen native clip phase; the existing `p8-poses` command remains the complete typed pose/clip/path export, and `p8-sprites` remains the original atlas/cell export.

`p8-pose-render ORIGINAL.jar --clip 28 --phase 32767 -o OUTPUT` writes `pose.png` and `pose.json`. The default image has transparent content bounds at the original source scale. `--viewport` instead crops to the authored handset canvas. `--mirror` reflects evaluated joints before component selection. `--player-x`, `--player-y`, `--camera-x` and `--camera-y` are explicit source world coordinates, initially zero. Some camera-zero poses lie partly outside the handset canvas, so content bounds retain the complete sprite and record their original canvas X/Y origin.

The manifest retains the source JAR hash; all thirteen original pose, clip, level-path, body-lookup, metric and atlas resource hashes, containing member paths and absolute `res*.raw` payload offsets; exact class/evaluator/component/cache/trigonometry profile hashes; selected source keys and packed frames; joint definitions; body metadata; every ordered component decision; initial player/camera state; output bounds; and the decoded RGBA hash. Body cell file names identify assets exported by `p8-sprites`; this command's complete output set is the PNG and manifest.

`generate-actor-thumbnails ORIGINAL.jar -o OUTPUT --size 96` writes one transparent `rider.png` from clip 3 at phase 0. It also accepts an extracted install, its `a.class` file, a folder containing an original JAR, or a ZIP containing one original JAR. The portrait shows the game's gameplay silhouette.

In Models, open the original JAR, a ZIP containing it, or the extracted install and select the rider row. Choose a clip, keyframe, or phase and use **Mirror** to flip the pose. **Render PNG** saves the displayed pose with transparency.

## Source fidelity

The original mode-0/2 key search is retained, including authored key order. Mode 0 wraps integer phase into 0–65,535; mode 2 clamps. The source Q8 interpolation preserves all sixteen selector nibbles: polar/Cartesian linear, ease-in, ease-out, endpoint holds and the alternate polar angle-wrap branch. Java signed shifts, arithmetic overflow and division truncation are explicit. Cartesian endpoint differences shift right eight before phase multiplication. Mirrored hierarchy joints use `2 * parent - referencedJoint`, followed by optional global X reflection.

Mode 1 is rejected because no imported clip uses it and its phase expression remains unverified. Native clip 28's authored duplicate final phases produce a zero selected denominator at phase 65,535; that request rejects instead of sorting keys or inventing a replacement interval. The original anomaly remains available in the typed export.

The body loop visits all 26 component definitions in source order. Length, signed bend and extent metrics select the first variant whose squared error strictly improves on the native threshold 999,999. The source Newton loop returns its first nondecreasing estimate, so it is intentionally different from floor-square-root. The native angle approximation determines the original orientation cell and quarter-turn anchor.

Front projection uses the source numerator 64, 128, 176, 240 or 352, denominator 6,000 and bias 3,000. X uses `playerX - cameraX`; Y uses `cameraY - playerY` with screen-Y inversion. Centers are the authored half-width/half-height, including the two source forms that call `Displayable` for their dimensions. This is an explicitly selected state, without a gameplay clock, camera tracking, background or HUD.

The renderer preserves runtime rotation, cached rotations and cached-sheet behavior. Sheet columns keep palette-zero padding and the source logical-height clip. All 1,320 alternate-plane body groups in the imported corpus are empty. The original sprites are black silhouettes; transparent previews need a contrasting background to show them.

Every listed evaluator, component, trigonometric and cache helper is contained in the same gated `a.class`; the external drawing calls are standard MIDP/Nokia graphics APIs. No separately obfuscated engine class supplies the listed arithmetic or cache layout. The complete class hash also covers own-class callees beneath the named method hashes.

## Bounds and source preservation

The reader bounds candidate resource archives to 16 MiB and thirteen selected resources to 8 MiB, with the prior pose and body parser limits retained. Evaluation bounds selected inventories and joint coordinates. Player/camera state is limited to one million source world units per coordinate; body metric vectors are bounded to their safe native arithmetic domain. Output axes are at most 2,048 pixels, retained image pixels at most four megapixels, and raster work at most 67,108,864 pixel visits.

The complete render plan, rendered image, bounded 32 MiB JSON and both output alias checks are prepared before either file is installed. Original JAR and direct neighboring sources are protected, bounded to 4,096 files and 256 MiB. The shared conservative helper also protects byte-identical source copies. Cancellation is observed throughout resource parsing, selected-key/joint traversal, planning, raster rows, JSON writing and transactional installation.

## Independent reference and validation

`p8_pose_source_audit.py`, `p8_pose_trig_audit.py` and `p8_pose_body_source_audit.py` retain static source routing and normalized instruction proofs without executing game code. After matching the exact front-projection forms, all 88 component drawing methods share retained-body hash `381b0849d51d9e35c04e06c5913a825088f7e2d96fb8b0f3b84eef4a3900f068`. An independent peer review checked both compact and expanded trigonometric helper families and the staged C# evaluator.

`p8_pose_joint_reference.py` and `p8_pose_body_reference.py` produce 1,592 defined mirrored/unmirrored selections per package. Across all 88, the reference contains 140,096 samples, 3,642,496 component decisions, 3,184,000 selected draws and 528 native-viewport PNGs. Complete selection aggregate: `4a454b349bb93b37115425ec03e47144dc79185c6862cfb79486debad6edf60f`. Golden metadata is `tests/NeversoftMultitool.Tests/GoldenFiles/MobileP8PoseAssembly.json`; reports are `output/mobile-p8-joint-reference.json` and `output/mobile-p8-body-pose-reference.json`.

Synthetic checks cover every selector, native rounding and axis angles, signed projection with nonzero state, quarter-turn pixels, nearest-variant ties and drawing order, opaque cached-sheet padding, missing selected pixels, resource/source revisions, mode 1, clip 28's undefined endpoint, cancellation and final-manifest collisions that preserve existing images and neighboring originals. All 43 focused tests passed with no skips in 1m22.729s, including complete selection comparisons and all 528 reference RGBA crops. The CLI/test build passed with 23 warnings and zero errors; the Windows build passed with eight warnings and zero errors.

`p8_pose_render_export_smoke.py --dll CLI.dll --all` passed 101 real command invocations: one native-viewport render for every original package, plus thirteen content-bound renders covering every angle-width/cache/projection/center family with signed nonzero player and camera positions. Every selected key, joint, component decision, body field, source profile, original resource hash/route, output bound and RGBA byte matched the independent reference. The exact output set was 101 PNGs and 101 manifests. Calls took 2.050–9.728 seconds under concurrent load. The report is `output/mobile-p8-pose-render-export-smoke.json`; six representative native/content-bound silhouettes were visually inspected in `output/mobile-p8-pose-render-inspection.png`.
