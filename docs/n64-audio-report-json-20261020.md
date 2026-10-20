# Trim-safe N64 batch catalog JSON â€” source checkpoint

**SOURCE ONLY â€” UNBUILT / UNEXECUTED.** Base NMT source is d16ea7d2cc199b7cbfab9b996c8521936c30b55b; exact Shared pin remains 15d3458e67a4feb407f10175684ff40049069606.

The preceding runtime build compiled with 315 warnings, zero errors and 145.51 seconds, but strict quality rejected two inherited IL2026 findings in N64AudioOutput's report serialization. Tests were not built or executed. This change addresses the reflective serialization overloads rather than adding an exception to those actionable warnings.

ExportAll now serializes typed pending/completed reports using STJ-generated JsonTypeInfo. A typed failure record replaces the object list. Pending property order remains schemaVersion, completionState, scope, identity, hasPinnedCueMap, cueMapUnavailableReason, entries, unavailableEntries. Final reports retain that prefix, then samplesWritten, unavailableEntries, failures. Pending omits samplesWritten/failures; final success retains an empty failures array. Nullable properties remain present, and each failure retains id before error.

The closed graph is identity â†’ runtimeProfile â†’ mixerProfile and the catalog entries/failure IDs. Exactly two closed generic enum converters preserve camelCase for N64RomAudioEntryKind and N64RomAudioEntryStatus, with their original default integer fallback. No reflection-based enum converter factory is installed. Generated metadata retains the existing computed isPlayable and durationSeconds properties. The context's partial declaration is required by STJ source generation; the three data-only report declarations are source guards and do not require authored executable PDB documents.

Source-safe preflight/staging, initial in-progress publication, cancellation checks, render loop and failure filter, final publication, notice text, AudioConvertResult and CLI contracts remain unchanged. All four other N64AudioOutput method declarations are unchanged after line-ending normalization. The existing materialized JSON strings remain; this repair does not redesign media buffering.

Thirteen new declared cases across three methods compare the actual generated serializer against independently authored full JSON literals for pending map present/absent and completed with empty/nonempty failures. They cover ordering, null presence and completed-only absence, provenance, cue metadata, computed duration and ID-before-error. Nine enum cases pin every current status name and both ID kinds. The original output/cancellation/failure tests and focused rendering tests are untouched.

Six C# files parse with zero tree-sitter ERROR/missing nodes. This is syntax evidence only. No SDK, test, source/PDB, native GUI, corpus or release qualification ran. The [compact ledger](complexity/n64-audio-report-json-20261020.json) records seven affected authored callables/initializers and the three metadata-only declarations, exact raw source/callable hashes and local/external cost bounds.

| Source | Raw SHA-256 | Qualification role |
| --- | --- | --- |
| N64AudioOutput.cs | 0f48d1a9f1ee04cc222accb4466c6dcb1b4b56f9ea2d4e5ca9f9dd0ecf4d3247 | authored executable source |
| N64AudioPendingReport.cs | 97c6a94c33c489c9e0d3d598339e3630ea252d21caa9c997babd9f30082e4c84 | metadata-only raw guard |
| N64AudioCompletedReport.cs | 1b90bf97915cf8a161d5d03ff6cbaec9515aa1132349ea49d92907d4d14cdd4a | metadata-only raw guard |
| N64AudioReportFailure.cs | 17b47be3db3711d4eaf5800de40e2fd3baaaa9d66e2d22c33db3ea112c61e832 | metadata-only raw guard |
| N64AudioReportJsonContext.cs | c1c42d377288f6ddaf4bffa5f7e5a4e00ff156a4b4bead35568894109a3c88ad | authored executable source |
| N64AudioReportJsonTests.cs | 689206daae9558d6eb28a7776411c0ac73c229494fa128e1b50a96448d04b11e | authored executable source |

R2 compiled the runtime with Full analyzers: 313 warnings, zero errors, 151.02 seconds and zero owned findings. The test build likewise passed strict quality with 632 warnings, zero errors, 111.58 seconds and zero owned findings. Actual focused execution passed 33 of 37 cases: all 24 original N64 cases and all nine new enum cases passed. The two pending and two completed full-JSON comparisons failed at the first newline: their literal oracle forced LF, while Windows STJ correctly retained its legacy CRLF default. Source/payload binding did not run. Those raw build/test results remain unchanged.

The test-only correction replaces exactly two expected.ReplaceLineEndings("\n") calls with expected.ReplaceLineEndings(Environment.NewLine). It preserves the production platform default and compares actual JSON unchanged; property ordering, values, nulls, absence and whitespace remain full-string assertions. Runtime/context/report declarations, all other tests, the 13 new cases/three methods and the combined 37 cases/24 methods remain unchanged. This corrected test source is unbuilt and unexecuted.

## Portable qualification — R3

The corrected platform-default newline oracle passed all 13 report cases; the combined N64 cohort passed 37/37 cases across 24 methods with zero failures/skips, reported 2.201 seconds. The test-only Full build at b5f3830fc86d273e367ccce7642fc5185e44d38a produced 632 warnings, zero errors and zero owned findings in 103.16 seconds. Actual source/payload binding passed nine documents/16 occurrences, using the unchanged accepted 040ab011 runtime and exact Shared 15d3458e67a4feb407f10175684ff40049069606.

The [compact receipt](../../Multitool.Shared/docs/validation/nmt-n64-pcm-qualification-20261020.json) preserves all prior raw results and distinguishes functional execution from final source correspondence. R1's quality rejection and R2's four newline-oracle failures are unchanged. Acceptance covers this portable report/stereo component; the current Windows callsite, native playback/listening, full N64 fidelity, migration and release gates remain open.
