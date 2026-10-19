# Shared texture alpha discovery in NMT

NMT now delegates loose model-texture alpha discovery to the existing Shared
`PngExporter.HasTransparentPixel` / `ImageAlphaAnalyzer` implementation. The
private duplicate decode/pixel scan is removed. The application retains its
advisory failure policy: malformed PNG data returns the original bytes with
`HasAlpha=false`, and PNG keeps priority over DDS. Texture lookup, DDS, materials,
conversion/export behavior and exact Shared pin `9dc5490d` remain unchanged.
Qualification baseline is NMT `d250a7bf`.

Actual Full Release, isolated, single-node locked/no-restore results:

- Portable test-project build: **939 warnings, zero errors**, 5m25.19s.
- Adapter tests: **5/5**, zero failures/skips, runner duration **2.707s**. Four
  cases vary the last pixel's alpha through 0, 1, 254 and 255; the fifth verifies
  malformed PNG byte retention and PNG-before-DDS priority.
- Windows x64 consumer build: **289 warnings, zero errors**, 4m53.60s.
- Passive correspondence: **4 source documents / 10 occurrences / 7 actual
  PE/PDB pairs**, including the exact executed app/test/Shared Media payloads.

Neither build reports a diagnostic in the two component source files. Inherited
analyzer/compiler/dependency warnings remain. The [validation receipt](validation/shared-texture-alpha-20261019.json)
records the exact source, payload, log and preservation hashes; the unchanged
[callable addendum](complexity/mesh-texture-shared-alpha-20261019.json) covers four
authored methods. Frozen qualification inputs retain README, 25 lock files,
the Shared pin and the four inherited staged deletions.

This closes the scoped common alpha-scan extraction and consumer checks. Native
material/GUI/rendered-pixel fidelity, broader corpus coverage, performance,
platform publishes and full migration/release readiness remain open. Evidence is
retained in [the bounded qualification directory](../../Multitool.Shared/TestOutput/nmt-shared-texture-alpha-20261019/).
