# Foundation adoption and retained media sources

Latest component: bounded STR native playback PCM, runtime `0ac4a9db` (October 8), exact Shared pin `52c3ca37`.
Full portable932/0 and Windows345/0; 39 focused cases pass without skips or introduced findings.
Existing Shared ownership and exact seek rounding remain. Actual loaded GUI A/V checks stay open.
The preceding bounded STR/XA and VID1 conversion audio runtime is `87d829dc`:
Full portable/test932/0 and Windows345/0; 97 focused passes/11 explicit corpus cases unrun;
six real WAV outputs are byte-identical to the preceding payload. See the
[audio receipt](../../Multitool.Shared/docs/validation/nmt-audio-streaming-20261008.md).
VID1 playback PCM and broader GUI/fidelity/release checks remain open.
The [current common-workflow handoff](foundation-common-workflow-handoff-20261008.md) separates implementation from remaining GUI, fidelity and release work.
The dated component sections below retain their original verification boundaries.

October 7, 2026. This checkpoint continues the six-milestone program and TB1–TB6.
Neversoft is the active consumer; AWE's common implementation handoff is retained,
with its deferred GUI, fidelity, quality and release requirements still open.

## Committed source

- Recovered foundation source and exact dependency adoption: `d938af3e`.
- Current STR/shared native playback runtime: `e228a5c8d0690a3628634f4f1e2f4b0364f53ba6`.
- Audio session and Textures browser checkpoint: `dc8bcc11ce1cdf00f30a50152441166b88788bff`.
- Preceding Audio source-lifetime runtime: `e0d33bdac949a792235d68a4106f216a11c740ec`.
- Texture lifetime checkpoint: `30490934c8dcd4e0d45832da039221ab17b08932`;
  preceding compatibility repair: `0e6270e10a02ca584beedc042d88bb196adb167a`.
- Recorded and working Shared pin: `00d66df3435dcf09575db0dabeffde7986f3942e`.
- Earlier existing-source checkpoints: corpus aliases `ca90206f`, GBC `62938715`,
  CHK rename command `44e53e51`, and VID frame-mode option `488055a0`.

The recovered set includes the 144 verified paths from the existing `c19f0923`
migration checkpoint. It was integrated into the canonical application rather
than replacing newer game readers or copying an entire historical checkout.
Four previously staged SampleGenerator deletions remain staged. Unrelated
corpus-test redesign, research, licenses and root README changes remain untouched.
No corpus rename command was executed.

## Implemented behavior

Textures now receives the window's source snapshot and borrows its archive backend
and original entry table. A thin adapter uses Shared `BrowserLease`,
`MediaInputOwner` and `MediaInputLease` to retain opened nested archives. Children
retire before their parents; the original source lease retires last.

Source replacement cancels and drains scan, count, preview and expansion work.
Queued updates check the initiating source. An admitted export captures its rows,
options and destination and retains its source independently. Replacement cannot
redirect that export. At most four workers run; individual failures leave successful
outputs intact. Cleanup failures retain the original handles for explicit retry,
and simultaneous operation/cleanup failures are reported together.

Window shutdown awaits texture retirement, including admitted exports. A scan
summary closes when its scan is canceled. New lifecycle status messages use the
existing live localization catalog.

The adoption also repairs the renamed Shared model type in the DDM adapter and
removes an old trim-analysis suppression from the Full profile. The DDM metadata
writer selects the nonreflective JSON overload. Existing geometry, material,
normal, native fallback and CLI behavior remain unchanged by these repairs.

## Texture verification boundary

| Check | Result |
| --- | --- |
| Full graph restore / committed-lock restore | Pass, including final current-source Full locked restore |
| Full portable test-project build | 928 warnings, zero errors; no diagnostics in the changed portable files |
| Full x64 Windows application build | 327 warnings, zero errors; no diagnostics in the changed Windows files |
| Focused portable tests | 101 pass, zero fail; one explicit DDM corpus case unrun |
| Interactive GUI | Queued until explicit desktop availability |

The focused tests cover seven new lifetime cases, retained nested WAD/PRE bytes,
source replacement with independent export cancellation, exact-entry guards,
incomplete scans and retryable cleanup. They also exercise DDM adaptation,
Explore ownership, archive streams, video conversion and VID/STR behavior. The
unchanged worldzone regression preserves its empty output directory and failure
exit code. These tests are narrower than the complete suite.

Full analysis exposes existing diagnostic debt. Earlier trim-policy/type errors,
introduced diagnostics and their repaired runs remain in the local logs; an
incremental clean build would not erase that debt. Unrelated dirty test redesign
is neither accepted nor validated by the selected run, so this is not a clean
recursive-checkout or release qualification.

Small logs and source/staging manifests are under
`../../Multitool.Shared/TestOutput/nmt-reconciliation-20261007/`:
`texture-portable-build-final.log`, `texture-focused-tests-final.log`,
`texture-windows-build.log`, `texture-windows-build-final.log`, and
`locked-restore-final.log`. The Windows build before the last GUI-only cleanup
repair reports 435 warnings; the final incremental build reports 327. The count
difference is not a claim of repository-wide warning removal.

## Audio adoption - October 7

Audio now receives the window snapshot, borrows its original archive table and
retains nested archives and lazy N64 sessions. `ExploreSourceLifetime` generalizes
the existing Textures adapter; both panes use the same Shared lease/input-owner
implementation. Audio preserves its source-replacement conversion-cancellation
policy, while Textures exports retain their independent job leases.

Reset closes admission and awaits scans, metadata, complete child publication,
serialized preview decoding and the complete conversion task before retirement.
Source/selection cancellation reaches preview codecs; legacy decoders that cannot
interrupt are still drained. Failed resource cleanup remains retryable. A failed
conversion is observed without permanently poisoning later source resets, and
native click handlers report failures without discarding successful output files.

N64 inputs remain complete ROMs with the same cue, bank and rate context. Archive
rows retain original occurrence objects, WAD language paths, nested DS banks,
companion cues and output planning. Preview cache keys still distinguish exact
child rows and MIDI/VAB options. Every Audio pane owns a unique temporary directory;
opening another application instance no longer deletes its previews.

| Check | Result |
| --- | --- |
| Full portable build | Initial 928 warnings/0 errors; updated test-project build 617 warnings/0 errors |
| Full x64 Windows build | Final 323 warnings/0 errors; no diagnostics in changed Audio files |
| Focused portable checks | 143 pass; 12 retained-source cases include five added resource-order/retry/registration cases |
| Explicit private-corpus checks | Both pass: N64 concurrent metadata/enumeration/render reuse and distinct WAVs from the real ExtraTrick pair |
| GUI interaction and release | Deferred; no native interaction or publish qualification claimed |

The 145 distinct passing checks include the unchanged worldzone empty-directory
and failure-exit regression. Source-contract assertions are wiring evidence, not
executed native GUI tests. The final UI error-reporting boundary is compiled by
the final Windows build. Existing warning debt remains; incremental counts do not
prove repository-wide cleanup. Six introduced Windows findings were repaired
before the final build. Earlier logs remain alongside the final evidence.

Local logs in the existing `nmt-reconciliation-20261007` directory are
`audio-portable-build-final.log`, `audio-windows-build.log`,
`audio-windows-build-final.log`, `audio-focused-tests.log` and
`audio-corpus-tests.log`. The first portable build's result is also in the session
output; its wrapper log contains only coordinator admission/command information.
The existing untracked contract inventory has only the corresponding renamed
N64 test ID updated; it remains outside this scoped source checkpoint.

## Native audio and texture browsing - October 7

Runtime `dc8bcc11` adopts Shared `NativeMediaSession`, Windows-first original
encoded audio preparation, optional FFmpeg/application decoder providers, and
progressive waveforms. Existing game-specific preparation remains for repaired
MP3 carriers, VID1, N64, VAB, MIDI and other specialized inputs. Original encoded
inputs use bounded streaming copies. This does not complete all codec streaming.
Source replacement drains playback and late preparation before releasing inputs;
failed cleanup retains owners. Pane-owned temporary previews are retired after
successful source reset. Navigation stops playback; language-only updates retain it.

Textures now instantiates Shared search, List/Thumbnail selection, gallery, cache
controls and bounded thumbnail workers, retaining its existing image viewer.
Preview focus is separate from whole-container export checks. Checked extraction
captures original entries, options and its own source lease. View mode persists;
list/gallery scrolling and focus survive presentation changes. Tooltips retain all
list metadata, including extracted counts and palette information.

The existing 512 MiB application cache is shared with Video. Eligible thumbnails
use exact content hashes and occurrence/recipe identities. Nested or companion-
dependent routes bypass persistent caching until complete invalidation is available.
Input and output bounds are explicit; existing decoder allocations before the
post-decode dimension check remain a limitation.

| Check | Result |
| --- | --- |
| Full portable build | Initial 928 warnings/0 errors; final test project 617/0 |
| Full x64 Windows build | Final 323 warnings/0 errors; no changed-file diagnostics |
| Focused portable checks | 169 pass, zero fail; two explicit corpus cases unrun |
| Source/payload correspondence | All 18 owned source hashes and built DLL hashes recorded |
| Interactive GUI | Deferred; no native fallback, waveform or new browser interaction accepted |

New tests exercise exact bounded staging, cancellation and retryable retirement;
thumbnail pixels, identities, invalidation and cache bypass. Existing source,
N64/DSP/cue, cache and unchanged worldzone checks remain included. The prior
checkpoint's two explicit corpus passes remain historical, not fresh acceptance.
Review repaired missing tooltip values. Ten introduced Windows diagnostics and
one stale source-contract assertion were fixed before final verification.

Compact evidence remains in the existing `nmt-reconciliation-20261007` directory:
`media-browser-source-manifest.json`, `media-browser-portable-build.log`,
`media-browser-portable-final.log`, `media-browser-focused-final.log`, and
`media-browser-windows-final.log`. Earlier failing logs are retained. Existing
warning debt, unrelated dirty source and four staged deletions remain; this is
not clean-checkout, platform publish or release qualification.

## STR custom codec and shared playback - October 7

Runtime `e228a5c8` registers the application STR decoder after Shared's optional
FFmpeg provider. Video now uses Windows-first admission for original STR inputs;
only a structured unsupported-codec result enters the fallback chain. Recognized
malformed STR remains an error. No whole-video transcode is required for this route.
Converted MP4 previews also use Shared NativeMediaSession. VID1 retains its existing
startup queue, native source and seek-command coordination pending equivalent parity.

The portable STR adapter reuses the established sector reader, MDEC frame decoder,
XA decoder and seek alignment. Video retains one compressed frame at a time,
normalizes BGRA to RGBA and preserves legacy timestamps and opaque-black recovery.
Audio uses normalized float PCM with complete-channel-frame alignment. Existing
whole-XA PCM preparation remains a buffering/cancellation-granularity limitation;
this increment does not invent a smaller duration limit or claim full streaming.
Poster-only geometry limits do not restrict playback.

Shared owns native sample delivery, playback, synchronization, track selection and
retirement. Exact known source references are preserved. Archive staging, read
cursors and source leases remain until the decoder and outstanding samples drain.
Source cancellation remains active after preparation; fallback and late cleanup
retain their prerequisites. Source cleanup failures retain retry handles. Shared
performs its own player detachment after draining native requests. Existing pane
activation governs autoplay; no independent STR frame timer was added.

| Check | Result |
| --- | --- |
| Full portable application/test build | Corrected graph 930 warnings/0 errors; final test-only build 617/0 after two test diagnostics repaired |
| Full x64 Windows application build | Final 323 warnings/0 errors; no introduced diagnostics versus preceding checkpoint |
| Focused portable tests | 78 pass, zero fail; three explicit VID1 corpus cases unrun |
| Correspondence | All ten source files and three built DLL hashes recorded |
| Interactive native playback | Open: first frame, pause/resume/seek, track changes, replacement during decoding, departure and shutdown |

Tests assert actual raw/CDXA pixels, stereo PCM values, seek positions, malformed
input classification, cancellation, copied-sample ownership and retained archive
staging. A 2064 by 16 frame verifies that thumbnail limits were not imposed on
playback. Existing STR reader/alignment, stage naming/copying, occurrence and VID1
startup checks also pass. The old native STR source remains until GUI parity is
established; no broader corpus, platform publish or release acceptance is claimed.

The first build's async-disposal test error and introduced analyzer findings were
corrected, with their original logs retained. Current compact evidence is
`str-source-manifest.json`, `str-shared-portable-final.log`,
`str-shared-test-build-final.log`, `str-shared-windows-final.log`, and
`str-shared-focused-final.log` in the same local reconciliation directory.

## VID1 custom codec and shared playback - October 8

Runtime `f1144d1e` routes VID1 through the same Windows-first, optional FFmpeg and
application-codec chain as STR. Shared owns playback, seek commands, transport,
native sample delivery and retirement. The private GUI player and seek coordinator
are removed; the standalone legacy `Vid1MediaSource` remains for comparison until
native interaction passes. The Shared pin remains `00d66df3`.

The adapter preserves original filename variants, emission-order pixels and
timestamps, seek anchors, last-good-frame recovery and PCM alignment. Normal video
uses the existing 24-frame queue and 32 slots. Six queued frames or 500 ms release
startup readiness; short streams can finish earlier. A 128 MiB output-pool and
recovery-image limit reduces capacity for larger frames without resizing them.
Codec reference planes, anchors, compressed input and PCM are separate allocations.
Options are captured once per provider so related decoder reopens agree.

Original source references, archive stages, cursors and leases remain retained
until decoded work and copied samples drain. Cancellation drains the prefetch
worker. Present but unavailable audio tracks are explicitly described. Existing
whole-file compressed video, first-track PCM and synchronous audio preparation
remain limitations; no complete streaming or prompt audio cancellation is claimed.

| Check | Result |
| --- | --- |
| Full portable application/test build | 928 warnings/0 errors; final test-only build 617/0 |
| Full Windows x64 application build | 323 warnings/0 errors; no new diagnostics versus the preceding STR checkpoint |
| Focused portable tests | 56 pass, zero fail or skipped; final run 12.696 seconds |
| Real fixture | `atvi.vid` provider admission/audio catalog and frame/seek comparisons pass; all three original explicit seek regressions pass |
| Lifetime and buffering | Controlled preroll deadline, bounded actual slot reuse, recovery, cancellation, seeks and copied-sample/source retirement pass |
| Interactive native playback | Open: first-frame cadence, pause/seek, tracks, replacement, departure and shutdown |

Seven introduced findings from the first build were fixed. The original build and
first test run remain in the bounded evidence directory. `vid-source-manifest.json`
records eleven source hashes and three DLL hashes; final logs are
`vid-shared-portable-final.log`, `vid-shared-test-build-final.log`,
`vid-shared-windows-build.log` and `vid-shared-focused-final.log`.
No GUI launch/input, WSL, backups, payload copies or public publication occurred.

## Bitmap browsing and retained conversion - October 8

Runtime `a25baa255941e6b93edc88d91ddac95bd003a8c5` adopts Shared List/Thumbnail,
search, independent export checks, source-owned thumbnail workers, cache controls,
live metadata localization, bounded preview scheduling and sequential conversion.
The Shared pin stays `00d66df3`. Width overrides replace only the affected cached
artwork; focus and checks remain independent. The window awaits bitmap retirement.

Scanning borrows the original Explore archive and retains nested containers.
Original duplicate names keep distinct occurrences. Preview replacement drains
before inputs retire, while conversions retain independent source leases and
captured widths/destinations. Convert all remains available; Convert checked
includes hidden checks and reserves names against **all** original inputs, so
unchecked PNGs and authored mip-named files remain protected for in-place output.
Individual failures appear in metadata without discarding successful outputs.

GUI and CLI execute the same bitmap processing helper. Existing CLI discovery,
options, output naming, alpha, TIFF mip companions and exit behavior are retained.
Cancellation is observed between reads and legacy synchronous codec/write steps.
Source and thumbnail retirement keep failed cleanup handles for an explicit retry.

| Gate | Current result |
| --- | --- |
| Implementation | Shared controls/controllers and original source ownership integrated; format interpretation stays in NMT |
| Consumer build | Full portable initial 932/0; final application 311/0 and test build 617/0. Full Windows initial 327/0; final 320/0. Existing diagnostic debt remains; no final diagnostics in the 23 owned files |
| Focused acceptance | 69 pass, zero failed/skipped on the final payload, 4.000 seconds; duplicate nested ownership, replacement during retained export, width/content/occurrence cache invalidation, alpha, cancellation, partial failure, naming, and the existing real TIFF CLI case |
| GUI acceptance | Deferred: List/Thumbnail switching, filtering/focus/check retention, width changes during decode, language, keyboard, resizing, navigation and shutdown |
| Remaining fidelity/release | Legacy full-image/read allocations, decoder cancellation latency, generic adapter wiring consolidation, broader corpus/platform/publish/quality gates remain open |

The gallery reuses the existing 64 MiB encoded-input, decoded-pixel admission and
window cache policy; codec allocations can precede pixel admission. One full-preview
worker limits concurrency, **not** individual input size. No claim of fully bounded
legacy image decoding or GUI parity is made. WinUI source review covered compiled
bindings, semantic theme resources, automation identifiers, localized captions,
worker dispatch, hidden checks, stale publication and retirement ordering.

Evidence is kept in the existing local reconciliation directory:
`bitmap-source-manifest.json` records 23 source hashes and three payload hashes;
`bitmap-shared-portable-final.log`, `bitmap-shared-test-build-final.log`,
`bitmap-shared-windows-final.log` and `bitmap-shared-payload-tests.log` record the
final checks. Initial logs retain the four test and seven GUI findings that were
repaired. No desktop input/windows, WSL, backups, payload copies or publication.

## Script export execution and retirement - October 8

Runtime `264b1bdb35f8fedbfdc7cc2046c13b8493ff2feb` retains Shared pin
`00d66df3` and moves GUI/CLI QB source and TRG JSON exports through the same
portable `ScriptExportOperation`. Shared `SequentialOperation` and
`ExclusiveWorkflowOperation` own ordered GUI execution and action retirement.
Original discovery, collision-safe names, CLI defaults, statistics, JSON and
exit behavior remain; the CLI's empty-QB rejection is deliberately preserved
separately from the existing GUI acceptance policy.

Exports capture rows, cached parses and destination before asynchronous work.
Original materialized archive inputs survive catalog disposal; replacement
invalidates presentation without changing an accepted export's inputs. Queued
callbacks check both source and job generations. Cancellation retains prior
successful outputs and settles incomplete rows; per-item errors are available
in tooltips and accessibility help. New job status strings use the live catalog.
The window now awaits script exports, scans and detail workers at shutdown.
Navigation retains the pane and selected detail instead of disposing it.

| Gate | Current result |
| --- | --- |
| Implementation/integration | Existing Shared exclusive/sequential execution adopted by NMT; QB/TRG parsing stays in the application adapter |
| Portable build | Initial 949 warnings/1 test name ambiguity; repaired build 617 existing warnings/0 errors. Application portion has 311 existing warnings; no findings in owned files |
| Windows build | Missing format namespace initially caused C# errors and XAML cascades; corrected 324/0, then final 318 warnings/0 errors after six introduced findings were repaired |
| Focused acceptance | 45 passed, zero failed/skipped, 1.799 seconds, including original CLI/planner/parser/archive checks and 11 new operation cases |
| GUI acceptance | Deferred: export/cancel, source replacement during export, error tooltips, language, navigation during parsing, and close during work |
| Remaining ownership/presentation | Shared source-session borrowing and structured script presentation remain open; the current catalog still reopens and buffers scripts and must retain DDX/BON/ZIP/CUT support |

The focused cases compare against the original path-based writers, cover partial
read/parse/write failures and cancellation, preserve cached parses without a
second source read, and export materialized ZIP entries after archive closure
and deletion. These are not an interactive GUI or complete archive-family claim.
Legacy synchronous parsing/serialization cannot be interrupted mid-call; shutdown
waits for those workers. Whole-script buffering remains explicit.

Local evidence: `script-source-manifest.json` records fourteen source hashes and
three DLL hashes; `script-portable-final.log`, `script-windows-verified.log` and
`script-focused-tests.log` record passing checks. Earlier logs retain the first
compiler failures, 21 test I/O findings, and the six repaired GUI findings.
WinUI review repaired stale canceled-row status and interrupted navigation
publication. No desktop actions, WSL, backups, payload copies or publication.

## Script source-session adoption - October 8

Runtime `febe241bcdd8af2b4c2de7d49899398a33527f2c` retains Shared pin `00d66df3`. Scripts now borrows
the complete original Explore filesystem, including DDX, BON, ZIP and CUT,
and retains nested archives through browsing and independent exports. Original
entry ordinals distinguish duplicate paths and survive table reordering.
BON opens through its existing filesystem; its texture naming yields no script
candidates. Format interpretation and parsing remain application adapters.

Shared latest-only scheduling replaces the detail-worker task list. Source
replacement cancels and drains browsing before retirement; admitted exports retain
separate input leases and captured outputs. Seekable TRG inputs parse directly
from original cursors. QB still uses byte arrays; nonseekable TRG streams still
buffer, and parsed graphs remain cached. Synchronous parsing cannot be interrupted
mid-call. This is not a fully bounded script pipeline.

The selected-file action clears sibling rows before parsing and can recover from
a failed recursive folder scan. Review caught and repaired the initial regression
that left sibling rows exportable after a malformed selected file. Unreadable
archive candidates now deliberately stay visible with individual errors instead
of being silently omitted. Existing CLI behavior and output planning are unchanged.

| Gate | Current result |
| --- | --- |
| Implementation/integration | Original full-family source borrowing, shared detail scheduling, independent job leases and window drain integrated |
| Portable build | Full initial 930 warnings/0 errors; final 928/0: 311 application, 617 tests. Two introduced findings repaired; no final findings in owned files |
| Windows build | Full initial 319/0, second 319/0, final 318/0. Async cancellation and token-parameter order findings repaired; no final findings in owned files |
| Focused acceptance | Final 80 passed, zero failed/skipped, 2.188 seconds; initial 78 passed before two selected-file cases were added |
| GUI acceptance | Deferred: scan/detail replacement, single-file failure, export/cancel, language, navigation, error presentation and shutdown |
| Remaining ownership/presentation | Existing root cleanup retry defect; structured script presentation, remaining whole-input/parsed allocations and parser cancellation latency |

The sixteen new scanner/stream cases cover full-family borrowing, six distinct
duplicate root/nested occurrences, breadth-first traversal without payload reads,
independent leases after source replacement, foreign identities, cancellation,
folder ordering, selected-file scope, and seekable/nonseekable TRG cursor disposal.
Existing CLI, output planner, export, archive and bitmap/lifetime checks also pass.

Nested-resource retry is supported. Review found an existing separate root defect:
Shared BrowserLease/BrowserSnapshot/BrowserSession and NMT ExploreArchiveSource/
ArchiveFileSystemBase can finalize disposal state before cleanup succeeds. Earlier
retry descriptions do not establish end-to-end root recovery. The next canonical
Shared repair and consumer adoption must test the actual failing archive chain.

Local evidence: `script-session-source-manifest.json` records eighteen source
hashes and three payload hashes; `script-source-portable-final.log`,
`script-source-windows-verified.log` and `script-source-focused-final.log` hold the
final checks. Initial logs remain for their recorded source. Static WinUI review
covered worker dispatch, snapshot guards, export admission and retirement; it does
not establish interaction acceptance. No desktop, WSL, backups, copies or publication.

## Root source cleanup retry integration - October 8

Runtime `6eaa0a3cbec0b74a24ed298c4a150ef6c0812b3e` adopts canonical Shared
`dda6172340450a5c3567286904547b7ebc09a0a3`. Browser sessions retain failed retired
sources; root and final-lease cleanup can be retried without decrementing ownership
twice or repeating successful cleanup. Cancellation callbacks finish before source
cleanup begins. Observed leases retain the same retry behavior and emit release
tracing once. A replacement source remains usable when an older source fails cleanup.

NMT's real archive source and base filesystem now share active disposal attempts,
keep reads closed after retirement starts, and retry failed cleanup. Concurrent
callers observe the same outcome. Synchronous cleanup reentry is rejected before
self-wait. The S3877 suppression covers only that throw: returning would falsely
report completed disposal, while waiting would deadlock. Subclasses must tolerate
retry after partial cleanup; the existing File, Gob and Jar hooks were reviewed.

| Gate | Current result |
| --- | --- |
| Shared implementation | Seven files committed; Full final incremental build 320 warnings/0 errors, with no owned-file findings; 73 focused tests pass, zero failed/skipped |
| Consumer integration | Five NMT source/test files and exact submodule pin committed; locked restore passes |
| Portable build | Full final 928 warnings/0 errors: application 311, tests 617; no owned-file findings |
| Windows build | Full 421 warnings/0 errors: Shared WinUI 103, application 318; no owned-file findings |
| Focused acceptance | 114 passed, zero failed, four explicit corpus cases unrun; 3.839 seconds. Includes eleven new retirement cases and the unchanged worldzone compatibility regression |
| GUI/release acceptance | Deferred; these portable ownership tests and Windows compilation do not establish interaction, clean-checkout, platform or release qualification |

The new cases reach the actual ArchiveFileSystemBase cleanup hook through both
BrowserSession and final BrowserLease ownership. They cover failure/retry, shared
concurrent outcomes, reentry, closed read admission, and invalid-path ownership.
Shared tests additionally cover canceled cleanup, blocked cancellation callbacks,
multiple failed generations, replacement preservation and single trace reporting.

The first NMT build failed on an xUnit ValueTask-to-Task mismatch and reported two
runtime findings. The test consumes that ValueTask once via AsTask; constructor
validation now uses the actual parameter scope; the reentry exception is documented
above. Earlier failures remain in their original logs. No parser, CLI default or
worldzone regression test was changed.

A separate Shared/AWE caller gap remains: BrowserSourceLoad discards a lease after
failed final cleanup. A complete follow-up must retain those leases, expose cleanup
retries, drain every outer load through AWE SharedFolderBinding and its seven panes,
and keep a retry route reachable through window/workspace shutdown. Existing
one-shot shutdown tasks are not that route. AWE's pin remains unchanged; this receipt
qualifies NMT's retained raw-lease chain only.

Local evidence under Shared `TestOutput/nmt-reconciliation-20261007/`:
`root-retirement-shared-manifest.json` and `root-retirement-nmt-manifest.json`
record source/payload hashes; `root-retirement-shared-tests-final.log`,
`root-retirement-nmt-tests.log`, `root-retirement-nmt-portable-final.log` and
`root-retirement-nmt-windows.log` record the passing checks. Existing diagnostic
debt remains. No desktop input, WSL, backups, payload copies or publication.

## Next work

Continue sortable-header live localization and the separate Shared/AWE catalog cleanup
retry follow-up recorded above, followed by
remaining common operations and native scenes. Advanced AWE animation and deferred
GUI/quality/platform/release checks remain independent open work. The four original
staged deletions and unrelated source/research/README edits remain preserved.
This checkpoint does not complete NMT or the six-milestone program.

## Structured script details - October 8

Runtime `0da56cbb929ad8b6698d67098318154be029c598` adopts the existing Shared
`StructuredDocument` and native `StructuredDetailsView` at unchanged exact pin
`dda6172340450a5c3567286904547b7ebc09a0a3`. The two private detail presenter/view
classes and their duplicated XAML are removed. A portable NMT adapter retains
TRG properties, positions, angles, commands, raw hex and links, and QB summary,
item fields and exact decompiled source. Declared TRG node counts remain distinct
from parsed occurrence counts.

References use the retained snapshot generation, exact file occurrence and original
node ordinal. Missing and duplicate declared TRG IDs remain explicit nonnavigable
references. Sorting cannot retarget a link. Preparation runs on the existing bounded
latest-only worker; stale callbacks cannot publish. Parsed rows remain inspectable
if complete-file decompilation fails. Language changes update copied display labels
without rebuilding documents or changing source text. Export behavior is unchanged.

| Check | Result |
| --- | --- |
| Full portable test-project build | 928 existing warnings, zero errors; application 311, tests 617 |
| Full x64 Windows application build | 318 existing warnings, zero errors |
| Focused portable tests | 92 passed, zero failed/skipped, including 12 new adapter cases |
| Actual GUI checks | 11 passed on generated QB/TRG inputs; three screenshots reviewed |

No final diagnostic names an owned source file. The first portable build's
introduced analyzer findings and their repairs remain in its original log.
GUI checks cover original counts/properties, missing references, exact navigation
after sorting, invariant QB text, keyboard item selection, retained pseudo-localized
details, malformed input and source refresh. The original system-language preference
was restored and the owned GUI exited normally. The Windows picker is visible but
not targetable through the current desktop helper; the existing startup-source
argument loaded the fixture folder instead. This is not picker acceptance.

An existing common-table defect is newly observed: sortable headers stay in English
during a language change even though the new details update immediately. It remains
open, along with broader theme/DPI, large/archived scripts, pending-decoder replacement,
quality, platform and release checks. Synchronous parser/decompiler calls still do
not cancel mid-call. Shared's explicit 65,536-row document admission remains; excess
content reports a failure rather than silently truncating.

Bounded evidence: `../../Multitool.Shared/TestOutput/nmt-reconciliation-20261007/`:
`script-details-manifest.json`, `script-details-portable-final.log`,
`script-details-windows.log`, `script-details-tests.log` and
`script-details-gui/results.json`. The manifest records six current source hashes,
two removed paths and three built payload hashes. The GUI fixture generator and
150 bytes of encoded fixtures are retained with the results.

Visuals: [TRG fields and links](../../Multitool.Shared/TestOutput/nmt-reconciliation-20261007/script-details-gui/trg-node.png),
[retained pseudo-localized details](../../Multitool.Shared/TestOutput/nmt-reconciliation-20261007/script-details-gui/trg-pseudo.png),
and [QB source](../../Multitool.Shared/TestOutput/nmt-reconciliation-20261007/script-details-gui/qb-source.png).

Original staging, unrelated source and peer claims remain preserved. Shared/AWE
catalog cleanup retries and the remaining consumer adoption/fidelity work continue
separately. No WSL, backups, payload copies or publication occurred.

## Native table localization (October 8)

Application adoption **bf2ddec4** records exact Shared runtime
**45212bfe2612d4ca8b911a76a5ae2486381b9ff8**. Shared stores caption bindings with
the native target, using weak managed controller keys, and subscribes to each
header's existing localization owner. Sorting, original source rows, selected
occurrences and column widths remain unchanged. No NMT runtime implementation is
copied into the application. The four original staged deletions remain staged.

The native regression reproduces a lost caption lookup across collection and a
sorted header without a host controller. The final existing-route probe passes
**11 cases / 58 assertions**, releases its owners and closes normally. Its two
mounted tables preserve source identity, selection, widths and ascending arrows
through French and English. The earlier weak lookup failed even though the observed
wrapper survived; this evidence does not establish that the wrapper was collected.

Full coherent Shared build: **921 warnings / 0 errors**; final affected build:
**374 / 0**. Full NMT Windows build: **857 / 0**. These different incremental
build graphs retain existing diagnostic debt; no new changed-line finding remains.
The controller's existing S3267 is unchanged. The probe has a narrowly documented
S1215 exception for deliberate garbage collection in its lifetime regression.
Portable tests were not rerun for this Windows presentation change; the preceding
92-case result remains evidence for its recorded source only.

Five actual GUI checks pass: original type sorting, all six translated resource
headers and accessibility help, retained RESTART/file/raw coordinates, reversing
the translated sort, and restoring System default with the same selected node.
The existing startup argument loads the previous tiny fixtures. The test window
closed normally and the original language was restored; theme was untouched.

Evidence under `../Multitool.Shared/TestOutput/header-localization-20261008/`:
`manifest.json`, `final-native.json`, `nmt-gui-results.json`, and the
[English](../../Multitool.Shared/TestOutput/header-localization-20261008/nmt-english.png) /
[pseudo-localized](../../Multitool.Shared/TestOutput/header-localization-20261008/nmt-pseudo.png)
screenshots. Windows build log remains in
`../Multitool.Shared/TestOutput/nmt-reconciliation-20261007/table-localization-windows.log`.
Earlier probe fixture failures and the build overlapped by peer integration are
retained, not counted as passes. No complete application or release claim.

Remaining: expanded pseudo-localized Format/Items captions clip at default narrow
file-column widths despite complete accessible names/tooltips. Broader themes/DPI,
other workflow interaction, clean locked/platform/publish checks, fidelity and
quality remain open. Shared/AWE catalog cleanup retry integration remains separate.

## Models and Levels preview retirement (October 8)

Runtime **175a01f446c686b969878a98ba1fc00fe57c5a01** adopts exact Shared
**7115012f84feec303b4a55446cbd089016517ed1**. Static and animated previews use
Shared's bounded latest-only preparation owner. Replacement invalidates old
publication, and clear/normal shutdown drains admitted preview work before the
existing compatibility renderer is released. This component does not migrate the
renderer, scanners, source sessions or exporters.

The final NMT Windows build passes with **318 warnings / zero errors**. No new
diagnostic remains; five existing S8949 findings in scan portions of changed
paths remain. The initial Shared focused run passed **56 tests**; that historical
run and its source boundary remain recorded separately while final Shared checks
are completed. A later canonical Shared build does not replace the NMT payload
built against its recorded pin.

Actual GUI checks ran on that final payload (PID 7052), using the existing
Spider-Man final `CD` folder without copying corpus assets. Selecting `spidey.psx`
reported 516 triangles, 18 bones and 300 animations. `anim_0` played with advancing
time; collapsing the file list preserved playback. Pause held at 0.65 seconds.
Selecting `anim_3` displayed a 0.40-second clip and a visibly different crouch.
Maps loaded `l1a3_g.psx`, reporting 6,935 triangles and 2,270 KB; collapsing its
file list and choosing View > Top responded. Returning to Meshes preserved
`anim_3` and the collapsed panel. These displayed counts are observations, not
an independent geometry-parity result. Normal Close drained and the owned
process/window exited; an exit code was not collected.

UI Automation snapshots sometimes lagged or retained the previous pane tree.
Navigation findings therefore use the reviewed visual evidence, without treating
stale automation output as passing assertions. No claim is made that playback
stopped while the Meshes pane was hidden.

Bounded evidence in `../../Multitool.Shared/TestOutput/preview-retirement-20261008/`:
`nmt-candidate.json` records six source hashes, the exact runtime/pin, three Windows
payload hashes, build evidence and GUI observations. Reviewed visuals:
[paused Spider-Man](../../Multitool.Shared/TestOutput/preview-retirement-20261008/nmt-spidey-paused.png)
and [level top view](../../Multitool.Shared/TestOutput/preview-retirement-20261008/nmt-level-top.png).
The final application build log is
`../nmt-reconciliation-20261007/model-preview-windows-final.log` relative to that
evidence directory.

Still open: source/session and scan ownership, cancellation latency inside
synchronous work, forced shutdown during active conversion, hidden-pane playback
deactivation, native renderer adoption, conversion/export fidelity, and broader
GUI/platform/quality/release acceptance. The four original staged deletions and
unrelated work remain preserved. This checkpoint does not complete the application
or the six-milestone program.

## Decoded playback return repair (October 8)

Shared `7229247640ab3084da9874f08333255969938b30` fixes the actual VID1 failure
where Play stayed stopped after Settings/Video navigation. Departure now cancels
old play intent before registering its reset through the existing seek coordinator.
The exact current player/coordinator guard prevents a draining retired input from
receiving another seek. Public borrowed-player behavior remains compatible.

The expanded native probe passes all **16 checks**, including replay after ordinary
and pending-seek departures, hidden-play rejection, replacement and disposal.
Full gallery **921/0** and final NMT Windows **998/0** pass with existing diagnostic
debt. Actual `atvi.vid` returns paused at zero; its stock Play button restarts frames
and time, and the application exits **0**. The final real-file navigation occurred
after the short clip ended; mid-clip departure is covered by the native probe.
Earlier failed GUI evidence remains. No precise startup/A-V timing or all-codec
acceptance is claimed.

Source, payload hashes, actual screenshots and logs are linked from the
[shared GUI receipt](../../Multitool.Shared/docs/validation/nmt-native-ddm-20261008.md).
This adoption also retains native inspection layout/source navigation from
`989840c6`; no source or codec format behavior is changed here. Full migration,
fidelity, quality and release remain open.

## Window-owned mesh scans (October 8)

Runtime `00c6d5d2` injects one window-owned catalog into Models and Levels and uses
Shared source-load/latest-only scheduling to retain scanning inputs, reject stale
publication and drain canceled work. Picker actions capture their initiating
preview and options before awaiting the destination. Runtime `59791abd` fixes a
real scan-dialog shutdown exception by queuing a managed callback.

All 43 existing Shared lifetime and 29 unchanged portable mesh-policy cases pass.
Final Full Windows build has 348 warnings, zero errors and no changed-file
findings. Actual Maps-first discovery, native DDM preview, panel collapse, refresh
and unchecked selection continuity pass at `00c6d5d2`. The repaired `59791abd`
build closes with Scan Summary open, automatically dismisses it and exits 0 with
empty stderr. Shared remains pinned exactly to `72292476`.

The canonical component receipt is
`Multitool.Shared/docs/validation/nmt-mesh-scan-lifetime-20261008.md`; bounded hashes,
logs and genuine images are in its `TestOutput/nmt-mesh-scan-20261008` directory.
The initial shutdown failure remains recorded. Temporary fixtures were removed
and original hashes are unchanged. Post-scan archive/catalog ownership and
independent export leases/draining are next; broader fidelity, GUI, quality and
release gates remain open. Original staging and unrelated changes are preserved.

## Retained mesh archives and exports (October 8)

Runtime `ce7e4e67` completes post-scan Explore archive ownership for Models/Levels,
including nested archives, preview/capture and animation-panel reads. Complete
export actions retain the original catalog through destination picking and drain
before pane shutdown. Failed source cleanup retries without replaying successful
control disposal. Existing ZIP/CUT and raw-ROM/worldzone policy stays intact.
`792e9f20` corrects the maintained GBC oracle's local-function comment; its compiled
route now supplies real source ownership.

All **64 focused portable cases pass**, with no skips. Final Full Windows build:
**348 warnings / 0 errors**, no changed-file findings; existing debt remains.
Actual GUI shows and previews both same-name models in distinct nested PREs,
retains preview on panel collapse, refreshes the source and exits normally with
code 0 and empty stderr. Picker cancellation restores export controls. Export
confirmation remains unverified because the desktop tool cannot target the
separate Windows PickerHost button. Archived models still use the compatibility
renderer. Native archive admission and external animation-catalog cleanup retry
remain subsequent work; full application acceptance is incomplete.

The [component receipt](../../Multitool.Shared/docs/validation/nmt-mesh-archive-lifetime-20261008.md)
links source/payload hashes, two actual screenshots and bounded build/test logs.
Shared remains pinned exactly to `72292476`. Original corpus hashes are unchanged;
exclusive archive access succeeds after exit. Automatic approval review rejected
temporary fixture cleanup, so the 334 KB generated archive remains explicitly
recorded. Unrelated changes and the four staged deletions remain preserved.

## Native archived DDM previews — October 8, 2026

Runtime `a7e8043a` keeps exact Shared `72292476`. Supported static DDM inputs now
use Shared native rendering from root and nested archives. Original ancestor and
leaf table ordinals qualify inspection identity; preview ownership rejects a
mismatched source snapshot. Existing fidelity gates and compatibility routes remain.

All 66 focused portable cases pass, including nine new identity cases. Full Windows
build: 348 warnings/0 errors; portable/test build: 933/0. No changed-file findings;
existing diagnostic debt remains. Actual nested previews, triangle picking, separate
source identities, source-row reveal, panel collapse, refresh and normal exit 0 pass.
The [component receipt](../../Multitool.Shared/docs/validation/nmt-native-archive-20261008.md)
links exact source/payload hashes, logs and four genuine screenshots.

Remaining Models/Levels browser adoption, external animation-catalog cleanup retry,
full fidelity, GUI export confirmation, quality and release acceptance remain open.
No new fixture/payload copies, WSL, backup or publication. Original staging and
unrelated source remain preserved.

## Animation archive cleanup — October 8, 2026

Runtime `59ee2504` retains exact Shared `72292476`. External animation discovery,
preview and export now use Shared asynchronous input ownership. Failed root or
final-lease cleanup retains the same resources for retry; cancellation drains the
scanner, and pane shutdown includes caller-side preview lease release.

All 28 focused cases pass; one existing explicit THAW corpus sweep was not run.
Final Full Windows build is 348 warnings/0 errors. Portable Full initially 940/0;
corrected test-only rebuild 622/0, with no final component diagnostics. Prior
findings remain in the logs. No new GUI acceptance or full migration completion is
claimed. The four original staged deletions and unrelated changes are preserved.

[Shared component receipt](../../Multitool.Shared/docs/validation/nmt-animation-retirement-20261008.md)
records source/payload hashes, scope and the next Models/Levels browser component.

## Shared Models/Levels browser — October 8, 2026

Runtime `df5f2eea` retains exact Shared `72292476`. Both panes now compose Shared
search, List/Thumbnail modes, view preferences, cache and bounded loading through
one application adapter. Original rows, independent preview focus, hidden checks,
export scope and pane-specific controls remain. Supported static DDM props use
native cached artwork with same-read primary/companion and occurrence identities.

All 71 focused portable tests pass without skips. Final Full Windows build is
348 warnings/0 errors; portable/test build is 933/0. Existing diagnostic debt
remains, with no final component findings. Actual GUI verifies both nested archive
thumbnails and native previews, independent checks, hidden export counts, mode
changes, panel collapse, refresh and normal exit 0 with empty stderr. Original
List preference restored; source hash unchanged and exclusive archive access passes.

[Shared receipt](../../Multitool.Shared/docs/validation/nmt-mesh-browser-20261008.md)
records 13 source/three payload hashes and two actual images. Actual level-row GUI,
other-format/actor artwork, narrow list layout, whole-array input preparation,
forced cleanup faults and wider fidelity/quality/release remain open. Next: Audio
browser/gallery, preserving lazy bank children and native playback. Original staged
deletions and unrelated changes are preserved; no backup, payload copy or publication.


## Audio shared browser checkpoint — October 8

Runtime `a9a1acf5f9b305feb037799fc5507efbad5cb705` records Shared
`a09315f72354c95d6c9f3e9d39be98eada9c8fe7`. Audio adopts Shared list/gallery,
visibility-only search, persistent view preference, bounded artwork and accessible
metadata while retaining original parent/sample identities, lazy bank expansion,
native playback/waveforms and original all-parent conversion inputs. Source and
shutdown drain accepted browser work. Shared thumbnail cleanup now retries failed
owners after worker retirement without reopening admission.

Full final Windows build: 348 warnings/0 errors, no changed-component findings.
The unchanged portable payload passes 69 focused cases; one explicit corpus case
is skipped. Shared loader/cache passes 26 cases. Actual GUI verifies two VAB
samples and discovered count, waveform/duration, mode/search continuity, Settings
reset, refresh and exit 0; stderr is empty and fixture handles are released.
The count defect and initial analyzer findings were repaired before this checkpoint.
Original List mode restored; language/theme unchanged. Precise mid-clip departure,
real artwork/archive and broad GUI/platform/fidelity gates remain open. Existing
narrow columns and whole-array reads remain; common conversion dispatch is next.

[Canonical component receipt](../../Multitool.Shared/docs/validation/nmt-audio-browser-20261008.md)
links eight source/three final Windows payload hashes and actual screenshots.
Four original staged deletions, unrelated work and peer pins are preserved.
No backup, payload copy, WSL or publication.

## Audio operation and Hash Reviewer checkpoint — October 8

Audio `e2b8ca2e` moves common per-input decoder dispatch into a portable executable
operation used by GUI conversion/preview and CLI. Caller rate defaults, original
source/companion namespace, existing physical streaming, partial results and CLI
failures remain. N64/GAX/cue orchestration and the existing batch loops are retained;
this does not complete all streaming or batch extraction.

Hash Reviewer `48ddae18` adopts Shared image presentation and latest-only preview
ownership. Captured inputs, exact row/revision guards, worker/channel draining and
awaited window shutdown replace unguarded background image publication. Ranking,
confirmation and paging stay application-owned. Synchronous PSX parsing drains on
cancellation; it cannot be interrupted within a parse.

Exact Shared pin remains `a09315f72354c95d6c9f3e9d39be98eada9c8fe7`.
Full portable build 1368 warnings/0 errors; affected test rebuild 622/0; Windows
348/0. No findings on the changed components; repository diagnostic debt remains.
Focused run: 143 passed, one explicit corpus case skipped. The initial 21 stale
source-wiring failures are retained in the receipt and repaired across the actual
dispatch/lifecycle owners, including baseline browser/source migrations.

Actual GUI VAG preview shows the four-second timeline and waveform. GUI conversion
and CLI export produce identical 176444-byte WAVs; row/status report success.
Hash Reviewer opens and picker cancellation works, but loaded-data GUI acceptance
remains open: Computer Use cannot target the separate PickerHost process. The
application exited normally with code 0 and empty stderr; no interactive app remains.
[Canonical evidence](../../Multitool.Shared/docs/validation/nmt-audio-operation-20261008.md)
links 16 source/five payload hashes and the genuine conversion screenshot.

Next: Archive Extractor and Game Unpacker operation/task lifetime. Broader media,
native fidelity, quality and release acceptance remain open. Original staged
deletions, unrelated edits and peer source/pins remain preserved.

## Independent tools and shell lifetime checkpoint — October 8

Runtime `597adb26` shares Archive extraction dispatch between GUI and CLI, retains
independent tool actions through cancellation/shutdown, and drains source/dependency
pickers and startup initialization before window resources retire. `e21e4bee` fixes
Audio Duration/Size/Status spacing. Shared remains exactly `a09315f7`.

Portable Full 937 warnings/0 errors; affected tests 622/0; final Windows 346/0.
All 29 focused tests pass; original ArchiveCommand tests unchanged. Introduced
analyzer/style findings were repaired; existing debt remains. Actual CLI ZIP paths
and bytes match, input unchanged. Actual GUI source startup, Audio conversion and
spacing, independent empty tool panes, retained Audio state/reset playback, source
picker cancellation and normal exit 0 pass. No loaded tool extraction or forced
late-picker shutdown acceptance is claimed. Legacy extractors still reopen paths.

[Canonical receipt](../../Multitool.Shared/docs/validation/nmt-independent-tools-20261008.md)
links exact source/payloads, historical attempts and the actual screenshot. No
payload copy, backup, WSL or publication. Four staged deletions and unrelated work
remain preserved. Next: remaining Audio batch orchestration; full migration,
fidelity, quality and release work stay open.

## Audio batch adoption - October 8, 2026

`c0526c91` uses Shared SequentialOperation in Audio CLI; `63bdc9e4` uses
Shared OwnedSequentialJob in the GUI while retaining final UI/source drainage.
The Shared pin stays `a09315f7`. All 40 affected portable checks pass; Full
portable933/0, affected tests622/0, Windows346/0 with no changed-file findings.
Actual conversion produces the earlier CLI's exact176444-byte WAV; Done/source
survive Settings and the native clock resets on return. Normal close removes the
process, stderr empty; the observer did not capture its exit code. Generated
redundant WAV removed after hash comparison. Initial assertion-formatting failure
and remaining GUI cancellation/format/quality/release gaps remain in
[the component receipt](../../Multitool.Shared/docs/validation/nmt-audio-batch-20261008.md).
STR/VID CLI adoption is the next separate candidate; the Audio Windows payload
predates it. Original staging and unrelated source remain preserved.

## Video batch and lifetime adoption - October 8, 2026

`8b14330b` adopts Shared sequential execution in STR/VID commands; `523e6e6b`
adopts Shared owned jobs and retryable input cleanup in the Video pane. Shared
remains exactly `a09315f7`. All 34 focused cases pass; Full portable933/0,
Windows346/0 with no introduced findings. Existing diagnostic debt remains.
Actual CLI and GUI conversion of the tiny synthetic VID1 produce the same
3037-byte MP4, all 60 frames, 16x16, two seconds. Source/check/OK row survive
Settings; normal GUI closure exits0 with empty stderr. The duplicate output was
removed after comparison. This is operation integration, not game-video parity.
Cramped Video columns, loaded cancellation and broader gates remain open in
[the receipt](../../Multitool.Shared/docs/validation/nmt-video-batch-20261008.md).
Texture export dispatch is the next separate candidate; staging and unrelated
source remain preserved.

## Texture operation and Video default layout - October 8, 2026

`30a67701` moves texture export dispatch from App to portable application Core,
using Shared's existing executable-operation contract. GUI and PSX CLI reuse the
same implementation; original streaming/byte-read policies and four-worker GUI
batch remain. `cb5fb467` fixes Video default pane allocation and column gutters.
Shared remains `a09315f7`. Full portable933/0, corrected tests933/0, Windows346/0;
36 focused passes,33 existing explicit corpus cases unrun, no introduced findings.
Actual checked GUI PNG/DDS output matches CLI, row/check/source/options survive
navigation, and normal close exits0 with empty stderr. Default Video columns are
readable in the actual capture; narrower/localized overflow remains open.
[The receipt](../../Multitool.Shared/docs/validation/nmt-texture-operation-20261008.md)
preserves synthetic evidence boundaries, corrected new-test failures, hashes and
screenshots. Generated duplicate outputs and the temporary VID hard link were
removed. Remaining batch ownership/buffering, wider fidelity and release gates
remain open; original staging and unrelated source are preserved.

## Texture dispatch and terminal results — October 8

Commits `a23f27bd` and `c15d102f` reuse the portable texture operation for NGC CLI extraction and retain completed four-worker GUI results through retirement. Shared stays pinned to `a09315f7`. All 28 focused cases pass; Full portable/test933/0 and Windows346/0 introduce no component findings. Actual checked GUI PNG/DDS bytes match CLI; source/check/options/OK counts survive Settings, and closure exits0 with empty stderr. Forced dispatch, late cancellation and cleanup-failure interaction remain untested; narrow columns and broader migration/fidelity/release gates remain open. [Shared receipt](../../Multitool.Shared/docs/validation/nmt-texture-results-20261008.md) links exact source/payloads and the actual screenshot. Original staging and unrelated source are preserved; duplicate GUI outputs were removed.

## Reachable tables and DS output — October 8

`c9fd68f5` adopts exact Shared `52c3ca37` and improves Texture column spacing.
Actual default/narrow scrolling, retained checks across view modes, source and
horizontal position through Settings, and normal exit0/empty stderr pass.
The first consumer run exposed layout clipping despite passing gallery geometry;
the repaired native probe adds hit visibility and passes59/59. Final Windows991/0
introduces no component findings. [Table receipt](../../Multitool.Shared/docs/validation/table-horizontal-20261008.md)
preserves the failure, source/payload hashes and actual before/after captures.

`f988e3e8` shares the DS PNG-writing loop across CLI and GUI operations while
retaining their distinct failure policies.34 focused tests pass, six explicit
corpus cases remain unrun. The portable build1371/0 identified four invalid XML
comments on local functions; the documentation-only correction is included in
the final Windows build. [DS receipt](../../Multitool.Shared/docs/validation/nmt-nds-texture-output-20261008.md)
records exact pixels, partial results, companion validation and source boundaries.
This does not establish real DS GUI parity or new animated writer fidelity.

Models/Levels terminal conversion-result handling is the next common operation
slice. Broader codec/rendering fidelity, buffering, GUI/platform/quality/release
acceptance and original staging remain open and preserved.

## Models/Levels conversion accounting — October 8

`e0527d8b` adopts Shared sequential execution while retaining each confirmed
conversion result before cancellation or observer failure. Original rows are
reconciled under the existing source/operation authority before queued callbacks
retire. Existing service, output plans, source leases, PNG/GIF and CLI behavior
remain. Full portable933/0 and Windows346/0 pass with no introduced findings;
12 focused cases pass, none skipped. Actual forced dispatcher/source replacement
and export-picker interaction remain open; prior Texture captures do not validate
this increment. [Component receipt](../../Multitool.Shared/docs/validation/nmt-mesh-batch-20261008.md)
and [common-workflow handoff](foundation-common-workflow-handoff-20261008.md)
separate integrated work from remaining implementation, fidelity and acceptance.
Shared remains52c3ca37; original staged deletions and unrelated changes survive.
