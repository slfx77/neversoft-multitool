# Application-codec waveform identity

XA and STR now supply the existing Shared analysis-identity contract. VID1 supplies
it when its first audio track uses the owned FFmpeg PCM preparation. Shared still
owns waveform generation, persistent storage, content and occurrence hashing,
track/timeline identity, native playback and retirement.

The managed key includes the actual NMT/Core/Media module revisions, runtime and
arithmetic capabilities, plus distinct raw-XA, selected-channel XA and aggregate
STR decoding recipes. VID1 adds the original Ogg-remux/PCM16 recipe and the actual
FFmpeg executable/runtime fingerprint, captured before its first process starts.
Replay retains that original executable identity. Unknown injected PCM, incomplete
external evidence and unsupported identity remain playable without persistence.
Identity lookup never reads, seeks or changes selected media tracks. VID1 drains
identity work through its existing operation gate before releasing process/input
owners. An identity already returned cannot be revoked if the executable changes
later during the same analysis; this retains Shared's existing policy.

Canonical Shared implementation: `8e7fe705633ae390a5d8cc657ba3fdddcb800bf8`.
The deliberate pin adoption from `2d7a0304` also includes prior Shared table,
picker, stream/replay and hierarchy-bound improvements. It does not establish
new native interaction, real-codec corpus fidelity or animated export acceptance.

The actual Full locked Release portable/application test build passes (1,461
warnings, zero errors); Windows passes (522 warnings, zero errors). All 121
executed affected tests pass, including the unchanged empty-worldzone regression;
one explicit corpus case is not run. All 16 new cache/lifetime cases pass again
after five test-only analyzer findings were corrected. That tests-only rebuild
uses the unchanged qualified production references (614 warnings, zero errors).
No diagnostics remain in changed files; repository-wide warning debt remains.
NuGet vulnerability-feed retrieval failed in these consumer builds (NU1900), so
this is not a fresh dependency audit. ImageSharp remains unchanged by owner direction.

Shared's facade and existing identity/lifetime cohort pass 34 tests. Its final
Full build passes with 260 warnings and zero errors after one test-only correction.
Native GUI interaction, real-corpus codec acceptance and other platforms remain
open. Receipt: `Multitool.Shared/docs/validation/nmt-codec-waveform-identity-20261013.json`.
