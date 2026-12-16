# App feedback — 2026-08-17

User feedback batch, categorized and triaged 2026-08-17. Linked from `BACKLOG_SUMMARY.md`'s stream table.

The batch splits cleanly into three categories: **A. viewer/GUI features and polish**, **B. THAW PS2 worldzone rendering fidelity** (all reported with P-key viewer poses that replay headlessly via `glb-render`), and **C. THAW PS2 model/cutscene fidelity**. Every pose below is verbatim from the report; the `#` comment names the source archive entry, so the repro is: convert that entry to GLB, then `glb-render <file.glb> <pose args> [--probe]`.

Each item records whether it was **confirmed against code** during triage or is **reported-only**. Reported-only items are real observations from the app; their stated cause (where one is suggested) is a hypothesis to test first, not a conclusion to implement against.

Status legend matches `BACKLOG_SUMMARY.md` (🔴 open · 🔶 partial · ✅ done · ⚪ blocked/by design).

---

## A. Viewer / GUI features and polish

### A1. 🔴 PS2-era day/night cycle + level lighting — reverse engineer and add a time-of-day slider

Feature request. **Not THAW-exclusive**: THUG2 and THAW have day/night cycles, and the user's "possibly
THUG too" is **confirmed against the THUG source** — the engine ships a real time-of-day system, so
the RE should target the shared THUG-family mechanism rather than a THAW-specific one. THAW (open
world, streamed zones) is still the richest case, and per-level lighting rides along. None of it is
currently reverse engineered or represented in the viewer. The ask is two-part:

1. **RE the PS2 lighting/time-of-day model across the THUG-family entries.** Triage anchors from
   `Sample/thug/Code/` (all confirmed present):
   - **Time of day is QB-script-driven**: the park editor stores a `tod_script` checksum and exposes
     `ScriptSetParkEditorTimeOfDay` / `ScriptGetParkEditorTimeOfDayScript`
     (`Sk/ParkEditor2/ParkEd.cpp:3164-3180`, `SetTimeOfDayScript` at :1389) — so the authored cycle
     states live in the QB corpus, which the tool **already decompiles**; a survey of `tod`-named
     scripts/structs across THUG/THUG2/THAW QBs is the cheap first step.
   - **Engine side applies a scene-level colour**: `Gfx/NGPS/p_nxmiscfx.cpp:1054-1055` reads a
     "Time of Day color" via `Nx::CEngine::sGetMainScene()->GetMajorityColor()` and pushes it onto
     geometry — i.e. at least part of the cycle is a scene colour modulation, a shape a viewer
     slider can reproduce directly.
   - Ancillary swaps exist too: `ScriptReplaceCarTextures` (`Sk/Scripting/skfuncs.cpp:956-959`) is
     explicitly "for time-of-day stuff" (car headlight textures), so a full cycle also involves
     texture swaps, not just lighting.
2. **Viewer: a time-of-day slider**, which can be borrowed from the Bethesda tool at
   `C:\Users\mmc99\source\repos\Xbox360MemoryCarver` (same author-pattern as the Settings drawer,
   which was already borrowed from Bethesda Multitool per `CLAUDE.md`).

This is the largest item in the batch — an RE investigation plus a viewer feature, not a bug fix. Note the
house rule from the PSX engine-light work applies here too: export/viewer lighting must come from **proven**
engine state, not an inferred rig.

### A2. 🔴 Mesh list: filename filter — confirmed against code

The Meshes & Characters file table has no way to filter by filename (the only filter in
`App/Tabs/MeshConverterTab.xaml` is the animations dropdown, `AnimFilterCombo` at :469, which filters
animation slots, not files). Add a filter button / text field over the mesh list. Game trees run to
thousands of entries, so this is a cheap, high-leverage usability win.

### A3. 🔴 Mesh list: group archive-contained meshes under expandable container rows — reported-only

THAW meshes live inside containers (`DATAP.WAD::worlds/worldzones/z_bh/z_bh.pak.ps2::…`), but the mesh
list presents a flat table. The ask: list each container as a row and make it expandable to its member
meshes. The Audio tab already has exactly this parent/child expandable-row pattern (bank → samples,
XA → channels — see `app-review-2026-08-12.md` C1-C3 for its control conventions), so the UI precedent
and its solved gotchas exist in-repo. Composes with A2: the filter should match both container and
member names.

### A4. 🔴 Display settings: wireframe toggle — confirmed against code

No wireframe toggle exists anywhere in the app (`grep -i wireframe` over `src/` hits only the vendored
three.js bundle and an unrelated QbKey name). three.js materials support `wireframe: true` natively, so
the viewer side is small; the toggle belongs in the Display Settings pane beside the existing
PS1-fidelity/lighting switches.

### A5. 🔴 Surface-animation toggles appear for games that have no surface animations — confirmed against code

The **Colour pulses** / **Texture wibbles** toggles (`MeshConverterTab.xaml:344-380`) are static content
in the Animations pane with no per-model gating — they show for THAW PS2 and every other format, even
though pulses/wibbles are a PSX-family feature (plus the GC VC/UV wibble headers, which the viewer does
not animate). The viewer already knows whether the loaded model has pulse/wibble bindings (the shared
60 Hz clock only advances when either exists — see the 2026-08-10 pulse-only clock correction), so the
gating signal exists; the toggles should hide (or disable with a tooltip, matching the Blender-missing
pattern) when the loaded model carries neither.

### A6. 🔴 "Colour" → "Color": UI labels should use American English — confirmed against code

The app's UI uses American English; the toggle label and its automation name say "Colour pulses"
(`MeshConverterTab.xaml:358` and `:367`). Fix the **user-facing strings only**. Do NOT rename code/data
identifiers: the GLB extras (`neversoftColourPulseChannels`, `neversoftColourPulse`), class names
(`PsxColourPulseChannels`, `PsxColourPulseEvaluator`, …), and manifest keys are a shipped compatibility
surface pinned by tests and consumed by the Blender importer — renaming them is out of scope for a
label fix.

---

## B. THAW PS2 worldzone rendering fidelity

All reported-only, all with replayable poses. Context that likely bears on several items:

- **PS2 worldzone multipass draw ordering shipped** (`Ps2WorldzoneGeometryWriter`, `3b66842`): authored
  vertices unchanged, GS submission order carried as `DrawIndex`/`PassIndex`/`OverlapGroup` metadata,
  applied in the viewer via `renderOrder` + LEQUAL. The shadow/window z-fighting and layering items
  below are candidate residuals of that path — first question for each is whether the metadata is
  wrong, missing for the mesh in question, or not honored by the headless renderer vs the app.
- **The headless `glb-render` alpha-tests instead of blending** — a pose that shows a wrong *blend*
  needs the in-app viewer for appearance judgments; the poses settle geometry/ordering questions
  (`--probe` lists every surface along the centre ray with gaps — a `+0` gap is a z-fight diagnosis).
- **Blend-mode export rules** for PS2 materials are documented in `CLAUDE.md` (GS ALPHA register
  classes; additive = luminance-to-alpha, subtractive = black + luminance-alpha; the THAW-PS2
  AREF ≤ 1 regression history). Several items below smell like a blend class not being honored
  (opaque shadows, opaque fake-light meshes, missing mud overlay) rather than geometry defects.

### B1. 🔴 z_bh: completely opaque shadow

Shadows render fully opaque (they should be a dark translucent blend — on PS2 typically a
subtractive/source-alpha blend over the ground).

```
# DATAP.WAD::worlds/worldzones/z_bh/z_bh.pak.ps2
--camera-eye=-13499.33,-95.7167,2535.359 --camera-yaw=-95.81 --camera-pitch=-25.02 --camera-fov=45 --camera-size=1237x1105

# DATAP.WAD::worlds/worldzones/z_bh/z_bh.pak.ps2
--camera-eye=-14848.24,-51.625,9086.718 --camera-yaw=-135.86 --camera-pitch=-26.73 --camera-fov=45 --camera-size=1237x1105
```

### B2. 🔴 z_bh: z-fighting shadow

Distinct from B1 — here the shadow fights the surface under it.

```
# DATAP.WAD::worlds/worldzones/z_bh/z_bh.pak.ps2
--camera-eye=-14979.76,-78.1875,3203.322 --camera-yaw=157.45 --camera-pitch=11.6 --camera-fov=45 --camera-size=1237x1105
```

### B3. 🔴 z_bh: z-fighting windows

```
# DATAP.WAD::worlds/worldzones/z_bh/z_bh.pak.ps2
--camera-eye=-14502.16,-88.9497,7109.001 --camera-yaw=147.82 --camera-pitch=30.68 --camera-fov=45 --camera-size=1237x1105
```

Note for B2/B3: the PSX side solved its shadow/window z-fight class this month (the lift clearance
rule, `b1ab5ab`) — the *diagnostic method* (probe for `+0` gaps, classify which mechanism owns each
face) transfers, but the PSX fix itself does not; THAW worldzones resolve draw order by metadata, not
vertex lifts.

### B4. 🔴 z_bhsm: file not fully rendering

`z_bhsm.pak.ps2` renders incompletely. User identifies it as **Zone Beverly Hills → Santa Monica**, a
streaming *transition* zone (THAW's open world streams between zones through these). No pose given.
Triage should start with whether the transition-zone paks have a structural difference (partial level
MDL, references into the two neighbour zones' resources) that the phase-420 level-MDL path or the
QB instancing resolver declines. Related to B10 (another zone class that under-renders).

### B5. 🔴 z_dn: road renders over glass

Draw-order/transparency inversion — an opaque road surface paints over a transparent pane in front
of it.

```
# DATAP.WAD::worlds/worldzones/z_dn/z_dn.pak.ps2
--camera-eye=5247.889,1492.144,-899.9779 --camera-yaw=13.17 --camera-pitch=-15.22 --camera-fov=45 --camera-size=1237x1105
```

### B6. 🔴 z_dn: misaligned windows (missing blending?)

User's own hypothesis: the misalignment may actually be a missing blend (a window layer that should
composite over another reading as offset geometry when drawn opaque).

```
# DATAP.WAD::worlds/worldzones/z_dn/z_dn.pak.ps2
--camera-eye=1798.427,1759.998,-3394.864 --camera-yaw=89.59 --camera-pitch=-6.45 --camera-fov=45 --camera-size=1237x1105
```

### B7. 🔴 z_ho: chairs sunken into ground

Placed props sit below the floor. Candidate owner: the QB-driven prop instancing path (exact
named-MQB → MDL → MCOL triads with direct XYZ + `Rx*Ry*Rz` authored transforms — see
`mesh-fidelity.md`'s compact-prop entry) — a wrong pivot/basis there would sink every instance of one
resource. **Measure before assuming a defect**: the PSX l1a3 chair taught that some furniture is
*authored* embedded into the floor and reads correctly in-game; the diagnostic (decoded base-Y vs a
downward floor query over the render mesh) is documented in `CLAUDE.md` and transfers directly.

```
# DATAP.WAD::worlds/worldzones/z_ho/z_ho.pak.ps2
--camera-eye=1034.087,66.023,1683.757 --camera-yaw=132.87 --camera-pitch=-19.69 --camera-fov=45 --camera-size=1237x1105
```

### B8. 🔴 z_ho: chainlink fence missing alpha

Chainlink renders without its cutout. The THAW-PS2 alpha ladder has a long regression history
(AREF ≤ 1 is the always-pass default, not a mask — `884d018` saga), so this wants the specific
material's blend/ATE state read out rather than a rule tweak. Compare the DC chainlink precedent
(2026-07-28: authored-alpha cutouts vs the ABR-0 wash) for how the fix was scoped there.

```
# DATAP.WAD::worlds/worldzones/z_ho/z_ho.pak.ps2
--camera-eye=-2384.156,-36.8161,1116.824 --camera-yaw=130.81 --camera-pitch=-8.17 --camera-fov=45 --camera-size=1237x1105
```

### B9. 🔴 z_sr: should have MANY visibility groups but has none; many texturing issues

Two distinct reports on one zone:

1. **Visibility groups.** z_sr (Skate Ranch) is the game's evolving hub — the engine shows/hides large
   object sets as the story progresses, so the user expects many toggleable groups. The converter
   currently emits none. Directly relevant shipped evidence: the QB placement census pins z_sr's
   **nine script-created references that lack `CreatedAtStart` resolving intentionally empty**
   (`mesh-fidelity.md`, compact-prop entry) — i.e. we already *find* script-created content and
   deliberately drop it. The PSX side's answer to the same situation was default-off visibility
   groups (`__ghost`, "What If?" content, scripted-traffic snapshots); the ask is the THAW
   equivalent: emit script-created/story-gated object sets behind default-off groups instead of
   omitting them.
2. **Texturing issues**, most visible at:

```
# DATAP.WAD::worlds/worldzones/z_sr/z_sr.pak.ps2
--camera-eye=-28431.75,1358.962,10570.58 --camera-yaw=48.23 --camera-pitch=-54.66 --camera-fov=45 --camera-size=1237x1105

# DATAP.WAD::worlds/worldzones/z_sr/z_sr.pak.ps2
--camera-eye=-24596.87,2169.769,9789.653 --camera-yaw=2.37 --camera-pitch=-74.6 --camera-fov=45 --camera-size=1237x1105
```

Note: the zone-TEX oracle (`ThawZoneTexOracleTests`) records zero proven *decode* divergences, so
suspect texture **assignment** (TEX0/VRAM mapping, streamed-content collisions) before re-opening the
decoder. See also B12/C2, which may share a cause.

### B10. 🔴 z_testlevel: only renders objects (level geometry missing)

Some worldzones don't render fully; `z_testlevel.pak.ps2` renders only its placed objects, no level
mesh. First question: does its level MDL exist and get declined by the phase-420 leaf path, or does
the pak genuinely ship no level geometry (a test shell)? Related to B4.

### B11. 🔴 z_ms: fake light meshes render opaque

Light-shaft/glow card meshes (authored additive geometry) render as solid. Almost certainly a blend
class not honored — the N64 corpus hit the identical symptom ("warehouse shafts exported solid white
and occluded the level", fixed by honoring vertex alpha / additive classes). Check the material's GS
ALPHA register class against the documented additive rules (0x48/0x68 → luminance-to-alpha).

```
# DATAP.WAD::worlds/worldzones/z_ms/z_ms.pak.ps2
--camera-eye=-57.504,-2289.129,2035.655 --camera-yaw=-177.97 --camera-pitch=9.8 --camera-fov=45 --camera-size=1237x1105
```

### B12. 🔴 z_lv: many texturing errors in one shot

Vegas zone, dense repro pose for the texturing class (see B9 note on assignment-vs-decode):

```
# DATAP.WAD::worlds/worldzones/z_lv/z_lv.pak.ps2
--camera-eye=17609.02,1666.168,4852.116 --camera-yaw=5.47 --camera-pitch=-44 --camera-fov=45 --camera-size=1237x1105
```

### B13. 🔴 z_sm_net: improperly blended geometry (four instances)

One zone, four blend-class failures — a good single-file testbed for the whole B-series blend work:

Shadow (cf. B1):

```
# DATAP.WAD::worlds/worldzones/z_sm/z_sm_net.pak.ps2
--camera-eye=-10121.3,-164.574,16950.64 --camera-yaw=17.64 --camera-pitch=-27.5 --camera-fov=45 --camera-size=1237x1105
```

Grass — should have a mud overlay (multipass overlay missing or drawn wrong; cf. the shipped
`XbxPassCompositor` overlay work on PC/Xbox — the PS2 worldzone path has no equivalent bake):

```
# DATAP.WAD::worlds/worldzones/z_sm/z_sm_net.pak.ps2
--camera-eye=-12373.79,417.5575,15750.3 --camera-yaw=-4.19 --camera-pitch=-89.9 --camera-fov=45 --camera-size=1237x1105
```

Window:

```
# DATAP.WAD::worlds/worldzones/z_sm/z_sm_net.pak.ps2
--camera-eye=-12506.92,588.5135,15521.07 --camera-yaw=-4.19 --camera-pitch=0.86 --camera-fov=45 --camera-size=1237x1105
```

Asphalt — should be dark gray / black (reads as a missing darkening pass — likely the same
multipass/blend family, e.g. a subtractive or modulate layer skipped):

```
# DATAP.WAD::worlds/worldzones/z_sm/z_sm_net.pak.ps2
--camera-eye=-12861.95,-122.9364,19591.78 --camera-yaw=-178.9 --camera-pitch=-69.1 --camera-fov=45 --camera-size=1237x1105
```

---

## C. THAW PS2 model / cutscene fidelity

### C1. 🔴 sec_jimbo_xen: cel-shading outline meshes drawn on top of the character

The mesh uses an inverted-hull-style outline technique; the outline meshes should render *behind* the
character (they only show at silhouette edges when backfaces are culled / depth-ordered correctly),
but almost all draw on top. Hypotheses to test: outline shells exported double-sided or with wrong
winding (so backface culling never hides them), or their pass/draw order lost. Reported-only.

```
# DATAP.WAD::models/skater_secret/sec_jimbo_xen.skin.ps2
--camera-eye=-0.6902,53.3501,138.8087 --camera-yaw=-2.93 --camera-pitch=-3.26 --camera-fov=45 --camera-size=1237x1105
```

### C2. 🔴 Completely corrupted textures on two standalone MDLs

Both are offset-named (keyless) MDL entries converted directly from inside their paks — not
worldzone level geometry — so the texture resolution path in play is the standalone MDL one
(TEX0/VRAM simulation and companion-TEX joins), not the zone-TEX path:

```
# DATAP.WAD::worlds/createapark/cap_shell3/cap_shell3.pak.ps2::0003C8C0.mdl
--camera-eye=-2719.192,447.7169,-3587.685 --camera-yaw=88.4 --camera-pitch=-15.15 --camera-fov=45 --camera-size=1237x1105

# DATAP.WAD::worlds/worldzones/z_mainmenu/z_mainmenu.pak.ps2::001A4670.mdl
--camera-eye=111.5497,693.3531,4014.061 --camera-yaw=-0.65 --camera-pitch=-0.65 --camera-fov=45 --camera-size=1237x1105
```

### C3. 🔴 Cutscene MDL renders incomplete and "front down"

A cutscene-pak MDL renders with missing geometry and pitched face-down — the orientation suggests a
basis/root-transform difference on the cutscene path (cutscene assets bind to animated rigs whose
rest transform the standalone converter may not apply), and the incompleteness a partially-declined
chain. Reported-only.

```
# DATAP.WAD::cutscenes/sm_levelevent/ps2/sm_levelevent_main/sm_levelevent_main.pak.ps2::00034A60.mdl
--camera-eye=3205.802,-106.8174,3247.081 --camera-yaw=44.63 --camera-pitch=1.38 --camera-fov=45 --camera-size=1237x1105
```

---

## Triage 2026-08-17 — every B/C item classified

Executed the same day the batch landed. Evidence lives under `TestOutput\triage\` (GLBs for every
zone in Day AND All time-of-day variants, `--probe` transcripts for all 23 poses in `probes\`,
renders in `renders\`) and `TestOutput\triage\debug\` (the new `--worldzone-debug-dir` output:
`<zone>.rejections.csv` + `<zone>.materials.csv` per zone). The A6/A5/A4/A2 GUI items shipped the
same day (`d74e8ff`, `93aad94`, `ec2606d`, `5676351`) along with the triage diagnostics
(`66bd0b6`: rejection logging + per-leaf GS-state CSV, `mesh --worldzone-debug-dir`).

**Cross-cutting finding #1 — day/night duplicate stacks are the dominant defect family.** THAW
authors many surfaces TWICE (day + night variant, coincident). Only ADDITIVE night overlays are
classified NightOverlay and dropped from Day exports (z_bh drops 444 leaves, z_lv 435, z_dn 178,
z_sm_net 150, z_sr 107, z_ms 35, z_ho 30 — the Day/All triangle deltas match exactly); NON-additive
night variants (window panes, lit-sign faces) ship into Day exports coincident with their day twins.
B2/B3/B5/B9.2/B12/B13a/B13c are all this class: probes show exact `+0` two-to-four-layer
MASK/OPAQUE/BLEND stacks (e.g. B5's pane pairs leaf_01491/01492 — consecutive leaves, both
standard-blend, same overlap group, pass 0/1, DIFFERENT textures = the day/night pair).

**Cross-cutting finding #2 — the draw-order metadata is CORRECT for every probed pair.** B2's
shadow (leaf 3521) draws after its ground (leaf 3090), same overlap group, pass 1; B13b's mud layer
(dest-alpha-synthesized OPAQUE, leaf 1683) draws after its grass (leaf 2797). The headless renderer
ignores the metadata by design, so probe `+0` fights are expected THERE; the app viewer resolves
these via `renderOrder` since `3b66842`. **The user's reported build may predate that work** — the
z-fight items need one in-app check against the current build before any further fix (Phase 4,
still pending).

Per-item verdicts:

- **B1 (opaque shadow)** 🔶 — at the pose: subtractive-FIX shadow leaf 3556 (A2 B0 C2 D1, FIX=44 →
  baked at ~0.10 alpha) + standard-blend layers over OPAQUE ground at +0.06. State is coherent;
  whether the current build renders it acceptably is a Phase-4 in-app question.
- **B2 (z-fight shadow)** 🔶 — textbook coplanar pair at exact +0, metadata CORRECT (see above).
  In-app check against current build decides: fixed-by-3b66842 vs live viewer defect.
- **B3 (z-fight windows)** 🔶 — centre ray clean; same day/night-stack class as B5.
- **B4 (z_bhsm not fully rendering)** 🔶 **cause confirmed** — MDL 0001C7D0 emits 17 leaves while
  **18 are eaten by the geometric quarantine** (`ShouldSkipWorldzoneLeaf`): the transition
  corridor's road/tunnel segments are large, origin-centred, normal-less strips — exactly the
  junk-heuristic's shape. (258 triangles total exported; rejections.csv rows carry every
  quarantined bbox.) **FIXED 2026-12-15**: the quarantine is gone. Over every package of American
  Wasteland, Project 8 and Proving Ground it hid only real geometry. The passage's four occluder
  walls, which the game never draws, are left out by their node flag.
- **B5 (road over glass)** 🔶 **cause confirmed** — three +0 day/night pane pairs (family above).
  Follow-up: TOD variant-pair selection beyond the additive-only NightOverlay rule.
- **B6 (misaligned windows)** 🔶 — window MASK over wall OPAQUE at +0.359 (not coplanar);
  blend-appearance question for Phase 4.
- **B7 (sunken chairs)** ✅ **FIXED 2026-08-17** — cause (second-pass measurement): all four z_ho
  prop models are **vertically CENTER-pivoted** (chair ±23.06, table ±17.19, barricade ±28.8,
  plant ±56.7) and the conversion placed each model origin exactly at the authored node Y
  (faithful to the QB data) — but chairs/tables/barricades author their node AT floor level, so
  they sank by ~half their height (39 chairs embedded 19.0–24.5 of a 46-unit model). The Y↔Z
  basis hypothesis was REFUTED (XZ placement correct). **Ground truth: two user-supplied PCSX2 GS
  captures of the patio** (`TestOutput\triage\gsdump\...224017/224838.render.png`), replayed
  through the in-repo GS renderer — the engine stands the chairs ON the floor, proving spawn-time
  seating. Fix: `Ps2WorldzoneGeometryWriter.SeatQbPlacementsOnFloor` — QB props now emit AFTER the
  level geometry and each instance takes the smallest non-negative lift that rests its base on a
  supporting floor sampled at its bottom centre + four bottom corners, bounded by the spawn height
  (the vertical centre) and capped at half the model height plus slack; fail-open (no floor / cap
  exceeded keeps the authored Y). Post-fix: 63/67 z_ho props rest within 6 units (mean |embed|
  2.3, from 19–38); pinned by `PopulatePs2Worldzone_ZHo_QbPropsRestOnTheLevelFloor` (chairs/tables
  strict ≤8; slope-sitting barricades and terraced-hillside plants take a loose bound — a Y-only
  lift grounds a slope prop's downhill corner where the engine's collision rest would TILT, up to
  ~14 at the uphill end). Rotation-fitting on slopes is deliberately out of scope.
- **B8 (chainlink missing alpha)** ✅ **FIXED 2026-08-18** (with D5) — the bimodal de-escalation
  now takes its MASK cutoff from the texture (0.5) instead of the engine-default register:
  `ApplyPs2GeomMaterial` floors the cutoff to 0.5 when the classification came from the bimodal
  branch AND the test register carries no deliberate threshold
  (`Ps2GeomRenderSemantics.HasDeliberateAlphaTestCutoff`: GEQUAL needs AREF ≥ 2, GREATER ≥ 1);
  a programmed AREF stays authored, and register-only MASKs are untouched (the 884d018 shape).
  Corpus gate: z_ho + z_sm Day A/B — ZERO alpha-mode changes; every cutoff change is exactly
  0.0078125→0.5 (110 + 120 materials, incl. the fence's two defective 711D88D6 materials — its
  third had an authored AREF=3 that already cut correctly). The in-app symptom is the FILTERED
  sampling case (mip-averaged hole alpha passes 1/128 at distance — also D5's
  clips-close/solid-far report); the headless nearest-sampling renderer can't show it, so final
  confirmation is the Phase-4 in-app pass. Pinned by `Ps2MaterialWriterBimodalCutoffTests`.
  Original evidence — fence leaf 3538
  (z_ho): engine state is standard source-alpha BLEND; texture 711D88D6's cutout is INTACT (84.6%
  of texels below half-alpha, holes at α≈2 — verified from the debug texture dump); the bimodal
  de-escalation (`Ps2MaterialWriter.ClassifyPs2GeomEffectiveAlphaMode` :204-210) converts BLEND→MASK,
  and the cutoff guard (:163-169) only exempts AREF=0 — this leaf's engine-default AREF=1 slips
  through to `ComputeAlphaMaskCutoff` = 1/128 ≈ 0.0078, which the α≈2 hole texels PASS → solid
  fence. Fix shape: bimodal-branch MASK should use the 0.5 cutoff (as the guard already does for
  texture-classified MASK), or the AREF exemption should cover ≤1 — either needs the 884d018-style
  corpus gate before shipping.
- **B9.1 (z_sr visibility groups)** 🔴 — feature follow-up as scoped; mechanism is format-agnostic,
  drop point known, nine non-CreatedAtStart refs corpus-pinned.
- **B9.2/B12 (texturing errors)** 🔶 **reframed** — worldzone texture-resolution tags are HEALTHY
  (19,213 rows: 18,987 `entry_material_group_exact`, 221 `entry_exact`, **5 unresolved**), so these
  are NOT assignment failures: the probes show 3-4-layer coincident stacks at both z_sr poses and
  the z_lv pose — the day/night duplicate family again.
- **B10 (z_testlevel only objects)** 🔶 **cause confirmed** — level MDL 00050D70 parses but **21 of
  its 23 leaves decode to zero vertices** (`parse/empty_batch`); only 2 emit while the two object
  MDLs emit 12 each. Follow-up: decode why this zone's level-MDL batches come back empty (likely a
  layout variant the phase-420 slicer declines).
- **B11 (fake lights opaque)** 🔴 **cause confirmed, two mechanisms** — (1) the glow sheets are
  billboard∧additive leaves forced to MASK by the billboard early-return
  (`Ps2GeomRenderSemantics.ClassifyWorldzoneAlphaMode` :42-43) — corpus-wide: z_sm_net 149, z_lv
  139, z_bh 130, z_sr 107, z_dn 13 such leaves — AND dropped from Day exports where non-billboard
  (the z_ms pose gains two MASK glow overlays only in the All GLB); (2) the cones themselves
  (leaves 881/887) are destination-alpha blends (A0 B1 **C1** D1) that fall to the OPAQUE branch
  when dest-alpha synthesis finds no mask candidate. Follow-ups: register-read-before-billboard
  (the gated one-liner — census now exists) + a dest-alpha fallback better than opaque + the
  viewer's name-gated additive path (PS2 materials never match `__st[13]`).
- **B13 (z_sm_net blending, 4 poses)** 🔶 — shadow/window/asphalt are the day/night-stack family;
  **mud (B13b) cause confirmed**: the mud layer EXISTS in both TODs as a dest-alpha-synthesized
  OPAQUE leaf (1683, synthetic=1) correctly ordered after its grass (2797) — current-build in-app
  should show mud; the user's build likely predates the renderOrder work. Only 4
  `redundant_blend_layer` skips fired in the whole zone (the over-drop hypothesis did NOT hold for
  this pose).
- **C1 (cel-shade outlines)** 🔴 **cause confirmed** — probe at the chest: 4 hits all
  `group_7601435B`, all OPAQUE, **all 2-sided, first hit back-facing 0.255 units in FRONT of the
  front-facing body** — the inverted-hull shell is never culled because `RenderMaterial.DoubleSided`
  defaults true and nothing PS2-side clears it. Render = full black silhouette. Fix candidate
  (DoubleSided=false for PS2 skins) still gated on the THUG-source cull check + corpus render-diff;
  skinned meshes also carry no draw-order extras (second cause).
- **C2 (corrupted textures)** 🔴 **cause-class confirmed** — renders show per-material subsets
  garbage while most materials are correct (assignment, not decode — consistent with the oracle).
  **C2a** cap_shell3: exactly ONE `.tex` precedes the MDL, so companion selection is right and the
  corruption is WITHIN-source (standalone path has no TEXA-aware resolver and no per-MDL hint,
  unlike the worldzone path). **C2b** z_mainmenu: the pak carries MANY texture entries (2 .stex +
  a dozen .img) while the standalone path consults exactly ONE nearest-preceding entry — the
  multi-source loss is structural. Follow-up: TEX0/VRAM-aware standalone companion resolution
  pooling all pak texture entries (reuse ZoneTextureCatalog). Note: z_mainmenu.pak.ps2 itself does
  not route as a worldzone ("Not a recognized THAW PS2 worldzone PAK" — no placement entry).
- **C3 (front-down cutscene MDL)** 🔴 **both halves resolved 2026-08-17 (second pass)** —
  (1) "Incomplete": the pak holds **42 MDL entries** (+5 skins, 4 ske, 1 ska, 47 stex) — one
  cutscene scene split across entries; `00034A60.mdl` itself parses 13 of 14 leaves (single parse
  rejection; census in `ThawTriageProbeTests.C3_CutsceneMdl_DeclineCensusAndBasisFacts`), so the
  fragment-look is per-entry conversion of a multi-entry scene, not a decode failure. The real
  feature is whole-pak cutscene-scene assembly. (2) "Front down": the piece is the Santa Monica
  pool-dig deck plane (998 × 2997 × 912 — a flat deck standing on its end in the render) exported
  at identity — and it carries **no bone preamble** (bones=0, records=10), so there is no in-file
  transform to borrow: the placement lives in the cutscene's companion data (its ske/ska/QB), which
  is where the fix must read from. The earlier "just add the axis swap" note is superseded — a
  blanket swap has no per-file evidence to stand on for these.

**Still pending from the campaign plan**: Phase 4 in-app verification (decides the B2/B5/B13-family
"fixed by current build?" question) and the C2 GUI-parity harness. B7's embed measurement and C3's
decline census landed in the second pass (`ThawTriageProbeTests`, `[CorpusFact]`-gated,
reports under the test TestOutput's `triage-harness/`); the rest of the Phase-2 harness was
obviated by extracted-directory listings and the debug CSVs.

## Follow-ups spawned by triage

1. ~~**TOD variant-pair selection**~~ — **RESOLVED DIFFERENTLY 2026-08-18.** The "day/night
   duplicate pair" model was WRONG: threading the level-MDL preamble records' ClassHash + Flags
   into the emitted leaves showed 98%+ of worldzone leaves resolve to AUTHORED node names via
   QbKey, and the B5 "pane pairs" are `Z_DN_SkDown_Bridge_WindowsNN` nodes whose extra pass
   carries THUG `NODEFLAG_ENVMAPPED` (0x4000) — an environment-map reflection pass over glass,
   i.e. correct multi-pass architecture, not a night twin. The REAL TOD mechanism is authored
   name tags: `NightOn_NN_` / `NightOff_NN_` node prefixes matching the QB corpus's
   `TOD_NightOn_NN` / `TOD_NightOff_NN` script groups. The additive-blend NightOverlay heuristic
   contradicted those tags in BOTH directions — it kept non-additive night content in Day
   exports (z_sm 206 lit bulbs/panes/reflections) AND stripped always-on additive effects
   (z_dn 178 interior ceiling/theater lights, z_lv 416 Vegas signage, steam/graffiti/water
   splashes) plus 7 day-only `NightOff` light-shadows. **Shipped**: `ClassifyWorldzoneRenderLayer`
   is now name-driven (NightOn→NightOverlay, NightOff→new DayOverlay, bare "night" deliberately
   unmatched — `Z_HO_HO_stores_night_salon` is a storefront); Day drops NightOverlay, Night drops
   DayOverlay, All keeps everything. Day drops now: z_sm/z_sm_net 277, z_ho 236, z_bh 385, z_lv 92,
   z_dn/z_ms 0 (untagged zones — their additive content is always-on and RESTORED to Day).
   Pinned by `Ps2WorldzoneTimeOfDayTests` (unit tags + z_sm corpus deltas 277/82). The z-fight
   family (B2/B3/B5/B9.2/B12/B13a/c) reverts to "multi-pass stacks with CORRECT metadata" —
   Phase 4 in-app decides. The debug CSV now carries leafChecksum/leafName/leafFlags. D3's black
   windows are a SUBTRACTIVE window-darkening pass whose portable bake reads too strong —
   moved to the blend-bake family (follow-up 3-adjacent). A1 groundwork: the numbered
   TOD_NightOn/Off groups are the slider's data model.
2. ~~**Billboard blend classification**~~ — SHIPPED 2026-08-18: additive/subtractive billboards
   classify BLEND (580 additive corpus-wide, every one a light card by resolved name —
   `bldgBlinkLights`, `light_bulb`, `light_reflect`, `_Glo`); ordinary billboards keep cutout MASK
   (z_sm's one non-additive billboard is a flag).
3. **Dest-alpha OPAQUE fallback** — PARTIAL 2026-08-18: graduated-alpha art now falls back to
   source-alpha BLEND; the four z_ms `JowBGlow*` sheets remain OPAQUE because their glow texture
   (DDAB2D04) is fully opaque-alpha (shape lives in RGB luminance) — indistinguishable by texture
   from the courthouse floor overlays where reduce-to-Cs OPAQUE is CORRECT. Each glow node is a
   two-pass stack (dest-alpha color sheet + additive partner at +0.017, which now blends), so the
   glow still reads; full fix needs looser synthesis matching (the mask pass exists but its
   geometry key differs) or an air-vs-base query.
4. ~~**Viewer additive gating by metadata**~~ — SHIPPED 2026-08-18: BLEND materials with an
   additive/subtractive GS register publish `neversoftBlendClass` in glTF material extras, and the
   viewer's additive path keys on `userData.neversoftBlendClass === 'additive'` alongside the PSX
   `__st[13]` names. Pinned by `Ps2WorldzoneDrawOrderTests` +
   `ViewerWireframeContractTests.Viewer_AdditiveBlendingKeysOnMetadataAsWellAsPsxNames`.
5. ~~**Bimodal-MASK cutoff**~~ — SHIPPED 2026-08-18 (B8 + D5): texture-based 0.5 floor on the
   bimodal branch, deliberate AREF preserved, corpus-gated (see B8's entry).
6. **Geometric quarantine refinement** for transition zones (B4).
7. **z_testlevel level-MDL empty-batch decode** (B10).
8. ~~**Standalone-MDL texture pooling**~~ — **RESOLVED DIFFERENTLY 2026-08-19** (C2a/C2b/D2 all
   fixed): the multi-source-loss theory was wrong — each backdrop/park MDL has exactly ONE
   correct nearest-preceding texture dictionary (z_mainmenu's 0012A000.tex sits directly before
   001A4670.mdl; the dozen .img entries belong to other content). The real bug was DECODE
   ROUTING in `MeshCompanionResolver.BuildPs2TextureProvider`: the zone-family v6 TEX shares
   its version-6 header with the skin-companion scene TEX, and `ThawSceneTexFile.Parse`
   "succeeded" first, scrambling most of the 84 backdrop textures. Zone dictionaries
   (`IsThawZoneTex`) now route through the exact zone decoder before the scene-TEX fallback.
   All three reported MDLs render clean at their poses (renders in `TestOutput/c2/`); pinned by
   `ThawStandaloneMdlCompanionTests` (in-archive companion selection + decode-routing identity);
   215-test THAW corpus sweep green.
9. **Cutscene-scene assembly** (C3) — assemble a cutscene pak's full MDL set into one scene with
   placements read from its companion ske/ska/QB data (a blanket axis swap has no per-file
   evidence; the MDLs carry no bone preamble).
9b. ~~**QB prop seating** (B7)~~ — SHIPPED 2026-08-17 (`SeatQbPlacementsOnFloor`, GS-capture
   ground truth); the only residual is slope TILT, which a translation cannot express.
10. **PS2 skin backface culling** (C1) — gated on THUG-source cull check + corpus render-diff; plus
    skinned-mesh draw-order extras.
11. **THAW script-created-content visibility groups** (B9.1) — as originally scoped.
12. **Phase 4 in-app verification pass** — settles every "fixed by current build?" item above.

## Addendum — 2026-08-18 reports (same campaign)

New feedback filed 2026-08-18, folded into the existing follow-up items where they share a cause:

### D1. ✅ `.stex` files detected as "Xbox" even on PS2 — FIXED 2026-08-18

The Texture tab's child rows hardcoded "Xbox TEX"/"Xbox IMG" from the extension family; `.stex` is
shared between THAW PC DXT containers and PS2 zone TEX, and the content dispatch
(`ParseXbxTextures`) already knew which decoder succeeded. The label now follows the decoder:
"THAW Zone TEX (PS2)" / "THAW PC TEX" / "Xbox TEX". (The CLI/GUI *probe* already discriminated by
content — this was display-only.)

### D2. ✅ z_mainmenu_net.pak.ps2::0007B1B0.mdl — corrupted textures — FIXED 2026-08-19 with C2

Same class as C2 (standalone-MDL texture resolution; follow-up 8 — see its resolution: the
zone-TEX decode-routing fix). The backdrop scene renders clean at this pose. Original repro:

```
# DATAP.WAD::worlds/worldzones/z_mainmenu/z_mainmenu_net.pak.ps2::0007B1B0.mdl
--camera-eye=2712.564,894.4571,3642.82 --camera-yaw=19.55 --camera-pitch=3.26 --camera-fov=45 --camera-size=1394x1105
```

### D3. 🔴 z_sm: five issues in one shot

Black overlays on windows; z-fighting overlay on the brick around those windows; opaque navy/gray
shadows; grass not blended with its dirt/mud overlay; concrete not blended with its overlay.
Candidate owners: the day/night duplicate family (follow-up 1) for the z-fight, the blend-class
follow-ups (2/3/4) for the unblended overlays and opaque shadows.

```
# DATAP.WAD::worlds/worldzones/z_sm/z_sm.pak.ps2
--camera-eye=-13219.29,903.7103,15954.25 --camera-yaw=-67.21 --camera-pitch=-40.91 --camera-fov=45 --camera-size=1686x1105
```

### D4. 🔴 z_sm: unblended pier overlays + z-fighting fence boards

```
# DATAP.WAD::worlds/worldzones/z_sm/z_sm.pak.ps2
--camera-eye=-10749.33,124.401,19323.5 --camera-yaw=-131.15 --camera-pitch=-32.14 --camera-fov=45 --camera-size=1686x1105
```

### D5. ✅ z_sm: texture not clipped at distance (clips correctly close up) — FIXED 2026-08-18 with B8

Distance-dependent cutout failure is the B8 signature: a MASK cutoff near zero (AREF=1 → 1/128)
passes mip/filter-averaged texels at distance while exact α=0 texels still clip close up.
Fixed by the bimodal-cutoff rule (see B8's triage entry): z_sm's Day export moves 120 materials
from cutoff 1/128 to 0.5 with zero mode changes. In-app confirmation rides the Phase-4 pass.

```
# DATAP.WAD::worlds/worldzones/z_sm/z_sm.pak.ps2
--camera-eye=-11486.38,-213.607,17671.72 --camera-yaw=7.73 --camera-pitch=-20.28 --camera-fov=45 --camera-size=1686x1105
```

## Addendum — 2026-08-19 reports (E-series, same campaign)

New feedback filed 2026-08-19. Exploration the same day (three agents: mission-pak routing, viewer
blend/draw-order semantics, QB node-array gating + TOD lighting) produced root-cause evidence for
most items before triage began; per-item verdicts land here as the campaign executes. All poses
verbatim (`--camera-fov=45 --camera-size=1410x1105` throughout).

### E1. 🔴 m_zbhgaps4_success: improperly mapped textures

```
# DATAP.WAD::missions/worldzones/m_zbhgaps4/m_zbhgaps4_success/m_zbhgaps4_success.pak.ps2
--camera-eye=232.4363,54.9146,208.9562 --camera-yaw=46.24 --camera-pitch=-9.45 --camera-fov=45 --camera-size=1410x1105
```

Exploration: mission paks route through the worldzone writer, but the level MDL's own `.tex` is a
144-byte 0-record stub that `IsZoneTex`'s `< 0x200` guard drops, so the TEX0 hint hands the level
MDL the *vehicle's* 3-texture `.stex`; the real dictionary lives in the base zone (`z_bh`), which
no cross-pak mechanism reaches today (`GetZoneStem` collapses only `z_*` stems).

### E2. 🔴 m_zhogaps13_gameplay: transparent / improperly decoded mesh

```
# DATAP.WAD::missions/worldzones/m_zhogaps13/m_zhogaps13_gameplay/m_zhogaps13_gameplay.pak.ps2
--camera-eye=295.6255,109.6376,207.1968 --camera-yaw=52.43 --camera-pitch=-16.33 --camera-fov=45 --camera-size=1410x1105
```

Same family as E1 (5 dictionaries pooled first-wins into one flat cache: vehicle + 3 ped-skin
`.stex` + the level `.tex`). Also exposed: **unpacked mission-pak dirs are LOSSY** — every unnamed
entry shares CRC `0x6F980DC3` at +0x10 → all named `mission.<ext>`, overwriting each other
(m_zhogaps13_gameplay loses 13 of 22 unnamed entries on disk). Repro/tests must read the raw pak.

### E3. 🔴 z_at: z-fighting details

```
# DATAP.WAD::worlds/worldzones/z_at/z_at.pak.ps2
--camera-eye=-5509.393,-130.8499,-2544.463 --camera-yaw=23.48 --camera-pitch=4.81 --camera-fov=45 --camera-size=1410x1105
```

### E4. 🔴 z_bh: completely fake shadow

```
# DATAP.WAD::worlds/worldzones/z_bh/z_bh.pak.ps2
--camera-eye=-11914.62,-162.7238,2889.089 --camera-yaw=135.62 --camera-pitch=-28.71 --camera-fov=45 --camera-size=1410x1105
```

B1 family. Viewer exploration confirmed the mechanism: `neversoftBlendClass='subtractive'` is
unhandled in-app — the baked black RGB renders as a LIT MeshStandardMaterial whose grazing-Fresnel
specular turns stacked shadow passes into an opaque navy slab.

### E5. 🔴 z_bh: z-fighting detail

```
# DATAP.WAD::worlds/worldzones/z_bh/z_bh.pak.ps2
--camera-eye=-11722.72,1258.12,1695.686 --camera-yaw=59.3 --camera-pitch=-9.63 --camera-fov=45 --camera-size=1410x1105
```

B2/B3 family. Viewer exploration: OPAQUE worldzone leaves export `BlendOffset = 0` (the PSX
opaque-overlay rank lift was never populated for THAW), and renderOrder+LEQUAL cannot separate
different coplanar polygons.

### E6. 🔴 z_bh: black overlay over window

```
# DATAP.WAD::worlds/worldzones/z_bh/z_bh.pak.ps2
--camera-eye=-12749.32,796.6087,1856.389 --camera-yaw=102.96 --camera-pitch=-3.95 --camera-fov=45 --camera-size=1410x1105
```

D3 family — subtractive window-darkening pass vs ENVMAPPED reflection pass; probe decides which.

### E7. ✅ z_bh: multiple object setups loaded simultaneously — FIXED 2026-08-19

```
# DATAP.WAD::worlds/worldzones/z_bh/z_bh.pak.ps2
--camera-eye=-15093.58,383.2593,3986.401 --camera-yaw=-72.09 --camera-pitch=-23.03 --camera-fov=45 --camera-size=1410x1105
```

**Cause confirmed in exploration**: THAW zone node arrays gate LevelGeometry with
`createdfromvariable = NODEFLAG_*` (story states: HOTELPRE/POST, CITYHALLPRE/DURING/POST, …) and
`createdfromtod = TOD_{phase}{On|Off}_NN`, mutually exclusive with `CreatedAtStart`; the engine
deactivates any sector without `CreatedAtStart` at load (`cfuncs.cpp:6276-6281`). The converter
reads neither field — both City Hall wrecking-ball states + both gas-sign states are present at
this exact pose. The name-substring TOD rule also misses 67 z_bh night-gated nodes.

### E8. 🔴 z_bh: roof shingles disappear as the camera gets further

```
# DATAP.WAD::worlds/worldzones/z_bh/z_bh.pak.ps2
--camera-eye=-12494.24,1461.783,5415.037 --camera-yaw=-141.15 --camera-pitch=-39.71 --camera-fov=45 --camera-size=1410x1105
```

The in-app flip side of B8/D5's cutoff fix: MASK materials run default trilinear mips at
anisotropy 1 under a hard 0.5 alphaTest — mip-averaged alpha erodes below the cutoff at distance.

### E9. 🔴 z_bh: z-fighting on distant meshes

```
# DATAP.WAD::worlds/worldzones/z_bh/z_bh.pak.ps2
--camera-eye=-12421.35,4688.725,6556.092 --camera-yaw=-48.88 --camera-pitch=-66.35 --camera-fov=45 --camera-size=1410x1105
```

E5's family at range: the exported BLEND/MASK separations are fixed world-space constants
(0.005/0.010) — sub-precision at 20k-unit view distances under any depth buffer.

### E10. 🔴 z_ch_net: completely transparent / missing computers

```
# DATAP.WAD::worlds/worldzones/z_ch/z_ch_net.pak.ps2
--camera-eye=243.9293,835.4468,1814.739 --camera-yaw=-20.39 --camera-pitch=-25.61 --camera-fov=45 --camera-size=1410x1105
```

z_ch_net ships zero object MDLs / zero `.mqb` — the computers live in the level MDL. Lead: with no
bone placements, every `IsLocalSpace` leaf is silently dropped
(`Ps2WorldzoneGeometryWriter.cs:151-182`).

### E11. 🔴 z_dn: strange window overlays

```
# DATAP.WAD::worlds/worldzones/z_dn/z_dn.pak.ps2
--camera-eye=2813.501,705.6515,1036.682 --camera-yaw=0 --camera-pitch=16.33 --camera-fov=45 --camera-size=1410x1105
```

E6 family (subtractive vs envmapped pass — probe decides).

### E12. 🔴 No level lighting parsed on PS2 games

Feature (A1 expansion): THUG2/THAW have a day/night cycle + weather; THAW currently only uses a
day/night switch to control light meshes. Exploration found the authored data model: `Class =
levellight` nodes (position, RGB, radii, exclusions, `createdfromtod` gates; z_bh 158, z_dt 150,
z_sm 103, z_dn 99, z_ho 48, z_lv 12) parsed by the engine after the node array
(`cfuncs.cpp:6417-6494`); world ambient/diffuse/direction are script commands whose global TOD
driver script is not yet located. Authored `brightness` is a runtime placeholder (116/117 zero).
Weather is particle-only (does not feed lighting).

## E-series execution log — 2026-08-19 (same day)

Seven commits: `6a13d53` (E-series recorded), `455231f` (TEX decode context), pak naming +
mission pooling, `7fe0729` (node-array gating), viewer subtractive/MASK, depth bias, level lights.
Evidence under `TestOutput/triage2/` (fresh Day/All/Night conversions with the gate-aware debug
CSVs, all 12 E-pose probes + renders, E7 before/after renders).

- **Latent regression caught first (not user-reported)**: `049db3c`'s zone-first TEX ordering
  silently rewired all 332 THAW PS2 skin companions through the zone decoder — `IsThawZoneTex`
  claims every skin companion (structural identity satisfied byte-for-byte), 331/332 diverged,
  752/905 textures changed pixels. Both v6 parsers false-accept each other's layout, so bytes
  cannot decide: `BuildPs2TextureProvider` now takes the CALLER's context (PakMdl → zone-first;
  skins/scenes → scene decoder). Census + routing pins in `ThawSkinCompanionDecodeTests`.
- **E1/E2 🔶** — three fixes shipped, one follow-up scoped. (1) Mission-pak extraction was LOSSY
  (all unnamed entries named `mission.<ext>`, overwriting each other) — colliding generated names
  now splice the pak offset in (`PakNameCollisionTests`; previously-unpacked mission dirs incl.
  Sample's want re-extraction). (2) Mission paks pool their base zone's texture dictionaries
  (m_zbhgaps4's catalog 3 → 866 textures; census: all 218 mission families map to exactly one
  zone). (3) Texture resolution itself proved HEALTHY (`entry_exact` per leaf). The remaining
  visual defect is **vehicle part assembly**: both mission vehicles render with parts at identity
  (E2's police-car roof standing through the body). The assembly contract was DISCOVERED — the
  vehicle's own mqb NodeArray carries `Class = ModelExport` nodes with exact per-part pos/Angles
  (`car` rotated (−90°,90°,180°), `Car_Wheel01..04`, `Car_Shadow`) — but the part→leaf join is
  unproven (13 leaves vs 11 ModelExport nodes; leaf ClassHashes are 0 on this path). Scoped
  follow-up; also fixes regular-zone vehicles, which have never been placed (their triads carry
  an interposed `.rnb` + nonzero CRCs). E2's uniform BLEND is faithful to the registers
  (std-source-alpha + authored AREF=30 test).
- **E3/E5/E9 🔶 (z-fight family)** — two mechanisms shipped: OPAQUE overlay passes above the base
  layer now export the PSX-style rank-scaled node-transform offset (they previously exported ZERO
  separation), and the viewer scales the log-depth term by `(1 − passIndex·2e-4)` per material —
  constant RELATIVE separation at every view distance, which is what E9's distant fights needed
  (fixed world-space offsets are sub-precision at 20k units; `polygonOffset` is inert under
  `logarithmicDepthBuffer`). E5's opaque layer (`wilsher_preblast01`) additionally left the
  default export via story-state gating. In-app confirmation = the Phase-4 pass.
- **E4 🔶** — the subtractive bake now recovers the GS darkening magnitude in-app
  (`applyNativeSubtractiveUnlit`: the portable 0.30 alpha constant divides back out; the exported
  PNG alpha already carries the ×255/128 GS rescale, so 1/0.30 is exact). NOTE: the design-pass
  theory "lit specular turns stacked shadows into a navy slab" was WRONG for current exports —
  `RenderMaterial.Unlit` defaults true, worldzone GLBs already ship `KHR_materials_unlit` (now
  pinned). The gain is the effective change; in-app confirmation pending.
- **E6/E11 🔶 cause identified, fix scoped** — the "black overlay over window" is a THIRD blend
  class: `alpha1 = 0x58` = (Cs−0)·**Ad**/128+Cd — a DEST-ALPHA-scaled additive envmap pass
  (leafFlags carry NODEFLAG_ENVMAPPED 0x4000; all three E6 layers share one reflection texture
  494971CE). It currently exports as plain BLEND, so the black-ish reflection texture DARKENS the
  window instead of glinting. Follow-up: classify C=1 (Ad) additive-family blends into the
  additive bake/blend-class path (approximating Ad; the GLB has no dest alpha), or default the
  envmap pass off behind a group.
- **E7 ✅ FIXED** (`7fe0729`) — see the entry above; A/B renders in `TestOutput/triage2/probes/E7*`
  (both gas-sign states stacked → one intact sign). z_sm pins: All−Day=264 / All−Night=90; story
  variants (FERRISAFRAME et al., 310 z_sm leaf instances) behind default-off `thaw.variant.*`
  visibility groups, restorable per state and pinned exclusive (`Ps2WorldzoneTimeOfDayTests`).
  The gate also fixed the TOD leak both ways (night-gated leaves without NightOn names now leave
  Day; two NightOn-NAMED spot glows whose nodes author TOD_NightOff gates correctly stay).
  Residue: nodes authored with NO flags at all (`Z_BH_g_cityhall_post_ball_shadow_01`) stay in
  Base — script-created by name, no declarative gate to read.
- **E8 🔶** — in-app fix shipped (`applyMaskCutoutStability`: alpha-to-coverage + max anisotropy,
  hard test removed; the PS1 nearest/no-mip path self-excludes). Verify in-app at the E8 pose
  near AND far, plus the B8 fence pose (the two reports are opposite failure directions of one
  mechanism).
- **E10 🔶 reframed** — the "computers" are `Class = levelobject` movables (`Z_CH_laptop` sits at
  the exact pose target) whose BODIES are external models: the zone pak ships only their baked
  shadow decals in the level MDL (z_ch has zero object MDLs / zero .mqb), and gameobjects
  (SKATE letters, secret tape) name explicit `model = "gameobjects\..."` paths that don't resolve
  in the curated Sample tree. The suspected local-space leaf drop was REFUTED (zero such leaves;
  the drop is now rejection-logged writer-wide — z_sm shows 22). Note the movables are
  `AbsentInNetGames`, so the _net export matching the engine lacks them regardless. Follow-up:
  external-model placement for levelobject/gameobject nodes (needs the model source located —
  likely another pak — and the levelobject name→model contract).
- **E12 🔶 v1 shipped + A1 unblocked** — authored `levellight` nodes now parse
  (`ResolveLevelLights`: z_bh 157 with position/colour/radii/exclusions/TOD gates, pinned against
  the decompile) and ship as GLB scene extras `neversoftLevelLights` (data-only: authored
  brightness is a runtime placeholder). **The global TOD driver is located and decompiled**:
  `pak/qb.pak/scripts/engine/tod_manager.qb.ps2` carries
  `tod_manager_default_{morning,afternoon,evening,night}` — per-phase level-colour modulation
  (`lev_r/g/b`, ≈×/128 neutral), ambient RGB + mod factors, TWO directional lights
  (heading/pitch/RGB/mod), an `indoor` sub-rig per phase, fog colour/alpha/dist, and `_sky`
  structs (sun theta/phi/RGB + sky RGB); the engine's default state is **afternoon**, zones can
  override via their level structure's `tod_manager_params`, and the NodeFlag switch mechanics
  (`tod_manager_update_fakelights_and_geo`) match the shipped gate implementation exactly.
  A1's remaining work is the application layer: viewer TOD tint/rigs + slider over the four
  phases, point-light application policy, per-zone override survey.

**Follow-ups spawned/updated**: vehicle part assembly (E1/E2 — ModelExport contract discovered);
external-model placement (E10 + B9.1 synergy); dest-alpha additive envmap class 0x58 (E6/E11);
Phase-4 in-app pass now also verifies Streams 5-7 (subtractive gain, depth bias, MASK stability);
Sample mission-pak dirs want re-extraction post naming fix; A1 application layer (data model
complete).

## Suggested working order

1. **A6 + A5** — label fix and toggle gating: small, self-contained, no format risk.
2. **A2 → A4 → A3** — mesh-list filter, wireframe toggle, then container grouping (largest of the three).
3. **B-series blend classes as one investigation** — B1/B11/B13 (opaque shadow, fake lights, mud/asphalt
   overlays) likely share a GS blend/multipass root; z_sm_net (B13) exercises four symptoms in one file.
   Then B5/B6 (ordering vs blending on transparencies), then B2/B3 with `--probe`.
4. **B9.1 visibility groups** — design piece (THAW analogue of the PSX default-off content groups),
   builds on the existing placement census.
5. **B4/B10** — under-rendering zone classes (structural triage first).
6. **B9.2/B12 + C2** — texturing: assignment-layer investigation across both worldzone and standalone
   MDL paths.
7. **C1, C3** — per-model draw-order/basis cases.
8. **A1** — day/night RE: schedule as its own investigation once the blend/lighting groundwork from
   the B-series is understood (they will share GS-state knowledge).
