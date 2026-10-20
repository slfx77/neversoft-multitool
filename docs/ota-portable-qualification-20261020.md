# OTA bounded synthesis — portable qualification

**Focused component qualified; GUI/playback and release readiness remain open.** Executed NMT source is `697368c61d8b565b53495a263494ae9efaed76ec`, exact Shared `15d3458e67a4feb407f10175684ff40049069606`.

| Gate | Actual result |
| --- | --- |
| Portable runtime Full / Release | 315 warnings, 0 errors; 157.85 s; zero changed-source findings |
| Test-project Full / Release | 632 warnings, 0 errors; 132.47 s; zero changed-source findings |
| Focused synthetic cohort | All 25 cases / 17 methods pass, 0 failures/skips; reported 1.680 s |
| Source/payload binding | Two documents / three occurrences match the actual executed payload and producer/deployment identities |
| Terminal ownership | Test process exited normally, is absent, and released its coordinator lease |

The seven new cases accompany all 18 original cases. Tests cover complete WAV/sample parity across block and note boundaries for all three articulation styles, independent phase/sample vectors, supplied-order/overlap compatibility, both prepared operation paths without source reads/disposal, and failed publication without destination damage or leaked staging.

The warmed calling-thread allocation assertion passes below 512 KiB while producing 1,270,080 frames / a 2,540,204-byte WAV. The exact allocated value is not logged. This is not a whole-process memory measurement. The source estimate is one producer PCM buffer up to 64 KiB, replacing normal conversion's full PCM array (up to 26,460,000 bytes); encoded inputs, timeline storage and public array-returning synthesis remain.

Both builds used Full/Release, isolated single-node compilation, locked/no-restore and `BuildProjectReferences=false`. Existing repository-wide diagnostics remain. The original R9 Windows app, exact Shared producers, 25 locks, stable README and four inherited staged deletions remained protected. No unchanged codec suite, Windows app/probe/dependency build or native GUI check was added.

The builds finished during the coordinated batch, but execution was deferred at its deadline. Terminal tests/binding subsequently ran during the peer's explicitly declared SDK-idle period under the maintained coordinator, after checking no new reservation or workload. The [structured evidence](../../Multitool.Shared/docs/validation/nmt-ota-pcm-qualification-20261020.json) preserves that basis explicitly; it does not represent a new peer grant or extend the expired deadline. All actual receipts, logs and source hashes are named by SHA-256. The immutable execution receipt remains functional-only; the later source-correspondence receipt supplies final component acceptance.

See the [implementation and limits](ota-bounded-synthesis-20261020.md). Native Windows consumer behavior, real-game listening/playback, corpus, platform publishes and complete release qualification remain open. Bitmap13 is deferred.
