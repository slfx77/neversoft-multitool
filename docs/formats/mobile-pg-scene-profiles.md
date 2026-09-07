# Proving Ground J2ME scene source profiles

This audit records selected-area loading, image-cache behavior, native canvas metrics and complete non-rider placement/backdrop drawing branches across all 76 supplied PG packages. It is source evidence for production routing. Raster comparisons remain separate from source equivalence.

The common typed grammar closes across all 76: matrix resource; matrix+1 area-to-backdrop selectors; matrix+2 fourteen signed layer scales; matrix+3 backdrop colors; matrix+4 six definition directories; matrix+5 packed backdrop images; paired twelve-slot image-bank and offset-directory resources; and the seven-byte visibility resource immediately after the latter directory. The visibility relationship is independently joined through the actual literal load and destination field read by each scene renderer, rather than inferred solely from adjacent IDs. All original global collectible overrides remain attached to the profile.

## Reproducible proof

The scripts read original JAR bytes and parse class files. Optional CFR calls decompile static classes without executing game code:

```text
python tools/research/mobile-later-j2me/pg_scene_helper_audit.py --decompile
python tools/research/mobile-later-j2me/pg_scene_canvas_inventory.py
python tools/research/mobile-later-j2me/pg_scene_profile_bindings.py
python tools/research/mobile-later-j2me/pg_scene_cache_reference.py
python tools/research/mobile-later-j2me/pg_scene_loop_audit.py
python tools/research/mobile-later-j2me/pg_scene_factored_equivalence.py
python tools/research/mobile-later-j2me/pg_scene_inlined_equivalence.py
python tools/research/mobile-later-j2me/pg_scene_backdrop_audit.py
python tools/research/mobile-later-j2me/pg_scene_backdrop_equivalence.py
python tools/research/mobile-later-j2me/pg_scene_render_bindings.py
```

`output/mobile-pg-scene-profile-bindings.json` contains all 76 exact resource bindings, selected-loader and scene-renderer identities, native metrics, cache policies, helper implementations and original class hashes. The candidate scene renderer is identified by its use of the source-routed backdrop-color field; there is exactly one in each supplied original. Each viewport is proven by the complete upper/lower `fillRect` argument pattern and the guarded horizon expression `height/2 - ((cameraY << 8) / ((projection * scales[1]) >> 8))`. Forms without a backdrop are checked explicitly.

There are 27 native canvas sizes. Projection values are 12,000 in 20 packages, 6,400 in 34, 8,727 in 15, 4,363 in three, and 20,000 in four. A selected-loader shape can contain several canvas/projection profiles; matching one loader hash is therefore insufficient to choose rendering dimensions.

## Class gates and helpers

The profile inventory retains every original class hash as a conservative gate. This intentionally includes more classes than the minimum dependency set, so an unaudited helper revision cannot enter through a matching loader alone. The inventories range from two to 43 classes per original. A future narrower gate should retain the complete resolved dependency proof rather than drop framework classes by filename.

The framework packages `bde808d5…` and `da886998…` illustrate why this matters: selected loading lives in abstract `ab`, the scene renderer in `ag`, packed-image decoding and abstract cache declarations in `n`, and concrete cache/draw implementations in `w`. The instantiated subclass chain runs through these classes. The audit resolves descendant implementations for virtual helper calls and retains their own class hashes. The other packages primarily keep those methods inside their monolithic `a` or `p` class.

The three packed indexed-image decoder bodies differ by an equivalent static-field store/reload, a loop-back jump and temporary-local allocation. Their byte grammar remains the independently decoded packed-image format. Cache population calls the PNG constructor with eight-bit indices; one constructor fixes that bit depth internally while the generic body receives it as an argument. The image allocation helpers create fourteen slot arrays and allocate each logical image array only if absent. Lookup returns zero for an absent array/image; release assigns the selected image entry to null. Normal draw helpers either honor the supplied anchor or compile the observed top-left anchor directly.

Full original helper bytecode and normalized hashes remain in the profile report. Helper matching establishes the recorded cache behavior; it does not erase differences in whole-renderer control flow, saved-state handling or triangle-edge coverage.

## Selected-area cache behavior

Seventy-five packages derive an image mask from their selected area's visible placement records. They visit all twelve image slots, use `slot % 6` to select the placement layer, mark each definition ID, and mark the next two IDs for the authored end-cap flag. Hidden placement bits do not remove these IDs from the loading mask. Positive-length image records are decoded only when marked and not already cached; explicit empty records stay empty.

`71b8500e2387…` instead fills every logical-image mask entry with true. It therefore preloads all nonempty bank images independent of the current visible placements. Its renderer still uses the normal visibility table. This behavior is explicit in the profile and must not be folded into the placement-derived policy.

Sixty-one packages release unrequested existing cache entries; fifteen retain them. Retention changes allocation across area transitions, although the bank identity of a logical image does not change. Output preflight should bound the complete source image inventory and generated caches, not assume one area's placement mask limits all retained pixels.

The independent fresh-cache census covers all 900 areas and 14,896 nonempty image-record requirements, including the preload-all profile. The earlier placement-derived-only count was 14,064 and omitted that profile's extra loads. All 5,280 nonempty physical images belong to slots 0, 2, 3 or 5. Alternate-plane slots 6–11 contain zero nonempty image records in every original; their missing/empty records remain in typed metadata. There is no alternate-plane sprite pixel set to omit.

All nine global collectible overrides per package are installed into cache slot five, corresponding to rendered layer three, after ordinary image and shape processing. They resolve to the original PNG source and global image slot through the constructor mapping, not a generic placeholder. This gives 684 source-verified override bindings across the corpus.

## Point-chain split

Fifty-five packages retain a definition offset and native bounds, then render point chains through triangle/fill calls. Twenty-one generate indexed triangle images during loading and later draw those images plus residual rectangles. The latter must not use the direct-triangle renderer: its pixels come from an explicit integer inequality rather than a MIDP triangle fill.

Each cache builder retains the original bounds algorithm: maximum begins at zero, minimum at `int.MaxValue`, and the minimum comparison occurs only in the `else` branch of the maximum comparison. Replacing this with ordinary min/max changes malformed or unusual point sequences. Source points are signed 16-bit pairs.

For cached profiles, both point axes are projected with `(point * 10 << 8) / ((projection * scales[8]) >> 8)`. Adjacent points produce an image only when both projected X and Y differ. Width and height are absolute endpoint differences. Let `u=x` for increasing projected Y, otherwise `u=width-1-x`; the opaque color index is selected when:

```text
u * height + y * width + ((width + height) >> 1) >= width * height
```

Palette zero is transparent magenta; palette one is the original chain color. Cached images draw with anchor 36 (left/bottom), then the original horizontal residual rectangle extends to the placement baseline. Zero-width/height segments skip image generation but retain the source residual-rectangle behavior. No invented one-pixel border or triangle raster policy is added.

The two framework six-int helpers inline triangle generation; the monolithic six-int helper calls a shared seven-int generator. The latter's complete 132-instruction body has normalized hash prefix `110ce93dd630`. The five-int direct bounds helper has 134 instructions and hash prefix `02c148e4e159`. Full hashes are retained in the report.

All 152 authored point chains occur in layer three and use RGB `(65,47,18)`. Every package has `scales[8] == scales[9] == 256`, so the cached loader's fixed scale index agrees with this layer's rendering divisor for supplied assets. There are two typed point-chain data sets. The 21 cached profiles generate 420 triangle images totaling 136,961 pixels. Every reference image and RGBA hash is in `output/mobile-pg-scene-cache-reference/`, with bounds, source points and exact slot/definition/segment provenance in `inventory.json`.

## Loader shape inventory

Prefixes below identify representatives; the JSON retains complete package and class hashes. “Release” and “retain” refer to unrequested normal image-cache entries.

| Representative | Packages | Point chains | Cache policy |
| --- | ---: | --- | --- |
| 06fc12bbf51d | 21 | Direct | Release |
| 10adc64bc33d | 1 | Cached | Retain |
| 15ad4b46c8bb | 1 | Cached | Retain |
| 1768d8c629a7 | 22 | Direct | Release |
| 194c94869e53 | 2 | Cached | Retain |
| 20ecbf6922fc | 1 | Cached | Release |
| 2f8522e58719 | 2 | Direct | Retain |
| 37627a79d81a | 2 | Cached | Retain |
| 40d30a5a52ec | 4 | Cached | Release |
| 43074a14f5df | 2 | Direct | Release |
| 4454f88dd540 | 2 | Cached | Release |
| 52bd9a1775ae | 1 | Direct | Release |
| 5d860c0bc476 | 2 | Cached | Release |
| 71b8500e2387 | 1 | Direct; preloads all images | Retain |
| 7a90c4a5d373 | 1 | Cached | Release |
| 983ce532967e | 1 | Direct | Release |
| 9e539a05fb9b | 1 | Direct | Release |
| a08bf7239ee4 | 2 | Direct | Retain |
| a160adb770b9 | 1 | Cached | Release |
| aeab118a05bd | 1 | Direct | Retain |
| b9ebf58a4683 | 1 | Direct | Release |
| bde808d57c80 | 1 | Cached | Retain |
| cbddc440cf67 | 1 | Cached | Retain |
| da886998b385 | 1 | Cached | Release |
| f236c953f340 | 1 | Cached | Retain |

## Complete drawing-branch comparison

`output/mobile-pg-scene-render-bindings.json` joins the source identities to the final drawing variants. All 35 factored placement branches and all 41 inlined branches match inspected complete templates. Their native branch destinations remain exact after the documented substitutions. Local renaming retains distinct storage slots. The optional zero initialization is removed only after proving that its destination is overwritten before any read or control-flow split. The comparison retains every operator, public API call and field/method descriptor.

The body renderer and its gameplay controller are outside this scene view. The comparison isolates the complete default branch of the original six-layer switch, retaining the layer-four rider branch in the original source proof rather than treating its large inlined bytecode as scene-asset variation. Both scene camera fields are joined back to the actual backdrop consumer fields for every package.

The resulting variants are:

| Source behavior | Packages | Rendering implication |
| --- | ---: | --- |
| MIDP `Graphics.fillTriangle` | 50 | Preserve source vertices/order; handset edge coverage remains explicit. |
| Nokia `DirectGraphics.fillTriangle` | 5 | Preserve the Nokia API identity and original RGB/opaque ARGB color. |
| Generated cached triangle images | 21 | Use the exact procedural image pixels and bottom-left placement. |
| Colored rectangle X pre-clipping | 2 | `1abd46146a3b…` and `a160adb770b9…` clip negative X and cap width before the native call. |
| Additional authored terrain fills | 1 | `0d805183aa38…` adds the original color/area-specific fills described below. |
| Optional moving-pickup coordinate offsets | 64 | Retained as source metadata; the authored static view disables this runtime state. |
| Four backdrop images | 62 | Original repeated backdrop draw between upper/lower fills. |
| No backdrop images | 14 | Source has no backdrop draw; any retained height field is initialized to zero. |

The five Nokia originals are `983ce532967e…`, `9e539a05fb9b…`, `a08bf7239ee4…`, `cafef5131950…` and `cfd3cd493d45…`. Their invocation owner is `com/nokia/mid/ui/DirectGraphics`; an earlier research message incorrectly called this Samsung.

For X pre-clipping, negative X is added to width and X becomes zero; the resulting width is capped to the native viewport width. The unmodified native height and Y remain intact. This usually preserves pixels inside a full native viewport but changes the source draw-call sequence/arguments and must not be omitted from provenance.

`0d805183aa38…` first performs the ordinary colored fallback fill. RGB `(97,70,27)` then adds a fill across the complete 240-pixel width at the same Y/height. RGB `(65,47,18)` in area seven instead adds two 1,920-pixel-wide fills at the original X and X+1,920. These are source-authored repairs and materially affect scene pixels.

The complete backdrop comparison has four templates: the ordinary and inherited image-backed bodies, a no-image body retaining a zero height field, and a no-image body without that field. The repeating offset is normalized by the original add/subtract loops; its geometry is equivalent to nonnegative modulo. No caller-side backdrop draw or extra palette transform is missing.

For example, original `06fc12bb…` resource 156 begins `BB 11 CC 33 11 44`. `p.H` assigns the resource bytes directly to `cT`; `z.H` returns an unchanged slice through `arraycopy` or `readFully`. The only later `cT` uses mask each component with `0xFF` and combine RGB for the two background fills. Area zero therefore really has upper color `#BB11CC` and lower color `#331144`; the purple result is not an alpha/key-color substitution.

`pg_scene_all_render_reference.py` generates native views and ordered calls from all these source profiles, using the separately generated cache images. Its manifests distinguish MIDP/Nokia triangle APIs, cached shape-image references, X clipping, authored repairs and camera-selection provenance. Direct triangle pixels retain the stated Pillow reference policy; production tests must account for handset raster-edge differences rather than calling them exact hardware output. Source proof alone does not grant a production raster profile approval.

## Typed original-JAR loading validation

The staged source table was adopted as `PgSceneSource` with 62 distinct complete class sets covering all 76 packages. It reads and hashes the same bounded JAR snapshot, rejects missing/changed/additional classes and retains absolute resource archive offsets. Typed parsing of a repacked package with unchanged classes remains distinct from recognition of an original package hash.

The combined PG suite passed all 19 tests, including all 76 original source profiles, 6,367 exact resource offsets/lengths/hashes, typed-data corpus digests, the initial 96 native views and CLI output/source-preservation cases. The initial direct reference contains 4,638 ordered calls and 1,898,496 pixels, with 219 explicitly declared triangle-edge differences. All 21 actual cache exports also matched 420 procedural images and 136,961 pixels.

The independent all-profile run completed 3,600 native views, 189,297 calls and 193,932,960 pixels: 27,834 fills; 152,498 image draws, including 3,620 procedural shape draws; and 8,965 triangle calls (8,129 MIDP, 836 Nokia). The initial 96 views retain exactly the same RGBA pixels and ordered calls, apart from the new explicit triangle API metadata. Camera selection uses layer two for 2,880 views and all non-rider source layers for 720 views whose layer two is empty. No area required the empty-area origin fallback. The complete artifacts are in `output/mobile-pg-scene-all-render-reference`; `verify_pg_scene_render_reference.py` verifies every PNG against its RGBA hash and compares the initial 96 views. These all-profile reference outputs are separate from the production validation reported above.

`pg_scene_all_render_golden.py` packages this reference into `output/mobile-pg-render-staging/MobilePgSceneAllViews.json` (12,441,190 bytes). Each view retains the original package hash, area, camera, viewport, encoded reference PNG, PNG/RGBA hashes, ordered-call hash and all triangle point lists. Per-profile rows retain source output paths and the drawing-variant flags. Ordered calls use the documented 18-field ASCII representation with a final LF per call, preserving clipping, source bank/backdrop/generated-chain identity, triangle API owner and exact source vertices. The compact golden avoids committing the complete 189,297-call JSON expansion while retaining independent pixel and draw-order checks.

The widened production renderer subsequently passed all 3,600 reference views: all 189,297 ordered calls matched exactly, and all 193,932,960 pixels were compared. All 984 cached-profile views were pixel-exact. The 12,276 differing pixels in direct-triangle profiles were confined to the declared one-pixel triangle-edge allowance. The combined targeted suite passed 25/25 tests with no skips (113.1 seconds). CLI exports for the widened original-package set remain a separate integration check.

The widened CLI then passed actual exports from all 76 originals, including all 900 area views at camera origin: 53,758 exact ordered calls, 48,483,240 compared pixels and 420 exact generated chain images. All 1,607 direct-triangle pixel differences stayed within the declared edge allowance. The verifier checked complete resources, images, manifests and output inventories, plus hashes of every adjacent original. Results are in `output/mobile-pg-all-scene-cli-smoke/verification.json`. All 11 CLI checks passed after correcting a cached-profile fixture; the Windows build passed with zero errors and eight warnings.
