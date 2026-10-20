# Standard-image stream adoption — October 19, 2026

The combined streaming component passed its R2 portable regressions and Windows
build at `f59cdfbb69d7322a8c7c8bffc00bf02b867fe054`, with runtime checkpoint
`d4dd1f83ee18845416d68b4a35a0e15091a5a221` and exact Shared pin
`9dc5490df1f82923ed7563bda6a2322c495c5a4c`. Native lifecycle, GUI and release
acceptance remain open. Exact artifacts and hashes are in the
[bounded qualification receipt](validation/standard-image-streaming-20261019.json).

| Path | Implementation | Acceptance |
| --- | --- | --- |
| Portable PNG/BMP/static GIF reader | One borrowed `ParseInput` entry point uses existing Shared range, source-observation, bounded snapshot and image-frame decoder implementations. | Affected reader, strict-container and borrowed-input cases pass in the 267-case cohort. |
| CLI image export | Opens the original file or archive occurrence; actual bytes govern the size limit before output publication. | Selected CLI naming, collision, source-preservation and cancellation regressions pass. |
| Selected texture preview and child discovery | The retained preview owner supplies cancellation and captures failed cursor/snapshot cleanup before releasing its source lease. | Actual Windows source compiled and bound; native source-replacement acceptance remains open. |
| Texture counting and executable export | Both call the same portable source adapter; failed cursor cleanup blocks publication and remains explicitly retryable. Late cancellation reaches transactional output writing. | Selected count, operation, partial-success and source-safe regressions pass, including the added late-cancellation case. |
| Loose/archive texture scanning | Probes streamed images with cancellation; marked parallel cancellation preserves its original failure. Failed input drains before registered resources, nested archives and source. | Selected source/occurrence lifetime and failed-input regressions pass. |
| Texture thumbnails | Streamed hashing and immutable miss capture preserve v1 cache framing, cache-hit no-decode behavior, mutation rekeying and ordered retirement. Legacy decoders can still request lazy encoded bytes. | All eight added portable thumbnail cases pass; actual Windows consumer compiles. Native loader/source replacement remains open. |
| Ordinary StandardImage expansion and expand-all | Adopted at `2a27be75` after thumbnail checkpoint `34d1f7b3`; retained source leases and interaction intent replace the buffered StandardImage route. | Windows compilation/source binding pass. The ten native expansion observations have not run. Other format expansion is unchanged. |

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

The same qualification also covers affected prepared SPU/VAG/raw/stereo, prepared
KVAG and public VAG file-conversion regressions. Their implementation and explicit
compatibility differences remain in the existing
[prepared SPU](prepared-spu-conversion-20261019.md),
[prepared KVAG](kvag-prepared-bounded-conversion-20261019.md) and
[VAG file](vag-file-streaming-20261019.md) records. Their source-checkpoint
"unexecuted" statements describe the earlier checkpoints; this receipt supplies
the later combined portable/Windows evidence without changing those historical
records. Public byte overloads still default to `CancellationToken.None`; the
thirteen purposeful per-call xUnit1051 exceptions preserve tests of those public
compatibility overloads, as recorded in the
[test diagnostic addendum](complexity/streaming-test-diagnostic-fixes-20261019.json).

R2 used Full/Release, isolated one-node, locked/no-restore builds:

| Gate | Actual result |
| --- | --- |
| Portable `net10.0` test-project build | 943 warnings, 0 errors; 3m55.27s. |
| Selected portable tests | 267/267 pass across 152 methods, including 79 added cases; 0 failed, skipped or pending. PID 72980 exited 0, was absent at cleanup, released its lease and did not time out. |
| Windows application build | 292 warnings, 0 errors; 4m10.41s. |
| Actual source/payload correspondence | 13 PE/PDB pairs, 36 distinct source documents and 68 document occurrences; all ten test payload files match the executed run. |

The retained R1 at `d67d3678598fc74f6fbaf7e52ff7b2700edbeab3` built with
985 warnings/0 errors and passed 266 cases; no R1 Windows build ran. It remains
historical evidence. All 42 recorded R1 portable component findings are absent
from R2. Warning debt is not globally cleared: the current Windows component has
an actionable IDE0011 at `App/Tabs/BitmapConverterTab.xaml.cs:262`. It remains
open and is not classified as inherited.

Before this documentation update, the original preserved-input receipt matched
all 25 lock hashes, root README, the four staged SampleGenerator deletions and
the exact recorded/working Shared pin. Completed R2 receipts are immutable and
refer to the qualified source; this documentation delta does not rerun or extend
their source freeze.

The separate Bitmap thirteen-observation batch and ten expansion observations
remain unexecuted. Original Video26 results do not qualify them. Real-game codec
fidelity, listening/playback, GUI interaction/source reset, allocation/performance,
actual corpus sweeps, Linux/macOS and published-binary checks remain separate.
The selected cohort excludes the corpus-walking `ImportedJ2me_AllStandardImagesDecodeThroughNestedFilesystem` case. No native,
whole-application migration, publish or release completion follows from these
portable regressions and Windows compilation.

Scoped callable reviews:

- [Reader and CLI](complexity/standard-image-stream-export-20261019.json)
- [Consumer adoption](complexity/standard-image-consumer-adoption-20261019.json)
- [Source and operation cases](complexity/standard-image-source-operation-tests-20261019.json)
- [Failed-scan input cases](complexity/explore-failed-input-tests-20261019.json)
- [Thumbnail producer](complexity/texture-thumbnail-snapshot-input-20261019.json)
- [Thumbnail consumers](complexity/texture-thumbnail-consumer-streams-20261019.json)
- [Thumbnail cases](complexity/texture-thumbnail-streaming-tests-20261019.json)
- [StandardImage expansion](complexity/texture-expansion-streaming-20261019.json)
- [Runtime diagnostic fixes](complexity/streaming-image-diagnostic-fixes-20261019.json)
