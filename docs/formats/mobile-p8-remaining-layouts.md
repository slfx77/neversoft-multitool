# Project 8 reduced resource layouts

The 21 packages outside the original 67-package scene family contain the same five-level traversal and object-record grammar, with fewer placement layers and different image indirection. A complete static census separates **four packed/direct-triangle packages**, **six packed/cached-slope packages**, and **eleven individual-image/cached-slope packages**. All twenty-one reduced layouts are implemented in `p8-scene`, using separate direct-triangle and cached-slope paths plus the source-proven image indirection for each class profile. Body-part poses remain a separate task.

This note concerns original J2ME resources and static Java bytecode. No game classes were executed. The source is the imported `original.jar` in `Sample/Builds/Tony Hawk's Project 8 (J2ME - Variants)/Variants/<package SHA-256>/`. `p8_remaining_layout_census.py` reads the catalog, validates each resource archive and emits full package/class identities, every resource's bundle/absolute offset/length/hash, typed scene hashes, viewport constants, missing-image mechanisms and procedural-tile hashes. Reproduce it from the repository root:

```powershell
python tools/research/mobile-later-j2me/p8_remaining_layout_census.py > output/mobile-p8-remaining-layout-census.json
```

The independent typed parser is `p8_scene_reference.py`. It reads either layout directly and retains coordinates, flags, path endpoints, interval fields, event bytes, logical-image provenance and RGBA hashes. The 21 sorted `package<TAB>typedSha256` rows, joined with LF and no trailing LF, hash to `8a0f20850e2a5e862bb22c5451b3e96bc557771f57d54eadc1b7c0732c17a956`.

## Census and routing

| Profile | Packages | Levels | Placements | Logical slots | Populated images | Decoded pixels | Generated slope tiles |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Packed, direct triangle | 4 | 20 | 1,036 | 736 | 296 | 169,156 | 0 |
| Packed, cached slope | 6 | 30 | 1,554 | 1,104 | 444 | 1,620,834 | 18 |
| Individual images, cached slope | 11 | 55 | 2,849 | 1,089 | 330 | 346,541 | 33 |
| Total | 21 | 105 | 5,439 | 2,929 | 1,070 | 2,136,531 | 51 |

Every package has 17 traversal strips, 823 segments, 197 events, no interval records and 259 placed objects. Reduced packages explicitly omit layer-zero placement resources. Their alternate slots contain no populated images; preserving their empty records does not supply a second authored visual plane.

The direct-triangle packages are:

| Package SHA-256 | Base | Viewport | Canvas class |
| --- | ---: | --- | --- |
| `2fc6eb3516d45087f7c08263b21b2c6b2f6c158d710b5cb1cd9ae1773e5808ee` | 68 | 128 × 116 | A |
| `dc9b18294011fcc3fa27059e1bbdd143f93e5f5213dcaff99bd54d7289e7aa38` | 68 | 128 × 116 | A |
| `7873d363138bf2988eb26336ea0818b37f89e50b3af7725ca45f9e947cee203a` | 73 | 128 × 149 | B |
| `a42fd8dfd4ea73a14c96ca88f2f51d4aa9b4da3bac0e51517cecb69f8c82e729` | 73 | 128 × 149 | B |

Class A SHA-256 is `3db601de0e64d9724f457639ead4415e4d2743785d0ca8dfc68b9f8f22efc81a`; class B is `b6b1a5afe99793d31fde34e7d45bd735807ade7575ad8ad81d6ee2290dda4063`. Both retain projection 12000 and the graphics-plus-six-integers helper with four native `Graphics.fillTriangle` calls. Their integer trigonometry, ±30° tangent constant 37837, cap/decoration placement and triangle/remainder rectangles match the existing scene renderer. The graphics-plus-four-integers scene method retains the half-height horizon; the inset has exactly one assignment, zero, across all classes in each JAR. Its inactive alternate branch retains the literal `0 / 0` projection, and there are no authored intervals selecting it.

Production direct-triangle routing requires one of these two exact class hashes; the six packed/cached-slope packages use two separately inspected class profiles below. The bare-resource `Parse` API cannot determine the slope implementation and continues to reject reduced layouts. Unknown reduced-layout classes are rejected; the eleven individual-image packages use the separate profiles documented below. Layout shape alone is insufficient: six cached-slope packages have identical indirection schemas. `P8SceneFile` also requires explicit `-1` layer-zero bank references and exactly the five layer-two placement references, so missing layers cannot silently become misrouted data.

The four-package canonical typed aggregate is `704a9c28d9ea46eef289e5950a670b66b38106cda5b0c9fdf3bf32d8666f80ba`. The preceding 71-package aggregate is `f7ffb57a20f2320c9db8144df216efa8b46111f577c20fc7e206be5dc79d2fad`. Each direct-triangle package has 184 logical slots, 74 populated images and 42,289 decoded pixels. The canonical individual package hashes are `f955843afb6e6094653acc7ff31007de427108f7367428465f6c1a5b00de5810` for class A's pair and `ac3ad41f59ba6915b30f53f73f6646a718e349aca4f75df894b04ad1925734e8` for class B's pair.

## Reduced resource grammar

All integers are big-endian. The `base+11` resource contains five consecutive s32 level IDs; its immediately preceding resource is exactly 25 s32 references, and the following resource is six s16 scale pairs. The original larger family uses `base+16` for that level table.

| Relative ID | Reduced layout purpose |
| --- | --- |
| `base-3`, `base-2` | u16 path-template offsets and template bytes, unchanged grammar |
| `base+0..4` | Five level payloads, unchanged strip/segment/interval/event grammar |
| `base+5..9` | Five layer-two placement payloads |
| `base+10` | Five repetitions of `[-1, -1, base+5+level, -1, -1]` |
| `base+11` | `[base, base+1, base+2, base+3, base+4]` |
| `base+12` | Six signed projection-scale pairs |
| `base+13` | Six RGB backdrop bytes per environment |
| `base+14` | Object-definition groups, including native slope flags/angles |

Packed revisions use four banks at `base+15..18`, four u16 logical-offset tables at `base+19..22`, ten s32 bank IDs at `base+23`, ten table IDs at `base+24`, six layer flags at `base+25`, and environment patterns at `base+26`. Slot zero is absent; slots 1/2 have 53/39 logical entries, of which 53/21 contain images. Alternate slots 6/7 have 53/39 explicit empty entries. In total, 110 equal-offset slots remain missing. Four environments occupy 24 RGB bytes and an 841-byte pattern resource; definitions occupy 378 bytes. Positive bank extents contain the same complete u16-length-prefixed packed image bodies already decoded by `InfospaceImageBank`.

Individual-image revisions use resources `base+15..100` for individual length-prefixed images or explicit two-byte `00 00` empty images. Five s32 resource-ID lists occupy `base+101..105`, and `base+106` maps the ten cache slots to those lists, with `-1` for absent banks. Flags and environments move to `base+107` and `base+108`. Slots 0/1/2/6/7 contain 3/9/39/9/39 entries. Thirteen references are explicitly `-1`; another 56 reference actual resources containing exactly `00 00`. The 30 positive images are nine decorations and twenty-one geometry images. The native loader reads u16 length first and skips zero before decoding at byte two. Preserve the two different empty-image mechanisms and actual resource IDs in metadata; do not equate the zero sentinel with a damaged positive image. Definitions occupy 216 bytes, with one environment using six RGB bytes and 172 pattern bytes.

## Cached slope proof and next implementation

The cached-slope source helper has descriptor `(IIIIIBBB)V`: cache dimensions/slot/image ID, angle and authored RGB. It returns immediately if the logical slot already has an image, then generates a two-color indexed tile for an absent slope slot. All seventeen packages have the same opcode sequence shape in this helper, SHA-256 `7adcec64a3a08099e88c9c40cedee57f4cce228346369bbbb1bb2db8421a4cee`; this is an audit aid, not a substitute for operand/control-flow verification. The two assignments of the long-axis constant are at bytecode offsets 132 and 155. The census reads those constants directly, without inferring them from screen width.

| Native viewport | Packages | Long-axis constant |
| --- | ---: | ---: |
| 96 × 65 | 1 | 12 |
| 128 × 128 | 5 | 16 |
| 176 × 204 | 5 | 22 |
| 176 × 208 | 1 | 22 |
| 352 × 416 | 5 | 44 |

Reference individual package `04668905f46a41212fba074ed081d9d1dd28cab71873ca7046ed155d13095e6a` has canvas SHA-256 `5c8607cf8bfdc86d0ff65f2abe9844fa9f27c74c6a21650ed3f57494c5821d54`. The packed reference `085129bd680684d3d4963b25afabd74a5959842e7a804bd75e149a6f9784f8d1` has canvas SHA-256 `2e96067c7d9aaf40683b949644559909b286db4f9d042cc1c02b0f9def76094b`. Static CFR output is retained in `output/mobile-p8-individual-cfr/a.java`, `output/mobile-p8-reduced-packed-cfr/a.java`, `output/mobile-p8-reduced-direct-cfr/a.java`, and `output/mobile-p8-reduced-direct149-cfr/a.java`. The individual tile-builder/raster methods begin at lines 309/361; packed reference equivalents begin at 355/407. The direct reference loader `h(int)` begins at line 2993. These local decompilations can be regenerated with the already verified CFR 0.152 tool; they are never loaded into a JVM as game classes.

For `A = abs(cos1024(angle))`, `B = abs(sin1024(angle))` and long-axis constant N, set `(W,H)` to `(N, N*B/A)` when `A>B`, otherwise `(N*A/B,N)`, using Java integer division. Orient X forward for a positive angle and backward otherwise; orient Y forward for `-90<angle<90` and backward otherwise. A pixel uses the authored RGB when `orientedX*H + orientedY*W + ((W+H)>>1) >= W*H`; other pixels use transparent magenta. All seventeen packages synthesize exactly three missing front-plane slots, with angles -15°, -30° and +30°. The research census emits dimensions and RGBA hashes for all 51 tiles.

The graphics-plus-eight-integers helper tiles this generated image along the slope. It derives rectangle width/height from inclusive right/bottom coordinates, uses `abs((sin<<16)/cos)` except ±30° use 37837, and clips to the active slope subrectangle. Tiles advance by the cached width. Their Y origin is either `top + offsetY + (i*tileWidth*tangent >> 16)` or `top + offsetY + activeHeight - ((i+1)*tileWidth*tangent >> 16) + 1`, depending on the cosine/sine sign. Native fill rectangles complete the tile's opaque side; remaining horizontal/vertical regions are filled separately after restoring the viewport clip. Native tile culling also uses the actual viewport width. The packed profiles implement this distinct raster path; replacing it with a filled triangle would discard authored pixel edges.

The packed implementation adds source-gated cached-slope profiles, generated-tile export and clipped sprite/rectangle raster commands. It reuses existing bounds, source-preservation preflight, typed metadata and packed-image decoding. The eleven individual-image lists now use the same verified tile path with their own source-class routing and sentinel rules. Validate every generated tile against the independent hashes, then compare representative 96 × 65, 128 × 128, 176 × 204 and 352 × 416 native crops. Body-part pose assembly, pose transitions and gameplay camera state remain outside this task.

The four-package extension compiled in the coordinated CLI build. Actual exports of all four JARs each produced five scenes, 259 placements and 74 logical-image PNGs in 4.52–5.04 seconds. Every field of all twenty scene manifests matched the independent typed reconstruction; all 296 logical-image PNGs matched independently decoded RGBA hashes. All 140 backdrop/layer/composite images matched the independent NumPy/Pillow renderer outside the already documented one-native-pixel triangle-edge convention, with 730 counted edge differences per package across geometry layers and composites. There were no differences outside those edges. The 128 × 149 level-zero overview was visually inspected: foliage, sloping geometry, platform breaks and the finish marker were coherent. Detailed results are `output/mobile-p8-reduced-scene-smoke.json` and `output/mobile-p8-reduced-<package-prefix>-reference.json`.

The preceding 67-package implementation passed the combined 133-test run with zero skips. The subsequent coordinated run passed the updated 71-package typed aggregate and source-class/absent-layer routing regressions, and the Windows build completed with zero errors. Its one unrelated rail-corpus fixture failure is tracked by that format's owner.

## Packed cached-slope implementation

Five packages share the 352 × 416 class hash `2e96067c7d9aaf40683b949644559909b286db4f9d042cc1c02b0f9def76094b`: `085129bd680684d3d4963b25afabd74a5959842e7a804bd75e149a6f9784f8d1`, `2b2908c0a3f023d189e88531cfc958f9b7b39c1f81d85a91c2371cd2e2d1ccb3`, `77f6d68d14cd611bfcf8ab4eb10c7bb842d8e3408bcb4c4bf04e07bf83074d18`, `af6321dd92b0814805224b67c1998fe18fdb0a81b45e459427585f68eac5cf91`, and `c8579f6067d5011efbe4db07482e9069c88508a358a9dc39d96c90253f9f219e`. Their projection is 4363 and slope-cell constant is 44. Package `7e214ec584f9ece456fab7b3cc3ee5368ca13f0b902400f8ed74accdc544484c` uses the 128 × 128 class hash `95b10058f0b28043fef8ba97302728bdc657bfc0eef4c6d5114a60d2a8468585`, projection 12000 and cell constant 16. Its independent static source is `output/mobile-p8-packed-cached128-cfr/a.java`, with the cached raster helper beginning at line 401.

Only these exact two classes select the packed cached-slope path. Generated images remain separate from `images`, whose encoded missing slots and resource offsets remain unchanged. Each `generatedSlopeImages` item retains slot/ID, definition resource and offset, angle, color, dimensions, output filename and RGBA hash. Images are written below `images/generated_slopes/`. A populated authored slot is preserved, matching the native generator's early return. Generated pixels consume the same aggregate 16,777,216-pixel allowance as decoded image banks; zero divisors and empty dimensions reject before allocation.

The renderer clips both tile sprites and completing color rectangles to the native slope subrectangle, then resets to the output canvas for the residual rectangle. It preserves the tile Y `+1` only on the cosine-times-sine nonnegative branch, and the front fill's original exclusive bottom. Negative/empty fill dimensions produce no pixels. Full-world overviews replace offscreen handset culling with output-canvas clipping while retaining the source tile phase. Tests explicitly distinguish the tile clip, the unfilled native bottom row and the residual rectangle after clip reset. Tile-repeat counts, retained primitives and sampled raster visits are bounded and preflighted before writing any output, including generated-image destinations.

An independent review against both Java helpers found no material discrepancy. All source-corpus intermediate products are within Java signed 32-bit range (maximum width-times-tangent 216,200,618 and height-shifted-by-sixteen 262,602,752); wider implementation intermediates preserve these values while protecting the larger export domain.

These six packages add thirty levels, 1,554 placements, 444 encoded logical images and eighteen generated tiles containing 13,772 pixels. The 77-package typed-data aggregate is `dc2385f59aa6530ec21736014736924f4e2b033265fc6881cf7863ea4fee9083`. Sort `package/slot/id<TAB>rgbaSha256` for all eighteen generated images and join with LF without a trailing LF: SHA-256 is `023244754feb982a5e812573fc2c69f33642cf36628b194281e5daff688c79e2`. The corpus regression pins both aggregates and definition provenance; six standalone generation cases pin every distinct procedural RGBA hash independently.

The coordinated CLI and Windows builds compiled the six-profile implementation with zero errors. All **150 focused tests passed with zero skips**, including the 77-package typed census, procedural hashes, raster boundary checks and output-alias regression. Actual exports of all six JARs completed in 5.24–7.70 seconds each. All thirty complete scene manifests, 444 encoded-image PNGs and eighteen generated tiles matched the independent reference. All 210 scene PNGs had **exact RGBA equality**, with zero differing pixels and no triangle-edge allowance. Additional native-size 352 × 416 and 128 × 128 crops each passed exact seven-layer comparisons and image/procedural metadata verification. Both crops and a full 352-profile overview were visually inspected. Detailed results are `output/mobile-p8-cached-scene-smoke.json`, `output/mobile-p8-cached-<package-prefix>-reference.json` and `output/mobile-p8-cached-native-crops.json`.

## Individual-image implementation

The eleven individual-image packages use seven exact renderer-class profiles:

| Canvas SHA-256 | Packages | Viewport | Cell |
| --- | ---: | --- | ---: |
| `5c8607cf8bfdc86d0ff65f2abe9844fa9f27c74c6a21650ed3f57494c5821d54` | 1 | 96 × 65 | 12 |
| `79aca88897fdb36f4e3e34a0e9e948aab0d65a2c55ebb9881a931ababf6b5552` | 2 | 128 × 128 | 16 |
| `5ff6d79fc72f9d9f3bead274d5f500087a7e9cff1d32baa8c9e599a4b0c6570b` | 1 | 128 × 128 | 16 |
| `f55f9ac7045a5b3193918312f9e5c5455be826406d76d11ef2114084f1c8b522` | 1 | 128 × 128 | 16 |
| `a7698b2f0525018f6bad41adac7b6c036f2c44e8e50ef7580128a86736e495f8` | 1 | 176 × 204 | 22 |
| `07fa02f6f773afb04f66a3a2eefa085e0edf1d57bbe6565112a43a99c01d21d7` | 4 | 176 × 204 | 22 |
| `e510183786ebd8e2ee6d12dad8573de2d42ab925d26c3ca96650f22bcd06c192` | 1 | 176 × 208 | 22 |

Only these hashes select s32 individual-image lists and the `base+106/+107/+108` routing. Each list is bounded to 4,096 entries. Every negative ID must be exactly `-1`; every nonnegative ID must identify an existing resource containing a complete u16-length-prefixed image or exactly `00 00`. Zero-length resources with trailing bytes, truncated positive images, missing IDs, oversized lists and nonempty layer-zero references reject. Slot zero must retain its three explicit `-1` entries. Repeated positive resource IDs still consume the shared decoded-pixel allowance for every retained image instance. Tests exercise each failure after a valid original-JAR parse/render control and verify malformed CLI input creates no output.

For each positive individual image, metadata retains its actual resource ID, record offset zero and encoded-body length excluding the two-byte prefix. A real `00 00` resource remains a missing logical image with its actual resource ID, while an absent reference retains `resourceId: -1`. Per package there are thirteen absent references, 56 explicit empty resources and thirty positive images. The same generated-tile path creates three source-defined slope images without replacing any of those original missing records.

The reusable static audit `p8_cached_raster_audit.py` verifies every cached-slope renderer and its sine/cosine callees across all seventeen packages. It retains branch destinations, non-viewport operands and resolved API calls while normalizing constant-pool indices, handset viewport constants and the two obfuscated trigonometric names. All sine bodies share normalized SHA-256 `96980a20032651b4218f7b774356b25c9d24da98d4270b23304ec2e961143932`, and cosine bodies share `40576ce0e26ac8db9561146e58fdbc7c220531a2e2db0794152fd7a573e850b3`. The raster control flow is identical; square viewports merely collapse the equal width/height literal labels. This confirms reuse without substituting a host trigonometry implementation or inferring cell sizes from display resolution. Audit output is `output/mobile-p8-cached-raster-audit.json`.

The eleven profiles add 55 levels, 2,849 placements, 330 decoded encoded images and 33 generated tiles containing 5,416 pixels. The independent all-88 typed aggregate is `52751859f05ebf5d9ec44ce5864d5257c4cf94a0a96f3e8d32d4da40fb40da75`; the generated RGBA aggregate over all 51 tiles is `d67808e21e367249941fe9339126e574707e26dbb080852acdf718d2ee0b61d5`. The full corpus regression pins both, along with definition-resource provenance, binary alpha and successful bounded render preflight of all 440 levels. Twelve independent tile-hash cases now cover cell sizes 12, 16, 22 and 44 at each authored slope angle.

Reproduce the full actual-export sweep with `python tools/research/mobile-later-j2me/p8_individual_export_smoke.py --dll output/mobile-wiring-build/bin/NeversoftMultitool/debug_net10.0/NeversoftMultitool.dll`. It passes each original JAR to this tool's `p8-scene` command, then compares every complete manifest, encoded PNG, generated tile and scene PNG against the independent source-data renderer. It additionally selects an authored slope in level zero for native-resolution crops at cell sizes 12, 16 and 22. It writes incremental results to `output/mobile-p8-individual-scene-smoke.json` and `output/mobile-p8-individual-native-slopes.json`; no game code is executed.

The coordinated CLI and Windows builds completed with zero errors, and every focused P8 test passed without skips, including the all-88 typed aggregate, all 51 procedural hashes, individual-image sentinel/bounds cases and malformed-input CLI controls. All eleven actual exports completed in 14.58–36.17 seconds each on the busy shared machine. Every field of all 55 manifests matched independent typed reconstruction; all 330 encoded PNGs, 33 generated tiles and 385 scene PNGs had exact RGBA equality, with zero pixel differences or edge allowance. Native-resolution slope crops at 96 × 65, 128 × 128 and 176 × 204 completed in 3.69–6.79 seconds and added 21 exact scene-image comparisons. All three crops and the smallest handset's full overview were visually inspected: native tile edges, repeated decorations, transparent areas, platform gaps and the finish marker were coherent. The incremental smoke reports contain every package, crop argument, elapsed time and image hash.
