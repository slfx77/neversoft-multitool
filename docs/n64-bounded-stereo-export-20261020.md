# N64 bounded rendered-stereo export - source checkpoint

Status: **SOURCE ONLY - UNBUILT / UNEXECUTED**. No SDK, discovery, test or native workload ran for this candidate. Exact Shared `15d3458e` remains unchanged.

Loop-free N64 effect and fixed-cue output now produces stereo directly in one reusable buffer of at most 4096 frames (16 KiB), then uses the pinned Shared `WaveExporter.WritePcm16Blocks`. It no longer creates the complete `4 x rendered frames` stereo array first. Existing decoded mono (`2 x stored-wave frames` bytes), encoded ROM/catalog storage and resolved control metadata remain retained; this is not a bound on whole N64 rendering memory.

The normal paths are GUI ConvertN64Rom -> N64AudioOutput.ExportAll, selected GUI preview -> ConsumePreparedRender, and CLI --effect/--cue -> RenderEffect -> WritePreparedRender. The session retains its linked cancellation source until synchronous block consumption/publication returns. No new source, decoder owner or framework is introduced.

Public `N64SoundToolsEffectPcmRenderer.Render`, catalog Render and `N64RomAudioRenderResult` retain their array contracts. One RenderFrames kernel serves array and block outputs, preserving global frame time, monotonic control-update order, source loop indexing, gain equations, rounding, clamp, stop/tail length and the existing fidelity notice. Full selection, fresh metadata, complete mono decode and render-plan/unsupported/array-limit validation precede output admission. Streaming does not expand previously accepted output sizes.

Outputs with sampler-loop metadata retain the original complete stereo array and exact WavWriter PCM16/smpl route. Loop-free finite hard-stop materialization may still repeat a stored-wave loop; that uses the same original source-index equation. Shared gains no loop API or pin change.

Output names, source protection/rechecks, captured batch source set, staging/overwrite/cleanup and in-progress/final catalog reporting remain in the existing owners. Batch failures retain earlier completed files and the existing per-row failure policy. No format, native RSP fidelity, runtime voice state or music reconstruction claim changes.

The new focused test file declares **13 cases / 10 methods**, all unrun: four window/tail byte-parity cases; an independent [500,250] half/quarter-gain vector at the 4096-frame boundary and zero target at eight samples; a warmed producer-only allocation bound with one reused buffer; the original eager array-size limit; actual ExportAll/report reachability; malformed late-frame preflight before the publisher; linked session cancellation during enumeration; cancellation on final source recheck with stage cleanup; exact sampler-loop output; and failed output replacement cleanup. Existing synthetic catalog and scratch fixtures are reused. The allocation bound is an authored assertion, not an observed measurement. Future qualification must also run the unchanged N64SoundToolsEffectPcmRendererTests (11 cases / 11 methods), giving a minimum focused slice of 24 cases / 21 methods. No long corpus/cart cohort is included, and no corpus is read.

Static tree-sitter parsing covers the eight authored C# files with zero ERROR/missing nodes, and scoped git diff --check passes. These checks do not establish compilation, analyzers, test discovery/execution or source/PDB binding. The [incremental M6 ledger](complexity/n64-bounded-stereo-export-20261020.json) binds only changed/new callables and the internal prepared metadata type; unchanged callable bodies are omitted.

Original N64RomAudioRenderResult.cs is byte-identical to its preimage (`6b86e1f29d9f3c84c462b4f40a79e8b535699f3a21ac76553398dfd8afabc86f`). Bitmap/Video/Audio native probe sources, old receipts, root README, inherited dirty/staged work, locks and the Shared pin remain outside this change.

Raw authored source SHA-256:

| Source | SHA-256 |
| --- | --- |
| src/NeversoftMultitool/Core/Formats/Audio/N64SoundToolsEffectPcmRenderer.cs | 946eec8263d3da15fc37a1633e6a11876a963ce2f4ea3927986c9c962e31e782 |
| src/NeversoftMultitool/Core/Formats/Audio/N64RomAudioCatalog.cs | 05332be050b56eddc03f20e8e35bc7c7e30e53cb2cd954cde20015caf581c339 |
| src/NeversoftMultitool/Core/Formats/Audio/N64RomAudioSession.cs | 072fea0f784fb5b938b28cb65e13beeaeabc49875df17d76cd97892cae065c6c |
| src/NeversoftMultitool/Core/Formats/Audio/N64RomAudioPreparedRender.cs | f70925371a1e5547ce4641d1c7847e8a75539fcc1733b62ad10e4d1ddc660bd1 |
| src/NeversoftMultitool/CLI/N64AudioOutput.cs | 177c3fec4cd4952bff07f1a445a9c37c25ecb506912eee23991744bc43494671 |
| src/NeversoftMultitool/CLI/N64AudioDecodeCommand.cs | b91e1387672ab950a75907640a6b4c8df265e0f2553cb4f402f79559c1e893e6 |
| src/NeversoftMultitool/App/Tabs/AudioConverterTabN64Operations.cs | 4e5b0d1dc2127e6f1be311d02cc3ec3c2fc503bf076a62ba14eafd1872b7165e |
| tests/NeversoftMultitool.Tests/Core/Formats/Audio/N64BoundedStereoExportTests.cs | fc177e7f437139680cff4125d38428f43c814faffab63ca5349f8ac6785af8cf |

## Portable qualification — R3

At source b5f3830fc86d273e367ccce7642fc5185e44d38a, exact Shared 15d3458e67a4feb407f10175684ff40049069606, the test-only R3 build passed Full analyzers: 632 warnings, zero errors, 103.16 seconds and zero owned findings. All 37 focused cases across 24 methods passed with zero failures/skips, reported 2.201 seconds. Actual executed-source binding passed for nine documents/16 occurrences. R3 reused the accepted 040ab011 runtime (313 warnings, zero errors, 151.02 seconds); no runtime rebuild occurred. The [compact receipt](../../Multitool.Shared/docs/validation/nmt-n64-pcm-qualification-20261020.json) records exact hashes and preserves the R1 quality rejection and R2 four-test failure history.

This qualifies the focused portable component only. The current Windows callsite remains unbuilt. Decoded mono and encoded/catalog state remain retained, and sampler-loop output still uses the original full stereo array. The producer-only reuse/allocation assertion passed; no exact allocation amount or whole-process memory bound is reported. Native playback/listening, complete N64 fidelity, migration and release readiness remain open.


## Sampler-loop streaming adapter candidate

**SOURCE ONLY - UNBUILT / UNEXECUTED at the new exact compatibility pin.** Only the private `N64AudioOutput.WritePreparedRender` publication adapter changes. It now feeds the existing reusable 4096-frame stereo producer to Shared's qualified declared-frame loop overload for both looped and nonlooped prepared output. Inclusive loop endpoints and literal play count are copied unchanged. The prepared loop route removes its complete `4 x output frames` stereo array; decoded mono (`2 x stored-wave frames`), encoded/catalog storage and control metadata remain retained. Public array Render/WriteRender APIs, the shared waveform kernel, source-safe transactions, names/reports/defaults and linked cancellation lifetime are unchanged.

Original catalog/renderer selection, complete mono decode, plan/array admission and loop-inclusive WAV limits remain before publication. The adapter retains `ValidateRenderedWavBounds`, now with the actual loop flag. The declared count is the same plan extent; the existing producer handles phase/control/tail math and Shared writes the same literal smpl fields. Cancellation or late producer/output failure still belongs to the existing staged owner.

The exact Shared compatibility child `7acd9f2d2f9c19b2647b370a30d4ee64d858ee95` is prepared in the canonical Shared repository from baseline `15d3458e`. Its five-path delta contains the qualified `3d79c32f` WaveExporter and its focused regression/review/result records. The consumer checkout adopts that exact commit; this adapter and pin are still UNBUILT / UNEXECUTED. No csproj, package or lock change is required. Prior portable N64 R3 and Shared writer qualification remain historical evidence and do not qualify this new integration.

Existing `N64BoundedStereoExportTests.SamplerLoopRetainsOriginalArrayWriterAndExactWaveBytes` reaches `WritePreparedRender` and compares its complete looped WAV against the original public array/WAV oracle; its historical name remains unchanged. Nonloop actual adapter parity is covered by `NormalBatchPublishesExactPreparedRendersAndRetainsReportContract`. Existing `FinalSourceRecheckCancellationPreservesDestinationAndCleansStage` and `OutputFailureRetainsInputAndCleansExactStage` cover publication failure/cancellation ownership. No equivalent mock suite or tests are added or executed.

One-file syntax parsing has zero ERROR/missing nodes, and all other method bodies in that file are byte-identical. The incremental M6 candidate entry records only this callable/lambda and exact raw transition: `0f48d1a9f1ee04cc222accb4466c6dcb1b4b56f9ea2d4e5ca9f9dd0ecf4d3247` -> `ea52c938d031881907d125655eb587e873eb046931091e44e99a0363cf445f4e`. Native playback, GUI compilation, consumer-pin acceptance and release readiness remain unqualified.


## Sampler-loop portable integration qualification — 2026-10-20

The sampler-loop adapter is now qualified in the focused portable route at source `ec09b0a1`, metadata successor `7b931777`, and exact Shared `7acd9f2d`. Consumer Media-only Full passed **204 warnings / 0 errors** in 13.19 seconds; NMT portable Full passed **313 / 0** in 151.09 seconds. Both had zero owned findings. The retained R3 test product ran against nine explicitly deployed runtime files: **37 cases / 24 methods passed, 0 failures / 0 skips**, in 2.148 seconds; no test-project rebuild occurred. Final binding accepted nine NMT documents/16 occurrences and, separately, the consumer WaveExporter document/two occurrences, with actual executed producer/deployment identities matching. The [compact receipt](../../Multitool.Shared/docs/validation/nmt-n64-sampler-loop-qualification-20261020.json) records source, pin, freeze and phase evidence.

This supersedes the candidate-only integration status above. The prior 37-case R3 result qualified loop-free bounded publication while sampler-loop output still used its full stereo array; the new execution reaches the declared-loop block route and retains the exact legacy WAV oracle. The consumer Media source/PDB binds its actual raw bytes independently: canonical Shared has the same Git blob but different EOL/raw bytes. The prior Shared 43-case writer result was not rerun.

Sampler-loop prepared output now avoids the complete rendered-stereo array. Decoded mono and encoded/catalog/control storage remain retained; public array APIs and original output limits are unchanged. This is no whole-process memory bound. The NMT Windows callsite remains unbuilt, and GUI/native playback, full N64 fidelity, migration and release acceptance remain open. Existing warning debt and historical receipts are retained.
