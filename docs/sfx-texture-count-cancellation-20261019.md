# NMT SFX cancellation and texture source counting

The candidate passes portable and Windows builds, its exact focused cohort and actual PE/PDB/source correspondence. The [validation receipt](validation/sfx-texture-count-cancellation-20261019.json) retains source, log and payload hashes. Qualification baseline is NMT `202cc1f4`, with unchanged Shared pin `9dc5490d`; eight runtime and three test documents are covered.

SFX extraction now receives the GUI/CLI job token through cue resolution and publication. Cancellation propagates instead of selecting raw-bank fallback, preserves previously published WAVs and retires current scratch output. Tokenless overload defaults remain. Cancellation is cooperative around synchronous resolver/decoder boundaries.

Texture counting now uses portable `TextureSourceDecoding`; the GUI delegates to it. PVR counting uses the existing source-based encoded read route, avoiding the former eager encoded read there. Decoded pixels and other format-specific arrays/caches remain: counting is not allocation-free. GBC cache and NDS companion routes receive the caller’s token.

Actual Full Release, isolated, single-node locked/no-restore results:

- Portable: **939 warnings, zero errors**, 6m28.51s.
- Focused tests: **83/83**, zero failures/skips, **3.859s** across 62 methods. The 23 new cases include four added since R2; another 20 existing NDS cases extend its retained 59-case cohort.
- Windows x64: **289 warnings, zero errors**, 5m00.79s.
- Source binding: **11 documents /21 occurrences**, including all Windows-only application sources and the exact executed test/application payloads.

Neither build reports a diagnostic in the eleven component files. Other diagnostic debt remains. [Callable review v1](complexity/sfx-texture-count-cancellation-v1.json) retains historical attribution; [v2](complexity/sfx-texture-count-cancellation-v2.json) supplies corrected-counter/NDS slices.

Live GUI/CLI cancellation, background-count/source replacement, broader real-corpus, platform, publish and release acceptance remain open. No memory/throughput benchmark or native startup acceptance follows from these checks.
