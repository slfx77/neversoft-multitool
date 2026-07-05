# Backlog — Mesh Reconstruction Fidelity

Created 2026-07-03; **sweep-verified 2026-07-03**. See `BACKLOG_SUMMARY.md`.

**Status legend:** 🔴 Open · 🔶 Partial · 🟢 Verified this session · ✅ Done · ⚪ By design

**Cross-ref:** `game-thpg-p8.md` (the `(1,8,8)` skin garble is a genuine, still-open strip-reconstruction bug — the one clearly-broken mesh path), `memory/thaw_worldzone_phase420_solved.md`.

> **⚠ The `CLAUDE.md` / `memory/` mesh-fidelity notes are STALE.** A 2026-07-03 conversion+render sweep (below) shows the character-mesh paths that those notes call "garbled / missing parts" now render **correctly** at HEAD. Trust the sweep, not the older prose. Corrected the same day I first (wrongly) transcribed the stale notes into this file — same lesson as the `README.md` "tested games" overstatement.

---

## Verified GOOD at HEAD (🟢 2026-07-03 sweep)

Conversion + `glb-render` inspection, current HEAD (post-v1.2.1 alpha fix `884d018`):

- **THAW PS2 character skins — whole corpus clean.** `mesh` over the full THAW `DATAP/models` tree: **332/332 files convert, 227,487 tris, 0 failures, 0 anomalies** (no 0-tri, no glTF errors). All 41 `skater_pro` skins convert with sane counts.
- **Chad Muska (the reported case) is FIXED.** Front/back/side renders show hair present + solid torso; **3,488 tris vs PC 3,491 = 99.9% recall.** The reported "missing hair + hole in torso" was the GS-alpha export regression (`884d018` / v1.2.1), **not** a geometry gap — both symptoms were the over-culled alpha mask.
- **The documented THAW worst-cases are resolved.** `skater_lasek` now **3,070/3,070 tris (100% recall**, up from the 2,930/95% in `memory/thaw_ps2_skin_format.md`) and renders clean. `pro_vallely_head` renders a complete head (the "PC Mesh 2 entirely absent" note is stale).
- **PSX (PS1) character models render correctly** — contradicting the `CLAUDE.md` "garbled / misaligned body parts" note. Spider-Man `blackcat`/`carnage` and THPS2 `burnq2`/`cab` all convert + render as complete, correct characters.

**Takeaway:** the meshes we *claim* to support are in good shape. The remaining real mesh work is (a) the genuinely-broken **Proving Ground (2007) character skins** — a VIF vertex re-encoding our decoder misreads; Project 8 skins render fine (see `game-thpg-p8.md`) — and (b) turning "good on a broad sample" into "proven across the corpus" via the QA harness below.

---

## Remaining — needs work

### 🔴 Build a mesh-QA regression harness (the real remaining fidelity work)
- Source: this session — the fidelity story is currently "looks good when spot-checked," which is how the stale notes above went unnoticed.
- What's left: a repeatable sweep that, across every supported mesh format + game, (1) batch-converts and flags hard failures (0-tri, glTF-validator errors), (2) where a PC/`.wpc` or other ground truth exists, computes **triangle recall** and flags files below a threshold, and (3) emits a render **contact sheet** for eyeball review. Wire it as a `tools/diagnostics/` script (Python over the CLI + `glb-render`) so regressions like the alpha bug are caught mechanically, not by a user noticing a hole months later. This is the durable answer to "are the meshes we claim to support actually perfect."

### 🔶 THAW worldzone level geometry — "missing parts" (NOT re-verified this session)
- Source: `memory/thaw_worldzone_phase420_solved.md` (user visual feedback after phase-420: *"level layout is now there, looks accurate, mostly correct textures… still missing parts"*).
- Evidence: the level-MDL leaf sub-chunk format is solved and 3,977/3,977 leaves parse (z_bh: 49,935 tris, validator-clean). Known residual limits documented in that memory file:
  - **Triangle-efficiency cap** — Format-A leaves average ~12 drawn tris after ADC degenerate suppression; we can't extract more than the engine draws (⚪ by design).
  - **Billboards not camera-facing** — Format-B quads are axis-aligned, not view-facing (glTF limitation without `KHR_materials_unlit` + viewer support).
  - **5 small object MDLs skipped** in z_bh (`FindMdlVifStart` rejects 880–2,944-byte props as "not a PAK MDL").
- What's left: the "missing parts" is now **subjective** — needs the user to point at specific regions. The one cleanly-identifiable lead is the 5 skipped small object MDLs. Everything else may be the by-design tri cap. Reopen only with a specific visual target.

### 🔶 THAW worldzone BLENDING — glTF fix IMPLEMENTED 2026-07-03; visual validation pending

- **Implemented (this session):** `ApplyPs2GeomMaterial` now converts additive/subtractive worldzone
  textures to a luminance-alpha blend plate (`ResolveWorldzoneBlendTexture`): subtractive (tree
  shadows, GS a2b0d1) → `ConvertBlendTexture(png,0,0,0)` (black, darkens); additive (glow, a0b2d1) →
  `(png,255,255,255)` (white). Cached under a DISTINCT name (`__blendsub`/`__blendadd`, null checksum)
  so the shared checksum-keyed opaque texture is never overwritten. Mirrors the shipped RW BSP path
  (`ApplyRwMaterial` `forBsp` branch). Builds clean; PS2 geom/alpha/semantics tests pass (0 failures).
- **Blender:** the worldzone MATERIAL already carries `ps2_gs` metadata with `leaf.DmaAlpha1`
  (`GetOrCreatePs2WorldzoneMaterial` line 286 via `MakePs2GsMetadata`), and the material dedup key
  (`Ps2WorldzoneMaterialKey`) includes `DmaAlpha1`, so subtractive/additive/opaque get distinct
  materials. `import_package._ps2_alpha_classification` already decodes a2b0d1/a0b2d1 → the Blender
  importer classifies the recipe. So NO Blender code change was needed for classification.
- **REMAINING (validate next):**
  1. **Visual validation** — the `mesh` command does NOT convert `DATAP.WAD` directly ("Unrecognized
     mesh extension"); the main `z_sm` level must be **extracted from the WAD first** (unpack), then
     converted. Render the z_sm glb and diff the tree-shadow / grass / asphalt surfaces against the GS
     render (143551) which is now tone-parity ground truth ([[gsdump-reference-bias-native]]).
  2. **Blender double-process check** — the `ModelDocument` texture is SHARED by both exporters. The
     glTF fix converts the texture to a black/white plate; the Blender "subtractive" recipe INVERTS the
     texture (import_package ~L410-430, "invert_color"). If Blender inverts the pre-converted black
     plate → white → wrong. The shipped RW BSP path has the IDENTICAL setup (convert + subtractive
     recipe), so this is either fine by precedent or a latent RW BSP bug too. **Must open a converted
     worldzone in Blender to confirm.** If wrong, make the texture conversion glTF-export-specific
     (do it in `GltfModelExporter` from the material's `ps2_gs`/blend metadata) instead of mutating the
     shared `ModelDocument` texture.
  3. Grass-with-dirt (std alpha, α-tested) and asphalt (opaque) were assessed as likely-correct; revisit
     if the z_sm render shows otherwise.

### ✅ CLI can now convert worldzones straight from DATAP.WAD (2026-07-03)

The GUI already discovered/converted worldzone PAKs nested inside `DATAP.WAD`; the CLI `mesh` command
rejected `.wad` ("Unrecognized mesh extension"). Fixed by `MeshCommand.TryScanArchiveWorldzones`
(opens WAD/PRE/PKR via `ArchiveAssetBackend.TryOpen`, probes nested `.pak/.pak.ps2` entries with
`Ps2WorldzoneDetection.IsWorldzonePak`, adds one candidate per worldzone with an `ArchiveAssetSource`)
+ `MeshExportCliOptions.ExportFromSource` (source-based export so the archive backend sibling-gathers
companion textures — no extraction). Result: `mesh DATAP.WAD` → **105/105 worldzones, 1,582,228 tris**,
textured (z_sm_net = 51,631 tris, 623 textures). Mirrors GUI `MeshConverterTabFileScanner.ScanArchive`.

### ⚠ FINDING (2026-07-03): worldzone static geometry uses NO subtractive/additive blend

Ran the additive/subtractive blend fix above across all 105 DATAP.WAD zones: **0 `__blendsub`/`__blendadd`
textures produced** (detection is identical to the existing `ClassifyWorldzoneRenderLayer` NightOverlay
check, so it's not a detector bug). So the tree shadows in GS capture 143551 are **dynamic engine decals
drawn at runtime** (the PSMT4 subtractive @0x35e0 staging area — a character/shadow-system draw), NOT part
of the static `z_*.pak.ps2` geometry the converter extracts. **Implication:** the additive/subtractive
glTF fix is correct + harmless (mirrors RW BSP, fires only when those modes occur) but is a **no-op for
THAW worldzones**. The worldzone "tree shadow / grass / asphalt" blend trouble the user sees is therefore
one of: (a) dynamic decals that aren't in the worldzone file at all (can't be extracted — reproduce the
shadow in-viewer separately, or accept), or (b) the **standard BLEND/MASK handling** of the 421 BLEND /
71 MASK worldzone materials (z_sm_net) — e.g. wrong MASK cutoff, wrong BLEND alpha, or draw-order/depth
sorting. **Next:** re-diagnose against a z_sm render — is the visible defect on a static surface (fixable
in the BLEND/MASK path) or the dynamic shadow (out of scope for the static converter)?

### (original diagnosis) THAW worldzone BLENDING — user-clarified 2026-07-03

- **User steer:** the worldzone conversion's main problem isn't missing geometry, it's **blending** — specifically **tree shadows, grass-with-dirt-patches, and asphalt**. The GS captures (143551 etc.) are from **Santa Monica (`z_sm`)**, which is where these surfaces look worst. Target both `.glb` AND `.blend`.
- **Diagnosis (from 143551 worldzone-ground materials + `Ps2GeomRenderSemantics.ClassifyWorldzoneAlphaMode`):**
  | surface | GS blend | current glTF map | issue |
  |---|---|---|---|
  | asphalt / grass base | `Cs` (opaque, a2b2) | OPAQUE | ✓ fine |
  | grass + dirt patches | std alpha, α-tested (ate1/atst5) | BLEND | probably ok (α-test + soft edge) |
  | **tree shadows** | **SUBTRACTIVE `Cd−Cs·As`** (a2 b0 d1) | **BLEND** | ✗ overlays a dark quad instead of *darkening* |
  | night/glow overlays | **ADDITIVE `Cs·As+Cd`** (a0 b2 d1) | BLEND (→ NightOverlay layer) | ✗ over-alpha instead of *adding light* |
  - Root cause: glTF has only OPAQUE/MASK/BLEND — `ClassifyWorldzoneAlphaMode` collapses additive+subtractive+std → `"BLEND"` (line ~60). Tree shadows (subtractive) and glow (additive) are the visibly-broken ones; asphalt/grass base are correct.
- **Confirmed fix plan (both formats):**
  1. **`.blend`:** emit the *correct* blend — a Subtract mix node for subtractive shadows, an Add node for additive glow. Precedent: RW BSP path already does luminance-to-alpha for additive (`Ps2GeomDestinationAlphaSynthesis` / material writer).
  2. **`.glb`:** best-effort approximation — subtractive → dark BLEND with alpha ≈ shadow-texture luminance (darken ≈ `Cs·As`); additive → emissive + BLEND (the RW BSP luminance-to-alpha trick). Inherently approximate; document it.
  3. Thread the distinct blend class (additive/subtractive/std) from `Ps2GeomRenderSemantics` through to BOTH material writers instead of collapsing to a single `alphaMode` string. Gate so the (correct) opaque asphalt/grass base path is untouched.
  4. **Validate** against the GS renderer (now tone-parity ground truth, see [[gsdump-reference-bias-native]]): render the converted `z_sm` glb from a viewpoint near 143551 and compare the shadow/grass/asphalt surfaces.
- **Exact fix sites found (2026-07-03) — mirror the PROVEN RW BSP path:**
  - The RW BSP path already does this correctly: `ModelDocumentGeometryAdapter.ApplyMaterial.cs` `ApplyRwMaterial` lines 304-312 — `forBsp && IsSubtractive → MeshTextureHelper.ConvertBlendTexture(png, 0,0,0)` (black + luminance-alpha → BLEND → darkens), `IsAdditive → ConvertBlendTexture(png, 255,255,255)` (white glow). Blender: `import_package.py._metadata_blend_hint` reads `rw_gs_alpha`/`ps2_gs` metadata → "additive"/"subtractive" → proper nodes.
  - **glTF gap:** the worldzone path `ApplyPs2GeomMaterial` (same file, line 103) classifies via `ClassifyWorldzoneAlphaMode` but NEVER applies the `ConvertBlendTexture` additive/subtractive treatment. Add it, keyed on `Ps2GeomRenderSemantics` additive/subtractive detection (a0b2d1 / a2b0d1) of `leaf.DmaAlpha1`.
    - ⚠ **Texture-sharing complication:** worldzone textures are cached by checksum (`renderMaterial.TextureIndex ??= AddTexture(document, name, png, checksum, ...)`). Converting a shared PNG in place would corrupt other materials using the same texture. The converted (blend) texture must be added under a DISTINCT cache key (e.g. `checksum` + a "blend-black"/"blend-white" suffix), like RW BSP adds per-material. Do NOT mutate the shared cached texture.
  - **Blender gap:** worldzone primitives attach only `Ps2WorldzoneLeafRenderMetadata` (`Ps2Worldzone.cs:131`), which `_metadata_blend_hint` doesn't read for blend class. Attach `RwGsAlphaRenderMetadata{IsAdditive,IsSubtractive,IsBlend}` (or a `ps2_gs` `Ps2GsRenderMetadata` carrying the raw ALPHA register — `_ps2_alpha_classification` already decodes a0b2d1/a2b0d1) to the worldzone primitive so the existing importer path fires.
- **Working example:** `z_sm` main level, nested inside `DATAP.WAD` (726 MB; on-disk `z_sm_*` paks are shops/IGCs, not the level). Convert straight from the WAD per [[thaw_worldzone_archive_discovery]]. Files to touch: `ModelDocumentGeometryAdapter.ApplyMaterial.cs` (`ApplyPs2GeomMaterial`), `ModelDocumentGeometryAdapter.Ps2Worldzone.cs` (metadata attach), and `MeshTextureHelper.ConvertBlendTexture` (reuse as-is). No `import_package.py` change needed once the metadata is attached.

---

## Done (for reference) ✅

- ✅ THAW worldzone level-MDL leaf format (phase 420) — `memory/thaw_worldzone_phase420_solved.md`; K-offset derivation + per-leaf VIF slicing + per-batch GS context + billboards.
- ✅ THAW worldzone discovery inside DATAP.WAD — `memory/thaw_worldzone_archive_discovery.md` (v1.2.1).
- ✅ THAW worldzone billboards as camera-facing quads in `.blend` — `memory/thaw_worldzone_billboards.md` (the `.blend` path; glTF stays axis-aligned).

## By design / won't-fix ⚪

- ⚪ Worldzone triangle-efficiency cap (ADC degenerate suppression) — we render exactly what the engine rasterizes.
- ⚪ Camera-facing billboards in **glTF** — no static-glTF way to do view-facing quads; the `.blend` export handles it via Track-To constraints.
