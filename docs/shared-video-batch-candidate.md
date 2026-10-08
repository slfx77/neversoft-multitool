# Shared video batch execution

This candidate pins Shared `8301d91b9ab9317a0e2b06a38a92da462107574c`.
It includes the reviewed 0BSD changes for the owner's image-buffer helper and
native image/thumbnail controls, plus separately reviewed portable inspection,
table/sorting and original-export adaptations. Shared Core now declares 0BSD and
retains all three provenance notices. Other Shared projects, application sources
and third-party notices keep their respective terms. Implementation bodies are
unchanged by the licensing edits. The new notice layout still needs clean
publish/package validation; existing build outputs retain their earlier terms.

The latest completed checks at Shared `d507274` and NMT `f4e4b830` passed
140 Shared cases and 616 NMT cases, with three and 57 respective skips and no
failures. The NMT portable build passed with zero errors and 749 warnings.
The follow-up Shared cleanup correction and NMT brace fixes now require their
own compilation. These portable results do not supply GUI or release acceptance.

The video browser now admits posters from its retained Explore archive source.
`VideoPosterReference` checks the actual source/entry ownership and logical path;
`ExploreArchiveSource` supplies a separate original-table occurrence token. Sorting,
filtering and duplicate paths cannot change that captured reference. Source setup
failure and replacement drain thumbnail workers before releasing their lease.
VID1 and STR use Shared's protected snapshot and persistent cache; FFmpeg uses its
existing bounded process-input snapshot and memory-only thumbnail cache. Loose
files retain the Windows read-sharing optimization. Original basenames still
control decoding; display names, conversion entries and CLI output paths are unchanged.

The [archive identity record](explore-archive-occurrences.md) documents legacy
first-match path compatibility, qualified-read rejection and nested-source limits.
The [poster integration review](complexity/archive-poster-integration-v1.json)
covers the actual GUI call sites and portable wrappers. Sixteen new source-routing
cases and five new poster/reference cases are authored but unrun. The poster cases
use real synthetic WAD/HED inputs, distinct STR colors, duplicate VID cache entries,
foreign-owner rejection and canceled old-source requests. In-flight native decoder
replacement, actual archive FFmpeg execution, private-corpus imagery and GUI
selection/recycling/keyboard/localization checks remain outstanding.

The video conversion pane and existing `sfd` command execute the same registered
`SequentialOperation` from Shared. NMT supplies the game-specific converter
adapter and immutable occurrence/options/output plans. The executable identifier
`video.convert.batch` does not rename or add CLI commands.

Shared owns ordered item execution and cancellation checks before and after
handlers and synchronous observers. Returned failures remain ordinary per-item
results, so later items run and successful outputs survive. Unexpected exceptions
propagate without rollback. A canceled task does not return a partial result list;
previously delivered observations remain with the caller. A converter returning
after its token is canceled cannot publish that item's completion or run a later
item. Observers must not be async-void.

The `sfd` command retains top-directory enumeration, suffix and case rules,
duplicate-stem rejection before output creation, executable discovery, output
directory timing, verbose probes/messages, defaults, its existing converter test
seam and failure exit code. The GUI retains deterministic suffixed output stems.
Neither interface acquires the other's naming policy. STR, VID1, FFmpeg, PSS audio
muxing and archive staging remain NMT implementations; their routing now lives in
Core instead of GUI method bodies. Existing preview helpers delegate to it.

The GUI captures checked source occurrences before execution; later checking,
searching or changing destinations does not alter that job. It retains the actual
Explore `BrowserLease` independently of browsing cancellation for both loose files
and the original archive entry occurrences. The
existing `OperationCoordinator` rejects obsolete progress and terminal callbacks.
Per-file completion also rejects delayed progress from a finished item. The
execution task is published before row notifications can reenter activation or
shutdown. Cancellation keeps conversion busy until the worker terminates. Window
shutdown cancels and awaits that retained task before releasing job ownership.
Cancellation no longer falls through to a 100-percent "Converted" summary.

Archive discovery now borrows a lazy legacy adapter over the filesystem already
owned by the window's `ExploreArchiveSource`. It preserves the existing legacy
format gate. Membership requires the same filesystem and original entry object;
a duplicate path or fabricated entry does not establish ownership. Discovery,
preview preparation and conversion each retain their own actual source lease.
The job's cancellation remains independent from browsing cancellation.

Preview preparation publishes its whole task before native callbacks, including
direct STR/VID decoding and fallback conversion. New selection cancels and drains
the predecessor; clear and shutdown drain the complete chain before native
teardown. Pane shutdown attempts all independent controller drains even when one
cleanup fails. Workspace shutdown retires its session and waits for an active
source scan to release its gate before completing. These are source-reviewed
implementations; native lifecycle acceptance remains outstanding.

Archive preview keys now distinguish original entry ordinals and raw metadata.
They exclude transient source generations so reopening an unchanged archive can
reuse its persistent converted video. They are not content hashes and do not yet fully invalidate companion changes.
Archive posters now use complete shared occurrence references. Raw disk-backed entries use Shared's
borrowed-handle `ReadOnlyFileRangeStream`, with independent cursors and bounded
main or companion ranges. Original entry objects remain the application identity;
legacy path-only lookup still selects the first occurrence, while qualified
references resolve the original table slot. Managed poster keys bind the captured
entry bytes, original path and occurrence, decoder options and pixel recipe. Their
512 MiB private snapshot ceiling is separate from the 512 MiB application cache
budget; legacy compressed source opening can still materialize an entry before
the protected snapshot begins.

Video staging copies through one 64 KiB buffer, checks cancellation between reads
and writes, preserves original leaf names and retires partial stages on failure.
It leaves the input stream open for its owner. Preview preparation runs opening
and staging outside the UI thread under its retained source lease; it also retires
a completed stage if source-stream disposal fails. Existing path-based conversion
routes use the same staging implementation. SFD/Bink's byte-input converter route,
compressed PRE/PKR/ZIP/DTRZ decoding, non-file archive implementations and direct
STR/VID materialization remain outstanding streaming work. Decoder selection,
byte-array API limits, PAK companion/rollover rules and WAD NO_WAD behavior are
preserved. This
increment also retains application-owned job controls and status strings; broader
shared presentation, live localization and audio/other-command operation adoption
are unfinished. Source leases preserve resource lifetime, not immutable external
filesystem contents. Existing output transactions remain converter-owned.

Validation is split deliberately. Ten new Shared and six new NMT portable cases exercise
ordered execution, exact-token cancellation, request/result identities and
retained successful outputs. Existing CLI, converter cancellation and output-stem
regression tests remain unchanged. Five further archive ownership cases cover
original duplicate entries, foreign/fabricated identities, independent job leases
across source replacement, and nonlegacy rejection without closing a borrowed
filesystem. The NMT cases remain unrun; the Shared sequential cases passed in the
recorded 26-case run at `a00bf9d4`. Source/callable reviews accompany
the changes; the archive ownership and preview reviews supersede the earlier
batch review for their changed files without rewriting historical evidence.
The portable application and test project compiled at
`bd7d7c0eae5d2a8269285bb6dfc6ffa125be6aaf` with Shared
`99a2568e726a92b16b4f4efdcd4b794cd90bb45c`: zero errors and 772 warnings.
That build used locked restore, the maintained coordinator and isolated compilation
on September 13, 2026. Fourteen findings in the new adapter/test files have been
corrected in source; the corresponding new GUI controller statements also use
braces. Current source requires a fresh build. The retained earlier payload does
not verify these corrections. Other actionable warnings remain outstanding.

A subsequent exact-source build request for application `fa0c3c72` and Shared
`e283a950` timed out before SDK execution, with 0.473 GiB free memory at admission.
That receipt does not verify the later archive ownership changes. No additional
SDK request was made for the new changes while memory remained below the gate.

The committed ownership checkpoint `6b790f9f`/`e283a950` subsequently received
its own request, recorded in Shared main's
`TestOutput/video-batch-v1/NmtBuildV3/exit.json`. It timed out at admission with
2.163 GiB free at request; no SDK ran and portable output hashes were unchanged.

The streaming increment adds 16 Shared range-stream cases and 22 Neversoft cases
for original occurrences, actual main/companion bytes, preserved compressed
validation, source replacement with a held lease, bounded nonseekable staging,
partial failures, original VID1 filename behavior, and actual conversion through
a stream-only source. The conversion test reaches the real VID1 parser without
starting FFmpeg. All 38 streaming cases were unrun at the first request. The Shared request against
`f8395ae7` stopped at the 4 GiB admission gate (3.369 GiB free at request), recorded
in Shared main's `TestOutput/archive-streaming-v1/SharedTests/exit.json`.
No SDK ran in that request. Memory subsequently fell below 1 GiB, so no Neversoft
request was started then and no gate was bypassed.

After the owner freed memory, Shared `f8395ae7` compiled and passed all 26 focused
cases (16 range and ten sequential-operation cases), with no failures or skips.
The exact-source result and portable payload hashes are in Shared main's
`TestOutput/archive-streaming-v1/SharedTestsV3/exit.json`. Shared `a00bf9d4`
addresses the resulting test-only analyzer findings: explicit read-count discards,
a narrowly documented array-overload test exception and reusable expected arrays.
It changes no production implementation. The corrected Shared checkpoint passed
26/26 again with no failures/skips and no warnings in the new range or sequential
tests; its build has 37 warnings elsewhere.

Neversoft `5aa134246616bcc464488dcd818d6705b030df46` with Shared `a00bf9d4`
compiled its portable application and test project with zero errors and 746
warnings in 4:02.37. `NmtBuildV4/exit.json` records the exact source, coordinator
exit and built payload hashes. Three diagnostics in the new archive test are
now fixed: an equivalent placement switch and explicit test-lifetime tokens on
source replacement. Production source is unchanged by these test corrections;
the revised tests still require compilation and execution.

`NmtTestsV4` stopped before tests at Microsoft's unsupported MTP/VSTest route.
`NmtTestsV5` uses the repository's documented direct test executable under the
same maintained admission pool, but timed out before starting it with 2.627 GiB
free at request. These are separate runner/admission failures; neither is a
passing or failing test result. The executable path is build output, not a
published application artifact. Native GUI acceptance remains open.
New source-hashed reviews supersede earlier reviews only for changed callables;
historical evidence is retained. Multi-gigabyte raw entries and cancellation of
an already pending operating-system read still need runtime coverage. Streaming
one layer does not establish bounded decoder or end-to-end video memory use.

Earlier admission timeouts remain tied to their recorded sources; they do not
supersede the later Shared test success above. Selected Neversoft tests and native
GUI cancellation, reentrancy, source replacement, queued progress and shutdown
checks remain unrun. The portable
target does not compile the GUI. No GUI or release readiness is claimed from
source review or the portable build.

Separate retained native command checks produced bounded posters from real SFD,
Bink and PSMF fixtures. Their exact source/profile evidence is in Shared's
`TestOutput/ffmpeg-game-poster-v1/RESULTS.md`. These external codec/PAM/dimension
checks do not execute this managed job, establish golden-pixel fidelity or
complete application acceptance. PSS/SMO checks and other supported revisions
remain outstanding. All accepted program milestones remain active; publication
is a separate operation.

## Current portable verification

On September 14, 2026, `f4e4b83021d17b1fc6f5c6a579ad84734df30ee9` with
Shared `d5072749a83f68d4b31947305f657153a77075ca` passed locked portable
compilation: zero errors, 749 warnings, 4:04.81. The matching direct test executable
passed 616 selected cases with no failures and 57 skips in 33.821 seconds.
All 21 new occurrence/poster cases, 22 streaming cases, six operation cases,
five ownership cases and the unchanged worldzone compatibility test passed.
Forty-seven skips are explicitly excluded tests; the remaining ten require
external fixtures or opt-in performance/presentation-hash settings.

The maintained coordinator enforced checkout exclusion, two build slots and
4 GiB admission. The exact source stayed clean throughout both requests and the
test payload matched the build's recorded hashes. The retained receipts are in
Shared main's `TestOutput/archive-streaming-v1/NmtBuildV7` and `NmtTestsV7`.
The compact Git-tracked summary is Shared's
`docs/validation/archive-posters-portable-20260914.json`.
Earlier unrun/admission statements above describe their original checkpoints.

Seven new IDE0011 findings in `VideoPosterReference`, `FfmpegPoster` and
`Vid1CachedPoster` are corrected by adding braces to existing single-statement
branches. No condition, return, exception or test changes in this correction.
`docs/complexity/archive-poster-integration-v2.json` refreshes the affected source
hashes; v1 remains historical evidence. This correction and the next Shared
cleanup-diagnostic pin require their own compilation. Portable success does not
complete GUI, corpus fidelity or platform-publish acceptance.
