# Project 8 J2ME packed poses and clip records

The typed pose/clip/path reader and `p8-poses` command are implemented and validated across all 88 imported packages. The existing `p8-sprites` command exports body atlases, cropped cells and selection/anchor metadata. The reader preserves original phases, packed joint fields and interpolation selectors. The separate [selected-phase assembly route](mobile-p8-pose-rendering.md), `p8-pose-render`, now assembles a chosen native phase across all 88 packages; automatic path-clock playback remains separate.

## Typed extraction and independent validation

`p8-poses ORIGINAL.jar -o OUTPUT` writes `poses.json` and ten byte-identical original resources: the five pose/clip resources below plus the five level path resources at `base` through `base+4`. Every resource retains its original ID, full containing JAR-member path, absolute payload offset within that `res*.raw` member, encoded byte length and SHA-256. The source JAR and verified class/evaluator/controller hashes are also recorded.

The manifest includes all 25 joint definitions, each explicit angle/radial bit offset and width, all 309 packed frames and their hashes, raw joint codes, integer degrees and radial normalization, and unused padding bits. Mirrored joints retain references without invented explicit codes. Clip references retain native IDs and table offsets. Each clip preserves original keys, packed selector bytes, per-joint selector nibbles, source order, default duration, signed displacement, and explicit flags for nonmonotonic phases or unverified mode 1.

All five path tables retain ordered strips, raw record bytes, source section boundaries, resolved start/end milliseconds and coordinates, repeat count, X reflection, optional duration/start/position overrides, extra signed displacements, ragdoll-specific fields, intervals and event payloads. Existing scene metadata calls the same path clock `distance`; this export names it in milliseconds based on the traced native clock/controller. No gameplay transitions or replacement timestamps are inferred.

The parser limits each selected resource to 256 KiB, all ten retained resources to 2 MiB, candidate archives to 16 MiB, poses to 1,024, clip keys to 8,192, and aggregate path segment/interval/event records to 8,192. Exact 46-class profiles select resource bases and frame packing. All destination paths are checked for source aliases, and the complete bounded JSON is prepared before the first write. Parsing and output loops observe cancellation.

Source protection includes the original JAR and direct neighboring files, bounded to 4,096 files and 256 MiB. The shared output helper conservatively protects byte-identical copies as well as matching paths. Existing files in the original source directory therefore remain protected; repeated exports to a separate output directory are supported. A last-manifest collision with an unrelated neighboring original is checked before any resource output is written.

`p8_pose_reference.py --all` independently decodes every original frame using whole-frame integer shifts, preserves clip records from the separately checked census and compares path values through the prior independent scene reader. It writes compact per-package expected JSON under `output/mobile-p8-pose-reference/` and the aggregate report `output/mobile-p8-pose-reference.json`. All 88 references completed: 27,192 poses, 10,120 clips, 39,688 keys, 440 levels, 72,424 path segments and 17,336 events. Compact typed JSON is 1,797,435–1,803,353 bytes per package. The canonical all-package SHA-256 is `42c89baacad63f9310482afacc40594adbdd2ee7701422c7cbcd2d09980b9978`.

Tests pin complete typed data and resource routing/hashes, all three angle widths, cross-byte radial fields, mirrored joints, unused padding, original anomalous key order, selectors, default and overridden timing, repeat/reflection and compact signed displacement. Negative tests cover malformed references/boundaries, aggregate limits, cancellation and source-safe output with a final-manifest alias. Both P8 pose test classes passed with imported-corpus coverage enabled and no skips. The actual CLI sweep then passed all 88 packages: 880 byte-identical resources and 88 manifests, with every typed field, profile, hash, route and exact 11-file output set independently compared. Calls took 2.176–21.474 seconds under concurrent machine load. The report is `output/mobile-p8-pose-export-smoke.json`.

## Primary-source evidence and routing

Run `python tools/research/mobile-later-j2me/p8_pose_census.py > output/mobile-p8-pose-census.json`, followed by `python tools/research/mobile-later-j2me/p8_pose_source_audit.py > output/mobile-p8-pose-source-audit.json`. Both operate on original imported JAR bytes and static class-file instructions; no game code executes. They reuse the already verified P8 resource bases and package/class hashes from the body-cell census.

The source audit resolves each loader call and proves that its destination field is read by the selected `(IIZ)V` pose evaluator. All five resources are relative to the level-resource base:

| Relative ID | Contents | Bytes in each package |
| --- | --- | ---: |
| base−8 | 25 joint parent/mirror pairs | 50 |
| base−7 | Maximum joint lengths | 26 |
| base−4 | Packed pose frames | 8,652 / 9,579 / 11,124 |
| base−3 | Big-endian u16 clip-offset table | 230 |
| base−2 | Clip headers, keys and interpolation selectors | 6,720 |

Readable source representatives are `output/mobile-p8-individual-cfr/a.java` (loader lines 2213–2219; evaluator starts at 3199), `output/mobile-p8-pose-sixbit-cfr/a.java` (loader 2369–2375; frame strides 3409–3410), and `output/mobile-p8-cfr/a.java` (loader 2554–2560; eight-bit evaluator with inlined trigonometry). Static CFR output is evidence alongside the original bytecode, not a host-language implementation to execute unmodified.

The complete evaluator has four normalized instruction bodies. Normalization preserves arithmetic, local indices, branch/switch destinations and field alias relationships; it changes only obfuscated own-class names, equivalent integer-push encodings and resolved constant-pool indices. The three-package eight-bit group inlines arithmetic that the larger group calls through helpers; the dedicated helper audit below verified their equivalence for selected-phase assembly.

| Packages | Frame bytes / angle bits | Evaluator SHA-256 |
| ---: | --- | --- |
| 79 | 36 / 8 | `65689af2ba03de2a978e2c440b7d6cb3864ea6f3c4076893a7f5b6d6b1c254e6` |
| 3 | 36 / 8, inlined arithmetic | `3c3c0521ae327787fd0b452a929fc4b781d5e330878710e5a52b578f5dd5c1e0` |
| 4 | 31 / 6 | `918847cbdfea44c68faeb1e66794d5f6ede5ab8dd2a3d7fcd99ef9a8dd0cd0a3` |
| 2 | 28 / 5 | `52770d84819c4473044f08bd78c7aa73927b264760dcc554337a182a41ac1c18` |

All 88 package/class hashes, loader bytecode offsets, destination fields and complete normalized proof arrays are retained in the audit output. Future production routing should use those verified class profiles, rather than infer pose packing from arbitrary resource lengths.

## Joint and packed-frame grammar

Each hierarchy record is `(parent:s8, mirror:s8)`. Both references precede the current joint, with −1 marking absence. There is one root, joint zero. The mirrored joints are 6 `(parent=0, mirror=1)` and 13 `(parent=3, mirror=8)`; the other 23 joints have explicit angle and radial codes. Mirrored coordinates are `2 * parentPosition - mirrorPosition`.

The length stream stores the root maximum as a big-endian u16 (400), followed by one u8 per remaining joint. Mirrored joints still consume a length byte. An explicit joint's radial bit width is `floor(log2(maximumLength))`, computed in native code by repeatedly shifting until the value is at most one. The 23 radial widths total 103 bits, occupying 13 bytes per frame. Complete joint names are not established; export numeric joint IDs and original hierarchy references.

Each frame begins with 23 angle codes, followed at the next byte boundary by the radial stream. Codes are packed most-significant bit first. All packages contain 309 frames:

| Packages | Angle code width | Angle storage | Radial storage | Frame stride |
| ---: | ---: | ---: | ---: | ---: |
| 82 | 8 bits | 23 bytes | 13 bytes | 36 bytes |
| 4 | 6 bits | 18 bytes | 13 bytes | 31 bytes |
| 2 | 5 bits | 15 bytes | 13 bytes | 28 bytes |

For a width `w`, the native integer angle is `((code << (8-w)) * 360) >> 8`. The radial code is normalized with integer division `(code << 8) / ((1 << radialWidth) - 1)`. Multiplication by the maximum length and coordinate rounding occur at different stages in the polar and Cartesian interpolation branches, so a generic floating-point skeletal interpolator would change the authored result.

The six-bit packages begin `366521f37eba`, `6f473914b700`, `8e3c8207aef6`, `8e5f2e0cad92`; five-bit packages begin `04668905f46a` and `7e214ec584f9`. The audit retains their full identifiers. Four other resources are byte-identical across all 88 packages:

| Resource | SHA-256 |
| --- | --- |
| Hierarchy | `656059878b78baed60b822699c86365d5d19395346de4513743860b9b7afed75` |
| Maximum lengths | `498b69bff43692b69717bc862e1eccc066c2e8ae2c44cabc51d445d3b6f17a25` |
| Clip offsets | `7151f72042e9ca2533bc7ebd37c717aa7f665e79d5f9838e816f8f0400486d3a` |
| Clip records | `be745b3f8d4854e241305d6c556301bb281b2c549f7eaf6bcc2da8a4eac6a58e` |

## Clip grammar and unresolved phase behavior

The offset table has 115 distinct u16 offsets. Native animation IDs start at three, so table index `i` maps to ID `i+3`. Each clip begins with `flags:u8, storedKeyCount:u8, defaultDurationUnits50Ms:u8`, followed by signed X and Y displacement fields in units of ten world units. Their byte widths are `(flags >> 4) & 3` and `(flags >> 6) & 3`: all authored fields use zero, one or two bytes. Two-byte fields are big-endian s16; one-byte fields are s8. Preserve the original bytes alongside the decoded values.

The path controller, `c(int,int,int,int)` at line 2473 of the five-bit source and line 2806 of the inlined eight-bit source, resolves the default duration as `clipByte2 * 50 * repeatCount`. All authored defaults are 100–3,500 ms per repetition. Path flags select one to four repeats, an optional replacement duration, X reflection and extra displacement. The drawing caller computes an eight-fractional-bit phase from elapsed time, shifts it to the clip's 16-bit phase domain, and wraps when repeat count is greater than one. These defaults can be exported accurately without claiming that every path uses them unchanged. The static source audit retains the timing/motion controller as well as the pose evaluator.

The controller has two normalized source bodies: 74 packages use `611dd4bdcb23d434610ec55da4406e2db4678672126235c0e163aa1bf7c0634b`; 14 use `e7073dd5e47d00d5a681cb13525c0d0efacabbc4c9528d064b9b067c0db92ebc`. Their duration and signed displacement branches were checked in both source representatives.

Each key begins with `poseId:u16, phase:u16`. Non-final keys then carry 12 bytes of packed four-bit interpolation selectors. The low nibble of the clip flags selects its phase mode:

- Mode 0: wrap phase into `[0,65536)`, and interpolate the last key back to the first. Every stored key has its outgoing selector bytes.
- Mode 2: clamp phase to `[0,65535]`. The final key contains only its four-byte pose/phase pair, with no outgoing selectors.
- Mode 1: a source branch exists, but none of the imported clips uses it. Its reflected-phase expression needs separate verification before exposing playback.

There are 13 looping and 102 clamped clips per package, containing 451 stored keys. Their records close contiguously and exactly at byte 6,720. Across the catalog that is 27,192 poses, 10,120 clips and 39,688 keys. Every referenced pose ID is within the 309-frame range.

One authored clip is nonmonotonic in every package: native ID 28, resource byte offset 1,475, flags `0xA2`. Its five pose/phase pairs are `(71,0), (72,32767), (73,65535), (74,29125), (75,29125)`. It ends at offset 1,550. The source key search stops at the first phase greater than the requested phase. At its clamped endpoint, the duplicate final phases can lead to a zero interpolation denominator; whether that endpoint is reachable depends on callers. The reader must preserve these phases and order, explicitly report the anomaly, and never sort or repair the source. A future evaluator must reject an undefined selected interval unless source reachability establishes a narrower supported domain.

Each explicit joint consumes one selector nibble. Low three bits choose interpolation: 0/1/2 are polar linear/ease-in/ease-out; 3/4 hold the first/second endpoint; 5/6/7 interpolate Cartesian offsets linearly/ease-in/ease-out. Bit three selects the angle wrap branch for polar interpolation. The native phase fraction has eight fractional bits, and signed shifts/divisions must match Java integer behavior. Full body assembly then uses the existing 26 ordered component records, nearest metric selection, native approximate angle calculation and the exported cell anchors.

This census verifies resource closure, routing, record references and authored default durations/displacements. It does not establish runtime path/branch selection, clip labels, gameplay transitions, ragdoll simulation, exact assembled-pose pixels or the reachability of the anomalous endpoint. Those remain explicit follow-up work after typed extraction.

## Evaluated joint and body assembly follow-up

`p8_pose_joint_reference.py` is a read-only reference for the next renderer slice. It evaluates the original mode-0/2 key search, eight-fractional-bit interpolation, native sine/cosine approximation, mirrored joints and final X reflection. Signed division truncates toward zero and arithmetic explicitly wraps to Java int32 where applicable. It samples every authored key phase, increasing-interval midpoints and the endpoint in all three distinct pose streams. Each packing family produces 796 defined samples; the only undefined request is clip 28 at phase 65,535. This reference is independent of the typed C# parser and does not execute native classes.

| Angle packing | Defined sample JSON SHA-256 | Maximum absolute coordinate in Q8 |
| ---: | --- | ---: |
| 8 bits | `6d979a8eb42454c7361fd16d5a4f9b76d76f327bc5c223a746e1fe8dff372d35` | 112,191 |
| 5 bits | `361d8ecf32df95f9d4140c25739b76c0c9154aabd753686ab2515697391fb822` | 107,857 |
| 6 bits | `9c6989e82fb18594287c348fde24e218498b00e9284ad8ca44d0110c39b5c2f3` | 113,047 |

The report is `output/mobile-p8-joint-reference.json`; complete sampled coordinates are under `output/mobile-p8-joint-reference/`. These independent coordinate references are now compared by the selected-phase production tests. Native sprite pixels are verified separately through the component/cache reference below.

Two rounding details matter for a faithful implementation. Polar interpolation multiplies the interpolated radial normalization by the maximum length, shifts right eight, and then applies the integer trigonometric value with a right shift of two. Cartesian interpolation first computes each endpoint with `(trig * normalizedRadius * maximumLength) >> 10`; it shifts the signed endpoint difference right eight **before** multiplying by the phase fraction. Evaluating a stored pose through a generic linear transform would lose this branch-dependent precision. At an exact key phase, hold-first/hold-second selectors also remain active and must not be replaced by a direct pose lookup.

The body draw loop is `b(Graphics)` at lines 3449–3579 of the five-bit source. It visits the 26 component definitions in their authored order. The primary joint pair supplies an integer segment length and direction; optional pairs supply signed bend and extent metrics. Candidate atlas variants minimize the sum of squared differences in these three metrics. Native comparison is strict `<` with an initial threshold of 999,999, so ties keep the first variant and a component can be skipped. Direction uses the native integer square-root/angle approximation in sixteenths of a degree, then selects orientation `(angle16 * rotationCount + 2880) / 5760`, wrapping an exact `rotationCount` result to zero.

Screen placement uses the primary pair's midpoint, path position, camera position and handset projection; the cell's preserved rotation anchor is then applied. The all-class audit below covers the component-selection/projection loop and exact cached-sheet padding/compositing. In particular, the four cached-sheet packages can have opaque palette-zero padding, already retained by the body-cell exporter. Base cropped cells alone do not establish the pixels of that internal cache, so joint evaluation, component choice, placement and cache pixels have separate comparisons.

`p8_pose_body_source_audit.py` locates each component drawing method through the verified `base−6` lookup and `base−5` metric destination fields. Across all 88 packages and 46 class revisions, it records 19 complete normalized drawing bodies, including their viewport literals and distinct cache paths, in `output/mobile-p8-pose-body-source-audit.json`. This is an inventory of source differences, not an assertion that all 19 bodies already share one projection or raster implementation.

The follow-up audit now matches each entire projection/prelude pattern and substitutes the explicitly selected front plane. It retains every other instruction and remaps all branch destinations; all 88 produce the same component-selection hash, `381b0849d51d9e35c04e06c5913a825088f7e2d96fb8b0f3b84eef4a3900f068`. Of these, 84 use a conditional prelude and literal centers, two compile the front plane directly with literal centers, and two use `Displayable.getWidth/getHeight` for their centers (one conditional, one direct). Numerators are 64, 128, 176, 240 or 352; the front-plane denominator is 6,000 and rounding bias is 3,000. All 1,320 plane-one body groups are authored empty. This establishes body-component coverage without assigning pixels to unused groups or claiming the runtime alternate-plane branch is valid.

`p8_pose_body_reference.py` independently applies the selector to every defined joint sample with and without X reflection, and produces selected native-viewport crops at explicit player/camera origin zero. Its integer square root preserves the source's first nondecreasing Newton estimate: for example, input 3 returns 2, while input 10 returns 3. Replacing that loop with mathematical floor-square-root would change selection near thresholds. The cached-sheet path retains palette-zero padding and the source logical-height clip. Its only opaque-zero atlas in each of the four imported sheet-cache packages is part 14, a 2×2 cell whose four rotations add no padding. All 88 references completed: 140,096 samples, 3,642,496 component decisions, 3,184,000 selected draws and 528 native-viewport PNGs. The canonical per-package selection aggregate is `4a454b349bb93b37115425ec03e47144dc79185c6862cfb79486debad6edf60f`; the report is `output/mobile-p8-body-pose-reference.json`. A representative visible silhouette was inspected on an opaque background. The selected-phase production route now passes these comparisons, as recorded below.

`p8_pose_trig_audit.py` retains all trigonometric helper bodies: 85 packages share the compact pair and three use expanded quadrant arithmetic. An independent source review verified the expanded helpers as well as the inlined evaluator: the extra quadrant branches reduce to the same signed polynomial once their input range is applied. This closes the helper difference across all 46 exact class revisions without executing game code.

The selected-phase implementation subsequently passed all 43 focused tests without skips, including every reference component decision and all 528 native RGBA crops. Real CLI validation passed 101 exports across all 88 originals, comparing complete metadata, all thirteen resource routes/hashes and every pixel. The [assembly document](mobile-p8-pose-rendering.md) records those checks and the remaining clock/gameplay boundaries.
