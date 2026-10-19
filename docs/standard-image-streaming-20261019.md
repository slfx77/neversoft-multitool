# Standard-image stream adoption — October 19, 2026

Source checkpoint only. Builds, tests and GUI acceptance have **not** run for this
candidate. The exact Shared pin remains `9dc5490df1f82923ed7563bda6a2322c495c5a4c`.
Bethesda's uninterrupted cycle 25 reservation is being honored; nothing is queued.

| Path | Implementation | Acceptance |
| --- | --- | --- |
| Portable PNG/BMP/static GIF reader | One borrowed `ParseInput` entry point uses existing Shared range, source-observation, bounded snapshot and image-frame decoder implementations. | Source reviewed; 20 new cases prepared, unexecuted. |
| CLI image export | Opens the original file or archive occurrence; actual bytes govern the size limit before output publication. | Existing CLI contract tests retained; current execution pending. |
| Selected texture preview and child discovery | The retained preview owner supplies cancellation and captures failed cursor/snapshot cleanup before releasing its source lease. | Windows build and native source-replacement acceptance pending. |
| Texture counting and executable export | Both call the same portable source adapter; a failed cursor close blocks result/output publication and remains explicitly retryable. | 19 added source/operation cases prepared, unexecuted. |
| Loose/archive texture scanning | Probes streamed images with cancellation; marked parallel cancellation preserves its original failure. Drained failed input retires before registered resources, nested archives and source. | Three new source-lifetime cases prepared, unexecuted. |

The original 64 MiB encoded limit, 16 megapixel limit, explicit decoders, strict PNG
CRC/end/APNG checks, BMP bounds and static-GIF policy remain. Output naming,
source-safe transactions, duplicate occurrence identities, existing-output skips,
CLI options and partial-success behavior remain subject to their existing tests.
The public `FormatProbe.ProbeTexture(string)` signature is unchanged.

Seekable inputs no longer require a complete encoded heap array on these paths.
Forward-only inputs use Shared's bounded temporary-file snapshot. Decoded RGBA and
codec state still allocate memory, and legacy archive `OpenRead` implementations
may buffer internally. The old `MemoryStream(byte[], false)` wrapped the original
array; it did not make a second encoded copy.

Ordinary tree expansion/expand-all and thumbnail hashing retain their existing
buffered routes. They are explicit follow-up work, not completed streaming
adoption. No allocation benchmark, actual listening/playback, corpus/platform,
publish or release claim follows from this checkpoint.

After the peer reservation ends, the next combined qualification is a portable
build and affected tests (including existing PVR, archive lifetime, CLI and
operation compatibility), a Windows build of the actual consumer, then a bounded
native source/reset batch. The separate optional Bitmap reset probe remains
source-only and unexecuted; its original Video26 results do not qualify it.

Scoped callable reviews:

- [Reader and CLI](complexity/standard-image-stream-export-20261019.json)
- [Consumer adoption](complexity/standard-image-consumer-adoption-20261019.json)
- [Source and operation cases](complexity/standard-image-source-operation-tests-20261019.json)
- [Failed-scan input cases](complexity/explore-failed-input-tests-20261019.json)
