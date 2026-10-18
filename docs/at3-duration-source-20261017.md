# AT3 duration source input

The Audio metadata worker now calls `AudioDurationProbe.ProbeAt3(AssetSource,
CancellationToken)` instead of requesting the complete encoded AT3 payload.
The wrapper reuses the existing observed source owner and stream RIFF metadata
reader. It retains the authored fact sample count divided by the sample rate,
unknown duration for ordinary malformed or unsupported metadata, original source
failures and cancellation, and retained ownership if retirement fails.

Seekable inputs read bounded chunk headers and prefixes. Forward-only inputs use
the existing seekable snapshot: bounded memory with temporary disk and input I/O
proportional to the remaining encoded input. The source remains borrowed. This
change does not make physical AT3 conversion streaming or alter the byte probe,
codec, CLI, naming or output policy. Shared remains pinned at `9dc5490d`.

The final Release/Full portable test build and Windows application build passed
with 625 and 293 warnings respectively, zero errors and no diagnostics in the
three changed files. All 39 affected cases passed, including 18 new cases and
zero skips. Six actual source/PE/PDB bindings and test deployment match. Tests
cover fact duration, chunks beyond the old header window, positioned and
forward sources, bounded metadata reads, original failures, retirement retry,
malformed input and cancellation. Twenty-two changed callable/lambda ranges
have source-hashed complexity reviews. These are focused results, not a
repository-wide warning clearance.

The initial build's test-only nested conditional finding and initial passing
run are retained separately. The equivalent expected-value local was rebuilt
and all 39 cases rerun. Tested production and GUI source stayed unchanged.

Deferred UI publication, real archives, source replacement, native playback,
listening, broader corpus/platform checks and final release acceptance remain
open. No GUI window was opened. Canonical evidence is recorded in
`Multitool.Shared/docs/validation/nmt-at3-duration-source-20261017.json`.
