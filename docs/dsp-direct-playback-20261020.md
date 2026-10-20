# DSP direct playback - source candidate, October 20, 2026

This source candidate lets NMT play the original supported Nintendo DSP-ADPCM occurrence through Shared's existing PCM decoder, media clock, track handling, transport and analysis interfaces. It adds no separate playback framework. Windows codecs and optional FFmpeg remain ahead of application providers; the existing converted-WAV fallback remains available after a clean unsupported-content decline.

The exact source bindings and callable costs are in [the narrow M6 review](complexity/dsp-direct-playback-20261020.json). Its base is `026f2d50798998d18155bafd58a6a672e221903e`; the consumer adopts exact Shared `f35c58a928549ae178ce27a8dd3570082e9e805e`. Shared prerequisites retain their 65-case / 36-method qualification under 11 exact intentional test exceptions. Adopted Shared Media remains accepted at 203 warnings / 0 errors in 19.22 seconds; it is not rebuilt for the successor.

Portable runtime R1 at `afd5fd33` compiled (314 warnings / 0 errors, 145.69 seconds), then failed S1854 quality. The explicit construction-state repair passed runtime R2 at `c852a6ac` (313 warnings / 0 errors, 154.25 seconds; zero affected findings). R1 Media and R2 runtime remain retained without rebuilding.

Test-build R2 failed (637 warnings / 1 error); R3 compiled (638 / 0, 117 seconds) but failed quality. R4 test-only Full compiled (636 / 0) with four exact intentional test diagnostics: raw quality remains false, zero actionable findings and quality with those exceptions passes. The R4 argument failure and R5 zero-match invocation are preserved and do not count as validation.

R6 actually ran all 167 cases / 81 methods:148 passed / 19 failed / 0 skipped. Its thirteen provider fixture contract failures and six stale routing-contract failures were repaired without production changes or dropped cases.

**Latest actual result: R7 test-only Full passed compiler/quality with its four exact intentional exceptions (636 warnings / 0 errors, 119.05 seconds). All 167 cases / 81 methods ran:166 passed / 1 failed / 0 skipped in 1.798 seconds; all 30 new cases passed.** PID 68556 exited normally with test-failure code 2, process absent and lease released. The sole remaining old CLI payload source-contract expectation omitted the caller cancellation token already forwarded by production. R8 changes that one expected literal to include `cancellationToken`, strengthening the assertion. **R8 is source-only, unbuilt/unexecuted.** The 19-document / 29-occurrence binding stage was not executed because R7's functional gate failed. Accepted R2 runtime / R1 Media remain retained; Windows/GUI/listening stay open.

The existing [four exact source-bound test exceptions](validation/dsp-direct-playback-test-exceptions-20261020.json) remain unchanged in rule/location/source hashes; no extra exceptions or suppressions are added. The M6 ledger now includes the six changed routing facts, two affected helpers and ten raw source-text dependencies. Those dependencies are test input hashes, not additional PDB/behavioral evidence.

## Implementation

- `DspAudioSource` owns a seekable encoded handle and fixed pending-frame/history state. It reuses the sole DSP recurrence in `WiiDspAudio.Streaming.cs`; the public array conversion APIs and literal reference tests remain independent and unchanged.
- Before exposing playback, the existing coherent header grammar, exact encoded length, every frame predictor, initial predictor/scale agreement and exact EOF are validated without PCM decoding. Arbitrary or unsupported headers decline; corruption after coherent supported recognition fails. A private marker distinguishes the adapter's clean decline from original opener/read/position/length `NotSupportedException` failures, which propagate unchanged.
- Reads deliver normalized mono PCM into caller storage. Sample seeks replay exact history from the original header state; partial final frames retain their authored sample count. Loop-flagged streams still play one authored pass. Existing output/sample limits remain in force.
- Playback preparation reuses existing bounded encoded staging with the actual original filename, including existing `.bin` staging for extensionless names. Original bytes remain unchanged. Independent playback and analysis handles have the same managed PCM recipe identity without sharing cursor position.
- Source handles, failed closes and staged-file prerequisites retain existing source-last retirement order. Constructor failures can retain an unpublished `IAsyncDisposable` source under Shared's existing partial-owner key; the qualified and adopted Shared chain repair supplies that prerequisite.

## Bounds and qualification

Each cursor has 164 bytes of fixed header/frame/sample/coefficient array payload, plus scalar/object/owner overhead. Existing complete encoded validation uses 18,492 bytes of fixed stack scratch. Existing staging uses a 64 KiB copy buffer and encoded temporary disk proportional to the input. No whole-input or whole-PCM managed array is introduced. Original archive `OpenRead` buffering, Shared/runtime allocations and arbitrary I/O latency remain external costs. Preflight is intentionally repeated for independent prepared playback and analysis handles.

The three new focused classes retain **30 cases across 21 methods**, all of which passed in R7. The complete 167-case cohort still has one old source-contract failure repaired in the unexecuted R8 candidate. They cover independent literal PCM, wide accumulation/clamping, uneven and partial reads, exact boundary replay, authored loop policy, cancellation, analysis independence, failed-close retry/order, whole-PCM allocation regression, extensionless admission, late malformed predictors, original failure identity, encoded staging and cleanup. The allocation assertion measures warmed calling-thread allocations, not process working set.

The declaration-derived affected portable cohort is **167 cases / 81 methods**, including the 30 new cases and independent `WiiDspAudioTests`, DSP streaming/source-probe/source-conversion/safety/retirement coverage and eight existing UI routing source-contract checks. Its literal selectors explicitly omit all `CorpusFact`/`CorpusTheory` methods; corpus and real-fixture classes are unselected. R7 actually matched the entire inventory and failed one case; the R8 one-literal test-only successor has not been built or run. Compiler/analyzer checks, focused tests, actual GUI playback, listening, real fixtures and release acceptance remain open. A syntax parse and source hash record do not close those gates.

## Final scoped qualification - October 20, 2026

The preceding sections are historical authoring snapshots through the unexecuted R8 handoff. This appended result supersedes their provisional status sentences; all earlier failed receipts remain preserved. [Final source-bound results](validation/dsp-direct-playback-qualification-20261020.json) record test/Windows source `c30ef2c7022debc0411affd54b4e427e21cbb07f` and exact Shared `f35c58a928549ae178ce27a8dd3570082e9e805e`. The retained portable runtime remains source `c852a6ac`; retained Media remains source `afd5fd33`.

| Build | Warnings / errors | Time | Scoped quality |
| --- | --- | --- | --- |
| Retained Media | 203 / 0 | 19.22 s | Zero affected findings |
| Retained portable runtime | 313 / 0 | 154.25 s | Zero affected findings |
| R8 tests | 636 / 0 | 114.61 s | Four exact intentional diagnostics, zero actionable findings |
| Windows application | 293 / 0 | 222.27 s | Zero affected findings |

R8 passed **167 / 167 cases across 81 methods**, zero failures/skips, in **1.524 seconds**, including all **30 new cases / 21 methods**. The actual executed payload binds **19 documents / 29 occurrences**. Windows producer/deployment binding passes **15 documents / 30 occurrences**. Test PID **38820** exited normally with code 0, process absent and build lease released; no timeout occurred. Test raw quality remains **false** because the four exact intentional diagnostics remain; quality with those exceptions passes. Dependencies were retained rather than rebuilt for the Windows/successor pass.

GUI interaction remains **unexecuted**: the ComputerUse native pipe was unavailable after initialization, reset and retry, and no application was launched. Native playback, real missing-codec fallback, listening, corpus execution, whole-application and release acceptance remain open. No CLI result is implied by this report.

A retained [production API WAV sample](../TestOutput/dsp-direct-playback-20261020/fallwater.wav) is available for review: **85,388 bytes**, mono **22,050 Hz / 16-bit**, **42,672 frames / 1.935238 seconds**. Its independently inspected PCM matches the existing official vgmstream r2117 oracle; The vgmstream reference was not regenerated, and the production conversion was run once. [Sample receipt](../../Multitool.Shared/TestOutput/nmt-dsp-playback-20261020/audio-api-sample.json) records the original input unchanged and the qualified runtime DLL guarded. The helper exited **1 after conversion** because it incorrectly expected `SamplesWritten` to mean PCM frames; this API counts one exported stream. Its actual API result object was not retained. The WAV/PCM bytes pass independent inspection; the wrapper failure remains separate. This is production API conversion evidence, with GUI, native playback, human listening and CLI end-to-end verification still open.
