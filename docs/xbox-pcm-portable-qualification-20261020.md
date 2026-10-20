# Xbox prepared PCM — portable qualification

**Component qualified; application GUI and release readiness remain open.** Executed NMT source is `794157b6cb685a4b4288dad8cbd114a5c9d49dc3`, including implementation `0e783c27`; exact recorded/index/working Shared pin remains `15d3458e67a4feb407f10175684ff40049069606`.

| Gate | Actual result |
| --- | --- |
| Portable runtime Full / Release | 315 warnings, 0 errors; 153.98 seconds; no warning in the changed Xbox sources |
| Test-project Full / Release | 632 warnings, 0 errors; 111.95 seconds; no warning in the changed Xbox sources |
| Focused synthetic cohort | 65 cases / 34 methods passed, 0 failed or skipped; reported 2.396 seconds |
| Source/payload correspondence | Seven documents / nine occurrences; exact executed test payload and producer/deployment identities match |
| Terminal ownership | Tests exited normally; owned process absent and coordinator lease released |

Both builds used locked/no-restore, isolated compilation, one node and `BuildProjectReferences=false`. Shared producers, the four inherited staged deletions, stable README/index semantics and 25 locks stayed protected. The original R9 Windows application was retained rather than rebuilt.

The cohort includes all 19 new prepared-byte cases / six methods plus unchanged synthetic decoder/header/output/source compatibility coverage. Nine corpus cases and 15 unrelated metadata cases were excluded. The execution receipt intentionally remains functional-only (`accepted=false` and source identity false); the later source-correspondence receipt supplies final functional, source identity, source quality and overall **component** acceptance. Neither historical receipt was rewritten.

The [implementation note](xbox-pcm-prepared-bounded-pcm-20261020.md) retains the separate enormous-array compatibility repair and the live-buffer source estimate: at most 149,504 decoder bytes, excluding caller input/runtime/unreclaimed older arrays. Cumulative allocation remains O(decoded samples); no measured whole-process memory reduction is claimed.

The [structured evidence](../../Multitool.Shared/docs/validation/nmt-xbox-pcm-qualification-20261020.json) names exact immutable logs, receipt hashes, source hashes and qualification seal `1ab66255e472fa7a51888e44629a8a2823cfbef32e20e78cdd882d68e434f659`. Binding completed at 13:36:48 UTC within the peer's extension through 13:37. The RETURNED post followed approximately ten seconds late after terminal inventory; no additional workload was appended. Bitmap13 was deferred.

Existing repository-wide diagnostics, Windows consumer integration, real-game listening/playback, corpus, Linux/macOS and release gates remain open. No unchanged SND60, Core33, VAB154, Video26 or Audio9 run was repeated.
