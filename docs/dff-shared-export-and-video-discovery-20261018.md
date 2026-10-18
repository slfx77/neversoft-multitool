# Shared DFF export and cancellable loose-video discovery

This checkpoint covers 14 source, test and helper files: six for video discovery/cancellation and eight for DFF export. The containing commit records the implementation; qualification base `02770af3` and exact source hashes are in the [structured receipt](validation/nmt-dff-shared-export-and-video-discovery-20261018.json). Wider Neversoft migration and acceptance remain open.

## Implementation

Eligible ordinary/static RenderWare DFF exports and admitted complete, single-palette rest skins adapt the prepared application model into Shared scene contracts and execute the existing `SceneGltfBuilder`. The production `GltfModelExporter` entry remains shared by registered GUI/CLI operations. Existing DDM behavior is unchanged.

Export-specific admission preserves hierarchy, duplicate names, instances, transforms, all four authored skin slots, inverse binds, skeleton root, material occurrences, source metadata and the separate coordinate-conversion root. Authored triangle order/accounting remains distinct from native BinMesh presentation order. Requested original normals remain unchanged; otherwise preparation retains compatibility full-vertex/material-group smoothing votes without smoothing twice.

Per-original-material samplers are an intentional fidelity repair. Raw declarations remain provenance without inferring shader behavior. BinMesh declarations and source index order remain metadata alongside geometry: necessary index provenance is duplicated, not an entire source file. Saved-output checks independently inspect graph, geometry, triangle-corner normals, skin data, samplers and metadata; Khronos checks also cover saved files.

Animated/external-clip, morph, unsupported plugin/shader, active GS/MatFX, differing-palette and other unrepresented documents retain the compatibility exporter. Features are not discarded to gain admission. Refusal reasons stay internal; choosing a backend adds no public warning or serialized field. Richer animation, shader and game profiles remain separate work.

Portable `LooseVideoDiscovery` owns loose-video discovery and the GUI finder delegates to it. The existing source-linked cancellation token reaches enumeration, format admission and VID1 video/audio indexing. Matching cancellation propagates rather than becoming malformed-input diagnostics. Existing suffix/content gates, case-insensitive deduplication, relative ordering, missing-directory behavior, no-token entry points and borrowed stream/iterator retirement remain. No traversal cap or parallel source owner is introduced.

## Completed component qualification

R7 passed its Full Release portable/test-project build (630 warnings, zero errors), all 148 selected tests without failures/skips, Full Windows build (292 warnings, zero errors), and 25 source/PE/PDB/deployment occurrences.

R8 changes only three typed PNG-byte assertions, retaining the identity/mutation assertions and selected cohort. Its actual test-only follow-up is closed:

- Full Release portable/test-project build: **PASS**, 628 warnings, zero errors.
- Selected tests: **148 PASS**, zero failures/skips, 62 methods; the preparation identifies **46 new cases** within this component's selected cohort.
- Correspondence: **25 PASS**: 17 current portable/test/deployed occurrences plus eight explicitly reused R7 Windows occurrences.
- All source guards match; owned processes are absent, the test lease is released and the normal window is returned.

R8 performs no Windows rebuild and creates no current Windows execution receipt. The original two Windows DLL/PDB hashes, producer identity and eight source/PDB document occurrences remain verified against unchanged R7 output before/after current compilation. The two introduced PNG nullable findings are removed; no diagnostic messages were added, and the 14 owned paths emit no R8 findings. Historical exporter warnings and broader diagnostic debt remain open; absence from an incremental log does not prove reanalysis or remediation.

R4 compilation and R5/R6 test failures remain preserved with their corrections. Hash-bound R7/R8 results and diagnostics are recorded in the structured receipt.

## Preserved boundaries and remaining gates

Exact Shared `9dc5490d`, 25 locks, 312 inherited status records, four original staged deletions and root README remain preserved. Original game inputs stay read-only. No CLI, dependency, pin, option/default, exit-code, serialized-field or output-convention change is introduced.

Real-game DFF export/render comparisons, richer animated/material profiles, archives/companions and GUI keyboard, source replacement, cancellation, playback and shutdown acceptance remain open. Saved synthetic GLBs do not prove complete game fidelity. Remaining M6 callable/diagnostic/dependency/licensing work, clean recursive publish/platform checks, Linux/macOS validation and release readiness remain open. Public pushes, packages and releases remain separate operations.
