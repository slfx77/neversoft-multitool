# Direct native DDM preview

October 8, 2026. This component is part of the continuing M1-M6/TB1-TB6 program.
It does not complete Neversoft's native viewer migration or release acceptance.

Runtime: `f95ec8f5b1c68551f055c1ad200676c438452cbd`, adopting exact Shared
`099ffc2dc4f2214ce1af4eb8a9a271a2cd6240a7` through the recorded submodule.

## Implementation

Models can pass supported loose static DDM geometry directly to Shared's native
scene presenter. Parsing, companion interpretation and DDM material admission stay
in Neversoft. Shared owns rendering, camera input, inspection, capture controls and
source-bound presentation. Preview does not require an intermediate GLB. Existing
PNG rendering prepares a compatibility GLB lazily without replacing the native view.

The existing export normal-voting algorithm is reused for native preview copies;
the original document remains unchanged. Unsupported blends, missing textures,
placed levels, archives and animated paths retain their compatibility route.
Maps-first scanning binds the Models source even when the shared catalog is already
populated. Native work drains before the window releases graphics.

## Evidence and boundaries

All **56 distinct affected portable tests pass**, including the explicit five-model
THPS2X frontend normal comparison. Initial Windows compilation exposed a nonexistent
format helper; using the scanner's existing DDM classification fixed it. Subsequent
introduced analyzer findings were repaired. The resulting Full Windows build has
**352 warnings and zero errors**, with no changed-source diagnostics; existing debt
and package advisories remain. Later framing-fix adoption is recorded separately below.

The original THPS2X frontend directory correctly discovers five placed DDM entries
under Maps. Its Xbox controller renders in the retained viewer. Its PSX companion
contains a real placement at (2, 0, -160), so this path was not relabeled as a model.

For direct native acceptance, two temporary hardlinks expose the unchanged controller
DDM (73,138 bytes) and DDX (266,616 bytes) as a standalone subset, without the PSX
placement. This does **not** certify placed-scene fidelity. The original corpus is
untouched; no binary payload copy is needed.

Actual application checks passed: Maps-first discovery then Models, native textured
rendering, widening and framing, exact triangle inspection/highlight, wireframe,
Settings navigation and return, lazy PNG preparation/dialog cancellation, source
refresh, reloading and normal process exit. Both initial GUI processes exited **0**.
The refresh/reload sequence also exposed stale collapsed-view dimensions, causing
horizontal clipping after panel resizing. Shared `099ffc2d` fixes this by waiting
for current visible layout before initial framing. It uses normal layout events,
with cancellation and generation checks, without forcing a layout pass.

The Shared Full gallery build passes with **921 warnings and zero errors**;
all **nine** real-window probe checks pass, including changed-width reveal,
already-visible replacement, cancellation and resource release. The first NMT
adoption build passes with 998 warnings and zero errors, but began while its local
pin checkout was completing. A subsequent build against the settled exact pin
passes with **35 warnings and zero errors**; these are existing package advisories,
and the incremental result does not clear the earlier analyzer debt.

On that final NMT payload, Maps-first discovery, native loading, widening, framing,
refresh, narrowing while cleared, and reloading all pass. The whole controller is
visible in the restored narrow viewport. Normal close exits **0**. One capture
reported "no monitor found for window" after an action; fresh window selection
recovered it, and the observed state confirmed the action had succeeded.

Local evidence is in
`Multitool.Shared/TestOutput/nmt-native-ddm-20261008`: build/test logs, exact source
hashes, fixture provenance, exit receipts, and actual native/compatibility screenshots.
The [shared receipt](../../../Multitool.Shared/docs/validation/nmt-native-ddm-20261008.md)
links those screenshots for review. The two temporary hardlinks are removed after
the follow-up inspection checks; their original paths and hashes are retained.

## Remaining work

- Complete other formats, archives, placed worlds, materials and animation admission.
- Source navigation is implemented in follow-up `5dd6a4a7`: the exact retained
  source path is displayed, and Open source reveals/focuses the original model row.
  Requests and selected targets are revalidated before navigation and deferred focus.
  All 41 affected tests pass; Full portable 933/0 and Windows 352/0 pass without
  owned-file diagnostics. Actual picking, collapsed-panel source navigation,
  keyboard focus, refresh and exit 0 pass. Shared `e79116d6` fixes narrow inspection
  layout: full-width scrollable details sit above separately scrollable commands.
  The settled-pin Full NMT build passes 998/0 (existing debt), and actual narrow,
  wide, pseudo-localized and Open source checks pass. Original System default
  language is restored; the application exits 0. The source/payload receipt is
  `TestOutput/nmt-native-ddm-20261008/inspection-layout-candidate.json` in Shared.
- Native CLI copy-view reproduction and complete existing rendering-option parity
  remain open. The existing headless capture path is preserved.
- Shared native disposal currently caches failures; resources remain retained, but
  retrying failed native cleanup still requires framework work.
- Injected failure, in-flight replacement, broad geometry/material fidelity, quality,
  platform/publish and release checks remain open.
