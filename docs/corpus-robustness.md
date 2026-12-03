# Non-GBA corpus robustness

Inventory audited 2026-09-04; PSP texture/native-pose and audio/video robustness update 2026-09-05;
Wii DSP one-pass PCM, streaming conversion, PG WAD discovery, scoped DS Blender
animation export, PSP Blender color/specular-state retention and PSP static-level
authored mip decoding updated 2026-09-06 UTC.
The audited baseline covers **50 non-GBA staged build directories and 625,673
extracted/loose files** under `Sample/Builds`. The seven GBA builds are deliberately
excluded because they are being audited separately.

**Current scope correction (2026-09-06):** the workspace now contains **62 non-GBA
directories** (69 including GBA). Nine mobile variant directories have been added:
THPS1 N-Gage, THPS4 Zodiac, and seven J2ME families (THPS4, THUG, THUG Level Pack,
THAW, DHJ, Project 8, and Proving Ground). Three GBC variant directories for THPS1-3
were additionally imported at 14:06:05 UTC on 2026-09-06. They are **not included** in the retained
625,673-file baseline or its all-family coverage claims. Unless explicitly stated
otherwise, the matrix and gates below describe the audited fifty-build baseline;
the additions have separate capability/verification boundaries.
The nine mobile trees still contain 11,727 files (11,682 J2ME, 39 N-Gage, six
Zodiac), independently recounted on 2026-09-06. The three new GBC trees contain
twelve files, including three ROMs and their original ZIP/provenance records.
The old `VideoCorpusRecognitionTests` was executed and failed its expected-fifty
assertion against 62. Its replacement scans every non-GBA tree, pins the twelve
additions individually and retains the original fifty-build recognition manifest
unchanged; see the [reconciliation record](../TestOutput/corpus-video-inventory-20260906/README.md)
for execution status. The first expanded run enumerated **637,385 files** and
found the identical complete video classification manifest, but failed because
the original fifty trees now contain **625,646 files**, 27 fewer than the retained
baseline. That unresolved inventory delta has not been silently accepted.
Inventory/recognition is not exhaustive playback or a GBC carrier-contained
video-applicability proof.

A reusable [path-level metadata inventory](../tools/validation/support/corpus-inventory.md)
now has 45 synthetic checks, including literal Windows trailing-space/dot names,
source/output isolation and GBA exclusion before traversal. Its first full run
exposed a real trailing-space directory that ordinary Win32 metadata lookup
trimmed; the corrected full run records 637,385 build-tree files plus four root
catalogs. Its separate full manifest audit passes. This does not resolve
or accept the historical 27-file difference. Metadata snapshots are non-atomic and
their manifest hashes do not authenticate source contents.

The older [mobile snapshot](../TestOutput/non-gba-mobile-variants-status-20260905/README.md)
is historical. The [current mobile checkpoint](formats/mobile-implementation-checkpoint.md)
and [parity table](formats/mobile-parity.md) now record verified authored-asset
exports for the supplied valid official originals, including scenes, selected
animation, sprites/models and applicable audio. Dedicated command exports do
not imply a complete unified desktop Levels/Mesh workflow; source constraints
and portable rendering/synthesis policies remain explicit. The newly imported
GBC families have not acquired asset-coverage claims from this inventory update.

This page tracks end-user outcomes, not merely whether a header can be parsed.
The end goal is **C in every applicable capability for every game**; collectables and gameplay
objects are deliberately the last layer, after dependable scene composition and collision space.

- **Complete / C** means the present corpus family is content-gated, usable through the
  shared preview or conversion path, and protected by a full-family/full-corpus gate where
  the corpus permits one.
- **Partial / P** means useful output exists, but a named fidelity, binding, composition, or
  coverage gap remains.
- **Inspect / I** means structure is preserved as JSON/metadata but cannot yet produce the
  requested rendered result.
- **Open / O** means there is no dependable user-facing route. Deliberately malformed,
  truncated, foreign, or authored-empty files are correct rejections rather than parser
  failures.

## End-goal status

| Capability | Status | What is solid | What still prevents end-goal coverage |
| --- | --- | --- | --- |
| Texture and bitmap viewing | **Complete for the audited fifty-build baseline** | PS1/DC/N64/PS2/Xbox/PC/DS/GC/Wii/PSP/X360/PS3 texture families, including all 880 THPS4 PC `*img.dat`, all 668 PSP level containers, and all 3,570 non-empty PS3 `FACECAA7` dictionaries; RLE/BMR/ZLB and standard bitmap families | No baseline decoder-coverage gap; new mobile variants are outside this gate, and authored material/texture binding on late scenes is tracked under meshes and levels |
| Video viewing | **Corpus-wide recognition/routing; representative playback/conversion verification** | STR, SFD, PSS, Bink, `.bik.xen`, PMF video and authored ATRAC3+ audio, VID1, TGR, and SMO share preview/conversion paths; one aggregate recognition gate pins 3,969 accepted inputs, with representative conversion tests | The aggregate is not exhaustive playback/transcoding validation; ffmpeg-backed playback/conversion remains environment-dependent; five suffix lookalikes reject and 19 foreign demo-disc PPV/VLC files are explicitly excluded |
| Audio extraction/conversion | **Broad direct-file support; some archive discovery and runtime fidelity remain partial** | XA/VAB/VAG/ADX/KAT/SFX/PCM/SND/PSS/VID, WAV/WMA, DS SWAV/STRM/HWAS, PSP AT3 and PMF ATRAC3+, 11,284 Wii DSP streams with exact one-pass PCM parity against a pinned independent decoder and automatic PG five-HED WAD discovery, DEE/SMO Bink-DCT, FSB3 MP3/XMA1, THAW paired XMA banks, late `.wav.ps3/.wav.xen` carriers, source-derived stereo N64 BFX envelope/volume/pan rendering with finite hard stops and loop materialization, executable-pinned THPS2/3/Spider-Man cue→BFX maps/reference WAVs with exact bank provenance, and the two context-independent Spider-Man zero-volume cues | Wii DSP loop playback, buffered archive reads and live GUI cancellation timing remain open; real PMF conversions cover representatives, not every soundtrack. N64 route-class voice management, positional falloff, nonzero Spider-Man cue-volume scaling, caller volume, and handle controls require runtime context and are excluded from the isolated reference render; static pitch is WAV-rate metadata rather than native RSP resampling, unknown absolute mixer-microframe phase is normalized to effect start, repeat callback jitter is approximated by a stable cycle, and 80 THPS2/3 records (48/32) require live runtime state |
| Static meshes | **Broad, uneven on late ports** | PS1, N64, DDM, RenderWare, native PS2/Xbox/PC (including every THPS4 delimiter-free scene/model DAT), THAW GC, DS, PSP GE embedded T4/T8 textures with authored mip images in the native-aware viewer plus native skins with fully parsed 1–8 declared widths, lossless four-lane export under a caller-selected plain rig, and automatic binding for all 561 proven physical Remix CUT owners and three authored P8 pairs per revision, all 668 PSP static worlds, native weighted THAW and P8/PG X360 skins, weighted P8 and PG PS3 skin/VRAM pairs, PG PS3 v4 base diffuse inputs on seven character shaders, later descriptor UV0/vertex colours, and proof-bound THAW X360 v3 base materials/textures for 2,350 exact skin owners | Native PSP GE RGB doubling, generated environment mapping, native LOD/quantized filtering and remaining material-state fidelity; most DHJ/PG Wii scenes; PSP level dynamic-object records; PG PS3 rigid levels and layered skin materials; descriptor-less later level attributes, extra UV sets, P8/PG authored materials, and the still-unproved THAW v3 secondary-pass blend/color/cutoff semantics |
| Skeletal animation | **Broad through THAW; one exact P8 native route, PG/PSP still partial** | PS1 lineage, runtime-proven THPS3 composition, THPS4 (including PC `*ska.dat`)/THUG/THUG2/THAW, conservative N64 and DS clips, native THAW X360 rig/animation export, explicit P8 v0x28 source/target-rig binding on later-native targets, complete P8/PG bounded key streams, and exact Remix CUT segment ownership with body OBA/head-neck placement, PSP-specific neutral binds, and native-aware CPU/browser full-matrix source-key playback | Portable Q/T still loses PSP non-unit endpoint scale/shear; affine Blender playback/neutral binds, full cinematic playback, P8 PSP character attachment, PG v0x48 native attachment, automatic later ownership, and broader dynamic visual validation remain open |
| WGT scaling metadata | **Inspect / I** | Exact compiled PS2 v1/v2 and Xbox v1 cutscene-head weight maps export as deterministic schema-v1 JSON; v2's extra per-vertex word remains opaque and raw | Applying weights requires caller-selected profile bone scales and an authoritative WGT-to-companion-skin vertex-order binding; Xbox v2, bare authoring WGT, and NGC remain rejected |
| Levels and sky/background | **Mixed** | PS1 composition, complete Spider-Man Windows environment/sky/backdrop composition, N64 static worlds, authored THPS2X DDM sky composition, authored THPS3 PS2 BSP main/sky/backdrop composition, strict THPS4 PS2/PC, THUG PS2 extracted/raw-PRE or direct `SKATE5.WAD` composition, 2004-08-22 final THUG2 PS2 composition from extracted files or direct `DATAP.WAD`, all 60 exact THUG2 Xbox/Windows final-build scene owners across extracted-PRE and direct layouts, THAW PS2 worldzones/TOD/sky, all named DS levels and their exact authored skies, THAW GC, strict Remix/P8 PSP runtime-manifest subsets, and small proven Wii subsets | Full Wii scenes; ambiguous PSP editor/mission/global layers; PG PS3 topology; systematic sky/background composition outside proven families |
| Standalone collision rendering | **Strong** | Little-endian COL v8/v9/v10, big-endian X360 v10, THPS4 PC `*col.dat`, proof-bound THAW GC `.col.ngc`, DS collision worlds, exact PSX/Dreamcast/Spider-Man Windows inline level surfaces, and THPS3 BSP per-triangle collision | Remaining THAW GC and Wii positions are external without an exact compatible owner; no dependable PS3 collision family is present |
| Render-scene + collision overlay | **Partial and opt-in** | Exact PSX/Dreamcast/Spider-Man Windows inline levels, strict world-scale N64 bundles, THPS3 BSPs, same-owner PS2 GEOM and Xbox/Windows SCN, delimiter-free THPS4 PC DAT, all 13 THPS4 PS2 loose main owners plus two editor-shell collision PREs, proof-bound THAW GC loose/typed-PAK families, all 24 authored THPS2X DDM/PSX main-level families, all 38 manifest-owned THUG PS2 raw-PRE main/COL pairs from loose files or `SKATE5.WAD`, all 30 manifest-owned THUG2 PS2 main/COL pairs from extracted files or `DATAP.WAD`, all 60 exact THUG2 Xbox/Windows final-build main/COL owners, all 23 cart-named DS level/LWC pairs, all 80 exact-owner THUG2 Remix PSP level/COL pairs, and all 80 manifest-owned Project 8 PSP main/package pairs can be shown/exported as a translucent overlay | It is not a general level matcher; unregistered PSX residue, non-level THPS2X pairs, structurally incompatible NGC families, PS3, unowned Project 8 PSP mission/global/zone residue, cross-owner hash/offset pairs, and unmatched later X360 scenes are deliberately excluded |
| Collectables and level objects | **Intentionally last / partial** | Strong PS1 object banks, trigger placements, pickups, and bounded traffic snapshots; THAW PS2 props/QB placement; DS entity translations | A systematic per-game object/collectable layer; DS entity rotation axes and broader scripted lifecycle remain unproved |

The shortest honest summary is: **media format routing is broad; authored scene composition is
not**. Recognition and probe counts are not exhaustive decoding or playback proof. Even a
corpus-complete decoder does not imply that a late-generation scene has its
materials, skeleton, animation, sky, collision, and gameplay objects joined into one view.

## Platform and engine matrix

Legend: **C** complete for the present corpus family, **P** partial with a named limitation,
**I** inspect only, **O** open, and **—** no separate relevant layer. “Overlay” means a combined
render-scene/collision view, not the standalone COL viewer.
The media **C** cells describe supported family routes under the stated gates, not successful
decoding/playback of every file: PMF has a full demux gate with representative real conversions,
and the aggregate video gate checks recognition only. Wii DSP now has full one-pass PCM
comparison and automatic PG WAD discovery, but Wii audio remains partial because
loop/runtime behavior is not closed by decoded-sample parity.

| Platform / engine family | Anim | Mesh | Level + sky | Collision render | Overlay | Audio | Texture / bitmap | Video | Objects |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| PS1: Apocalypse, THPS1-4, Spider-Man/EE | C | C | C | C¹ | C¹ | C | C | C² | P |
| Spider-Man Windows (PSX-derived) | C | C | C¹ | C¹ | C¹ | C | C | C | P |
| N64: THPS1-3, Spider-Man | P | C | P | P¹⁸ | P¹⁸ | P¹⁵ | C | — | P |
| Dreamcast: THPS2, Spider-Man | P | P | P | C¹⁶ | C¹⁶ | C | C | C | O |
| THPS2X / early Xbox | P³ | C | C³ | P³ | C³ | C | C | C | P |
| THPS3 PS2 / RenderWare | C | C | C¹⁷ | C¹⁷ | C¹⁷ | C | C | C | P |
| Native PS2: THPS4 through Proving Ground | C | C | P | C | P⁴ | C | C | C | P |
| THPS4 Windows / Aspyr DAT | C⁵ | C⁵ | C⁵ | C⁵ | C⁵ | C⁵ | C⁵ | C⁵ | O |
| THUG2/THAW Xbox and Windows | C | C | P | C | P⁴ | C | C | C | P |
| THAW GameCube | C | C | P | P⁶ | P⁶ | C | C | C | P |
| DS: American Sk8land, DHJ, Proving Ground | P⁷ | C | C¹⁹ | C | C¹⁹ | C | C | C | P |
| Wii: DHJ, Proving Ground | P | P⁸ | P⁸ | I⁶ | O | P²⁰ | C | C | O |
| PSP: THUG2 Remix, Project 8 | P⁹ | P⁹ | P¹⁰ | C | P¹⁰ | C¹¹ | C¹⁰ | C¹¹ | O |
| Xbox 360: THAW | P¹² | P¹² | P | C | O⁴ | C | C | C | O |
| Xbox 360: Project 8, Proving Ground | P¹² | P¹² | P | O | O | C | C | C | O |
| PS3: Project 8 | P¹² | P¹³ | P¹³ | O | O | C | C¹⁴ | C | O |
| PS3: Proving Ground | P¹² | O¹³ | O¹³ | O | O | C | C¹⁴ | C | O |

Notes:

1. PSX-lineage games ray-cast the level SModel rather than loading a duplicate collision mesh.
   Dedicated collision mode re-emits both visible and loader-invisible faces, grouped by the
   distinct raw collision halfword rather than the PSX GPU/render word. The runtime transforms the
   serialized vertex words directly—including sprite-type vertices—and rejects collision function
   class one before reading its indices. Identity requires exact THPS/Apocalypse level-owner
   evidence, an exact v2.x TRG `SpoolEnv` registration, or a valid same-stem v2.x TRG plus the VAB
   marker retained by six legacy PS1/Dreamcast `*_g` packages; arbitrary props/characters and remote archive evidence are
   not promoted. In particular, Apocalypse's bare `death`/`war` payloads are `SpoolIn` actors.
   Across the 20 audited PSX/Dreamcast/Spider-Man Windows builds, **670 physical sources / 535
   per-build level stems** emit **2,182,243** triangles from 2,661,969 declared triangles: 478,027
   triangles belong to the runtime-skipped class, 1,699 participating triangles are geometric
   degenerates, and zero participating references are unresolved. This includes 1,396,461 visible
   plus 126,347 loader-invisible face instances, with 243 authored collision-flag values and 177 on
   runtime-participating faces. Any rejected face record, invalid object reference, or invalid
   participating vertex reference makes the whole collision view fail closed; skipped-class indices
   are deliberately never dereferenced. The PS1 subset is 567 sources / 442 stems / 1,858,481
   emitted triangles. Spider-Man Windows contributes 67 exact registered environments / 163,702
   emitted triangles; its unregistered `zArt_G` payload is excluded. The dedicated Windows
   composition sweep now parses and exports all **67/67** registered environments, retaining **57**
   authored backdrops and **25** sky-bearing documents / **55** sky meshes / **8,515** sky triangles.
   Their standalone main geometry is **182,718** triangles and main-plus-sky is **191,233**; `zArt_G`
   remains standalone. A strict fallback repairs L1A2a only when its ordinary bank emits no sky: the
   exact same-owner v2.1 TRG must register that geometry, AUTOEXEC must select one unique different
   named `.psx` bank, and only explicit `BackgroundCreate` hash joins are appended. The alternate-bank
   path never runs geometric fallback or expands colocated background flags, so unregistered donor
   props and pickups remain excluded. Missing, malformed, or case-ambiguous owners preserve the
   original main/backdrop and GLB. An all-build content census over
   **444** non-GBA PSX-lineage `*_G.psx` candidates finds exactly **34** qualifiers (11 PSX prototype,
   11 PSX final, one Dreamcast prototype, 11 Windows); only the four L1A2a copies activate, each with
   the same **+3 meshes / +513 triangles** and validated three-mesh GLB delta.
2. The aggregate content-gated manifest accepts 331 of 335 STR candidates; the four rejects
   are an AFS audio archive or non-video payloads, not missing video decoders.
3. THPS2X `.ANIM` files are frontend timeline forests, not skeletal animation, and remain
   inspection-only. This is not the whole character-animation family: THPS2X and THPS2
   Dreamcast also ship PSX v4 character containers handled by the shared decoder.
   `PsxFormatRevisionCrossGameTests` pins that distinction from Spider-Man Dreamcast's v6
   characters. A whole-family THPS2X character-to-rendered-mesh playback gate remains
   unestablished, so the end-goal animation cell is partial, not inspection-only or complete.
   DDM level
   composition now reads the exact `<level>_t.trg` `BackgroundCreate` registrations: all 500/500
   authored commands across 24 level families resolve to 25 unique background objects. Twenty
   families author sky geometry and four author none. Sky layers retain authored paint order,
   backdrop colour, placement anchor, and camera-lock semantics. The corpus also has 104 exact-stem
   DDM/PSX structural pairs, all with non-super PSX revision 6, but only those same 24 complete
   authored-level families are promoted to overlay support. They contain 19,527 collision
   objects/meshes and 328,442 structurally valid faces (306,154 visible plus 22,288 hidden
   collision-only), emitted as 485,549 non-degenerate overlay triangles; 89 other declared face
   records fail structural gates. Directly viewing a `.psx` remains partial collision rendering
   because the ordinary display path intentionally omits the hidden collision-only faces.
4. The overlay resolver is deliberately opt-in and exact: same owner/directory and same stem,
   with byte-order/content validation. The loose corpus has **3,365/3,620** `.geom.ps2` files with
   an exact `.col.ps2` companion and **90/192** `.scn.xbx` files with an exact `.col.xbx`
   companion, plus **29/29** THPS4 PC delimiter-free `*scn.dat` → `*col.dat` pairs. Many of the
   broad PS2/Xbox counts are object assets, so they are not claims of level coverage; THPS4 PC's 13
   authored main levels are separately corpus-gated with render composition and overlay. THPS4 PS2's
   13 canonical loose main directories contain no exact same-owner `.col.ps2` or `.col`; instead,
   their shipping manifest selects thirteen collision PREs and two separate editor-shell PREs.
   All fifteen strict compressed-v2 containers hold one exact owned v8 payload: **10,766 objects,
   538,221 vertices, 486,113 authored faces**, emitting **485,334 overlay triangles**. All **9,545**
   render-object nodes join unique collision checksums with float-rounding-bounded header boxes;
   each component additionally provides a same-object non-degenerate triangle coordinate anchor.
   Both editor components are transactional, and their explicit dictionary-space provenance does
   not claim PRK/custom-park instancing. Direct `SKATE4.WAD`, selected skies/shells, residue, and
   rejected ownership do not acquire generic fallback. See [THPS4 PS2 collision](formats/thps4-ps2-collision.md).
   THUG PS2 is another strict packaged exception:
   38/121 direct GEOMs are manifest-owned mains whose selected raw collision PRE contains one exact
   little-endian v9 COL; the other 83 canonical GEOMs reject terminally. The 2004-08-22 final THUG2
   PS2 tree is separately gated by two exact
   shipping manifests: 30/90 GEOMs are shipping normal/network mains and own a strict same-stem v10
   COL; the other 60 are terminal non-owners. The same gate operates on direct root-`DATAP.WAD`
   members without extraction; all 272 relevant archive payloads match the extracted tree. There
   is also a distinct THUG2 Xbox/Windows final-build gate. Exact per-layout hashes for both shipping
   QB manifests admit 15 Xbox extracted-PRE mains, 15 Windows extracted-PRE mains, and 30 Windows
   direct normal/`_net` mains. Those **60 physical owners** compose the unsuffixed authored sky and
   independent main/sky TEX namespaces before an exact v10 COL overlay. Their source census is
   **2,483,548 main + 10,268 sky triangles**, **27,328 texture records**, and **51,989 collision
   objects / 1,988,889 collision vertices / 1,694,421 collision faces**; 40,981 collision objects
   share a nonzero checksum with their main scene. Sky, editor/residue, ambiguous, cross-owner, and
   damaged-manifest paths reject terminally. There are no exact loose `.scn.xen`/`.col.xen` pairs in
   the measured corpus. NGC is admitted only by
   the stronger external-pool proof in note 6; PS3 and hashed `.mdl.xen` pairings remain excluded
   rather than guessed.
5. THPS4 PC's delimiter-free families now all route through strict payload gates: **601/601
   `*tex.dat`, 880/880 `*img.dat`, 601/601 `*col.dat`, 420/420 `*skin.dat`, 152/152 `*mdl.dat`,
   29/29 `*scn.dat`, and 1,966/1,966 `*ska.dat`**. `data/scripts/Levels.qb`, not filename
   resemblance, supplies the 13 authored sky/main joins and two editor shells; this preserves the
   Motox → Hof_Sky exception and excludes unused Can_Sky/Pink_Sky residue. The static scene files
   retain materials, hierarchy placement, textures, and exact EOF; SKA uses the port's shipped
   2,048-entry Q/T compression tables and reaches the shared animation export IR. Media adds 3,612
   DEE, 47 SMO, 506 WAV, and 27 TGR files.
6. NGC collision topology, BSP metadata, and intensities parse, but vertex positions live
   outside the collision file. THUG decompilation shows `mp_raw_vert_pos` binding to the loaded
   render scene's position pool, so THAW GC now renders only a proof-bound subset. Loose ownership
   requires one exact same-directory stem; hash-named entries require one typed COL and one typed
   scene in the selected PAK directory. Both then require matching object count/checksum/order,
   exactly one static-or-skin pool with `totalVerts` positions, finite coordinates, valid face
   ranges, object and scene bounds (the audited static and skin winners both require the format's
   1/32-unit collision/render precision), and real non-degenerate geometry. The canonical loose
   census accepts **210/722** (23 static MDL and 187
   skin), declines 495 incompatible non-empty families, and records 17 authored-empty families.
   The 680 PAK-expanded typed-entry copies yield 225 accepted, 289 declined, and 166 empty. No
   cross-directory/name proximity, size-only choice, or fake coordinates are used; standalone
   collision fails closed and optional scene overlay fails open. Wii stays inspection-only because
   its scene dialect/ownership is not proved by this THAW-specific gate.
7. Sk8land has 77 models with 11,156 applicable clips. DHJ's 322 and Proving Ground's 467
   applicable bindings are not character-model denominators: saved independent classification
   divides them into **129 drawing models + 193 camera stubs** and **135 drawing models + 332
   camera stubs**, respectively. The current C# corpus gate reports 128 and 131 documents with
   baked animation; camera stubs must not be counted as failed character exports. Read-only raw
   GX research finds singular used bind matrices in seven DHJ drawing models and none in PG.
   All seven now use original local vertices and identity inverse binds in production,
   raising DHJ's baked drawing count from 121 to 128. Five of those models share
   authored planar geometry that still moves and emits nondegenerate triangles; replacing its
   zero scale would alter real source data. The classification and hashed witnesses are saved in
   `TestOutput/nds-singular-bind-recon.py` and `.json`; the subsequent production gate is
   `TestOutput/nds-singular-verifier-20260906-7d82f831/run-02`.
   A [pre-integration affine diagnostic](backlog/nds-affine-animation.md)
   reconciles all 789 bindings, 87,570 drawing frames and 1,396,587 matrix samples.
   The pre-integration diagnostic isolated seven singular-bind omissions; cloudcover and all four
   PG omissions still fail decomposition despite invertible binds. An already-baked PG
   clock has up to 6.45% relative linear-matrix coefficient residual after
   normalization, so baked counts are not lossless-motion proof. All seven restored
   models pass 3,748 source frames and 1,402,692 CPU corner comparisons; all sixteen
   corpus/synthetic GLBs validate without errors/warnings. Posed camera framing
   and byte-matched textured browser playback are verified. The custom `.blend`
   route now also passes all seven models, 3,748 source frames and authored poses
   before/after save/reopen: 2,803,596 corners, maximum normalized error 4.85204e-7
   against an unchanged 1e-6 gate. Exact zero scales, UV/colors and all twenty
   packed PNGs survive; scoped portable unlit material/pixel and complete saved
   timeline checks pass. The explicit identity-rest/raw-local representation does
   not remove the ordinary non-rigid bind guard or prove general affine support.
   See the [Blender integration evidence](../TestOutput/nds-blend-int-20260906-f183d04e/README.md).
   Native timing, between-key interpolation, live GUI verification and native
   shading remain open; finite placeholder normals are not a lighting-fidelity proof.
8. With the Wii GX directory and pass layout, a source-level probe admitted **392/392**
   Downhill Jam and **1,199/1,199** Proving Ground Wii scene, model, and skin files.
   Full level and sky composition and packaged app verification remain open.
   [Wii mesh checks](development-status.md#downhill-jam-and-proving-ground-wii-meshes)
9. PSP GE parsing exports 9,509 base meshes. A dedicated native-character audit accepts
   **5,198/5,200 skins** (Remix 3,316; P8 Final 941; P8 Rev1 941), covering **98,718 draw groups and
   6,038,438 weighted vertices**. Every group has `BONEMATRIXNUMBER 0`, exactly the declared 1–8
   `CALL` palette entries (`callArgument / 0x40` is the bone ordinal), and every serialized u8 weight
   record sums to 248. Declared width is not active influence count: after lossless sparse-lane decode
   and positive-lane compaction, the corpus maximum is **three active positive influences**. The
   existing four-lane `JOINTS_0`/`WEIGHTS_0` path therefore represents every accepted vertex
   losslessly; the previously proposed `JOINTS_1`/`WEIGHTS_1` extension is unnecessary. Export uses
   `/248` as a corpus-derived portable normalization, not as an unevidenced claim about the native
   runtime's arithmetic.

   **Native GE skin/model embedded decoding and authored-UV base binding are implemented;
   full material appearance remains partial.** All 9,509 accepted native payloads retain their
   geometry. The 9,328 textured files expose 27,703 per-file texture states / 109,729 authored
   mip states, with no out-of-blob pixel reads or indices outside loaded palettes. Three pinned
   PSP executables prove blob-relative address relocation and inherited RGBA8888 CLUT setup.
   Per-PRIM materials retain texture enable, wrap/filter, alpha/blend, mapping, and culling state;
   `FF` does not reset it and `LOADCLUT` latches the palette at command time. The shared model
   parser now supplies embedded images to rigid/skinned/animated exports without external
   companion guesses. Short wide mips use actual fixed GE tiles, including the three blimp copies.
   Explicit known front-face state now projects single-sided rendering and exact list/strip
   winding for 636 draws; four enabled draws without a front-face setting remain unresolved.
   Blender now uses a scoped PSP alpha shader: material/vertex/texture alpha, authored uniform
   image alpha, normalized mask cutoffs and supported GEQUAL test-before-blend coverage are
   preserved without the legacy Xbox/PS2 heuristics. This is a float projection, not native
   byte-rounded GE coverage; the combined operation remains unprojected in standard glTF.
   PSP material primitives now use Blender `FLOAT_COLOR`, preserving authored RGBA4444
   multipliers exactly instead of rounding them through byte-backed sRGB storage. Actual
   saved/reopened synthetic pixels and six real lit/unlit models across all three builds pass;
   their source geometry/UVs and all 32 authored mip images remain exact, and six GLBs validate
   without errors/warnings. Raw material specular `57` RGB24 and `5B` float24 payloads also
   survive material identity, manifests and GLB extras with missing distinct from zero.
   The explicit PSP gate passes 193 tests, including independent raw/parsed state comparisons
   for all 1,023,922 draws (9,492 nonzero values for each register). Neither change applies
   native lighting/RGB doubling. Remix's extended instruction/relocation witness establishes
   runtime-state dependency, not a fixed address, default light values or asset ownership.
   See the [color/state integration](../TestOutput/psp-color-int-20260906-7c6a1e2d/README.md)
   for the surrounding-regression and build scope; native appearance remains partial.
   The native-aware viewer now applies the same supported floating-point GEQUAL/full-mask
   test before standard source-alpha blending, including untextured draws, and protects PSP
   hard MASK thresholds from the generic alpha-to-coverage heuristic even without authored
   mips. The source census contains 122,147 eligible draws in 5,464 physical files; 121,820
   have nonzero thresholds. Consumer annotations do not erase portable/native fidelity gaps.
   This combined-alpha increment passes 212/212 targeted tests and the default non-GBA suite
   passes 4,782 with zero failures (1,127 explicit cases not run, ten skips). Three fresh
   three-build witnesses export 68 triangles with zero Khronos errors/warnings/infos.
   Both source and deployed browsers pass 44 GPU cases / 88 pixel readbacks plus exact
   discard/keep queries each, and nine actual models plus three fallback/MASK variants.
   CLI/test and Windows GUI builds pass; deployed viewer assets match source hashes.
   See the native texture contract's verification snapshot; artifacts are under
   `TestOutput/psp-ge-alpha-1788629163988`.
   The native-aware browser additionally projects the five measured fixed-weight,
   additive and reverse-subtractive RGB equations, with their supported preceding alpha
   tests. The source population is 10,576 nonempty PRIMs in 631 files; this includes
   6,356 still-unbound generated-coordinate draws and a degenerate fireball template,
   so it is not a count of newly complete renderings. Source pixels/raw flags and
   portable GLB fallback remain unchanged. Depth settings remain portable, double-sided
   draws use one pass, and destination-alpha preservation is explicitly not PSP stencil
   emulation. Native integer arithmetic and global submission order remain unimplemented.
   This RGB-blend increment passes 229/229 targeted tests and 3,115 actual-Three Node
   assertions; the default non-GBA suite passes 4,798 with no failures (1,128 explicit
   cases not run and ten skips). Source and deployed browsers each pass 53 GPU cases /
   212 readbacks, two depth checks, 17 actual models plus three fallback variants, and
   four native-pose clips with eight retained CPU-oracle comparisons. Eight fresh GLBs /
   2,217 triangles have no Khronos errors/warnings; the copperbike's 134 unused-UV infos
   remain expected. Both builds pass and deployed assets match source. See
   `TestOutput/psp-ge-blend-verification-1788631857186` and the native texture contract.
   PSP mixed Repeat/ClampToEdge materials in Blender now sample each axis independently
   with explicit base-level bilinear taps. This fixes repetition/seam behavior but its shader
   does not sample authored lower mips or reproduce quantized filtering; equal-axis and other
   platforms' samplers are unchanged.
   This does not claim native lighting, RGB doubling, generated environment coordinates (8,026
   draws), or every blend/alpha combination. Those gaps are named in GLB/Blender
   metadata; generated-coordinate draws are not falsely textured with stored UVs. All native
   model mip images are now retained: GLB carries a versioned source-slot library for bound
   materials, the viewer uses those exact levels with WebGL sampling, and Blender packs every
   level as data with persistent mappings. Ordinary glTF, CPU still rendering and Blender's
   shader remain base-image projections. The independent source census has **109,729 images /
   62,492,053 pixels**, with zero WebGL-overlong chains; `.psp_level` is a separate dialect. See
   [the native texture contract](formats/psp-ge-mesh-textures.md).

   The authored-mip increment passes **203/203 targeted tests**, including the full native
   model pixel gate, and **115 final focused tests** (one explicit case omitted there already
   passed in the full run). With Blender enabled, the default non-GBA run passes **4,774**, with
   **1,127 explicit cases not run and ten skips**, zero failures. Fourteen GLBs / 13,330 triangles /
   16 clips retain 264 bound mip images and pass Khronos with no errors/warnings; the blimp's
   24 unused-UV information messages remain expected. All 14 Blender files reopen with 268
   retained images, including four unbound blimp images; 168,215 bound logical RGBA pixels
   match GLB exactly. Both source and deployed-GUI browser runs pass eight actual views and
   six GPU cases / 22 pixel readbacks each without JS/WebGL errors. CLI/test and Windows GUI
   builds pass, with deployed viewer/importer assets matching source hashes. This is authored
   image retention and WebGL sampling, not native GE
   LOD/lighting or a native Blender mip shader. Evidence is in
   `TestOutput/psp-authored-mips-1788626940000`.

   The preceding mixed-axis follow-up passes **159/159 focused GE tests** with no skips, including
   **86** independently checked Blender sampling cards on black and grey backgrounds. The
   default non-GBA run passes **4,690**, with **1,149 skipped/not-run cases**, zero failures;
   both builds pass. Two real mixed-wrap assets (158 triangles) export to GLB and Blender,
   pass Khronos without errors/warnings/infos, and reopen/render. Identically framed before/
   after views confirm the authored tape's U repetition is restored. Scope is base-level
   portable sampling, not native mipmapped appearance. Evidence is retained in
   `TestOutput/psp-ge-sampler-1788607137458`.

   The preceding Blender-alpha follow-up passed **156/156 focused GE tests** with no skips, including
   30 synthetic alpha/RGB cases under each of two source-kind containers rendered on both
   black and grey EXR backgrounds. The default non-GBA run passes **4,688**, with **1,148
   skipped/not-run cases**, zero failures; both builds pass. Five real native assets export
   to GLB and Blender (58 triangles / 9 materials / 7 GLB images), pass Khronos with no
   errors/warnings/infos, and reopen/render in Blender. See
   `TestOutput/psp-ge-alpha-1788605621132` for retained evidence.

   The preceding culling/lighting-state follow-up passed **722 targeted tests**, including the full raw
   state gates and a real Blender culling round trip, with zero failures/skips. The default
   non-GBA suite passes **4,679**, with **1,146 skipped/not-run cases**. Both builds pass.
   Fifteen fresh GLBs (13,520 triangles / 168 clips / 80 images) pass Khronos without errors or
   warnings; 20 software views complete. These retain the same bounded appearance scope.

   The preceding native-texture increment's final targeted run passed **681 tests**, with zero failures
   and one optional Blender-dependent skip. It includes the full 9,509-payload pixel gate,
   all 668 static PSP levels, the 649 physical CUT rigs, and all 4,629 supported clip compositions.
   The wider default non-GBA suite passes **4,642**, with **1,143 skipped/not-run cases**;
   explicit corpus cases are exercised separately by the targeted run. Both GUI and CLI builds
   succeed. Fresh exports cover **43 GLBs / 58,108 triangles / 477 clips / 250 images**, all with
   zero Khronos errors/warnings, and **30** software review renders succeed. The blimp's remaining
   unused-UV information messages correspond to explicitly unprojected environment materials.
   These are pixel/binding/structural checks, not a claim of game-identical material appearance.

   All associated skeleton payloads parse: Remix 649/649 files / 318 unique payloads / 2–55 bones;
   P8 Final 38/38 and Rev1 22/22 files / nine unique THAW-layout payloads / 6, 15, 30, 39, or 52
   bones. A caller-selected plain `.ske` now enables the weighted mesh path without directory,
   stem, count, or proximity inference. Authored automatic ownership remains narrower: physical Remix
   `.cut.psp` GUI archive scans and direct `mesh` inputs now apply **561** unique skin/rig bindings whose CIF/cifstruct object and SKE
   NameKey both resolve inside the same CUT. All 649 local SKE payloads pass the exact dropped-checksum
   cutscene-layout gate, all 561 owners pass complete positive-joint range validation, and a real multi-rig
   Peach CUT pair emits weighted GLB end to end through that same backend path. The other 154 skins remain
   ownerless rather than falling back to order, filename, proximity, or compatible bone count; the GUI leaves
   those rows rigid and direct CUT CLI input exports only authored pairs. Physical Project 8
   `.pak.psp` GUI archive scans and direct `mesh` inputs now bind **three relations in Final and the same three in Rev1**.
   Two forklift drivers use the package-local cutscene object manifest; the school banner uses
   `scripts/profile_levelobj.qb.psp` in the exact same-build `datap/pak/qb.pak.psp` + PAB.
   The reader retains raw PAK type/+0x0C asset IDs without changing historical names or `Crc`.
   Literal model paths and SkeletonName aliases select unique local members; strict little-endian
   THAW SKE validation and all positive source lanes must pass before weighted output. Missing,
   duplicate, malformed, cross-backend, extracted-only, or unowned evidence binds nothing.
   This establishes rigged mesh output, not animation attachment or runtime placement of these objects.
   All six real weighted GLBs pass Khronos validation with zero errors/warnings; the driver skins
   emit 1,259 and 1,226 triangles and the banner emits 640 triangles in each revision.
   One Remix CUT still demonstrates why guesses are invalid—it contains 13 skins and ten rigs—while
   a P8 PAK contains two skins and two distinct 52-bone rigs that only its script disambiguates.
   Project 8's
   **1,608/1,608 `.ska.psp`** files now route through directory discovery and the `ska` CLI and
   parse exactly: Final and Rev1 each contribute 804 files / 11,494,292 bytes / 21,306 tracks /
   1,404,353 quaternion keys / 169,062 translation keys, and the two relative-name populations
   are byte-identical. Per build, 402 files are compressed 52-track character clips and 402 are
   named one-track PLATFORM object clips. The latter can use the existing flat object-rig export;
   the former remain structural until automatic ownership, animation attachment, transform basis,
   and visual motion are proved. Compression
   tables resolve from `datap/anims`; absent table-indexed Q/T data fails closed. Recursive outputs
   mirror source paths only where stems collide, including a parent scan across both revisions.

   Remix's physical CUT animation population now has a separate, executable-proven compact
   decoder: **5,283/5,283 clips** across 68 of 78 containers, **209,628 tracks / 1,813,021 Q keys /
   981,734 T keys**. All retain the version-1 legacy envelope, with exact flags `0x06919000`
   (3,337 clips) or `0x06919100` (1,946). Per-bone size sums equal both allocations, decoded key
   counts match the headers, and only exact zero terminal alignment is accepted. The shared
   scalar Q reader is independently proved by Remix `SYSDIR/BOOT.BIN`: ELF-relative `0x172DC`
   selects bit-8 separate 15-bit timestamps, bit-15 compact bytes, and bit-16 signed scalar
   table reads at `index*8+6`; `0x16B00` expands signed components at `1/16384`. SHA-pinned
   executable tests retain that evidence. Bit 16 alone is not a compact-width discriminator;
   the adjacent THUG2 PS2 scalar correction is described below.

   **Remix attachment update (2026-09-05):** exact CIF2/CAM ownership now identifies 4,629
   supported clips in 51 catalogs, using the runtime's `ObjectName + 10 * segment` key rule.
   Physical CUT preview/export uses its exact local skin and rig; named OBA tracks provide actor
   movement, while heads follow the same-segment parent body's animated neck and world transform.
   OBA and CAM header durations need not agree: the camera drives stream transitions, OBA uses
   the shared clock and holds each final key. Own-duration bounds and exact index/name/start
   provenance remain required. This admits the two authored face-test clips previously lost to
   an artificial duration-equality gate, without a filename or two-tick allowlist.

   The exact PSP CUT skeleton reader uses runtime `InvertUniform` arithmetic, not a general
   inverse or normalized neutral Q. The difference is material for `ja_voltraman`'s 52-bone
   Megabeast rig (28 clips); all other legacy skeleton dialects keep their separate behavior.
   Head attachment evaluates `InvertUniform(IBM_neck) * (IBM_neck * animatedGlobal_neck)`
   explicitly, with the runtime's orientation-only `dummy_scale_zz` correction.
   Portable absolute clips emit Q/T and unit scale so glTF cannot retain neutral-pose scale.

   **Native-aware endpoint update:** authenticated imports now retain original integer ticks,
   raw XYZ/W-sign provenance and complete body/head pose dependencies alongside portable channels.
   Version-1 animation extras bind exact emitted node indices, without changing source joints,
   hierarchy, weights or IBMs. CPU and browser consumers evaluate complete local matrices before
   hierarchy/skin accumulation; exact and held Q endpoints keep their affine distortion. The
   browser applies them after the mixer, including seeks, and restores TRS/matrix/auto-update
   state on clip switch and unload. Blender retains the raw descriptor as action data but its
   ordinary FCurves remain explicitly labeled as the normalized approximation.

   Verification: **637/637 targeted tests** pass, including all 4,629 native descriptor/pose
   constructions and 689 physical OBA streams. The final focused rerun passes **65** tests
   (59 native-animation and six video-probe cases); its two omitted explicit corpus cases
   already pass in the targeted run. The final default non-GBA suite passes **4,735**, with
   **1,127 explicit cases not run and 24 skips**, zero failures. Fourteen fresh GLBs retain
   184 native-aware clips and pass Khronos with no errors/warnings/infos/hints. Real CPU and
   browser rendering and five Blender action-data round trips are checked; native Blender
   affine playback is not. Earlier failed video-fixture runs and the final successful reruns
   are retained in `TestOutput/psp-native-pose-1788619911717`.

   **Motion fidelity remains partial.** The native-aware path uses the explicitly defined
   independent-segment float32 input clock and direct source-key evaluator, not cinematic
   dynamic clock correction or the alternate compressed cache. Matrix arithmetic is not claimed
   bit-identical to VFPU. Interior NLERP is approximated in portable channels by SLERP using
   authored knots and adaptive quarter/mid/three-quarter checks (Q chord 0.0001, T 0.002 native
   units). Those are sampled local-curve tolerances, not an all-time vertex-error guarantee.
   In particular, native exact-key/last-key branches copy non-unit Q without normalization;
   portable unit Q loses the resulting affine distortion. Peach Bam's chest frame-zero key
   has squared length 4145/4096, producing a 2.3926% perpendicular-plane stretch that normalized
   Q omits. The new production native evaluator reproduces the independently pinned raw-byte
   weighted-vertex witness; the older normalized-reference body/head tests remain portable-only
   evidence. Native affine Blender/portable helper-node export, cinematic transitions/lifecycle,
   automatic P8 PSP attachment, and wider in-game visual validation remain open. See
   [the native pose contract](backlog/psp-affine-animation.md).

   The preceding placement/bind regression snapshot passed **450/450**, with no skipped cases, including the
   full **649 physical / 318 unique SKE** gate and **4,629 composed clips / 1,757 head clips**
   with zero missing placement contexts inside the supported catalog. The latter is a portable
   composition gate, not native endpoint-fidelity proof. Fresh AU5 (17), face-test (2), and
   Voltraman (6) exports produce **25 GLBs / 389 clips / 38,686 triangles**, all with zero
   Khronos errors/warnings; 20 software review renders also succeed. That earlier snapshot
   predates the native GE base-texture implementation above. `PspCutAnimationImportTests` additionally
   samples the actual exported Megabeast joint transforms to ensure neutral scale does not
   leak into portable animation.
   That preceding default non-GBA run passed **4,571 tests**, with **1,142 skipped/not-run cases**
   (the structured report separates 1,122 pending explicit cases from 20 other skips);
   relevant full-corpus cases are included in the separate 450-case targeted run above.
   CLI/test and Windows GUI builds both succeed, with existing warning populations retained.
10. All **668/668** Remix/P8 `.psp_level` files consume exactly and emit their static GE world plus
    embedded T4/T8 textures: Remix 80 / 80,327,774 bytes; P8 Final and Rev1 each 294 / 61,488,910.
    The authored-image follow-up independently verifies all **42,376 resources / 168,489 mip
    images / 128,669,682 pixels**, not just base images. Fixed 16-byte-by-eight-row GE tiles
    correct 45 images across 30 files, including 25 bases previously decoded as compact short
    tiles. Full parsing and inspection now validate every lower-level sampled palette index
    and fixed-tile source span. Exact-owner standalone/composed texture attachment and the
    GLB/browser mip-image contract are independent of native-model shading metadata; Blender
    retains the levels as packed data without native mip sampling. The original application,
    independent raw oracle and updated application are compared under unchanged source hashes.
    See the [level texture contract](formats/psp-level-textures.md) and
    [current integration evidence](../TestOutput/psp-level-int-20260906-b63f0a9d/README.md).
    The shared Blender color-storage follow-up now retains linear float32 RGBA
    for every portable Color layer, including both level encodings. Nineteen
    targeted cases and an actual 288-corner old/current sky save-reopen comparison
    pass; six retained packages also match 505,014 independently decoded raw
    corners. This closes the demonstrated stored-value quantization/clamping
    defect, not ordinary untextured/alpha shader projection or native lighting.
    No new broad regression/full-current-worktree build is claimed; see the
    [scoped verification](../TestOutput/blend-color-int-20260907-c40d9b1e/README.md).
    Across the three builds this is 1,785,387 strips, 8,646,324 vertices, and 5,075,550 theoretical
    triangles. The trailing 64-byte dynamic-object records remain deliberately omitted.
    Composition is evidence-gated by the same build's `levels.qb`, each structure's exact wrapper,
    and the PSP `load_level` branch—not `_sky`, basename, or proximity. Remix uniquely resolves 42
    main variants (21 single-player + 21 `_net`): 40 compose an authored sky and both Mainmenu
    variants explicitly have none. Its five editor structures author five sky/shell alternatives,
    but one shared `sk5ed` main has no unique theme, so all stay standalone; `Default_Sky` likewise
    has no packaged `Default` main. Each P8 build uniquely resolves 40 world-zone variants (20 + 20):
    36 compose a sky and `z_mainmenu`/`z_training` author none. Missions, SFX layers, `global`,
    `z_world`, and navmesh residue remain standalone because no explicit unique main ownership was
    proved. Composed documents retain runtime sky→main order, independent material/texture namespaces,
    and camera-locked sky metadata; missing/ambiguous/malformed optional composition falls back safely.
    Remix also gives every one of its 80 level containers a unique same-directory, same-stem
    `.col.ps2`: 1,426,087 vertices and 1,203,984 valid-index faces, of which 1,200,479 are
    nondegenerate. Those exact pairs support the opt-in translucent overlay. Project 8 stores
    collision inside the exact same-stem `.pak.psp` instead: the 40 manifest-owned variants in each
    build (20 normal + 20 `_net`) select exactly one renderable raw `.col`-typed little-endian v10
    entry. Across Final + Rev1 these 80 entries contain 38,540 objects, 1,816,152 vertices,
    1,504,590 valid-index faces, and 1,501,166 nondegenerate overlay triangles. Ten additional typed
    entries are structurally valid authored-empty v10 controls. All declared object/vertex/face
    partitions match, every face index is valid, and all 80 collision/render AABBs overlap. The
    remaining 254 `.psp_level` files per build (508 total) fail the manifest-owner gate even when a
    same-stem package exists, so missions, global/SFX layers, and zone residue remain standalone.
11. All 334 PSP PMFs pass the strict PSMF demux. Exactly 333 carry wholly consumed ATRAC3+
    private-stream frames; this corpus gate does not decode all 333 soundtracks. Separate real
    ffmpeg tests convert one representative of each 568/752-byte layout to PCM WAV and
    AAC-in-MP4 through OMA wrapping, plus the formerly failing 1,325-frame track with a
    sample-length check. `ICON1.PMF` is the sole authored video-only file; its conversion route
    uses explicit `-an`.
12. P8/PG next-gen SKA key streams parse under strict section and track boundaries across
    **44,649/44,649 files**: P8 X360 9,467, P8 PS3 9,467, PG X360 8,641, and PG PS3 17,074.
    PG PS3's partial animation status includes skeleton-only export with an explicit rig and
    flat-rig PLATFORM exports; it does not imply PG native character attachment or proven
    dynamic playback fidelity. Its weighted skin route now restores the GPU vertex order. Rigid levels and native PG animation attachment remain open.
    All **735** matching later-layout `.ske.xen`/`.ske.ps3` files / 6,393,196 bytes pass their own
    exact big-endian gate (280 unique payloads, 56,248 bones, 2–123 per file) and work as
    caller-explicit animation source/target rigs. A real P8 101-bone/101-track default clip exports
    a skeleton-only GLB with 200 animation channels. The same clip now attaches to a strict native
    weighted skin on both X360 and PS3 when the caller explicitly supplies two platform-matched exact
    rigs: the skin's target rig and the animation's source rig. The shipping CAS maps
    `models/Skater_Pro/pro_hawk.skin` to target QbKey `0059B561`; that 101-bone rig and
    `human.ske` have distinct poses but identical QbKey sets and all 101 parent edges, so the complete
    source→target map is exact. The default clip's v0x28 quaternions agree with the source pose after
    the shared SKA conjugation (minimum absolute dot greater than 0.999999), while its translations
    agree within 0.005. X360 and PS3 target/source/clip payloads are byte-identical, and both native
    Pro Hawk exports retain weighted geometry, 101 joints, and 200 animation channels. Partial maps,
    cross-platform rig provenance, renamed/non-exact rigs, and any non-v0x28 wrapper fail closed.
    A separate PG `board_default`/`board.ske` oracle independently proves that v0x48 keys use the
    same conjugation; PG native-mesh attachment remains disabled. The later X360 skin format
    itself does not distinguish P8 from PG, so production deliberately exposes this as an explicit
    P8-clip route on an explicitly rigged later-native target; the CAS ownership edge is a corpus
    oracle, not an automatic owner lookup. The X360 subset now also binds to a separately
    selected strict native later skin: P8 accepts **790 files / 3,380 meshes / 1,017,213 vertices /
    73,876 batches** and PG accepts **716 / 3,229 / 1,199,803 / 102,268**. Every accepted mesh has
    an exact stated table, standard 0x30-byte descriptor, class-ordered k1/k2/k3 batch totals,
    class-correct zeroed unused palette slots, exact attribute/UV0 streams, and complete topology.
    The exact quantization gate admits k1 only as 0/65535 or 4/65530; k2 requires its second lane
    and a 65534–65535 sum while allowing a zero first lane; k3 requires +0x0E to dominate both +0x0C
    and the residual, permits a zero first lane or residual, and admits the observed residual-over-
    first quantizer reversal only through three LSB under a 65535 total. Palette slot 3 is always zero; the lane
    at +0x0E drives palette 0 and +0x0C drives palette 1. Maximum palette indices are 93 (P8) and
    122 (PG). Declared `AARRGGBB` `/255` colours cover **3,332 P8 meshes / 1,009,747 vertices** and
    **1,229 PG meshes / 570,268 vertices**; colour remains optional and independent of UV0. The
    authored half-float pairs `FFFF/FFFF` and `00FF/FFFF` map only that vertex's UV to zero, while
    undeclared and other non-finite values do not broaden the exact path. Declaration 36 is not
    treated as colour because the P8 population proves it aliases UV data. Only a caller-selected
    exact later `.ske.xen` file or explicitly chosen
    archive entry can activate an X360 skin; directories, basenames, siblings, cross-platform PS3
    rigs, and implicit archive ownership never do. The writer preflights every positive source
    influence before emitting any skin. PG's live `riggerintro_main/cutscene` demonstrates why: its
    same-stem 104-bone rig is too
    short for palette index 104 on 11 vertices / 65 emitted corners, so it falls back wholly to rigid,
    while an explicit 105+-bone later rig is in range. P8 v0x28 discovery, preview, and export are
    enabled only under the explicit two-rig/full-map gate above; P8 PS3 uses the distinct exact mesh
    binding in note 13. PG v0x48 attachment, automatic ownership, PG PS3 rigid levels, and visual motion
    fidelity beyond the default-pose oracle remain unproved.
    Separately, all **348** THAW X360 `.ske.xen`
    files / 1,239,748 bytes pass the earlier exact THAW layout (230 unique payloads, 11,785 bones,
    2–52 per file). The strict THAW-only scene path now parses **2,386/2,386 `.skin.xen` files** /
    103,657,520 bytes into 7,136 meshes and 1,188,075 vertices, including the exact palette and
    normalized one-to-three-joint weight lanes. Only a caller-selected exact THAW `.ske.xen` can
    activate skinning; implicit companions, renamed/legacy rigs, and later P8/PG layouts stay closed.
    That same exact selection now makes the WinUI row animatable: folder/archive discovery, optional
    QbKey source-rig mapping, preview, GLB, Blender, and GIF export all retain the click-time target-rig
    identity, while replacement or clear invalidates stale discovery and preview work. A real 52-joint
    `Ped_Female` skin plus walk clip exports 42 animation channels. Attribute lanes beyond proven UV0
    remain opaque.
    The bounded v3 material slice now ships on that exact THAW skin route. All 2,386 skins parse
    **7,245 fixed 0x1DC-byte records / 18,383 authored passes**, every one of 7,136 mesh checksums
    resolves locally, and malformed headers/sizes/counts, duplicate material IDs, unsupported roles or
    addressing, non-finite proven colors, and unresolved mesh references fail closed. Source slot zero supplies the
    visible base texture, proven U/V addressing, and sidedness. All **8,114 role-zero color passes** and
    **10,269 auxiliary-role passes** retain source order plus raw flags, checksum, vec4 bits, packed
    blend, and packed addressing in native metadata. Blender manifests carry all of them.
    Material-scoped GLB extras carry the same records for the 7,136 referenced materials (**8,005** role-zero
    and **10,157** auxiliary passes). The 109 table-only materials remain in the document/Blender
    manifest but have no GLB material node to attach to. None of these unproved fields feeds the legacy
    multipass compositor.
    Across all 334 exact Windows/X360 twins, the unrelated readers agree on all 1,114 materials'
    role-zero pass counts, texture sequences, colors, addressing, sidedness, and effective nonzero
    cutoff state. Exact same-directory naming proves **2,350** texture owners (334
    `.skin.xen`→`.tex.xen`, 2,016 `.skin.skin.xen`→`.tex.stex.xen`) whose 12,914 dictionary records
    contain all **18,259/18,259** nonzero authored references. The remaining 89 references occur only
    in 36 ownerless skins, which deliberately stay untextured; explicit paths, remote archive matches,
    subdirectories, and malformed/PS3 dictionaries cannot override ownership. Blend, numeric cutoff,
    material-color multiplication, name-like checksum, base flags, draw order, and later role-zero
    compositing remain metadata-only rather than guessed, so this is robust base-material support—not
    a claim of full v3 render-state parity.
13. Project 8 PS3 has a validated native-skin subset: **615** exact `.skin.ps3`/same-directory
    `.skiv.ps3` pairs retain **1,719 meshes / 482,480 vertices / 33,855 position-weight batches /
    653,929 raw triangles**. The model writer emits **653,648** nondegenerate triangles, and declared
    `AARRGGBB` `/255` colour covers **1,710 meshes / 481,499 vertices**. Positive-weight joint indices
    span 0–88. All **161** Project 8 `.ske.ps3` files pass the exact later-layout gate (142 unique
    payloads); their unique SHA-256 set is exactly equal to the 142-payload Project 8 X360
    `.ske.xen` set, independently proving the shared bone order/layout without widening the runtime
    domain. Binding requires a caller-selected exact `.ske.ps3` file or explicitly chosen archive
    entry and preflights every positive influence across the complete decoded source before emitting
    any skin. It never infers ownership from basename, directory, proximity, or bone count: 96 of the
    161 PS3 rigs are large enough for the corpus-wide maximum, so a merely in-range rig is not an
    identity proof. Proving Ground PS3 skins store a destination vertex slot at +0x1C of each 32-byte
    CPU skin vertex. NMT scatters positions, normals and weights to these slots before applying VRAM
    attributes and strip indices. The original Tony Hawk mesh matches every one of its 6,297
    oriented Xbox 360 triangles, including its 13 material groups, normals, UVs, RGBA colors and
    weights. The retail v4 shader library identifies the base diffuse sampler for Tony’s seven
    shader templates. His local texture dictionary supplies 11 of the 13 material references.
    Layered effects, shared texture bindings, PG native animation and rigid levels remain open. The explicit
    P8 v0x28 two-rig/full-map animation route in note 12 covers this P8 PS3 skin subset; automatic
    owner selection, PG animation attachment, and visual-motion validation beyond the default pose
    remain open.
14. PS3 IMG accepts 2,851/2,853 descriptors; the two rejects are physically truncated payloads.
    Separately, every one of the next-gen TEX corpus's **3,570 non-empty PS3 dictionaries / 23,090
    records** has decoded pixels. Exact named/type-hash twins cover 2,388 / 15,573. Same-build
    byte-identical dictionaries cover 1,083 / 6,577 only when all eligible exact-length owners have
    byte-identical payloads. Authoritative raw PAK ownership covers the last 99 P8 dictionaries / 940
    records: 19 / 91 exact-name entries and 80 / 849 collision-renamed/indexed entries. Indexed pairing
    requires the complete typed populations to agree on count, preserved order, name CRC,
    collision-neutral logical stem, and declared payload size; 877/877 independently named controls
    confirm the ordinal invariant with zero counterexamples. Raw, wrapped, and PAB-backed archives
    share the archive reader. Mutually inconsistent exact-name spellings, conflicting content
    payloads, short owners, cross-build matches, duplicate descriptor keys, incomplete populations,
    and metadata mismatches are rejected rather than guessed.
15. **N64 ROM effect/fixed-cue Audio-tab integration ships (2026-09-05).** A complete audited
    big-endian `.z64` opens as one lazy ROM parent, with exact effect/cue child identities,
    finite WAV preview and batch export through the shared Core catalog/publication adapter.
    Folder scans and full ROMs nested in archives use the same session context; detached bank
    inspection and caller-rate raw-wave controls remain CLI-only. Metadata enumeration does
    not decode PCM; unavailable rows retain reasons and cannot start preview. Batch export
    separates effect/cue namespaces and retains every row in `catalog.json`; per-file staged
    publication preserves sources and an `inProgress` report marks interrupted batches.
    All four ROM exports pass: **4,475 WAVs = 1,680 effects + 2,795 fixed cues**, plus 377 explicit
    unavailable rows (297 no-play, 80 runtime-state-dependent). Full RIFF/fmt/data/smpl framing,
    catalog identities/statuses/output paths and unchanged source hashes are checked. Actual
    Windows THPS2 checks prove ROM selection/expansion, effect and cue transport/seek, visible
    no-play reasons with disabled controls, and nonplaying parent selection. This is not an
    exhaustive live UI race or GUI export-button gate; folder/archive and stale-work behavior
    additionally have service/source-contract tests and review. See the
    [increment evidence](../TestOutput/n64-audio-tab-20260905/README.md).
    The effect/cue reference gates below do not establish music/sequence playback.
    N64 direct effect playback is complete for the proven initial-event boundary in the four audited
    final ROMs: all 1,680 BFX effects resolve through 1,775 PTR waves at the exact returned 22047 Hz
    mixer rate, applying signed base-note/fine-tune and effect-note pitch with Nintendo's runtime
    polynomial. `n64-audio-decode --effect` now bakes the source-derived envelope, intrinsic volume,
    squared low-level gain, and equal-power pan into stereo PCM. Controls advance on 60 NTSC callbacks
    per second with fixed channel tempo 409, or 409/256 logical ticks per callback (95.859375 ticks/s).
    The active `N_MICRO` path uses an additive linear gain rate updated once per eight mixer samples;
    it is not an exponential ramp. Finite events hard-stop when the interpreter crosses the note end,
    before release processing, so looped stored waves are materialized only through that stop and emit
    no `smpl`. All 320 stored ALADPCM loops are infinite; among the 359 effects that reference 314
    distinct loop waves, output contains 331 direct stored-wave loops, 27 finite hard-stop
    materializations without a loop, and one `logicalEffectCycleApproximation` loop for the sole
    repeating effect.
    Static cue targets are closed for every audited bank; mutable runtime ownership is not guessed.
    `n64-audio-decode <ROM> --cue-bank <exact-carved-source> --cue-index <record>` now renders
    each single fixed target through that same initial-BFX path. This makes **2,795 cue records / 595
    build-local distinct BFX effects** directly reference-renderable (THPS2 589/187, THPS3 510/155,
    Spider-Man 1,696/253). The 297 executable-proven no-play records and 80 live-state records fail
    before destination creation. Exact bank spelling is case-sensitive, and corpus representatives
    with nonzero route flags produce byte-identical WAVs to their resolved direct `--effect` targets.
    THPS2 therefore has **589 fixed BFX targets + 34 executable-proven no-play sentinels + 48
    live-state choices = 671 records**. Of those choices, 15 arise during alias lookup: twelve (`F4`,
    `13C`, `156`, and `157`) have exhaustive
    target/no-play outcome sets. The three `158` records retain an unestablished outcome when their
    guards pass with a selector outside the three proven cases; a cue-bank path/hash does not prove
    which owner is live at playback time. Another 33 THPS2 records and 32 THPS3 records carry compiled
    target bit `0x8000`; a second pinned helper selects the low target or an exact alternate BFX from
    live manager state. THPS3 is therefore **510 fixed + 30 no-play + 32 live-state = 572**.
    Spider-Man's independently pinned
    482-entry big-endian `u32` table supplies **1,696 targets + 233 full-word `0xFA0` no-play =
    1,929**, preserving its packed class bits separately from the effect index. THPS1 has no cue
    banks. Raw `aliasRaw` remains `u32`; THPS2/3 lookup masks it to the low 16 bits while Spider-Man
    uses the full 32 bits, and schema v4 exports the resulting `lookupAlias`. Disk word +4 is now
    correctly named `falloffRaw`, not pitch: SHA-pinned positional consumers use it as the attenuation
    outer bound with `raw >> 3` as the inner bound. THPS2/3 non-positional consumers ignore it and
    cue volume; Spider-Man applies `volumeRaw` as unsigned Q4.12 before a separate 3/4 wrapper gain.
    The boot-pinned queue handoff and handle-volume setter prove that every inspected Spider-Man
    consumer computes `((callerOrFalloffVolume * volumeRaw) >> 12) * 3 >> 2`. Nonzero cue volumes
    still need the missing caller/position input, but zero annihilates it before either truncating
    shift. Production therefore applies volume only to the two exact zero records in
    `sfx/032.sfx.n64` (records 49/50, aliases `0x19A`/`0x19B`, effects 20/19), guarded by exact
    bank SHA, raw record bytes, resolved target/routing fields, and every required executable evidence
    range. Record 50 renders 7,993 all-zero PCM frames; record 49 retains only four ±1 samples from
    the native initial `N_MICRO` ramp across its unchanged 3,509 frames. The other **1,927**
    Spider-Man records, including 285 above-unity values, receive no inferred scaling; THPS2/3
    likewise receive zero overrides.
    A standalone bank has no exact boot binding, so its manifest labels these names as an audited-N64-
    family consumer inference rather than claiming that its particular input was executable-pinned.
    All four N64 audio JSON inspectors and WAV decode now materialize a sibling temporary file before
    replacement, pin linked/junction parents, conservatively reject source aliases, and remove staged
    output on failure or cancellation.
    Most packed target high bits select route/voice-management classes. On THPS2/3, `0x8000` is
    separate from the true `0x7C00` route mask and can change which BFX bytecode is referenced through
    that live-state helper. The schema records all of these consumer/dispatcher evidence ranges and explicit
    `notApplied`/`notExecuted` statuses. It also records
    typed code/data evidence, exact selected BFX/PTR source/size/SHA-256 and binding basis, runtime
    state layouts, exhaustive branch alternatives, and unestablished outcomes. Except for the two exact
    zero-volume records above, the isolated cue route applies only `aliasRaw`; falloff, cue volume,
    route management, positional/caller state, handle controls, and later dynamic changes are preserved
    or disclosed but not rendered. The shipped
    corpus contains no later reachable BFX command beyond the already-rendered initial event: 1,339
    reachable stops, 340 indefinite notes with unreachable stops, and one wrapper repeat. The stored-rate
    WAV does not emulate native RSP pitch resampling. Because the absolute API-call phase within a
    mixer microframe is unavailable, it normalizes that phase to effect start. The sole repeat carries
    its 24.8 deadline remainder, producing 111/112-callback restart gaps. A phase-complete player/mixer
    loop would span 9,407 notes and about 777 MiB of stereo PCM16, so the compact output deliberately
    advertises a stable `logicalEffectCycleApproximation` instead.
16. THPS2 and Spider-Man Dreamcast use the same PSX-derived collision contract as note 1. Their
    exact subset is **36 sources / 26 per-build level stems / 160,060 emitted triangles** from
    210,931 declared: 50,793 are runtime-skipped and 78 participating triangles are degenerate. The
    default render remains unchanged; collision is a default-off overlay which adds the
    loader-invisible surface and preserves its raw classification.
17. THPS3 PS2 composition is read from the shipping `SKATE3/Scripts/levels.qb`, never inferred from
    filenames. Its 13 single-player mains resolve to 11 authored sky BSPs and 11 unambiguous backdrop
    colours. Foundry and Warehouse explicitly author no sky; Tutorials maps `Tut.bsp` to the exceptional
    `Sk3Ed_Bch_Sky.bsp`. Sky primitives are camera-locked and retain a separate TXD/material namespace.
    Collision uses the same BSP topology, but the Neversoft atomic extension stores a version-6
    side table with one little-endian `u16` flag per triangle. Of 43 BSPs, 39 non-empty runtime
    worlds have a complete usable table and emit **771,579** overlay triangles from 772,002 source
    triangles across 394 raw flag values; 423 geometric degenerates are omitted. Three DCC/source
    BSPs correctly lack the runtime extension and `Ware_Test10.bsp` is authored-empty. Main-level
    composition overlays only the main world, never its camera-locked sky, and default output is
    unchanged.
18. N64 render-bank blob B stores two independent halves per triangle: the low `u16` is the PS1
    DISC render word, while the high `u16` carries the collision/trigger classification. An
    independent THPS1 School join compares literal PSX visible-plus-invisible faces with all placed
    N64 bank triangles after the production quad split and per-corner matrix transform. It finds
    **7,031 uniquely owned, position-identical participating triangles**: 6,985 retain the complete
    high word and all **7,031/7,031** retain its low two-bit runtime function class. Production
    therefore interprets only that proven class-one exclusion and preserves every remaining bit in
    the complete raw `u32`; it does not invent trigger or collision subtype names.

    The Levels checkbox and `mesh --collision-overlay` now append this surface only for measured
    world-scale bundles whose exact shell, render-bank id and bytes, object/mesh ownership, active
    static-or-animated matrix binding, finite coordinates, and every participating corner all
    validate. Across the four final ROMs, **240/241** world bundles qualify: 634,250 placed triangles
    contain 484,628 runtime-participating records and emit **483,572** non-degenerate overlay
    triangles. THPS1 is 32/32 and 80,526 emitted; THPS2 57/57 and 107,883; THPS3 57/57 and 138,674;
    Spider-Man 94/95 and 156,489. `models/065/065_l5a5_o.psx.n64` is the sole rejection because it
    has no renderable participating surface. GLB extras and Blender manifests retain the raw word,
    both halves, and loader visibility; the flagless/default GLB remains byte-identical. This is a
    generic, default-off inline collision/trigger overlay, not a standalone collision-only viewer.
19. DS sky ownership is an exact runtime-name join, not a proximity inference: for a recovered
    `<stem>_Visual` level set, only the separately recovered, case-sensitive
    `<stem>_Sky_Visual` name and its CRC may identify the optional sky set. The three carts expose
    **23 named levels and 20 exact skies**; `Frontend_Visual` is the sole no-sky control in each.
    American Sk8land contributes 7/8 skies (7 pieces, 426 vertices, 196 triangles), Downhill Jam
    6/7 (19, 992, 500), and Proving Ground 7/8 (19, 1,024, 500), for **45 pieces, 2,442 vertices,
    and 1,196 triangles**. Composition preserves authored sky→main order, separate sky/main
    material and texture namespaces, and camera-locked sky metadata. A missing, ambiguous, or
    malformed optional sky is discarded as a whole and the main level still renders. Collision
    uses the same proof standard but a separate authored spelling: the selected geometry entry's
    recovered CRC identifies one exact, case-sensitive `<stem>_Visual` set, which derives only
    `<stem>_Collision.lwc`; that LWC must itself have the recovered canonical name and CRC and be
    unique in the selected entry's container directory. All **23/23** named levels pass across LWC
    versions 1/3/4 and every collision/render AABB overlaps in the shared Z-up-to-Y-up basis. Their
    **138,507 faces** include 151 repeated-index records and 421 total geometric degenerates, so the
    default-off translucent overlay emits **138,086 triangles**; 21,177 edges remain inspection-only
    and 4,194 volume faces retain separately coloured translucent groups. Missing, remote,
    duplicate, wrong-case/CRC, malformed, and degenerate-only candidates fail open to the unchanged
    render level. Standalone LWC conversion retains its existing diagnostic output.

20. Wii DSP one-pass conversion is now independently PCM-gated for **6,578 DHJ loose files**
    and **4,706 distinct PG WAD ranges**, not merely recognized by headers. DHJ's pinned HED
    independently owns every loose name/size. PG's five language indexes contain 6,791 references;
    exact name/range duplicates are decoded once. Automatic same-directory streamsn.wad
    discovery now merges its e/f/g/i/s indexes into 4,706 native paths, preserving HED
    memberships. The e/i tables are byte-identical and both select English VO; no default
    language or synthetic language folders are inferred. All names/ranges/memberships and
    automatically discovered ArchiveAssetSource PCM fingerprints pass independent gates.
    All 4,706 native-path CLI extractions, collision-free WAV naming, Windows compilation
    and live archive discovery/preview/playback/seek/same-archive reset checks also pass.
    See the [discovery evidence](../TestOutput/pg-wii-wad-discovery-20260906/README.md)
    for current verification scope. All 471,720,648 mono 22,050 Hz samples match vgmstream r2117 exactly; four
    zero-coefficient tables require its explicit raw-DSP/TXTH route because its standard
    recognizer rejects them. No source bytes or PCM are substituted. Twenty PG streams store
    loop flags; no looping/native-mixer/hardware fidelity claim is made. Physical probing and
    conversion now use bounded buffers, cooperative cancellation and shared transactional
    source protection. All 6,578 loose files pass the new physical path with unchanged PCM;
    the 4,706 PG ranges pass the shared byte adapter. A 4,000,003-sample physical conversion
    writes an 8,000,050-byte WAV with 26,136 managed bytes allocated inside conversion.
    The array-returning Decode API and existing archive ReadBytes interface are not bounded
    streaming routes. See the [streaming evidence](../TestOutput/wii-dsp-streaming-20260906/README.md)
    for retained failures, exact scope and final build/test status. Live GUI cancellation timing, synchronous
    folder scanning and published archive-reader lifetime ownership remain separate boundaries.

## Quantitative gates for the current frontier

**2026-09-05 regression checkpoint:** the Windows GUI build succeeds. Default non-GBA coverage
across an initially timed-out run and its exact unvisited-test continuation is **4,923 passed,
zero failed, 10 skipped, and 1,140 explicit tests not run**. Fresh discovery and the two reports
agree on all 6,073 entries with no omissions or duplicates. The initial run remains recorded
as aborted; the targeted explicit media gates below were run separately. Details and the
reproducible coverage audit are in `TestOutput/media-conversion-robustness-1788634222989/`.

- **THUG2 PS2 scalar/compact animation correction:** the shipped `SLUS_209.65` reader proves
  bit-16 scalar-table components with either full or compact widths. The old literal-byte path
  was incorrect for these families: `au_5` clip `5E9F5D33`, bone 1 at frame 288, stores Y index
  244, whose actual signed scalar is -64, not +244. The exact version-1 flag profiles cover
  1,903 physical CUT clips and 5,056 compressed loose clips. This includes all 87 partial
  animations: the original-count/bitmap prelude precedes Q/T data, full bone indices remain
  intact, and mask-clear tracks are suppressed. Unused high mask bits are ignored, matching
  the runtime. Separate executable pins prove loader and consumer behavior; the older THUG
  literal-byte grammar remains protected by its independent compiled-versus-authoring oracle.
- **Standard web bitmaps:** 4,455/4,477 non-GBA PNG/JPEG/GIF files identify and fully decode.
  The remaining 22 are zero-byte Proving Ground Wii PNG entries and are explicitly rejected.
  In-place conversion reserves source PNG names and TIFF-derived `_mipN` names so authored files
  cannot be overwritten.
- **THPS4 PC delimiter-free DAT:** 601/601 `*tex.dat` files consume exactly and expose 8,332 RGBA
  textures across 38,093 exact-size mips; one is an authored-empty eight-byte dictionary. All
  880/880 `*img.dat` files decode: 841 P8 surfaces (16- or 256-colour, including 103 padded
  layouts) and 39 BGRA32 surfaces, covering 34,553,888 stored bytes and 12,133,382 pixels. The
  independent collision gate accepts 601/601 v8 `*col.dat` files: 11,701 objects, 646,877 vertices,
  and 669,796 faces. It validates the post-face BSP graph (90,386 internal nodes and 102,087 leaves),
  proves that every object face is reachable through the 1,557,770 object-local references, and
  consumes every file exactly through EOF. Static scene parsing accepts all 420 skins, 152 models,
  and 29 level/sky/shell scenes: 601 files / 48,967,304 bytes. Animation accepts all
  1,966 SKAs (72,368 bone tracks, 599,567 quaternion keys, 139,026 translation keys, and 1,096
  custom keys) through the shared export IR.
- **Next-gen textures:** 12,335 `FACECAA7` files / 90,477 records, including DXN/BC5. All
  embedded X360 allocations pass exact 4 KiB, logical-size, and non-aliasing gates. All 3,570
  non-empty PS3 dictionaries / 23,090 records decode through the proof-bound source breakdown in
  note 14; zero remain metadata-only. Separately:
  13,712/13,712 `.img.xen`; 2,851/2,853 `.img.ps3`; 12,127/12,127 Wii `.img.ngc`; and
  PSP IMG covers 4,515 THUG2 Remix files plus 3,141 in each P8 Final/Rev1 build (6,282 P8;
  **10,797 build-tree files total**).
- **Scenes and rigid meshes:** THPS4 PC's 420 skins, 152 models, and 29 scenes consume exactly:
  48,967,304 bytes, 11,014 materials, 10,431 sectors, 33,310 meshes, 1,306,185 source vertices,
  and 2,071,700 strip indices; all 29 scenes
  populate 726,332 nondegenerate triangles. Its 13 authored main levels compose sky/main/shell in
  script order with per-scene texture dictionaries and camera-locked sky metadata. Separately,
  4,242/4,242 THAW GameCube scene files parse under strict attribute/range validation. PSP has
  9,509 supported rigid wrappers (6,894,277 vertices); 543 authored-empty/name-collision wrappers
  are rejected. Its separate `.psp_level` route consumes all 668 static worlds exactly: 1,785,387
  strips, 8,646,324 vertices, 5,075,550 theoretical triangles, and decoded embedded textures.
- **Compiled WGT inspection:** version 1 remains exact on explicit `.wgt.ps2` and `.wgt.xbx` inputs:
  `u32 version`, `i32 N`, `3N × f32` weights, then `3N × s8` indices, with exact EOF
  `8 + 15N`. Its original 12-file loose oracle is unchanged at 219,126 bytes / 14,602 vertices /
  eight unique payloads; 212 v1 CUT members contribute 3,997,036 bytes / 266,356 vertices and all
  match those loose payloads. Version 2 is accepted only with the explicit PS2 suffix and uses an
  exact little-endian SoA: `u32 version=2`, `i32 N`, `N × u32` opaque unknown raw words,
  `3N × f32` weights, then `3N × s8` indices, totaling `8 + 19N`. The loose v2 gate accepts
  eight physical files / 130,860 bytes / 6,884 vertices / six unique payloads across THUG2 PS2 and
  Remix. In THUG2 PS2, 40 members from 10 of 43 CUT containers total 654,300 bytes / 34,420 vertices /
  four unique payloads, all matching one of the four exact loose THUG2 PS2 payloads. The exporter
  keeps v1 schema-v1 JSON byte-stable, writes each v2 word as fixed `0xXXXXXXXX`, and reports
  `geometryApplicationStatus: "notApplied"`; it neither assigns semantics/bone names nor changes a
  mesh. Xbox v2, bare `4 + 24N` authoring WGT, and NGC remain strict rejections.
- **THPS4 PS2 authored sky:** the shipping `SKATE4/Scripts/Levels.qb` resolves exactly 13 canonical
  loose mains among 29 strict-parsing `SKATE4/Levels/**/*.geom.ps2` scenes: 12 unique sky files, two
  editor shells, and two unreferenced residue skies. The shared parser composes sky → main → shell
  with independent material/texture namespaces and camera-lock metadata only on sky primitives.
  The 13 documents emit exactly 837,055 triangles; both editor levels include their shells, and
  Motox correctly reuses Hof's 142-triangle sky for 31,944 composed triangles. Missing, ambiguous,
  or malformed optional ownership fails open transactionally, while an unreferenced `Can_Sky`
  retains byte-identical standalone GLB output inside and outside the build tree.
- **THUG PS2 authored sky, raw-PRE texture, and collision (final extracted tree + root `SKATE5.WAD`):** the exact 32,365-byte shipping
  `SKATE5/Scripts/game/Levels.qb`, its generic scene/collision loader grammar, and every per-level
  wrapper resolve 19 direct owners in both normal and `_net` form: 38 main documents total, with 32
  authored sky uses and six explicit no-sky variants. The exact 2003-10-2 final loose tree and direct
  root-WAD entries use the same proof. The selected raw scene PRE binds all 38 exact main dictionaries
  and 30 of the 32 exact sky dictionaries. Both TestLevel variants'
  `Green_Sky` geometry is intentionally untextured: its sole leaf carries a zero texture checksum and
  the package has no sky dictionary. Across all 38 compositions, **14,762** textures are emitted and
  **94,826** materials bind (**228 sky + 94,598 level**). The 121 loose GEOMs all parse and serialize
  standalone (2,130,799 triangles); the accepted sky → main set is pinned at 1,481,704 composed
  triangles. Five editor themes share one `sk5ed` main and remain ambiguous, AU/WWW lack the
  unsuffixed sky their loader requests, Default/Test lack a main, and 24 files across 14 unreferenced
  residue stems remain standalone. Dictionary routing follows only the manifest-selected
  `Pre/<level>scn[_NET]/Levels/...` package and never guesses across packages or into the separate MTX
  namespace. The exact selected `Pre/<level>col[_NET].pre::Levels/...` entry supplies v9 collision
  only to that main: **36,215** objects, **1,010,210** vertices, **805,683** declared faces, and
  **803,879** emitted overlay triangles, producing **2,285,583** combined triangles. The other 83
  direct GEOMs reject terminally. Missing or malformed optionals leave owned geometry intact;
  ambiguity, cross-owner paths, case-fold duplicates, and raw/extracted disagreement bind nothing.
  The root WAD has **9,591** unique normalized paths. All **131** ownership-relevant direct payloads
  (**148,108,989 bytes**), **68** nested TEX payloads (**82,496,288 bytes**), and **38** nested COL
  payloads (**21,665,226 bytes**) match their loose/extracted twins byte-for-byte.
- **THUG2 PS2 authored sky and collision (final extracted tree + root `DATAP.WAD`):** the exact 39,665-byte
  `DATAP/scripts/game/levels.qb` and 55,900-byte
  `DATAP/scripts/game/menu/gamemenu_levelselect.qb` intersect 19 level definitions with 15 shipping
  menu entries. They select exactly 15 level families / 30 normal and `_net` mains from the
  2004-08-22 final build's 90-GEOM loose tree. Every owner composes its unsuffixed sky before the main
  with separate material/texture namespaces and sky-only camera locking, for **1,323,958** triangles;
  all 60 frontend/editor/dev/sky residues remain standalone and cannot claim composition. The same
  tree has 90 COL and 90 TEX files. Only the 30 manifest-owned mains may opt into their strict
  same-stem little-endian v10 COL: **25,531** objects, **983,413** vertices, **837,417** declared
  faces, and **835,100** emitted overlay triangles, producing **2,159,058** combined render+collision
  triangles. The other 60 canonical GEOMs are terminal overlay rejections. The root WAD contains
  exactly 90 direct GEOM + 90 TEX + 90 COL members plus the two manifests; all **272/272 payloads /
  170,990,469 bytes** are byte-identical to the proven extracted tree, all **11,954** normalized HED
  paths are unique, and direct archive composition reproduces the same geometry, texture-binding,
  and collision totals without extraction. PRE mirrors remain corroboration, not ownership evidence.
  Native PS2 support remains partial outside this one proven build and route.
- **THUG2 Xbox/Windows authored sky, texture, and collision:** three exact final-build manifest
  profiles admit 60 physical owners: 15 Xbox extracted-PRE normal mains, 15 Windows extracted-PRE
  normal mains, and 30 Windows direct normal/`_net` mains. Every owner composes its unsuffixed sky
  before the main with independent TEX/material namespaces, then may add only its manifest-bound
  strict little-endian v10 COL. The physical-source census pins **190,491,426 main bytes / 2,483,548
  main triangles / 3,803,661 main vertices / 42,117 main materials**, **384,460 sky bytes / 10,268
  sky triangles / 9,240 sky vertices / 248 sky materials**, **180,388,528 texture bytes / 27,328
  records**, and **43,447,812 collision bytes / 51,989 objects / 1,988,889 vertices / 1,694,421
  faces**. All skies and the 15 normal-owner COLs align across the three layouts; Windows extracted
  mains equal their direct-normal twins, 10/15 Xbox mains equal Windows, and all 15 Windows direct
  normal/`_net` main and COL pairs differ. Exact owner,
  manifest hash, case uniqueness, v10 layout, renderable topology, overlapping aggregate bounds, and
  at least one shared nonzero scene-sector/COL-object checksum are required. A malformed sky or TEX
  namespace returns the unmodified standalone main transactionally; after authored main+sky
  composition succeeds, a malformed COL suppresses only the optional overlay and preserves that
  composition. Sky/residue/cross-owner/case-ambiguous paths cannot inherit a generic overlay.
- **DS authored sky:** the three final carts expose 23 named levels and 20 exact recovered sky
  owners. Their 45 sky pieces contain 2,442 GX vertices and 1,196 triangles: American Sk8land
  7 pieces / 426 vertices / 196 triangles, Downhill Jam 19 / 992 / 500, and Proving Ground
  19 / 1,024 / 500. Each cart's `Frontend_Visual` is the only explicit no-sky control; exact
  name/CRC ownership, sky→main order, separate resources, camera locking, and fail-open fallback
  are corpus-gated.
- **DS collision overlay:** all 23 cart-named levels own exactly one canonical same-container LWC;
  versions 1/3/4 contribute 138,507 faces, 21,177 edges, and 4,194 volume faces. Every paired
  collision/render AABB overlaps after the shared coordinate transform. The default-off Levels GUI
  and `nds-mesh --levels --collision-overlay` paths emit 138,086 non-degenerate triangles with
  unlit, double-sided blend materials and source-count metadata; 421 geometric degenerates are
  omitted (151 repeat an index). Default level and standalone LWC output remain unchanged.
- **PSP authored sky:** Remix resolves exactly 42 normal main variants from the shipping legacy-QB
  manifest (40 with sky, two explicit no-sky); each P8 build resolves exactly 40 world-zone variants
  from its sectioned-QB manifest (36 with sky, four no-sky). Real Remix and P8 compositions export
  textured GLBs with independent sky/main namespaces and camera-locked skies. Editor alternatives,
  missions, SFX/global/world layers, missing companions, and malformed manifests are adversarially
  gated and remain standalone.
- **Project 8 PSP collision overlay:** those same 40 exact owners per build require a unique
  same-directory `<scene-stem>.pak.psp`; normal and `_net` variants never substitute for one another.
  Raw `.col` type ownership, exact little-endian v10 aggregate partitions, all-valid face indices,
  exactly one renderable entry, authored-empty siblings, and overlapping collision/render AABBs are
  checked before mutation. Final contributes 19,269 objects / 908,068 vertices / 752,283 faces /
  750,571 emitted triangles; Rev1 contributes 19,271 / 908,084 / 752,307 / 750,595. Thus 80 owners
  emit 1,501,166 nondegenerate triangles while 508 non-owner `.psp_level` files reject. The Levels
  checkbox and `mesh --collision-overlay` share this gate, preserve PSP sky composition, and export
  the combined document to GLB.
- **THPS2X authored sky:** 500/500 `BackgroundCreate` registrations resolve without ambiguity to
  25 unique DDM background objects across 24 level families. Twenty levels compose sky meshes;
  the other four author no sky object. A real multi-layer gate pins camera-locking, backdrop colour,
  placement anchor, and six-layer authored paint order.
- **THPS3 PS2 authored sky:** the exact shipping master list yields 13 single-player mains: Foundry,
  Canada, Rio, Suburbia, Airport, Skater Island, Los Angeles, Tokyo, Cruise Ship, Warehouse, Burnside,
  Roswell, and Tutorials. Exactly 11 have same-build, uniquely resolved authored sky BSPs; Foundry and
  Warehouse intentionally have none, and Tutorials uses `Sk3Ed_Bch_Sky` rather than a basename match.
  Eleven have unambiguous authored backdrop colours (Airport's only colour is multiplayer-only and
  Warehouse authors none). All 13 pass the composed viewer/export gate with independent main/sky
  texture providers and material windows; a real Tutorials composition also exports to GLB.
- **Later SKA and native skin:** all 44,649 P8/PG X360/PS3 files pass the structural wrapper, section-table,
  size-table, and bounded key-stream gate. One P8 track has 66,790 quaternion keys, confirming
  that the stored u16 total is a low word. All 735 matching later SKE files pass a separate exact
  layout gate. Exact P8 v0x28 and PG v0x48 default-pose oracles independently prove the shared
  conjugated local-quaternion convention. An exact, same-platform source rig with a
  complete QbKey/parent map can attach a P8 v0x28 clip to an explicitly rigged later-native target;
  Pro Hawk X360 and PS3 corpus oracles export weighted native meshes, 101 joints, and 200 channels.
  Separately, strict descriptor-bearing X360 skins now retain exact native one-to-three-joint weights,
  UV0, and optional `AARRGGBB` `/255` colours for 790 P8 and 716 PG files (6,609 meshes, 2,217,016
  vertices, 176,144 batches). Colour covers 3,332 P8 meshes / 1,009,747 vertices and 1,229 PG meshes /
  570,268 vertices. The two corpus-proven half-float sentinel pairs (`FFFF/FFFF` and `00FF/FFFF`)
  zero only their own UV; exact class quantization and unused palette slots remain hard gates. A skin
  accepts only an explicitly selected exact later `.ske.xen` after a whole-source positive-joint
  range preflight. Project 8 PS3 adds 615 exact scene/VRAM pairs, 1,719 meshes, 482,480 vertices,
  33,855 batches, 653,929 raw triangles, and 653,648 exported triangles; its positive-weight joint
  maximum is 88. It binds only a caller-selected exact `.ske.ps3`, with the same complete-source
  preflight and no inferred rig. Its 161 exact PS3 rigs have 142 unique payloads, exactly the
  same unique hash set as Project 8 X360, while the platform domains remain distinct. Same-stem/
  directory inference, automatic animation ownership, Proving Ground v0x48 native attachment and rigid PS3 levels,
  layered materials, descriptor-less level attributes, extra UV sets, and visual animation
  fidelity beyond the P8 default-pose oracle remain unproved and disabled.
- **THAW X360 native skin + explicit animation rigs:** all 2,386 `.skin.xen` files pass the strict
  THAW layout and retain 7,136 meshes, 1,188,075 vertices, 110,481 position/weight batches, exact
  global indices, normals, UV0, and normalized one-to-three-joint influences. All 348 `.ske.xen`
  files pass the exact THAW skeleton gate and can be selected directly or from an archive for mesh
  or `ska` export. The same exact retained mesh-rig gate now enables `.ska.xen` discovery, preview,
  and animated export in the GUI without widening later or legacy rig selection. A real 52-joint
  pedestrian skin plus walk clip exports 42 animation channels.
  The 735 P8/PG controls reject the THAW gate and route only through their distinct later-layout
  gate. That route now accepts explicit P8 v0x28 source/target/full-map animation binding as described
  above; automatic ownership, PG v0x48 attachment, authored materials, and unproved extra attribute
  lanes remain disabled.
- **THPS4 PC audio:** 3,612/3,612 DEE files (57,784,660 bytes, 116,881 Bink frames) satisfy the
  strict BIKi/Bink-DCT profile and every file decodes through ffmpeg. All 47 SMO soundtrack
  carriers satisfy their separate stereo profile and route directly to WAV as well as through
  the video path.
- **PSP AT3 audio:** all **12,122** exact ATRAC3+ WAVE headers now pass a strict authored-window
  gate, including complete RIFF/terminal data, whole encoded blocks, positive eight-byte `fact`,
  and the three menu files' forward-loop metadata. Firmware-derived output begins at raw frame
  `factDelay + 368` and contains exactly `factCount` frames. Nine real conversions pass: one
  mono/stereo example per build plus all three `SND0.AT3` files. Synthetic ramps pin byte-exact
  trimming, variable delay, inclusive loop coordinates, raw play counts, large metadata, and
  loose/archive parity. Short/long/already-trimmed or malformed decoder output preserves an
  existing destination. GUI duration uses the same source window. These **76 AT3 tests** include
  the three all-header gates; they are not exhaustive compressed-frame decode or hardware/GUI
  playback validation. See [the source contract](formats/psp-at3-audio.md).
- **Produced compressed-audio WAVs:** the shared ffmpeg publication gate validates the complete
  RIFF/chunk walk, unique PCM16 format/data, exact authored rate/channels, frame alignment, and
  trailing chunk extents. The tolerant authored-file reader remains unchanged. All 55 focused
  output-validation cases and 104 cross-audio regressions pass, including the retained FSB3/XMA,
  late audio, DEE/SMO, PMF/PSS, Wii probe, and authored RIFF-reader gates. Their different corpus
  versus representative-decode scopes still apply.
- **PSP PMF audio:** all 334 PMFs pass the strict demux/probe gate: 333 contain exact
  private-stream ATRAC3+ frames and one is explicitly video-only. `PsmfAudioExtractorTests`
  separately performs real WAV and AAC-in-MP4 conversions for one representative of each
  568/752-byte layout and the formerly failing 1,325-frame track, whose decoded WAV duration
  matches within one source sample. Those representative conversions are not a full-corpus
  decode sweep.
- **Late compound audio:** all 6,534 files classify exactly: 3,759 `.wav.ps3` (3,530 raw MP3 +
  229 one-stream FSB3) and 2,775 `.wav.xen` RIFF/XMA1. Each of the 27 authored
  codec/rate/channel/loop layouts has a real ffmpeg decode gate.
- **N64 effect audio:** four audited final ROMs expose 1,680/1,680 exactly resolved BFX effects
  over 1,775 PTR waves. The corpus sweep decodes every selected wave, checks exact effective and
  integer WAV rates, validates all stored loop bounds, and classifies the rendered results as 331
  direct stored-wave `smpl` loops, 27 finite loop materializations with no output loop, and one
  `logicalEffectCycleApproximation` `smpl` loop. Synthetic regressions pin the 60 Hz / tempo-409 clock,
  finite hard stop, envelope and squared-gain targets, eight-sample additive-linear `N_MICRO` ramp,
  equal-power stereo pan, stored-loop relocation, and repeating-cycle bounds. Cue inspection separately
  pins 83 banks / 3,172 records, records the exact
  selected BFX/PTR bytes behind each effect-index domain, and fails closed outside the compiled
  THPS2/3/Spider-Man alias ranges; the inspector does not accept THPS2 live state and therefore
  leaves those executable branches as the alternatives described in note 15. Spider-Man's two exact
  zero-volume cues additionally apply a bank/record/executable-pinned zero effect scale; its other
  1,927 cues and all THPS2/3 cues retain the reference-render default because their runtime input is
  not known.
- **Large audio banks:** 12 FSB3 banks expose 22,454 streams (5,418 MP3 + 17,036 XMA1). THAW
  X360's two paired DAT/WAD banks expose another 3,703 XMA1 streams and tile all 516,990,976 WAD
  bytes exactly. These bank populations are structural coverage, not exhaustive stream decodes.
- **Wii DSP PCM:** `WiiDspCorpusTests` compares every byte of independently decoded one-pass
  PCM through shared Handheld conversion: **11,284 streams / 471,720,648 samples**. DHJ contributes
  6,578 HED-owned loose files / 124,295,712 encoded bytes; PG contributes 4,706 distinct ranges /
  146,342,208 encoded bytes from its explicitly selected five language HEDs. Of those distinct
  Proving Ground ranges, 20 have the DSP loop flag enabled. All 6,578 Downhill Jam streams
  have it disabled. Loop points, restart state and playback fidelity still need verification.
  Full index hashes,
  source identities and decoded-PCM manifests are pinned; five fixed default fixtures include
  authored silence. All streams are mono 22,050 Hz, have zero initial histories and whole final
  frames; synthetic tests cover the absent nonzero-history/partial-frame cases. Four zero-table
  streams use vgmstream's raw-DSP/TXTH path without altering source bytes. The first native run's
  missing-WAV failure at an authored-silence recognizer boundary is retained, not counted as a
  pass. See the [increment evidence](../TestOutput/wii-dsp-decoding-20260906/README.md) for exact
  reference provenance, hashes and verification runs. This is not loop playback, GUI/CLI package
  discovery, whole-carrier protection, cancellation or hardware parity.
- **Video:** the retained fifty-build baseline has 625,673 files and
  pins **3,969 content-approved inputs**: 1,688 BIK, 1,062 `.bik.xen`, 334 PMF, 331 STR, 270 VID1,
  147 PSS, 63 SFD, 47 SMO, and 27 TGR. This is deliberately not a suffix-only count. Five lookalikes
  reject under the shared probes (one text `.bik`, one Dreamcast AFS archive named `.STR`, and three
  non-video `.STR` files); 14 WTC PPV and five VLC files on a foreign multi-game prototype disc are
  excluded by exact manifest paths. Output naming is collision-safe and MP4 writes are staged and
  validated. `VideoCorpusRecognitionTests` pins the scope, per-family/per-build totals, and every
  rejection/exclusion reason without transcoding those 3,969 movies. Separate decoder and ffmpeg
  tests cover representative pixels and conversions; the aggregate is not exhaustive playback,
  visual-fidelity, or successful-transcode verification for every movie.
  The 2026-09-06 expanded scan covers 62 non-GBA trees / 637,385 files and produces
  the identical complete classification body (all family/build counts and exact
  rejected/foreign paths). Its full inventory gate remains failed: the original
  fifty trees are 27 files below their retained count. The twelve added-tree
  counts all match; no loose video candidates occur there. See the
  [retained reconciliation failure](../TestOutput/corpus-video-inventory-20260906/README.md).
  Standard ffmpeg-backed conversion now shares `-map 0:v:0? -map 0:a?` between loose-file and
  archive/stdin inputs, preserving all input audio tracks; specialized PSS/PMF mappings remain
  separate. Metadata probes feed stdin, drain stdout/stderr, and await exit concurrently under
  one 10-second deadline. Cancellation prevents conversion from starting after a cancelled
  probe; timeout/cancellation attempts whole-process-tree termination with bounded cleanup.
  `SfdConverterProbeTests` exercises output backpressure, early stdin closure, quiet blocked
  input/output, cancellation, and shim-child cleanup. The bounded
  `SfdConverterMultiAudioTests` regression requires a successful stdin probe and preservation
  of six AAC tracks from one SHA-pinned Bink fixture (600 frames at the literal 2997/100 fps);
  that regression scope is not an all-movie transcode claim.
  Conversion now independently feeds stdin, drains progress, and awaits exit. Caller cancellation
  works during quiet encodes and blocked input; a 30-second completion grace begins only after
  stderr EOF or root-process exit, not after an arbitrary total encode duration. The **10/10**
  runner regressions pin backpressure, early stdin closure, quiet cancellation, live-tree cleanup,
  EOF grace, callback failure, and public staged-output/source preservation. An independent fixture
  also proves actual stderr EOF while its parent/child stay live and stdin remains blocked.
  This does not claim containment of detached orphans after their root has already exited, and
  successful MP4 structural recognition remains different from full movie playback proof.
- **Standalone collision:** 11,265 little-endian v8/v9/v10 files render; the sole named reject is
  THPS4 PS2's legacy v1 `canada.col.ps2`. THPS4 v8 accounts for 1,007 files, 12,523 objects,
  699,488 vertices, and 748,848 faces. Separately, **764/764 big-endian THAW X360 v10** files
  render (32,034 objects, 1,268,567 vertices, 996,233 faces), as do the 601 THPS4 PC DAT files
  above. THAW GameCube additionally renders the exact external-pool subset in note 6: 210/722
  canonical loose families plus 225/680 typed PAK-entry copies; incompatible and authored-empty
  families remain deliberate rejections.
- **Inline collision surfaces:** 670 exact PSX/Dreamcast/Spider-Man Windows environment sources
  across 535 per-build level families emit 2,182,243 of 2,661,969 declared triangles, including
  126,347 loader-invisible faces and 177 runtime-participating raw collision-flag values. The engine
  rejects 478,027 triangles by face class before reading indices; 1,699 participating degenerates
  are omitted and zero participating references are unresolved. THPS3
  has 39/43 complete non-empty runtime BSPs: 771,579 of 772,002 triangles emit across 394 flag
  values, with 423 geometric degenerates omitted. Missing face records, partial BSP sectors,
  invalid indices, remote archive evidence, and actor/object payloads fail closed.
- **Paired collision overlay:** exact-stem discovery covers 3,365 loose PS2 GEOM pairs and 90
  loose Xbox SCN pairs, plus all 29 THPS4 PC scene DATs. All 13 authored THPS4 PC main levels compose
  a render scene and v8 collision overlay. THPS4 PS2 still has no exact same-owner loose COL for
  its 13 composed mains, but now has a separate manifest-owned packaged route: thirteen main
  collision PREs plus two editor-shell PREs. All fifteen package/topology/alignment gates and all
  thirteen composition gates have passed, emitting 485,334 collision triangles while preserving
  837,055 base render triangles. Editor mains retain dictionary-space provenance rather than
  claiming placed custom-park collision; unsupported ownership does not inherit generic fallback.
  All 147 focused cases, 33 default and seven bounded real-source regressions pass,
  as do three actual GLB/Blender exports, Khronos validation and viewer load/visibility
  checks. The final Windows-target rebuild also passes (zero errors, nine warnings;
  analyzers disabled). The initial broad regression sweep timed out and is not
  claimed complete. All attempts are retained in the
  [verification record](../TestOutput/thps4-ps2-packaged-collision-20260905/README.md).
  THPS2X has 104 exact DDM/PSX pairs, but only 24 carry both authored main-level markers and are
  enabled. Their 22,993,532 collision bytes contain 19,527 objects/meshes and 328,442 retained faces;
  visible and hidden collision-only faces together emit 485,549 non-degenerate triangles. Malformed,
  ambiguous, wrong-endian/version, remote-directory, non-level, and unsupported-platform candidates
  fail closed. The one proven THUG PS2 final build adds exactly 38/121 manifest-owned main/raw-PRE
  overlays and rejects the other 83 GEOMs terminally; its strict v9 payloads emit 803,879 collision
  triangles and 2,285,583 triangles with composed render layers, identically from loose files or
  direct `SKATE5.WAD` entries. The one proven THUG2 PS2 final tree adds exactly 30 manifest-owned main/COL
  overlays and rejects its other 60 canonical GEOMs; the owners emit 835,100 collision triangles and
  2,159,058 triangles combined with their composed skies/mains. Direct `DATAP.WAD` entries reproduce
  the same results without extraction. THUG2 Xbox/Windows adds 60 physical exact owners across Xbox
  extracted PRE, Windows extracted PRE, and Windows direct normal/network layouts. Their strict v10
  companions contain 51,989 objects, 1,988,889 vertices, and 1,694,421 faces, and bind only after
  exact manifest/composition, bounds-overlap, and shared-checksum gates. The THAW GC subset uses the same proof for a default-off
  translucent overlay; a real pigeon fixture adds 45 collision triangles without changing default
  scene output. The inline
  PSX-lineage, THPS3, and N64 surfaces use this same default-off viewer/export route without
  inventing a companion file. N64 contributes 483,572 non-degenerate triangles from 240/241 strict
  world bundles, grouped by its complete raw classification word; GLB extras and Blender manifests
  preserve every collision-group boundary. DS contributes 138,086 triangles from all 23 exact
  runtime-name/CRC level/LWC owners; remote, ambiguous, malformed, and name-mismatched peers reject.
  Project 8 PSP adds 80/588 manifest-owned world-zone main/package joins and 1,501,166 triangles;
  its other 508 level containers, case-ambiguous packages, malformed/non-v10 typed entries,
  non-empty degenerates, invalid indices, multiple renderable entries, and disjoint bounds reject.
- **NGC collision topology and binding:** THAW GC topology is 1,402/1,402, while the renderable
  exact-owner subset is quantified in note 6. Proving Ground Wii is 671/672 inspection-only; the sole
  reject has inverted scene bounds and is treated as an authored broken/stale record.

## Ordered remaining work

The easiest-first queue should prioritize bounded end-user coverage before deeper native
arithmetic research. THPS4 PS2 packaged overlays now pass all fifteen package/alignment and
thirteen composition gates, all 147 focused cases, forty bounded/default regressions, actual
GLB/Blender exports, viewer checks and the final Windows-target rebuild (zero errors,
nine warnings; analyzers disabled). See the
[increment record](../TestOutput/thps4-ps2-packaged-collision-20260905/README.md); the initial
broad cross-family timeout is retained and is not a full regression-sweep pass.
N64 ROM effect/fixed-cue Audio-tab integration now passes its shared-catalog/session/output
tests, all four real-ROM exports (4,475 WAVs plus 377 explicit unavailable rows), CLI parity
and existing corpus regressions, Windows compilation and actual THPS2 playback/seek checks.
See its [increment evidence](../TestOutput/n64-audio-tab-20260905/README.md); neither increment
should be conflated with complete runtime/gameplay emulation.

SEQ folder discovery and foreign-format preview diagnostics now pass 47 focused cases,
79 surrounding regressions, the eleven-song Apocalypse render/energy gate, Windows builds
and live loose/archive song playback, seek and unsupported-format checks. Clearing a preview
now disables transport controls, also verified through an actual archive rescan. This fixes
a genuine loop-boundary crash exposed by a valid unity-pitch
instrument, with independent waveform checks for fractional and multi-period pitch steps.
See the [increment evidence](../TestOutput/seq-audio-routing-20260905/README.md).

SEQ event validation, cancellable block rendering and transactional WAV publication now pass
292 focused/regression cases, the eleven-pair render gate and the current thirteen-file pQES
identity/termination sweep. Two-pass rendering preserves exact PCM against a frozen reference;
`city.seq` streams its full 1,049.453-second timeline plus release tail to 185,476,356 WAV bytes
with 976,672 managed bytes allocated inside the renderer. Actual CLI output matches that WAV
hash; Windows compilation and all ten live preview gates plus seek pass. One existing symlink
test is skipped for missing Windows privilege. Thirteen parsed files are not thirteen renderable
pairs: THPS2 DC/THPS2X's duplicate songs lack local VAB banks. Native SPU fidelity, archive
sidecar provenance and live GUI cancellation/batch testing remain separate boundaries.
See the [hardening evidence](../TestOutput/seq-audio-hardening-20260905/README.md).

FSB3/THAW XMA parsing, payload copies, batch and single previews now propagate cancellation,
as do AT3/native-window trimming, late PS3/X360 carriers, DEE/SMO and PMF demux/conversion.
GUI/CLI token forwarding is source-contract tested; the shared file-input decoder drains bounded
stderr, permits long conversions and bounds completion after parent exit or stderr EOF.
Completed bank samples remain published while the current target survives failure/cancellation.
All **547 focused/regression cases and 25 selected explicit corpus cases pass** (three true
platform/privilege skips in the focused run; none in the corpus run). Windows compilation also
passes with zero errors and nine warnings. Structural populations and representative real decodes
remain different gates: 14 banks / 26,157 streams are parsed, not exhaustively decoded.
See the [increment evidence](../TestOutput/compressed-audio-cancellation-20260905/README.md)
for build status, exact populations, real conversions and retained failed attempts.
Live GUI Cancel/rescan timing, synchronous archive reads, complete carrier/companion provenance,
and separate WMA/mobile/PSS/VID1 encoders remain outside this cancellation claim.

Wii DSP's stored one-pass PCM is now independently verified for all 11,284 indexed loose/range
sources. The final test/CLI build passes with zero errors; 94 focused cases and three selected
explicit Wii gates pass across the retained runs, including a full built-in fingerprint rerun.
See the [verification evidence](../TestOutput/wii-dsp-decoding-20260906/README.md); this is not a
new full non-GBA regression or live GUI playback gate.
Physical DSP conversion now uses cooperative cancellation, bounded buffers and shared
transactional source protection, with the full fingerprints unchanged. GUI batch/preview and
CLI routes preserve the physical source rather than preloading it; archive entries retain
their existing buffered reads. Unpublished archive scans now arbitrate cancellation versus
queued UI publication before releasing their handles. See the
[hardening evidence](../TestOutput/wii-dsp-streaming-20260906/README.md) for verification status.
The final focused run passes 322 cases with one Windows symlink-privilege skip; two full Wii
corpus gates and a real CLI PCM check also pass. This is targeted verification, not a new
all-game default regression or an executed WinUI cancellation/playback gate.
PG language-indexed WAD discovery now passes 373 focused cases (three Windows capability
skips), the complete independent five-index union gate and all 4,706 automatic-source PCM
conversions against unchanged fingerprints. The shared batch planner also produces 4,706
distinct output names from 1,365 basenames. Actual CLI extraction and representative WAVs,
all three existing archive compatibility cases, Windows compilation and all ten live GUI
discovery/preview/playback/seek/rescan gates pass. Two failed helper runs are retained;
correcting UIAutomation selection access and waiting for a freshly repopulated list did
not change application behavior or relax the required checks. See the
[increment record](../TestOutput/pg-wii-wad-discovery-20260906/README.md).
Authored loop-context fidelity,
live GUI cancellation timing, synchronous folder scanning and published archive lifetimes
remain separate work. Do not treat PCM parity as a completed Wii audio runtime.

The aggregate inventory now includes nine mobile and three newly imported GBC variant trees.
The full scan retains every old video classification but exposes an unexplained 27-file reduction
in the original fifty trees; preserve that failed count gate until the delta is attributed.
Current mobile authored-asset export evidence is substantially beyond the old snapshot, but
neither those exports nor the GBC directory census imply complete desktop workflows or new
GBC asset support. The old fifty-build capability totals must not be widened by assumption.

DS animation now preserves all seven singular-bind DHJ drawing models through production
GLB export, raising its drawing bake count from 121/129 to 128/129; PG remains 131/135.
The restored models pass full source-frame/corner comparisons and actual GLB validation;
posed viewer framing and a textured browser witness also pass. The three-cart static,
sky and collision regression passes all 47 cases, including 18 explicit corpus cases.
The custom Blender package route now passes the same seven models through the
actual application exporter, authored pose and full source-key save/reopen gates,
plus exact packed texture and portable unlit pixel checks. Its explicit new bind
mode leaves ordinary non-rigid bind rejection unchanged. Five non-TRS drawing
omissions, existing accepted affine residuals and native timing/shading remain
open (note 7). See the [GLB integration evidence](../TestOutput/nds-singular-integration-20260906-bc97ff143ea841a58bacf7b03b536869/README.md)
and [custom Blender integration](../TestOutput/nds-blend-int-20260906-f183d04e/README.md).
The larger fidelity frontiers below remain ordered separately, with collectables last.

1. Finish the smaller native PSP GE appearance gaps first: known front-face culling now ships
   (636 draws; four remain unknown), as does Blender's scoped floating-point alpha projection,
   including supported test-before-blend coverage. The native-aware browser now consumes
   that supported floating-point combined test too, and preserves hard PSP MASK thresholds
   when authored mips are absent/rejected. Blender's mixed-axis base-level wrapping
   now ships. Authored native-model and static-level mip images now reach the viewer and are
   retained as Blender image data; the level route also corrects compact short-tile decoding.
   Native LOD selection, quantized filtering and Blender mip sampling remain open.
   The viewer also projects all five remaining measured RGB blend patterns, including
   their preceding supported alpha tests, without changing portable GLB or depth state.
   Native byte-rounded blend/alpha arithmetic, stencil/framebuffer behavior and render ordering
   remain distinct fidelity gaps. Blender vertex-color precision and raw specular-register
   retention now pass their scoped saved-export and full-PSP state gates; those inputs are
   preserved without applying lighting. Separately prove runtime
   primary lighting and RGB doubling in the correct colour space, then assess generated environment coordinates,
   native LOD selection, and native arithmetic. Embedded T4/T8 decoding and
   per-draw authored-UV base binding are implemented; do not reopen address/CLUT/swizzle guesses
   already pinned by the native texture tests.
2. Finish native PSP animation fidelity: extend the implemented CPU/browser full-matrix
   source-key path to affine Blender/portable export and validate dynamic motion against the game.
   Cinematic clock correction/cache/visibility remain separate. Remix CUT segment
   ownership, body OBA/head-neck placement, and PSP neutral-bind arithmetic are implemented;
   portable Q/T remains a normalized-endpoint approximation (note 9). Prove P8 PSP character
   attachment separately. The 561 Remix CUT and three-per-revision P8 PAK mesh owners bind
   automatically; unrelated PSP ownership must remain explicit and fail closed.
   Declared widths 1–8 already fit the lossless four-lane export because no
   accepted vertex has more than three active positive influences; do not add `JOINTS_1`/`WEIGHTS_1`.
3. Extend the explicit P8 v0x28 animation route with automatic owner evidence and visual dynamic-motion
   validation; separately prove PG v0x48 native attachment. Derive descriptor-less later level
   attributes, extra UV sets, and P8/PG authored materials/textures without borrowing THAW semantics;
   separately derive THAW v3 secondary-pass blend/color/cutoff behavior before rendering it.
4. Derive full Wii scene layouts, the PSP level-container dynamic-object records, and Proving Ground
   PS3 topology before enabling them.
5. Extend PSP editor/mission/global ownership and bring sky/background composition to every remaining
   level family only where runtime evidence makes the join unique.
6. Broaden the remaining NGC/Wii collision families only where same-space position ownership is
   proved. Do not infer companions from proximity, size, or basename alone across directories.
7. Add optional runtime-driven N64 player fidelity only with explicit inputs: callback-indexed handle
   stops, route/voice management, caller volume/position, native RSP resampling, absolute microframe
   phase, and repeat jitter cannot be recovered from a cue record alone.
8. Add collectables and gameplay objects last, using trigger/QB/runtime evidence rather than
   proximity guesses.
