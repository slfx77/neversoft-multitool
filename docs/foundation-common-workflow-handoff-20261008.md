# Neversoft common-workflow handoff

## Current bitmap ownership and PAK cancellation checkpoint - November 11

This six-path correction is based on NMT `e76f3d4003ae8dd3b8baac223b92df3b7430a9a2`
with Shared `995eab2a41a41479f86880e8c8b49d989832f56b`; all 207 inherited working
paths remain outside its ownership. [BitmapBrowserThumbnailProducer](../src/NeversoftMultitool/Core/Formats/Rle/BitmapBrowserThumbnailProducer.cs)
now forwards asynchronous retirement to its existing texture producer.
[BitmapBrowserPresentation](../src/NeversoftMultitool/App/Tabs/BitmapBrowserPresentation.cs)
transfers that decoder owner to the thumbnail loader ahead of the original source
lease. Failed loader admission retains both owners in the existing retry registry;
cleanup failure preserves the original admission error and the unfinished inputs.
Bitmap decoding, width-sensitive identity, alpha and persistent artwork policy are
unchanged. [PakArchive](../src/NeversoftMultitool/Core/Formats/Archives/PakArchive.cs)
forwards the caller's token into lazy compressed-companion preparation, preserving
borrowed stream ownership and the existing complete-admitted-entry/final-callback
cancellation boundary.

The other three paths are [BitmapBrowserThumbnailProducerTests](../tests/NeversoftMultitool.Tests/Core/Formats/Rle/BitmapBrowserThumbnailProducerTests.cs),
[BitmapBrowserOwnershipSourceContractTests](../tests/NeversoftMultitool.Tests/Core/Formats/Rle/BitmapBrowserOwnershipSourceContractTests.cs)
and [PakDeflateRetainedStreamingTests](../tests/NeversoftMultitool.Tests/Core/Formats/Archives/PakDeflateRetainedStreamingTests.cs).
Their 22 cases include six new cases for retryable cursor/source-lease
ordering, Windows adapter ownership wiring, and Deflate/LZSS cancellation before
the full companion is consumed. Existing `TextureBrowserThumbnailProducerTests`
and `PakRetainedStreamingTests` also belong to the focused cohort.

One locked Release/Full portable test build passed with 13,783 warnings, zero
errors (7:37.64); 58 selected synthetic cases passed in 8.251 seconds, with four
original-corpus cases explicitly excluded. The one affected Release/Full Windows
build passed with 4,827 warnings, zero errors (6:17.76). Runtime/test/obj copies
match, including the Windows DLL/PDB; no MSB3026 occurred. The 207 inherited
working files and all six qualified source hashes remained unchanged.
The intended CA1001 producer ownership and CA2016 companion-token findings are
absent. Windows still reports CA2000 at the ownership transfer and CA2213 on the
presentation's existing asynchronous fields; retained cleanup was reviewed and
exercised, but this slice does not clear broader analyzer debt. The existing
[batch folder](../TestOutput/resume-owner-cancellation-20261111) retains the exact
source freeze and logs. Two runner bookkeeping corrections reused the successful
portable build and selected tests rather than repeating SDK work.
No new GUI interaction, Linux execution, publication,
native-codec replacement or complete M6/release acceptance is established by this
source slice.

## Current local Windows delivery checkpoint - November 11

The Windows publication uses runtime checkpoint
`9cbf733ca7125ada92e091d43733bd3cebad0a77` and Shared
`1733868e9acce5af76b8e813e53f2ebd9c292db7`, preserving all 207 inherited
working files. The project-only packaging change keeps `notices/` entries and
`Magick.Native-*` libraries external to the single-file executable. It changes
distribution layout, not decoder or application behavior. One fresh locked
Release/Full publish passed with 15,941 warnings, zero errors and an elapsed time
of 8:38.23; Fast outputs were not reused as release evidence.

All eight owned assembly/PDB source checks passed. The 64 external `notices/`
files, nine `LICENSES/` files, three root notices and native image DLL match
their build-output byte counts and hashes. The published `--no-gui --help`,
`capabilities`, and single-file `image` commands all exited zero. The retained
THAW J2ME 1.2.67 `icon.png` (218 bytes, 16 × 16) produced a 439-byte 16 × 16 PNG,
SHA-256 `001b5f50d8b319871a3fad7fc373d7a471e10df3cb177c51e7cd9d4dbe385931`.
The exact original identity, commands and output are recorded in the existing
delivery results; no whole-game or corpus qualification is implied.

At delivery checkpoint `21ae41b377b59e900beec71c88aaf93e044dea60`, a 4.03-second
native BMP replacement check passed using the original 32 × 32 `kenicon.bmp`.
Fresh published CLI baseline, replacement and restored runs all exited zero and
produced the same 2,312-byte PNG, SHA-256
`f7a272177c6a06af008c8ac9a3889ce31c844a203a7651a6b261773f3e8fb843`.
The direct module identity and replacement-process initializer marker confirmed
the existing modified-lqr receiver; the exact stock DLL was restored. The
[existing result](../TestOutput/resume-windows-delivery-20261111/native-replacement/result.json)
records the inputs and commands. GUI interaction, Linux, other codecs and the
lqr algorithm remain outside this check.

Evidence remains under `TestOutput/resume-windows-delivery-20261111`:
the Full publish logs, eight PDB/source receipts, `external-files.json` and
`cli-result.json`. Current GUI interaction, Linux publication, broader format
acceptance, diagnostic and dependency debt, complete licensing/distribution
readiness and final release acceptance remain open. The managed PNG route does
not exercise Magick.Native.

## Current Warehouse native capture checkpoint - November 11

The original Warehouse map from **Tony Hawk's Pro Skater 2X (Xbox, 2001)**
completed one windowless native CLI capture on the current Windows Fast build.
`--no-gui mesh-render` read `skware.DDM` and its six same-folder companions,
with `--size 3840 --azimuth -45 --elevation 45`, and exited zero in 23.59 seconds.
The saved 3840 x 3742 PNG was inspected: textured map geometry, ramps, rails and
placed props fill the view. This is direct native rendering, not a saved GLB or
Blender render.

Evidence remains in [the existing capture folder](../TestOutput/resume-ddm-native-20261111/warehouse):

- [Saved PNG](../TestOutput/resume-ddm-native-20261111/warehouse/skware.png):
  7,465,649 bytes, SHA-256 `a72f9957eaa053929f0194f466a259d6177b28a836a0621271737f81851a21fc`.
- [Command and input record](../TestOutput/resume-ddm-native-20261111/warehouse/command-receipt.json):
  SHA-256 `7be8b5dbacdefabaf285d812606b513911b2f1ba237bc028a83af61a1aaefdcc`.
  It records the exact arguments, executable and assembly hashes, seven original
  input hashes, memory admission, process result and output dimensions.
- [Command log](../TestOutput/resume-ddm-native-20261111/warehouse/capture.log).

The build used NMT `39b03736055eeaa31552e32cf09dba9d247474a7` and Shared
`1733868e9acce5af76b8e813e53f2ebd9c292db7`, with all 207 inherited paths and
seven original files preserved byte-for-byte. This is the actual built candidate,
not clean-release acceptance. The run does not qualify original GPU parity,
pointer picking, browser thumbnails, GUI interaction, Vans capture or exported
GLB/Blender output. Earlier review feedback and accepted historical evidence
remain intact; no new question or reopening of the approved Warehouse card is
needed for this capture.

## Current PSX palette checkpoint - October 23

The existing texture preview now supplies the selected physical PSX texture's
palette to Shared inspection. It preserves the first matching CLUT, ordered raw
16-bit entries, duplicate colors and source identity. Existing preview pixels,
export behavior and source retirement are unchanged. Direct-color textures do
not acquire an invented palette; native STP/ABE/ABR interpretation is not added.

All 34 focused cases across 17 methods pass, including 11 new cases across seven
methods. Portable, Tests and Windows Full builds have zero errors and no findings
in the changed files; existing warning counts are 313, 642 and 293 respectively.
The completed R2 records normal child and build-resource retirement. Evidence:
`TestOutput/next-common-image-inspection-20261024/actual-r2/qualification.json`.
The failed R1 timeout remains historical and receives no qualification credit.

Exact Shared `8ff08964` is retained. The build used the current working tree,
including 36 inherited modified test sources; this is scoped integration evidence,
not clean-checkout or whole-application acceptance. Palette GUI interaction and
the consolidated application acceptance pass remain open. The 226 inherited
changes are outside this checkpoint.

## Current script export checkpoint - October 23

QB/TRG script export keeps declared unfinished output/input owners through the
existing GUI action and global CLI retained-command hosts. Ordinary recoverable
item errors, cancellation tokens, earlier publications and completed callback/count
semantics remain distinct. GUI retry finishes before new source admission under
the existing cancellation/dispose fences. No parallel owner framework was added.

All 51 focused cases / 40 methods pass freshly in R2 (nine new owner/host cases
across six methods plus 42 affected regressions). The retained R1 portable/Tests
and fresh R2 Windows Full builds have zero errors
and no findings in any of the four changed files; existing warnings are
313 /
642 /
293.
Three current bindings cover 5,535 physical source occurrences,
12 selected occurrences and 43 normal deployment paths. R2 owners, readers, leases
and matching HOLD returned normally. R1 Windows' 420-second wrapper timeout and
raw false ownership/qualification flags remain immutable; the separate R1 recovery
receipt permits continuation and gives no R1 test credit. Raw consumerQualified
remains false. Composite evidence:
`TestOutput/nmt-script-export-retirement-next-20261023/actual-r2/qualification.json`.

Exact Shared `8ff08964` and all 226 inherited entries remain preserved, including
36 unrelated modified compiled Tests sources. GUI wiring is source-reviewed and
Windows-built; actual GUI cancellation/shutdown, corpus, physical disk-close fault,
clean-HEAD whole-consumer, performance, platform and release acceptance remain open.

## Current mobile CLI checkpoint - October 23

JAR, J2ME RAW and JAMDAT CLI extraction now use the existing retained-input and
cleanup-retry owners. Each route preserves its original probe, reporting,
cancellation and partial-output policy. JAR keeps its original ZIP behind pending
output/snapshot cleanup. Parser/copy bodies, GUI listing and exact Shared `8ff08964`
remain unchanged.

Current qualification is 87 distinct cases / 44 methods: 78 retained R1 passes
across 43 methods plus nine fresh R2 variants of one method. There are 96 historical
passing case executions. The 32 new cases comprise 30 actual Command cases and two
internal-probe/public-facade boundary cases across eight methods. R1 Full warnings
were 313 / 643 / 293 with zero errors; its raw result remains held for one test S6966.
Only the test fixture's ZIP close changed to awaited DisposeAsync. R2 rebuilt Tests
Full (642 warnings / zero errors),
with no affected-file findings, and ran only those nine variants. Production builds
and their zero-affected-finding proofs are retained from R1.

The current portable/Tests/Windows binding composition covers 5,534
physical source occurrences, 19 selected source occurrences and 43 normal deployment
paths (30 retained runtime plus 13 fresh Tests). Both batches returned normally.
Raw R1 and R2 receipts remain under
`TestOutput/nmt-mobile-retained-cli-proposal-20261023/actual-r1` and `actual-r2`.
All 226 inherited entries remain preserved, including 36 unrelated modified compiled
Tests sources. This is scoped working-tree integration; clean-HEAD whole-consumer,
GUI, corpus, performance, platform and release acceptance remain open.

## Current DTRZ CLI checkpoint - October 23

The `.dz` command now retains the original input from its accepted listing through
extraction and any failed-cleanup retry. It reuses existing command/input owners;
the parser, decoder, GUI behavior and exact Shared `8ff08964` pin are unchanged.
Original banners, full verbose names, unsupported-input handling, cancellation
boundaries and already-published members are preserved.

All 60 focused cases / 42 methods pass, including nine new actual-command cases.
Portable, Tests and Windows Full builds pass with 313 / 642 / 293 warnings, zero
errors and no diagnostics in the four changed files. Three current source/PDB
bindings cover 5,533 physical source occurrences and 43 normal deployment paths.
Execution and cleanup returned normally at 23:58:50 UTC. Evidence is retained in
`TestOutput/nmt-dtrz-retained-cli-20261023/actual-r1/qualification.json`.

All 226 inherited entries remain preserved. Tests includes 36 unrelated modified
C# inputs, so this is scoped working-tree integration, not whole-consumer or
clean-HEAD acceptance. GUI, corpus, platform and release gates remain open.
Next: finish the remaining JAR, J2ME RAW and JAMDAT CLI retained-input adoption.

## Current Zodiac retained-extraction checkpoint - October 23

Runtime `52874667aff28d806d7c8634778e5eaebdc8fbff` commits seven Zodiac paths.
The separate P8 test checkpoint is `a8ac01fb941db5eccef6b3e7b084660bc838ef72`.
The GUI/CLI routes retain one original DAT cursor from listing through extraction
and publish each member through existing Shared sibling staging with explicit
Move/overwrite. Original directory grammar, names, CLI output, progress and
cancellation boundaries remain. Zodiac now uses the existing application
source-alias checks before publication. Pending cleanup stays reachable through
existing input/command owners before original-source release and new admission.
Earlier members stay published; failure before the current publication preserves
its prior destination. A post-publication observer failure does not roll it back.
Recorded and clean working Shared remain exact `8ff08964ca3803db2b8aff764122e804557354af`.

All 57 current cases / 32 methods pass in R2: 54 Zodiac/CLI cases / 29 methods plus
three ordinary P8 facts. P8's prior inherited changes retain unknown authorship;
this scope adds two test-token arguments and excludes its real-corpus fact.
R1 crashed with StackOverflow because the derived MemoryStream fixture recursively
dispatched between span/array reads. No XML exists, so it receives no passing-case
credit or reliable case count. Its seven new IDE0011 findings remain historical.
Only that test file was repaired: private exact MemoryStream composition and seven
brace bodies, with all assertions and case attributes preserved. R1 raw
passed/consumer/safe flags remain false; separate outer receipts prove safe return.
R2 raw consumerQualified=false remains. Root and peer accept scoped managed
integration, without whole-consumer acceptance.

Current evidence retains R1 portable/Windows Full builds with 313/293 warnings
and uses fresh R2 Tests Full with 642 warnings, all zero errors and no current
affected-file or changed-hunk findings. Historical R1 Tests Full with 649 warnings
is superseded. Three current source/PDB bindings cover 5,532 physical occurrences
and 13 required source occurrences. Normal deployment comprises 30 retained runtime
paths plus 13 fresh Tests paths. Both windows retired owners/readers/leases and
matching HOLDs normally, last at 22:54:26 UTC, without forced retirement. All other
226 inherited entries and README remain preserved; the staged diff is empty and
outside index entries are unchanged. The original 37 inherited modified compiled C# files include the now-owned P8 test; 36 other modified compiled
test files remain outside this scope. This is not clean-head Tests qualification.

The copy path retains one 81,920-byte buffer plus admitted directory/name/path
metadata and staging bookkeeping, without a full archive snapshot. Existing
alias/content checks can scan equal-length inputs; no total-memory, latency or
performance bound is claimed. Declared-owner fixtures test retry ordering, not
physical disk-close faults. Retained handles do not freeze in-place writes or
provide universal hardlink/TOCTOU protection. GUI, real corpus, native/GPU,
payload-decoder fidelity, whole-consumer and release remain open. The
[validation and cost record](validation/zodiac-retained-extraction-20261023.json)
retains exact source epochs and the raw crash. Earlier dated bytes stay unchanged.

## Current NDS discovery checkpoint - October 23

Runtime `67282c8d8a3d0765fddf1f4134d65585026b053b` adopts the existing source
metadata probe for loose SWAV/STRM/HWAS discovery. The public path facade retains
content-based labels and ordinary I/O diagnostics; the existing Audio scan worker
passes its token. Failed cursor retirement escapes normalization and remains
reachable through the existing scan owner before its source lifetime. No decoder,
player, output-publication policy or public signature changes. Recorded and clean
working Shared remain exact `8ff08964ca3803db2b8aff764122e804557354af`.

All 50 current distinct cases / 18 methods pass by composition: 47 unchanged R1
cases plus all three corrected R2 theory variants. The slice adds 16 cases /
seven methods. R1's 50 executions had 49 passes and one failure because the HWAS
virtual-length fixture retained a contradictory stored-length field. Only that
fixture was corrected; production validation and expected labels were preserved.
R2 ran three cases, giving 53 historical executions: 52 passes and the retained
old failure, including two previously passing variants run again. R1 retains raw
passed=false, consumerQualified=false and safeToRelease=false on its failure path;
its supervisor and activation independently prove normal safe return. R2 passes
while raw consumerQualified=false remains. Root accepts scoped managed integration.

Four Full builds execute: R1 portable/Tests/Windows with 313/644/293 warnings, then
R2 Tests with 644. All have zero errors and no affected-file or changed-range
findings. Current portable and Windows PE/PDB pairs come from R1; current Tests
comes from R2. Their three bindings verify 5,531 physical source occurrences.
The 43 current normal deployment paths comprise 30 retained runtime paths and
13 fresh Tests paths. All child processes, readers, leases and matching scheduling
markers return normally, last at 21:37:42 UTC, without forced retirement. The
original 227 outside entries and README/index are preserved. Tests compiles
37 inherited modified C# files: this qualifies its working-tree producer and
selected cases, never clean-head Tests Full or those unrelated changes.

Seekable discovery removes the complete encoded-file array, retaining a small
stream buffer, prefix and container-header work. The three synthetic layouts
observe 512-580 requested/read bytes and requests no larger than 512 bytes;
580 is not a universal bound and these do not bound operating-system prefetch.
Forward-only inputs can still require temporary storage proportional to encoded
extent. Header admission removes incidental array-size and unread-body I/O
coverage; it proves neither PCM/decode acceptance nor payload completeness.
GUI, native/GPU, real corpus, listening, performance/peak memory, wider fidelity
and release remain open. The [validation and cost record](validation/nds-audio-discovery-20261023.json)
keeps the exact source epochs and raw failures. Earlier dated sections remain unchanged.

## Current raw8 Shared adoption - October 23

The deliberate consumer target is exact Shared
`8ff08964ca3803db2b8aff764122e804557354af`, selected from the qualified raw8
RGBA/RGB24 runtime. The newer canonical Shared `9594ac43` is a different source
epoch and is excluded. All consumer Shared projects, imports and producer source
roots resolve inside NMT's clean pinned subtree. NMT runtime
`caa536d9e890b1adefb02f46b96376b20cbef0ec` records exact clean `8ff08964` as
both its recorded and working pin. Its two-path checkpoint contains only that
gitlink and ImageWriter's XML memory/workspace remarks; no application callable
source changed.

Three serial Release Full builds succeed: portable 847 warnings, Tests 644 and
Windows 499, all with zero errors. Portable and Windows rebuild their referenced
pinned graphs; Tests uses the fresh bound portable producers. All 35 existing
cases / 22 methods pass, with no new cases or reruns. Current PE/PDB binding
covers six portable producer pairs, one Tests pair and nine Windows pairs,
including 46 required source occurrences. The three app/test producers verify
1,978 / 1,429 / 2,123 physical source documents. Embedded catalogs and shader
bytes match their pinned sources; 43 normal copy-local counterparts include two
PRIs and three PNG notices. This is managed binding, not native shader execution.

The raw batch preserves passed=false, consumerQualified=false and
diagnosticReviewPending=true because the Windows source-range filter reports two
diagnostic rows. Portable and Tests have no changed-range rows. Independent and
root assessments accept only those exact S1244 comparisons: unit mask alpha and
an exact integer wrapping endpoint are conservative correctness checks; nearby
values must remain distinct. No source fix, suppression or rerun follows this
disposition. These additive assessments accept scoped managed integration and
leave the raw receipts unchanged. All seven build/binding/test phases exit
zero and close normally. The controller exits one for the review gate; supervisor
and activation preserve their raw false flags while confirming safe return,
empty cleanup failures, no timeout/kill, and matching HOLD removal at
20:33:18 UTC. See the [validation record](validation/raw8-shared-adoption-20261023.json).

The original 227 status entries remain outside the checkpoint. No inherited
modified runtime C#/XAML/HLSL input is in these app producers. Tests Full compiles
37 inherited modified C# files: this pass qualifies the working-tree test
producer and selected cases, never clean-head Tests Full or those unrelated
changes. All eight selected test files are Git-clean; four physical sources have
ordinary LF/CRLF differences.

The focused image cases exercise publication, validation, straight-alpha pixels,
RGB under zero alpha and RGB24 declaration. Compressed bytes and sizes may
change. The remarks explain that borrowed input, the complete encoded buffer
and returned PNG can overlap, with row/IDAT buffers and external compression
workspace additional. No speed, size-improvement or peak-memory claim follows.
Native/GPU, GUI, original-game corpus, wider fidelity, release and whole-consumer
acceptance remain open. Earlier dated sections retain their original pin and
evidence; WORKING-STATE remains the current ownership/action record.

## Current text-publication checkpoint - October 23

Canonical NMT main contains qualified runtime
8fc33865484ffff34f9e2a4e09b80b4b6be1e10f at unchanged recorded and working
Shared 4d4f00b4. The following document-only checkpoint adds no runtime changes.
N64 inspection JSON and the Infospace text manifest now use existing Shared
staging with explicit Move/overwrite, strict UTF-8 without BOM and bounded
encoding. Both source checks, stable resolved-parent selection and original
cancellation/errors remain. Failed cleanup keeps the exact output-before-stage
owner through the existing Texture or command boundary; the next command retries
before admitting input. Generic/path/external writers and game decoding are unchanged.

Current Release Full producers pass with portable 313, Tests 644 and Windows 293
warnings, zero errors and no current changed-hunk findings. Actual PE/PDB binding
covers 1,978 / 1,429 / 2,123 physical source documents and all 24 required
candidate/host occurrences. Both app assemblies embed the exact 48,744-byte catalog.
Normal copied products match retained producers; no Shared rebuild or manual copy.

All 34 distinct cases / 28 methods are supported by 32 unchanged R1 cases plus
the two current-source R2 theory variants; 17 cases / 11 methods are new to this
migration. R1 actually ran 34 cases and R2 ran two, for 36 case executions.
R1's Tests build had 645 warnings and one S6966 in the async test file read, so
its raw overall passed=false / exit 1 remains historical. Only that read was
changed to the awaited API with the test token. R2 rebuilt Tests, verified its
current PDB/deployed app pair and passed the affected theory's two variants.
Both batches' processes, readers, leases and matching HOLDs returned normally.
See the [qualification record](validation/text-publication-shared-20261023.json)
and [cost/review record](complexity/text-publication-shared-20261023.json).

This closes this bounded common-library adoption. Synchronous I/O blocking
remains; context-capture safety is not a responsiveness measurement. The slice
adds no GUI, playback, native-render, real-game, platform or release acceptance.
Consolidated acceptance, documented buffering and wider material/geometry/
animation/export fidelity remain separate. WORKING-STATE remains the current
action/ownership record; the dated sections below retain their original evidence.
Preserve README, 313 inherited status entries, exact pins, raw index and the four
staged SampleGenerator deletions.

## Prior Video status checkpoint - October 23

Canonical NMT main contains qualified runtime checkpoint
`5718b657901bce82ef3da2cb55f25db7811bee73` at unchanged exact recorded and
working Shared `4d4f00b424c1f79152168516f29eab363f6f5585`. The current
scoped change retains four complete Video status resource messages and their
original filename/count/raw-error arguments through the captured Shared workflow
authority. It follows `c2e9757c` (Texture scan status resources); source, picker,
decoder, cancellation, publication and retirement contracts are unchanged.

Two serial app-only Release Full builds pass: portable 313 warnings / zero
errors and Windows 293 warnings / zero errors. There are no changed-hunk
findings; five existing Windows diagnostics elsewhere in the Video file remain.
Actual PE/PDB correspondence verifies 1,978 portable and 2,123 Windows physical
source documents, and both assemblies embed the exact 48,744-byte catalog. All
four build/binding phase owners and drained outputs closed normally. Qualified
dependency producers were retained with `BuildProjectReferences=false`; this is
not a fresh recursive build or publish. No tests or GUI checks were run for this
presentation change. See the [Video qualification receipt](validation/video-status-localization-20261023.json)
and [cost/review record](complexity/video-status-localization-20261023.json).

Common source/workflow ownership, browser/images, media delivery and executable
operations are adopted. Native scenes/worlds/inspection are adopted where the
original source meets the qualified native contracts; unsupported material,
geometry, skin and animation behavior retains explicit compatibility paths.
The route table below separates these common owners from remaining application
adapters, fidelity exceptions and acceptance. The bounded route review found no
additional generic framework extraction required before unrelated migration can
advance; it does not close documented buffering or native capability gaps.

Earlier evidence retains its original source: the October 22 combined receipt
at `4f91cc84` / Shared `e98f885c` records 26 fresh GBA cases / 11 methods plus
455 source-matched retained cases /
224 methods (481 / 235 in aggregate, not a new current 481-case execution).
See the [combined qualification](validation/deck-jamdat-physical-audio-qualification-20261022.json).
The [native deck receipt](validation/thps3-deck-native-rest-20261022.json)
records one inspected production 384-square rest PNG (31,363 bytes; SHA-256
begins `8e2c7a79`), explicit offline deck row 0 / choice 0 and parser rest
geometry. It does not qualify runtime equipment, idle pose or gallery/cache
behavior. The owner withdrew the LOD task after the GBA platform clarification.

Consolidated GUI acceptance remains open, including centered waveform/seek,
source replacement, picker/dispatcher shutdown, cancellation, cache, keyboard,
locale/theme/DPI and real-game playback. The latest mono waveform GUI attempt
did not reach `Audio.Files` and produced zero screenshots/checks; it adds no
centering or seek acceptance. Wider native rendering, animation/export fidelity,
format buffering, quality/licensing, platforms/published binaries and full
M1-M6/TB1-TB6/release qualification remain open. Earlier LZSS-buffering wording
is superseded by bounded physical/nested PAK/PAB preparation; intentional
byte-array compatibility fallbacks remain. This is a common-workflow
handoff, not a declaration that NMT is complete.

The canonical [WORKING-STATE](../../Multitool.Shared/WORKING-STATE.md) and central
component matrix remain the sole current action and ownership record. Dated
checkpoints below retain their original evidence limits. Preserve inherited
work, README, exact pins and the four staged SampleGenerator deletions.

October 18 GFC checkpoint: physical and nested GFC readers now parse a borrowed
stream after bounded complete-extent/EOF validation, sharing existing strict
field/chain rules. Nested companions use existing owned captures and retire
before publication, retaining exact occurrence selection and retry ordering.
No Shared runtime/API, pin, CLI or chunk-codec change. Exact clean `9dc5490d`
remains. All 92 synthetic cases pass (49 new), plus three existing real-cart
opening cases; zero skips/failures. Full portable/tests and Windows builds pass
with 625/293 existing warnings, zero errors and no changed-file findings.
All 17 source/PDB occurrences and test deployment match. Initial test-only
analyzer findings and the mixed-case diagnostic-filter correction are retained.
See [GFC scope](gfc-source-streaming-20261018.md).

At that October 18 checkpoint, runtime, project, dependency-lock and Shared-pin
status was clean. Its 310 grouped inherited changes were research/tests/goldens/
tools/documentation, hooks and release/license work, not uncommitted migration runtime. The existing
October 16 reconciliation already established this; preserve those changes and
four staged deletions separately. They do not block unrelated consumer adoption.
Remaining format buffering, GUI, full reconstruction, richer fidelity, platforms
and releases stay open. Consolidated application acceptance remains required.


October 18 archived DSP checkpoint: extensionless archive discovery now validates
one owned readable cursor and retains typed metadata for row format/duration.
The unambiguous DSP path avoids repeated full-payload reads; FSB3 priority,
non-DSP fallback and existing conversion behavior remain. Cancellation and failed
cursor retirement reach the existing scan owner. Exact clean Shared `9dc5490d`
remains unchanged.

All 92 affected cases pass, 27 new, with no skips. Full portable/tests and Windows
builds pass (625/293 warnings, zero errors, no changed-file findings); all 25
source/PDB occurrences and test deployment match. Six windowless checks against
the actual Windows scanner/row code pass. Initial 91/92 failure was a new empty
fixture that could not reach its configured read fault; only that fixture gained
one byte before the passing run. Runtime code and assertions stayed unchanged.
GUI, real-archive corpus, asynchronous replacement/publication, platforms and
release gates remain open. See [DSP source scope](dsp-source-probing-20261018.md).


October 18 native rest/VAG checkpoint: eligible prepared THPS3 rider rest models
now use the real Shared native thumbnail pipeline. Headered VAGp audition uses
bounded original encoded staging and an owning application decoder through
Shared playback, avoiding complete WAV preparation for supported inputs.
Windows codecs and optional FFmpeg remain first; unsupported profiles retain
the existing WAV fallback. Exact clean Shared `9dc5490d` remains.

All 77 affected cases pass, 59 new, with zero skips/failures. Full portable/tests
and Windows builds pass with 625/293 warnings, zero errors and no changed-file
findings; 31 source/PDB occurrences and test deployment match. Two real production
rest captures exposed and verified the source-front correction, with complete
ordered retirement. The final camera repair changed Windows thumbnail code
only; unchanged portable/test sources and payloads retain their passing result.
Actual before/after images are in canonical Shared
`TestOutput/nmt-native-browser-audio-20261018/visual-review.html`.

Native listening/transport, GUI, waveform publication, replacement/cancellation
races, cache invalidation, full actor portraits, corpus/platform/release gates
remain open. See [rest-thumbnail scope](gba-thps3-native-rest-thumbnails-20261018.md)
and [VAG playback scope](vagp-native-playback-20261018.md).


October 18 THPS3 native morph checkpoint: the existing GBA adapter now sends the
prepared textured rider and complete clip directly to Shared's native presenter.
Full tests/Windows builds pass (625/293 warnings, zero errors); all 18 affected
cases pass, eight new. Six source/PDB occurrences and test deployment match.
Three actual fixed-camera native captures from real clip 13 are visually
inspected. Existing assumed 60 Hz linear timing is explicitly retained; runtime
outfits, engine comparison, interactive/archive lifecycle and exported-file
fidelity remain separate. Exact clean Shared `9dc5490d` remains. See
[scope](gba-thps3-native-morph-20261018.md).


October 18 SPU streaming checkpoint: the main checkout now uses bounded source
conversion for extensionless SPU and bounded stream stereo detection. Exact
clean Shared `9dc5490d` remains. All 159 affected cases pass, including 45 new,
with zero skips or failures. Final Full test/Windows builds report 625/293
warnings and zero errors, with no changed-file findings; two initial test-only
CA1861 findings are repaired. Twenty-five source/PE/PDB occurrences and actual
test deployment match. The detector reads a 4.7 MB prefix with 130,120 managed
calling-thread bytes. Original source/staging and protected hashes remain.
Native GUI/listening, broader archives/corpus, platforms and release remain open.
See [scope](spu-source-streaming-20261017.md).


October 17 legacy AT3/texture language checkpoint: source-based legacy RIFF
metadata no longer requires a complete encoded array; the existing stream reader,
admission, staging, decoder and ownership policies remain. Texture list statuses,
badges and tooltips now follow the existing live catalog without replacing rows,
checks, artwork or source owners. Final Full portable/tests 934 warnings and
Windows 293 warnings, zero errors; all 36 affected cases pass, 11 new, zero skips. Seven actual
source/PE/PDB occurrences and test deployment match; exact clean Shared `9dc5490d`
is retained. Interactive language/preview retention, real-codec/archive/listening,
platform and release acceptance remain open. See
[scope](at3-legacy-source-and-texture-language-20261017.md).


October 17 AT3 duration checkpoint: the Audio metadata worker now uses the
existing observed source owner and stream RIFF reader without a complete encoded
array. Final Full tests/Windows builds625/293warnings,0errors;39affected passes,
18new,0skips;six actual source/PE/PDB bindings and test deployment match. Exact
clean Shared9dc5490d retained. Physical AT3 conversion, byte APIs and CLI remain.
Native GUI, corpus and wider acceptance stay open. See [scope](at3-duration-source-20261017.md).


October 17 loose Bink audition checkpoint: DEE/SMO no longer require complete
encoded arrays before the existing physical decoder. Full Windows293warnings/0errors,
actual source/PE/PDB correspondence and all6windowless public-caller rejection/cancel
checks pass. Exact clean Shared9dc5490d remains; CLI/AT3 unchanged. Valid codec,
listening, GUI and wider acceptance stay open. See [scope](loose-bink-preview-20261017.md).


## Current Nintendo DS source checkpoint (October 17)

SWAV, STRM and HWAS batch conversion, audition and deferred duration now use
the existing source owners. The CLI disambiguated-name branch uses the same
bounded decoder. The internal metadata wrapper reuses existing header readers
and retains byte-probe metadata without conversion-only PCM limits. No Shared
pin, codec or CLI contract changes. Previously these callers loaded complete
encoded payloads and could select the complete-PCM byte path.

All 142 affected cases pass, including 38 new cases. Final Full portable/tests
and Windows builds have 625 and 293 warnings, zero errors and no introduced
changed-file diagnostics. Fourteen actual source/PE/PDB occurrences and test
deployment match. All 16 windowless checks of the actual Windows batch/preview
methods pass with exact PCM WAVs, names, short/forward reads, source borrowing,
cursor retirement, malformed input and cancellation.

The warmed synchronous CLI caller allocates 172,840 managed bytes while converting
1 MiB encoded HWAS into 4 MiB PCM. This is an executing-thread allocation check,
not peak process memory or an independently measured historical comparison.
Forward-only inputs still use bounded disk snapshots; legacy byte APIs and
custom ReadBytes-only source fallbacks remain. Deferred UI publication, listening,
real archives/BrowserSession, platforms, publishing and full migration acceptance
remain open. See [implementation and limits](nds-audio-source-routing-20261017.md)
and the canonical active-work record. No GUI was opened.

## Current Ogg source-input checkpoint (October 17)

NMT consumes exact Shared `9dc5490df1f82923ed7563bda6a2322c495c5a4c`.
Ogg/Vorbis discovery reads its original cursor directly; conversion and converted
audition use existing bounded staging and retirement, closing the source before
decoding. The duplicate page/packet validator and checksum now delegate to
Shared. The original 64 MiB admission, format precedence, prepared-byte priority,
Windows-first playback, output planning and failure behavior remain.

All 220 distinct affected cases qualify, including 30 new cases and three real
codec checks. The identified N-Gage Ogg source route and the existing Ogg/AMR byte
routes match their PCM goldens. Three maintained source-contract checks now follow
the common operation registry and streaming PMF interfaces. Final Release/Full
portable-tests and Windows builds pass with 625/503 warnings, zero errors and no
changed-file findings. Nineteen PE/PDB source occurrences and actual test/Windows
Shared deployments match the frozen candidate. Existing diagnostic debt remains.

GUI/listening, other codecs and corpora, clean recursive/post-commit builds,
publishes, Linux/macOS execution and full migration/release acceptance remain
open. Canonical evidence: `Multitool.Shared/docs/validation/nmt-ogg-streaming-20261017.json`.

## MP3 source-input checkpoint (October 17)

MP3 discovery, conversion and converted audition use the existing Shared input
owners without a required encoded array. Discovery inspects its original cursor
once; forward-only input replays its six-byte discriminator into a Shared
seekable snapshot. Conversion stages only the strictly admitted MPEG range and
closes the source before decoding. The existing THDJ leading-fragment/zero-tail
recovery, exact omission notice, 64 MiB admission, prepared-byte priority and
Windows-first native playback policy remain. The strict MPEG parser is reused;
frame interiors are not newly validated or decoded by metadata inspection.

All 101 affected cases qualify: 99 unchanged case bodies from the first run and
two corrected extent cases. All 33 new cases pass. The initial fixture supplied
real sparse zero bytes instead of EOF; its explicit actual extent was corrected
without weakening assertions. Production source was unchanged for that rerun.
Final Full normal-reference portable/test and Windows builds pass with
934/625/293 warnings, zero errors and no new scoped findings. The two existing
strict-parser equality warnings remain unchanged. Eighteen PE/PDB source
bindings and the actual test deployment match the frozen candidate.

The exact clean Shared pin remains `b26448c2`. Forward preparation uses O(input)
temporary disk up to the existing practical encoded-byte ceiling before the
format limit is checked. Non-MP3 compatibility probes and ReadBytes-only sources
retain their buffering. Native interaction/listening, installed codecs, real
mobile corpus, platform and release gates remain open. See the scoped receipt
at `Multitool.Shared/docs/validation/nmt-mp3-streaming-20261017.json`.
The complete M1-M6/TB1-TB6 program remains active.


## Previous AMR source-input checkpoint (October 17)

GUI conversion/audition and the portable audio operation stage AMR through the
existing Shared process-input owner without a required encoded array. CLI and
GUI discovery reuse a bounded NB/WB scanner, including renamed archive entries,
and retain metadata instead of reopening the complete payload. Existing byte
APIs, codec deadline, output publication, errors and caller-owned leases remain.
Source closure must succeed before decoding; conversion revalidates its private
input independently of cached display metadata.

All 68 affected cases qualify: 64 unchanged case bodies retained from the first
run plus four corrected seekable/short-read fixture cases. All 24 new cases pass;
the initial two fixture failures remain recorded. Full locked portable, final test
and Windows builds have 934/625/293 warnings, zero errors and no changed-source
findings. Fifteen PE/PDB source bindings and test deployment match. Shared remains
at the exact clean `b26448c2` pin. This is implementation/integration evidence;
native playback/listening, GUI interaction and platform/release gates remain open.

The original 64 MiB format admission remains; its boundary was source-reviewed,
not newly exercised. Private input capture retains the previous practical byte
extent ceiling and O(input-size) temporary disk. Other mobile formats and custom
ReadBytes-only sources retain their existing allocation limits. See the
[scoped receipt](../../Multitool.Shared/docs/validation/nmt-amr-streaming-20261017.json)
and canonical active-work record. The full six-milestone program remains active.


## Current THPS2 GBA regional-map checkpoint - October 17

Source `9a7380a87e3677c602ae26f630a396c4986ad647` retains exact clean Shared
`7bd758a7c162f33635793db74dd2b426aca2ec45`. THPS2 GBA art now supplies requested
regions to the same Shared map producer adopted for GBC. It preserves the
original two-plane painter order, zero-index rules, opaque backdrop and
transparent edge padding. Only bounded palette/metatile/map metadata is cached;
no complete RGBA surface is prepared for tiled previews. The existing full-image
methods remain unchanged. THPS3/later games, collision and overlays retain their
existing rendering paths.

All 14 focused cases pass: 13 synthetic cases and original Hangar art at
2064x1344, including regional edges and the actual Shared tile bridge. Invalid
rectangles, malformed metadata, cancellation and malformed record-offset
arithmetic are covered. These establish parity with the existing reader, not an
independent engine-fidelity result. The original LZ77 helper remains bounded to
one MiB per decode and does not cancel internally; checks surround each call.

Final Full portable/test/Windows builds: 313/625/290 warnings, zero errors/no new
scoped findings. All ten source/PDB bindings and 18 deployment pairs match.
The initial source passed 14 cases but had four validation-style findings and
one synchronous fixture-read finding. Equivalent overflow helpers and async
fixture reading repaired them; that earlier result stays separate. The qualified
GBC cohort was not repeated. Original 310 status records/staging and 26 protected
paths remain.

Receipt: `Multitool.Shared/docs/validation/nmt-gba-map-regions-20261017.json`.
Actual native panning/source replacement, wider GBA families, platform and release
readiness remain open. No GUI was launched. Next investigation is actual static
PSX native admission; packet-color, display-domain modulation, visibility,
animation and unsupported materials must retain fallback until represented.
The full M1-M6/TB1-TB6 program remains active.

## Previous GBC regional-map checkpoint - October 17

Source `e4d117480b942d3d3b65355f714321798f4d6ab5` adopts exact clean Shared
`7bd758a7c162f33635793db74dd2b426aca2ec45`. THPS1/2/3 GBC art previews now
render requested cells directly into Shared's pooled 256x256 map tiles. Shared
owns scheduling integration, buffer transfer, cancellation and retirement; NMT
supplies original tile-bank, signed-addressing, palette and flip rules. Full-image
exports remain available. THPS3 diagnostics retain their full-image fallback.

Each producer captures the original source lifetime. Map replacement stops and
drains producers before releasing the encompassing source lease. Layer identity,
original pixel bounds, selection and per-layer view state are preserved; art,
diagnostics and 3D coordinates are not inferred to align.

All 28 focused cases pass: 13 literal pixel cases, three existing graphics cases,
three real-game saved-golden comparisons and nine existing map-adapter cases.
The Shared producer separately passes seven ownership/packing/cancellation tests.
Final portable/Windows builds pass with 313/504 warnings and zero errors/no new
scoped findings. The unchanged test sources compiled with Full analyzers at 625
warnings, then refreshed against the corrected application at four dependency
warnings; this incremental count does not clear diagnostic debt. The private
layer helper's unused argument was repaired before any NMT test ran. All 26
source/PDB bindings and 18 actual producer/deployment pairs match.

Original 310 status records, staging and 26 protected files remain. Receipt:
`Multitool.Shared/docs/validation/nmt-gbc-map-tiles-20261017.json`.
Actual native pan/zoom, rapid layer/source replacement and platform/release
acceptance remain open. No GUI was launched. Next implementation is THPS2 GBA
regional art through the same producer; its 14-case candidate is patch-only.
The full M1-M6/TB1-TB6 program remains active.

## Previous native GBA morph checkpoint - October 17

Source `c377c66055c7bcb550ed88a023d9e5bb83e3cb3d` retains exact clean Shared
`10a768a0f41df9dbbcfa921a6012a9b0adb0acd1`. Selecting one complete THPS2 GBA
skater clip now prepares its original document once and sends its geometry,
colors, morph targets and keys directly to the shared native viewer. Native
autoplay uses the existing playback clock after current-source/activity admission.
The original document remains available for lazy compatibility fallback; other
families and unsupported declarations retain their existing paths. No parser,
exporter, dependency, Shared contract or pin changed.

All nine focused cases pass: eight synthetic and one real Spider-Man/Kickflip
clip. Full portable/test/Windows builds: 313/625/290 warnings, zero errors/no
introduced findings. Nine source/PDB bindings and 24 deployments match. One
fixture-only nested ternary was corrected after the initial 626-warning test
compile; no tests had run, and the portable build was retained without replay.

Actual windowless native capture passes for source keys 0/9/17 at
0/0.15/0.283333 seconds: 234 triangles, all 18 targets/keys and one fixed
orthographic camera. Three distinct 384x384 images total 18,642 bytes; source
and native cleanup complete without errors. The capture encoded no GLB and
opened no GUI. It establishes sampled native morph rendering, not interactive
transport, independent game fidelity or a verified engine clock. The existing
60 Hz/linear preview policy remains explicitly assumed.

Local visual gallery:
`Multitool.Shared/TestOutput/nmt-gba-native-animation-20261017/visual-probe/results/index.html`.
Receipt: `Multitool.Shared/docs/validation/nmt-gba-native-animation-20261017.json`.
Original 310 status records/staging and 26 protected paths remain. Raw ROMs
nested inside other archives retain the pre-existing discovery limitation;
already-carved archive entries and loose records have stable source identities.

Next: bounded GBC 2D map production through Shared's existing pooled tile
contracts. Pixel decoding preparation is patch-only; no application change or
tile adoption is claimed yet. Actual native controls/source replacement,
other scene families, platform/quality/licensing/release and full M1-M6/TB1-TB6
remain open. Foundation GUI remains stopped; no WSL, backup, clone, payload copy
or public operation occurred.

## Previous encoded-bank operation checkpoint - October 17

Source `a8befda4a190de3f88d87a39e391743237464774` retains exact clean Shared
`10a768a0f41df9dbbcfa921a6012a9b0adb0acd1`. FSB3/THAW XMA whole and selected
conversion now execute registered handlers. Selected GUI previews consume the
helper's internal returned path, retaining sanitized names and physical/source
stem differences. Prepared bytes take precedence; THAW retains original DAT
identity. Public result fields, CLI defaults, codec behavior and input ownership
remain. Capabilities report FFmpeg and the applicable DAT requirement.

All 16 focused checks pass: ten synthetic, two real selected streams and four
capability cases. Proving Ground FSB ordinal 686 and THAW ordinal 14 match the
existing single-sample helper WAVs byte for byte, with original read-only input
handles. Both returned paths and the unchanged five-field public schema pass.
Full portable/test/Windows builds: 313/625/290 warnings, zero errors/no introduced
findings. Twenty source/PDB bindings, two catalogs and 24 deployments match.
One redundant null-forgiving test operator was corrected after the initial
626-warning test compile; the passed portable build was retained, with no replay.

Original 310 status records/staging and 26 protected files remain.
Receipt: `Multitool.Shared/docs/validation/nmt-fsb-xma-operations-20261017.json`.
Native playback/workflow interaction, platform and broader quality gates stay open.
Next component: direct GBA morph animation through the existing Shared native
scene path; source-complete preparation is being drafted without changing Shared
contracts. DFF/native material limitations remain explicit. Full M1-M6/TB1-TB6
continues; no GUI, WSL, backup, clone, payload copy or public operation occurred.

## Previous selected-XA operation checkpoint - October 17

Source `f5d8c7a3b7035f604c7c549675955f57edd2e190` retains exact clean Shared
`10a768a0f41df9dbbcfa921a6012a9b0adb0acd1`. Selected XA previews now execute
`audio.convert.xa` using native channel numbers, without ordinal remapping or byte
wrapping. Source and prepared-byte helpers retain their distinct cancellation,
output and retirement behavior, including completed output retained after a late
source-close failure. Whole-file CLI defaults and the VAB/KAT/cue paths remain.

All 16 focused checks pass, 13 new. They cover exact compatibility output for
channels 2/5/7, invalid/missing channels, prepared precedence, cancellation,
interrupted reads, retained cleanup and whole-file/CLI behavior. Full portable
application/test/Windows builds pass with 313/625/290 warnings, zero errors/no
introduced findings. Twelve source/PDB bindings, two unchanged catalogs and 24
deployments match. This validates orchestration; XA decoding was unchanged.
Actual native playback/replacement/close interaction remains open.

Original 310 status records/staging and 26 protected files remain.
Receipt: `Multitool.Shared/docs/validation/nmt-selected-xa-20261017.json`.
Next: registered selected/whole FSB3 and THAW XMA conversion, returning actual
helper-generated paths and reporting FFmpeg/DAT requirements. Six production
changes are prepared as an unapplied patch; focused tests are being prepared.
Full M1-M6/TB1-TB6 and broader platform/fidelity/domain/quality/release stays active.

## Previous selected-bank operation checkpoint - October 17

Source `5874b6b6279f07bdee6ed7afeba6bedc826840cf` retains exact clean Shared
`10a768a0f41df9dbbcfa921a6012a9b0adb0acd1`. Raw selected VAB/KAT previews now
execute `audio.convert.vab` / `audio.convert.kat`. The nullable request selector
retains sparse one-based VAB IDs, zero-based KAT IDs, Auto/explicit VAB rates,
KAT authored rates, flat output names and prepared-payload precedence. Invalid or
empty selections never fall back to whole-bank export. Cue paths, parent preview
early returns, whole-bank CLI defaults and source ownership remain intact.

All 18 selected checks pass, 13 new. Full portable application/test/Windows builds
pass with 313/625/290 warnings, zero errors/no introduced findings. Fourteen
source/PDB bindings, two unchanged catalogs and 24 deployments match. The GUI
adapter remains on the existing background preview worker; no controls changed.
Actual native preview/replacement/close interaction remains open.

Original 310 status records/staging and 26 protected files are preserved.
Receipt: `Multitool.Shared/docs/validation/nmt-selected-bank-20261017.json`.
Next: selected XA channels through the same registered-operation route, preserving
native channel numbers and distinct source/output failure behavior. Its patches
were prepared while this candidate compiled; they have not yet been applied.
Full M1-M6/TB1-TB6, platform/domain/fidelity/quality/licensing/release remains open.

## Previous score CLI operation checkpoint - October 17

Source `a2c554450f4754ff6151730cc40ce038ce2e6c91` retains exact clean Shared
`10a768a0f41df9dbbcfa921a6012a9b0adb0acd1`. Dedicated `smaf-render` and
`midi-render` commands now use registered audio operations. Nullable MIDI sequence
selection preserves the original option and sequence-specific output stem. The
previous fallback-only MIDI path now has an executable `audio.convert.midi`
registration with explicit FluidSynth-library and SoundFont requirements.
Command options, defaults, names, metadata, messages and exit behavior remain.

All 17 selected cases pass, including seven new cases. They cover actual SMAF
operation/CLI output against the retained analytic PCM reference, MIDI sequence
selection, protected outputs, cancellation and capability reporting. Full portable
application/test/Windows builds pass with 313/625/290 warnings, zero errors and no
introduced findings. Eighteen source/PDB bindings, two catalogs and 24 deployment
pairs match. The initial 13-case run exposed the missing MIDI registration:
eight passed and five failed. Those outcomes remain; the tests were kept while
the registration was repaired. Existing diagnostic debt remains open.

The original 310 status records, staging and 26 protected files are preserved.
Native MIDI output/listening remains unrun because the explicit library and bank
are absent. No GUI, WSL, dependency/pin change or public operation occurred.
Receipt: `Multitool.Shared/docs/validation/nmt-score-cli-20261017.json`.
Next: selected raw VAB/KAT previews through their existing registered operations;
retain cue handling and whole-bank defaults. Full M1-M6/TB1-TB6 remains active.

## Previous bounded GAX operation checkpoint - October 17

Source `27975df326b7e3a0e2b04e7506006ed326b77453` deliberately adopts exact clean Shared
`10a768a0f41df9dbbcfa921a6012a9b0adb0acd1`. GUI catalog export/selected
preview and `gba-music`/`gba-audio` now invoke `audio.convert.gax`. Reused
engine-frame and 4096-word sample windows feed Shared's exact PCM16 WAVE writer.
Collecting APIs remain compatible; production no longer collects whole-song PCM.
Prepared discovery metadata prevents CLI rescans and preserves compact inputs,
explicit sample rates, original names, counts, console text and exits. Staged
publication/alias protection and mid-render cancellation are deliberate repairs.

All 38 selected cases pass, including 16 new GAX cases, 14 existing cross-game
theory cases and one existing actual GLB operation. The retained independent title
reference remains 18157 Hz, 563312 words and its exact PCM hash. Final Full
portable application/test/normal-reference Windows builds pass: 313/625/504
warnings, zero errors and no changed-file findings. Thirty-three source/PDB
bindings, two catalogs and 24 deployments match. The pin's existing D2 repair
is adopted explicitly; 21 scoped warning identities match its qualified receipt.

Original 310 status entries/staging and 26 protected paths remain. Six logs are
retained with verified lossless readback in 88,514 bytes. Initial analyzer findings,
the expected-count mistake and portable/Windows source-checker correction remain
recorded; tests were executed once. No GUI, WSL, routine backup/clone, payload
copy or public operation. Receipt:
`Multitool.Shared/docs/validation/nmt-gax-streaming-20261017.json`.

Next implementation: route the dedicated SMAF CLI through its existing operation;
then preserve MIDI sequence selection while doing the same. Neither next source
is claimed or edited. GUI/listening, complete GAX 2/3 fidelity, platform publishes,
domain work, quality/licensing/release and full M1-M6/TB1-TB6 remain open.

## Previous Xbox texture operation checkpoint - October 17

Source `d785ebcbaf9b1c4267c15f11ef1ba26f86876792` retains exact clean Shared
`9ab174108958c8d8df2e62892100dc0f110777af`. The Xbox texture CLI now invokes
`texture.extract.xbx-family`. Application-owned interpretation preserves strict
Aspyr/Xenon/PS3/DAT names, physical-file reader fallbacks and VRAM lookup, planned
stems, exact PNG writers, counters, parser messages and thrown output failures.
Empty parsed inputs still succeed; nonempty zero-decoded inputs fail. Existing
GUI detected formats, CLI arguments/defaults, cancellation boundary and output
conventions remain unchanged. There is no new source owner, reader or exporter.

All 61 selected synthetic cases pass, including 18 new cases. Full portable/test/
Windows builds pass with 313/625/290 warnings, zero errors/no changed-file findings.
Eighteen source/PDB bindings, two embedded catalogs and 24 deployments match.
The original 310 status entries, staged changes and 26 protected paths remain.
Five logs are retained losslessly in 45,312 bytes, including the rejected initial
missing-import compile. No GUI, WSL, backup, clone, payload copy or public operation.
Receipt: `Multitool.Shared/docs/validation/nmt-xbox-texture-operation-20261017.json`.

Shared source `10a768a0f41df9dbbcfa921a6012a9b0adb0acd1` separately qualifies an
exact PCM16 block writer (23 passes, 16 new). NMT has not adopted that pin/API.
Next: bounded GAX synthesis and GUI/CLI operation integration through this writer,
keeping the existing engine math, natural ending, frame cap and ring-out. Preserve
the independent THPS2 reference rate, PCM count and hash. No NMT GAX source has
been claimed or edited. Native GUI/platform/domain/fidelity/quality/licensing/
release acceptance and all M1-M6/TB1-TB6 obligations remain open.

## Previous executable extraction and PNG staging checkpoint - October 16

Source `18f3ac4569d435c4055b9bc45b7d8db43f532a7c` retains exact clean Shared
`9ab174108958c8d8df2e62892100dc0f110777af`. PAK, Disc and NextGen texture
requests now execute through their existing typed registrations. The exact
handlers, sources, companions, progress, results and cancellation remain.
Capabilities keep existing fields/platforms and list only invariant dependencies;
source-specific PAB/MPK, track/Wii-key and PS3 VRAM requirements stay reader-owned.
Three localized captions describe those conditions. Registration opens no source.

Single-layer GBC PNG export writes its live image directly into the existing
transaction stage, removing the application MemoryStream and encoded copy.
The strict 32 MiB publication bound, source alias checks and noncancelable encoder
remain. Post-render cancellation can avoid encoding; write/bound failure may leave
an empty parent directory. The publication bound is not a temporary-disk or
ImageSharp-workspace cap. Batch preparation/publication ordering is unchanged.

All 52 selected cases pass, no skips/failures: 51 synthetic cases (13 new) plus
one existing real GBC PNG/source-protection case, in 10s232ms. Full portable/test/
Windows builds pass with 313/625/290 existing warnings, zero errors and no changed-
file findings. Thirteen source/PDB bindings, both embedded catalogs and 24 deployed
files match. Original 310 status entries, staging and 26 protected paths remain.
Four terminal logs are compressed losslessly from966,384 to34,173bytes. No full
45-case PNG cohort repeat, dependency/pin/Shared runtime change, GUI, WSL, backup,
clone, payload copy or public operation. Receipt:
`Multitool.Shared/docs/validation/nmt-conditional-operations-20261016.json`.

The Xbox CLI follow-up is now qualified by the source-bound checkpoint above;
its original strict-name/fallback/I/O/stem/diagnostic/zero-output rules remain.
These earlier 52 cases are not a second execution of the current 61-case cohort.
Broader acceptance remains open.

## PNG processing checkpoint - October 16

Source `217dd8139c31a6d7c2c2476e537a5eb040fd3e90` keeps exact clean Shared
`9ab174108958c8d8df2e62892100dc0f110777af`. All 31 direct PNG encodes in
21 Core/CLI files now delegate the complete borrowed image and original
stream/path to Shared. Native pixel types, frames, metadata, alpha, encoder
policy, output limits, batch planning and source ownership remain. Explicit
`CancellationToken.None` preserves the existing noncancelable encode boundary.
The three Xbox wrapper calls already delegate to Shared and remain unchanged.

All 45 selected synthetic/cartridge cases pass, no failures/skips. This includes
the complete 3,392-frame THPS3 export; the cohort took 13m47s and is not a routine
check for unrelated changes. Full portable/test/Windows builds pass with
313/625/290 existing warnings, zero errors and no introduced findings. The
43 touched-file findings in each application build match the prior diagnostics
on unchanged lines/code/column/message. There are 64 source/PDB bindings and
24 matching deployed files. An initial cancellation-warning candidate was
corrected before execution; an interrupted test build resumed without repeating
the completed portable build. Six logs were compressed losslessly to45,662bytes.
Original 310 inherited status entries, staged index and 26 protected README/lock
paths remain. No Shared runtime/dependency/pin, GUI or other-consumer change.

Receipt: `Multitool.Shared/docs/validation/nmt-shared-png-20261016.json`.
Pfim BGR/BGRA branches and the texture-oracle writer lack direct route coverage
in this selected cohort. GUI/platform/clean-checkout/quality/licensing and full
M1-M6/TB1-TB6 acceptance remain open.

That seven-file registration candidate and single-layer GBC buffer removal are
now committed and qualified by the current checkpoint above. The separate Xbox
CLI reader policy remains unfinished. The full PNG cohort retains its original
source scope and is not repeated for unrelated changes.

## Media preparation ownership checkpoint - October 16

Source `d127011e3ea16c8a5c5bbd998fe8ba6189b20cf5` keeps exact clean Shared
`9ab174108958c8d8df2e62892100dc0f110777af`. Audio preview, video metadata and
video preview now use Shared owning retained admission. Video still owns its
fallible pre-admission cancellation/playback/early-return cleanup; independent
staging/native-failure roots remain. Later shutdown freshly drains late rejected
inputs before existing explicit retry. Source/generation/autoplay/clock/codec,
native-player and metadata publication behavior remain.

Full Windows application compilation passes with 290 warnings, zero errors and
no introduced finding. The strict runner stopped for review after compilation:
all six touched-file findings exactly match the preceding build on unchanged
source lines, diagnostic code, column and message. They remain quality debt; no
suppression or passing-build repeat occurred. Three source/PDB bindings match,
and 32 qualified portable/test/Shared payloads are unchanged. No portable code
changed or tests were rerun. The earlier 48 cases retain their recorded scope.
Original 310 changes, staging and 26 protected README/lock paths remain. The one
terminal log is compressed losslessly. Native interaction remains unverified.
Receipt: `Multitool.Shared/docs/validation/nmt-media-owned-admission-20261016.json`.

All four NMT retained preparation callers with owned inputs now use owning
admission; Hash/Scripts calls without inputs retain their existing contract.
The later live reconciliation found no missing uncommitted application runtime:
the 310 inherited entries are research/tests/goldens/documentation/hooks/release/
licensing. Preserve those separately. Current implementation work is above. Native/platform/fidelity/domain/quality/licensing/release
acceptance and the full M1-M6/TB1-TB6 program remain open.

## Retained preview input cleanup checkpoint - October 16

Source `e079879ec8a000946724f6f092bcf71736b9996e` records exact clean Shared
`9ab174108958c8d8df2e62892100dc0f110777af`. Existing native presenter, PNG capture
and thumbnail paths now consume the qualified Shared input-cleanup implementation.
Models/Levels delegate failed source-root retention to Shared. Actual native and
worker drainage still gates release; admitted independent roots are all visited
even if a sibling fails. Earlier failed cleanup is snapshotted before first
release attempts on current roots, preserving explicit retry and dependency order.
Textures uses Shared owning retained admission instead of a separate rejected-input
list. Later shutdown freshly drains late rejected cleanup, waits existing channel
work, retries and reports actual pending ownership. Selection, mip/frame/channel,
camera, compatibility and source-generation behavior remain.

All 48 affected cases pass: 18 PVR streaming/ownership (three new), 12 original
source-lifetime and 18 native PNG capture-plan cases. Full portable/test/Windows
builds report 847/625/504 warnings, zero errors/no changed-file findings. Ten
affected source/PDB bindings and 18 deployed files match the reviewed source.
Scoped post-build review finds no introduced actionable issue. These checks do
not establish actual native failure/replace/close/retry behavior or full migration.
The original 310 changes, staging and 26 protected README/lock paths remain.
Four terminal logs were compressed losslessly; no backup, payload copy, GUI or
WSL was started. Receipt:
`Multitool.Shared/docs/validation/nmt-preview-owned-cleanup-20261016.json`.

## Direct PSMF codec composition checkpoint - October 16

Source `6bbb5b279edd25ec1e3f9f8ca6488213e76671ae` retains unchanged exact clean
Shared `5ee33b3c75dbb259618e2bdeb0fb3ad20bc92429`. The actual window registry now
includes the PSMF application codec after Windows/optional FFmpeg admission.
Original H.264 and private ATRAC3+ are combined through Shared's owning decoder,
session and native playback bridge. Audio maps pointer-selected source PTS onto
complete PCM frames; whole-wrap epoch alignment preserves lead-in and gaps.
Seeks reset/replay the coded prefix with fixed storage. There is no new player,
frame timer, complete-video transcode, inferred delay, sample trim or mute.

All 201 affected cases pass, including 84 new cases and the compact unchanged
movie's real H.264/ATRAC and repeatable PCM replay. Four explicit corpus cases
remain unrun. Full portable/tests/Windows builds have 313/625/290 warnings,
zero errors and no changed-file findings. Fourteen source/PDB bindings and two
actual test deployments match; the scoped post-build review found no actionable
introduced issue. Initial nullable/conditional and test-only analyzer findings
were fixed before acceptance, with no passing production build repeated for the
test-only correction. Original 310 status entries and staging remain preserved.

Native audible synchronization, pause/seek, replacement and shutdown remain
open while Foundation GUI access is stopped. These portable/compiled-consumer
results do not prove complete PSMF game/hardware parity, a full suite, release
readiness or completed NMT migration. [Detailed contract](formats/psmf-playback.md).
Receipt: `Multitool.Shared/docs/validation/nmt-psmf-playback-20261016.json`.


## Previous owned PSMF audio preparation - October 16

Source `1d9117a2fc5c61b783e474e110a5b8a799ade8e2` retains unchanged exact clean
Shared `5ee33b3c75dbb259618e2bdeb0fb3ad20bc92429`. Physical, prepared-byte and
borrowed-stream conversion now use the same owning compressed OMA preparation.
The actual bounded demux exposes throwing format/I/O/cancellation behavior for
playback while its legacy bool/error wrapper remains. Decoder retirement precedes
file deletion; failed preparation cleanup preserves the original error and exact
retryable owner/path. No complete movie or decoded PCM buffer is introduced.

All 72 affected cases pass, including 16 new ownership/failure cases and the
unchanged real shaba soundtrack's exact OMA hash. Three explicit broader corpus
cases remain unrun. Normal Full portable/tests/Windows builds pass with
313/617/290 existing warnings, zero errors and no touched-file findings.
Five source/PDB bindings and two test deployments match. Eight initial test-only
async-I/O warnings were repaired before execution; production portable was not
rebuilt for that correction. The original 310 status entries and staging remain.

Direct PSMF playback is not yet registered. The [timing contract](formats/psmf-playback.md)
records pinned references and verified packet-to-AU pointers. Next: map bounded
OMA PCM reads and replay seeks onto those source timestamps, then compose through
Shared's existing clock/session. No RIFF delay, inferred trim or player-mute policy
was added. Native GUI stays stopped; full suite, platforms, fidelity, quality,
licensing and release acceptance remain open.

Receipt: `Multitool.Shared/docs/validation/nmt-psmf-prepared-input-20261016.json`.


## Previous Models/Levels export localization - October 16

Source `d8ad1924a9bb2d0fc19466c152355d45f169a9aa` retains exact clean Shared
`5ee33b3c75dbb259618e2bdeb0fb3ad20bc92429`. Existing Shared bindings now own the
conversion-count caption, retained level projection/direction labels, and model
companion overwrite dialog. Picker descriptions use the current admitted catalog
when opened. Controls, selected tags, camera/source/job state and export behavior
remain in their existing owners; no language-change refill or new framework.

Twenty-six resource keys cover three projections, twelve directions, conversion
counts, picker labels and the overwrite dialog. All 124 assertions against the
actual rebuilt catalog pass: original Core count/level labels, fallback,
pseudo-localization, raw filenames and unchanged process cultures. Normal Full
portable/Windows consumer builds pass with 313/290 existing warnings, zero errors
and no touched-file findings. Both pane sources match the Windows PDB; both embedded catalogs match
the frozen resource. Post-build WinUI review finds no actionable introduced issue.

Live native caption/selection/dialog refresh, keyboard/DPI/layout checks remain
OPEN while Foundation GUI access is stopped. Catalog checks are not GUI evidence.
The original 310 status entries, staging/four deletions, README/locks, Core
projection metadata/count policy and exact pin are preserved. Broader consumer,
fidelity/domain/quality/licensing/platform/release acceptance remains open.

Next substantial media work: direct custom PSMF composition through Shared's
existing decoder chain/native session. Raw packet/AU observations do not establish
ATRAC sample origin, priming, clock or seek mapping; qualify those before admission.
No PSMF provider is claimed or implemented by this localization increment.

Receipt: `Multitool.Shared/docs/validation/nmt-export-localization-20261016.json`.
Packet: `Multitool.Shared/TestOutput/nmt-export-localization-20261016`.

## Previous bounded ADX checkpoint - October 16

Source `3b5b0dfb0db5b1efb15a5fc25759334a4926b3df` retains exact clean Shared
`5ee33b3c75dbb259618e2bdeb0fb3ad20bc92429`. The actual GUI/CLI operation now decodes
physical, prepared and snapshotted ADX through one bounded block-group writer
and existing Shared transactional output/WAV serialization. Public signatures,
codec arithmetic, all 1..255 channels, final clipping, output names/results and
original source-capture/retirement precedence remain. Decoder arrays total at
most 260,355 bytes, independent of track length; existing encoded-input and
PCM-size caps remain. Default OpenRead/ReadBytes and prepared byte arrays retain
their existing allocation boundaries; source snapshots still use temporary disk.

All 63 focused cases pass, including 29 new cases. Normal Full portable and
Windows application builds pass with 313/290 warnings and no changed-file
findings. The focused compile takes 6.22 seconds with six existing warnings;
its 13-file input does not qualify the full test project. One real Dreamcast
AMB_HANGAR.ADX produces the exact same 21,114,924-byte WAV as the previous decoder.
Thirteen source/PDB bindings and two deployment files match.

Deliberate repairs: all ADX output preserves an existing destination on failure
or cancellation and rejects known original-path aliases. Mutable input ending
after preflight now fails closed instead of publishing a short WAV. Final input
retirement can still fail after successful publication; output rollback is not
promised then. OS snapshot-final-dispose fault injection remains unverified.

The original 310 status entries, staging/four deletions, README, locks and pin
are preserved. Temporary focused output and both comparison WAVs were removed.
Native playback/GUI, platform publishes, remaining migration/fidelity/domain,
repository-wide quality/licensing and M1-M6/TB1-TB6 acceptance remain open.
GUI remains stopped. Next implementation: Models/Levels live export localization
using existing Shared bindings, preserving tags, selection and CLI/output labels.

Receipt: `Multitool.Shared/docs/validation/nmt-adx-streaming-20261016.json`.
Packet: `Multitool.Shared/TestOutput/nmt-adx-streaming-20261016`.

## Previous bounded Nitro checkpoint - October 16

Source `e5a7ccaa8b3d95deb3e7bae2e529407253071ccb` retains exact clean Shared
`5ee33b3c75dbb259618e2bdeb0fb3ad20bc92429`. Unprepared SWAV/STRM/HWAS use the actual
GUI/CLI operation and existing source, transactional output and Shared WAV owners.
The positive Nitro whole-file compatibility fallback is removed. Prepared bytes
and public legacy array/file APIs retain their existing routes.

One shared Nitro math kernel preserves PCM8/16/ADPCM, block resets, channels,
clipping, zero-fill, permissive headers and the one-byte-short final STRM rule.
Zero-frame STRM retains its late-start error; a narrow CA1512/CA2208/S3928
exception preserves that exact existing message. Looping remains metadata.
SWAV working arrays total 52 KiB; STRM uses 28 KiB mono or 56 KiB stereo, independent
of authored block or track size. Source/output buffering is separate. Default
OpenRead/ReadBytes may still materialize custom inputs; forward-only sources use
the existing bounded-memory disk snapshot. Size caps/result fields remain.

All 137 ordinary affected cases pass, including 70 new cases. All three affected existing real-cart
checks pass: 335 SWAV effects / 8,447,968 samples and 30 STRM tracks / 79,347,626 samples
match the legacy PCM exactly; nested archive enumeration remains correct.
Three existing HWAS corpus cases remain unrun in this increment.
Final Full portable/test graph: 926 warnings; Windows app-only: 290 warnings.
Both builds have zero errors and no introduced scoped findings. Nineteen source/PDB bindings and two
actual test deployments match. Original 310 status entries, staging / four deletions,
README, tracked locks and absent global.json remain intact.

Unprepared Nitro now gains HWAS's transactional publication/source-alias repair;
prepared-byte publication behavior is unchanged. Initial style diagnostics were
repaired; an ad hoc path-checker and explicit-run summary-count correction are
recorded without repeating already passing tests. Interrupted Windows v1 is not
acceptance evidence. Final source and built payload are qualified separately.

Actual GUI interaction, published binaries/platforms, custom ATRAC synchronization,
remaining consumer migration/fidelity/quality/licensing/release and full M1-M6/TB1-TB6
remain open. GUI stays stopped. Next identified processing gap is bounded ADX
output; it is not claimed or implemented here.

Receipt: `Multitool.Shared/docs/validation/nmt-nitro-streaming-20261016.json`.
Packet: `Multitool.Shared/TestOutput/nmt-nitro-streaming-20261016`.

## Previous bounded HWAS checkpoint - October 16

Source `af6cad497c590948685f779edafd2e9139db6791` retains exact clean Shared
`5ee33b3c75dbb259618e2bdeb0fb3ad20bc92429`. Actual GUI/CLI conversion uses
fixed windows, existing source ownership, transactional output and Shared WAV
serialization. Array and streaming paths share one exact nibble kernel.

Decoder array payloads total36KiB; source/output buffers are separate. Forward
inputs use the existing bounded-memory disk snapshot. Prepared bytes and positive
Nitro compatibility retain their array paths. Legacy default OpenRead/ReadBytes
sources retain that compatibility allocation. Original PCM size limits remain.

Deliberate repair: unprepared HWAS preserves existing output on cancellation or
failure and refuses overwriting its source. Existing results, codec arithmetic,
reset/padding/channel behavior and prepared-data precedence remain unchanged.

All62ordinary affected cases pass,29new; three explicit corpus cases were not
run (console skipped, CTRF pending). Final Full portable/tests graph926 and
app-only Windows290warnings, zeroerrors/no added-line findings. Eight source/PDB
bindings and two deployments match. Original310statusentries, staging/four
deletions, README, locks and absent global.json remain exact.

Next: bounded STRM/SWAV using shared header/kernel logic and fixed channel-frame
windows, preserving accepted layouts. This is not implemented here. Native/corpus,
custom ATRAC timing and broader M1-M6/TB1-TB6/quality/licensing/platform/release
acceptance remain open. GUI remains stopped. Canonical receipt:
`Multitool.Shared/docs/validation/nmt-hwas-streaming-20261016.json`.

## Historical Windows-first PSMF admission — October 16

Source `34f5addd04cd8c90e0650625208ed698062c19db` retains exact Shared
`5ee33b3c75dbb259618e2bdeb0fb3ad20bc92429`. The actual Video preview now uses
the same bounded reader to prove matching declared and observed original tracks
before offering the original PSMF to installed Windows codecs. Initial coverage
is revision0012, one nonempty video occurrence and zero or one complete ATRAC
soundtrack, with matching channels and frequency-code2/44.1kHz. Unsupported
layouts retain complete conversion; malformed input, I/O and cancellation retain
their classifications. BF control packets do not manufacture an audio track.

Late native failure re-inspects the retained PSMF instead of trusting an FFmpeg
inventory that can omit private audio. Existing enabled-selection, generation,
source identity and retirement guards remain. Actual converted H.264/AAC stream
counts and Windows admission are verified before adopting a recovered input.
No independent player, clock, demuxer, dependency or Shared pin was introduced.

All173 affected cases pass,45new; three optional corpus cases were not run.
Full/isolated portable/test/Windows builds:313/617/290warnings, zero errors and
no changed-file diagnostics. Fourteen source/PDB bindings and eighteen scoped
deployments match. Inherited310statusentries, staged index/four deletions,
README and locks remain exact. Four terminal logs959938→34025bytes are retained
losslessly in the bounded run packet.

**Acceptance remains open:** installed Windows codecs and live late recovery,
plus direct custom-decoded ATRAC priming, packet/AU/sample timing and seeking.
This admission step does not qualify A/V synchronization, native GUI behavior,
full PSMF coverage, broader M1–M6/TB1–TB6 work or release readiness. Foundation
GUI interaction remains stopped. Canonical receipt:
`Multitool.Shared/docs/validation/nmt-psmf-native-admission-20261016.json`.


## Historical raw PSMF timing reader checkpoint — October 16

Source `b84b37ac42ef72e9cced838faabe16a6c7f65b57` retains exact Shared
`5ee33b3c75dbb259618e2bdeb0fb3ad20bc92429`. The existing bounded reader now
observes raw packet PTS/DTS, private-header bytes and source/elementary offsets,
plus independently validated complete audio-frame boundaries. Missing and
malformed timing remain distinct. No packet-to-frame timestamp, decoder priming
or private-header offset meaning is inferred. Legacy Probe/OMA behavior and
borrowed input ownership remain; PSS reuses the same timestamp field validator.

All 128 affected cases pass, 31 new; three optional corpus cases were not run.
The final diagnostic-only repair repeats those 31 cases. Full portable/test/
Windows builds report 313/617/290 warnings, zero errors and no changed-file
findings. Seventeen source/PDB bindings and eighteen scoped deployments match.
The inherited staging, four deletions, 310 status entries, README and locks
remain unchanged. No GUI input, new dependency or Shared pin change occurred.

**Direct PSMF playback is unfinished.** Presentation-window interpretation,
packet/AU-to-decoded-sample mapping, priming, replay/seek alignment and production
provider/native integration remain open. This reader step does not qualify A/V
synchronization, hardware parity, native acceptance or release readiness.
Canonical `Multitool.Shared/WORKING-STATE.md` and its source-bound validation
receipt retain the current program state; earlier checkpoints below are historical.


## Historical bounded PSMF checkpoint — October 16

Application source `b83a155fad72d937fb59d404ffcef727f1536a65` retains exact
Shared `62b230588b0c64514b7e8f5cd20f03dcfd47ca37`. Existing PSMF probe and OMA
conversion callers now use one bounded PES buffer and fixed framing state per
private channel. Complete elementary streams and stripped frame-body arrays
are removed. Validation finishes before opening the destination; a second pass
writes compressed bodies directly from the retained immutable input. Original
selection, malformed/silent input, cancellation and retirement policy remain.
Duration arithmetic also avoids the former signed-int overflow after 1,048,576 frames.

All 73 affected checks pass, 20 new. The real PSP shaba soundtrack remains exactly
81,856bytes/SHA256 `25e5c011f972eb8f483331b7bf23449a7b363222992446982e968b4de1f153cf`.
Three opt-in corpus cases were not run. Final Full portable/Windows builds pass
with 311/288 warnings and zero errors; eight executable source/PDB bindings match.
The final test deployment was incremental (4 warnings), following full initial
test compilation617 warnings. No introduced final touched-file findings remain.

Canonical Shared `32fe5bfbe3a4503c84463f04d4b3d3613f310650` separately adds an
actual native root-process wait before input release; its36 affected checks pass.
NMT has not adopted it. A stronger descendant snapshot experiment was withdrawn:
real conhost children can exit before cleanup captures them, so lifetime tracking
is still needed. Existing descendant checks remain unchanged in committed code.

Direct PSMF playback is still outstanding. Its original audio AU0 PTS 85820
precedes video/header 90000; OMA drops original AU timestamps and is not evidence
for PSS co-start or a presentation-window/priming rule. Next integrate original
private timing and actual seeking through existing Shared composition, then
adopt the exact new runtime with that consumer change. Native GUI, full timing,
platform/publish, quality, licensing and broader program gates remain open.
Foundation GUI stays stopped after owner Escape. Existing four staged deletions,
README, other dirty source, peer BMT work and all consumer pins are preserved.

[Source-bound receipt](../../Multitool.Shared/docs/validation/psmf-bounded-extraction-process-retirement-20261016.json).

## Current PSS playback integration checkpoint — October 16

Application source `9173d65f86cff46823ff91e6ccca975ecc93aed6` adopts exact
Shared `62b230588b0c64514b7e8f5cd20f03dcfd47ca37`. The production codec registry
and original-container preview route now compose MPEG video with qualified
private ADS PCM under Shared's existing native player, source ownership and
clock. The first decoded picture is retained; PCM sample zero uses that actual
picture's timestamp, independently of audio PES timestamps. ADS/WAV preparation
uses bounded disk stages rather than whole-video transcoding or whole-PCM arrays.

Admission is intentionally limited to one MPEG-2 video occurrence and one A0
PCM16/code1/stereo/48 kHz/512-byte-interleave ADS stream with the engine private
prefix throughout. Other profiles retain conversion. Windows still probes
first; the required private-track identity and engine timing interpretation
cannot be satisfied by a video-only/native count-based result. FFmpeg and
application decoders follow the existing Shared fallback policy.

All 151 distinct affected NMT cases pass (53 new). After final changes, the 29
affected provider/preparation cases repeat successfully, including the real ATVI
picture and PCM oracle. Final isolated portable/Windows/test builds pass with
311/288/617 warnings and zero errors, using recorded producers from the initial
normal-reference build. No final touched-file findings remain. S1854 has one
method-scoped documented exception for exceptional ownership checkpoints.
Six PDB groups match 23 executable source bindings; nine deployed Shared
assemblies match their pinned producers. This is processing and build evidence,
not native GUI or full-length synchronization acceptance.

The earlier one-0x00-prelude explanation below is withdrawn explicitly. The
actual PES prefix is `FF A0 00 00`; existing A0+3 extraction is correct. Local
engine code ignores audio PES PTS and co-starts continuous PCM with the first
displayed decoded picture. THUG and THAW final ATVI inputs are byte-identical,
so the two paths represent one unique fixture, not independent game coverage.

Still open: Shared's immediate exclusive-file-access checks intermittently fail
in a combined media cohort (including unchanged cases). Standalone probes pass;
live Restart Manager reported zero owners. No cause or speculative runtime fix
is claimed. Native GUI pause/seek/source replacement, full-length A/V timing,
other PSS revisions and PSMF/private ATRAC remain outstanding. Foundation GUI
remains stopped after physical Escape. Advanced fidelity, release, quality and
licensing requirements remain active.

[Source-bound receipt](../../Multitool.Shared/docs/validation/nmt-pss-native-playback-20261016.json).

## Prior PSS preparation checkpoint — October 16

Application source `d08726b6f55b1fb21d92c36c5443436d7c7a5477` adds a strict,
bounded private-audio inventory beside the existing compatible PSS probe and
conversion paths. It distinguishes absent, supported ADS, unsupported ADS,
other audio and malformed data; it preserves original track identities,
cancellation, operational failures and retryable input retirement.

Canonical Shared `272745037e225096bd734fba24b935c6a66fa885` separately supplies
required selected-track admission, same-clock video/audio composition and PCM
metadata preservation under the existing session. This application still pins
exact clean `a8aced2f1daaeadb87a89e6f631c9843e041a5d9`; production PSS preview
and provider registration have not adopted the new components.

All 98 affected NMT cases pass (35 new, including one real THAW input), alongside
134 scoped Shared cases. Full isolated portable/Windows/test builds pass with
311/288/617 warnings and zero errors; no final introduced scoped findings.
Runtime and selected-test sources correspond to their actual PDBs. The other
63 unchanged NMT cases ran before the final two test-only corrections; only the
affected 35-case class was rerun. This is not full-suite or GUI acceptance.

The real PSS has private PCM16LE ADS, stereo 48 kHz, 512-byte interleave and 509440
frames. Its first video PTS is3938. One0x00 byte precedes SShd after the legacy
three-byte private prefix, so strict audio origin stays unknown. The initial
real-test expectation of 3938 was corrected; production admission was unchanged.
FFmpeg detects its video but misses its private audio. No synchronized playback
claim follows from first packet timestamps.

Next: qualify private framing and decoded sample-zero/continuity; implement the
application PSS provider and adopt Shared's exact commit when integrating it.
Keep the existing whole-MP4 fallback until direct playback passes. PSMF/PMF
private ATRAC remains separate. GUI remains stopped after physical Escape.
Source-hashed callable reviews, wider M1-M6/TB1-TB6 and release gates remain open.
[Receipt](../../Multitool.Shared/docs/validation/pss-shared-playback-preparation-20261016.json).

## Prior native camera-control checkpoint — October 16

This consumer adopts exact Shared `a8aced2f1daaeadb87a89e6f631c9843e041a5d9`.
Its existing model/world/level adapters already delegate presentation activity to
Shared. Both presenters now deactivate the retained camera commands; the map
coordinator also gates them while 2D is shown. Leaving 3D closes the Views/authored
menu cascade and mode dropdown before their callbacks can issue commands. The
borrowed source, pose, mode, authored selection and localization remain attached.
Source clearing dismisses both popups; language updates retain current state.

Canonical Full native build passes in19.37seconds:112warnings/0errors, with six
findings on unchanged lines and none on added lines. After-build WinUI review
found no actionable defect. This consumer's Full isolated Windows build with
normal project references passes in7:08.54:1,036warnings across the whole graph,
0errors. That aggregate is not comparable to prior app-only warning counts.
Four runtime PDB/source hashes match in both checkouts, and deployed native and
patched SharpGLTF.Core DLLs match their actual Release producers.

The pin changes exactly four native UI files; portable runtime, projects,
packages and locks are identical. The prior physical-Deflate portable build is
reused source-corresponding evidence, not a fresh execution. No GUI was launched,
no substitute UI tests were invented, and no transient binary copies were made.
Actual popup dismissal, rapid navigation, hidden-source replacement, authored
camera retention, map switching and language behavior remain deferred native
acceptance. Arbitrary reentrant activation is not proven by source review.
The initial wrapper argument rejection occurred before Csc and is recorded.

Other consumer pins, inherited source/staging/four deletions and README remain.
Foundation GUI stays stopped after physical Escape. M1-M6/TB1-TB6, wider fidelity,
quality, licensing and platform/release gates remain open.
[Receipt](../../Multitool.Shared/docs/validation/native-camera-controls-activity-20261016.json).

PSS preparation has advanced as recorded above; its production provider and
preview integration remain unclaimed and unfinished. STR/VID1 already use Shared
BYOC. Video-only admission must not silently drop known private audio.

## Prior physical Deflate checkpoint — October 16

Source `a8c571aa08834816fa705d6067307790e7a0d005` retains exact Shared
`692e6ace083050b91669a2fe545e95e06aa1a151`. Physical Deflate PAK/PAB preparation
now uses bounded decoded snapshots through the same helper as nested archives.
The preparation also serves direct extraction. Original primary/PAB handles,
borrowed cursors and decoded snapshots retire in order; no naming path is
reopened. Independent requested member streams survive archive retirement.
Raw file admission, LZSS weak arrays/reloads, catalogs and empty/stub policies remain.

All 46 distinct affected cases pass without skips, including 21 new cases.
The final corrected preparation class repeats 15 cases; the other 31 passed on
the same unchanged application and unchanged test sources. Full isolated portable
and Windows builds pass with 311/288 existing warnings, zero errors and no
findings in changed runtime files. Final focused compilation takes 8.73 seconds,
with six existing linked-type/package warnings and no selected-file findings.
The intentional sync-dispose bridge assertion has a narrow documented S6966
exception. Actual portable/native PDBs match all five runtime files; the final
test PDB matches all six selected classes and its application matches the producer.

Initial missing-import, stale-plan rejection, two report-option admission errors
(no tests executed), and the test reader's three oversized raw-read failures
remain recorded. Test-only fixes did not repeat application builds. The final
171 temporary files (72,597,997 bytes) are removed; earlier focused attempts were
also cleaned. Shared's exact focused profile is committed at `f6f1fae6` with 47
passing Python helper checks.

Inherited staging/four deletions, README and consumer pin remain unchanged.
No GUI input after physical Escape. Native/corpus, clean recursive builds,
platform/publish, broader quality/licensing and M1-M6/TB1-TB6 remain open.
LZSS buffering, explicit whole-array APIs and proportional temporary disk remain
separate costs. [Receipt](../../Multitool.Shared/docs/validation/nmt-physical-deflate-capture-20261016.json).

## Prior nested Deflate checkpoint — October 16

Source `1c3274d00437558c74742701ad17bf745e0d760a` keeps exact Shared
`692e6ace083050b91669a2fe545e95e06aa1a151`. Nested Deflate-wrapped PAK/PAB
now uses bounded complete source captures and decoded temporary files. The original
PAK grammar, catalog, exact same-directory companion and member APIs remain.
Encoded captures retire after decoded admission; members retain independent
snapshots after source retirement. LZSS retains its weak-array fallback.

All 21 selected cases pass without skips, 17 new. Full isolated portable and
Windows builds pass with 311/288 existing warnings, zero errors and no findings
in the changed runtime files. Actual PDBs match all five source files. The focused
test build takes 6.93 seconds; 171 temporary files (72,408,377 bytes) are removed.
Earlier test-formatting findings and an invalid empty-stream fixture retain
separate evidence. Those test-only corrections reused the application build.

This closes the nested Deflate buffering path; physical wrapped PAK preparation
still retains decoded arrays. Decoded temporary disk and metadata remain costs;
the actual 2 GiB boundary and wider private-corpus/platform/GUI acceptance are open.
Inherited staging/deletions, README, locks and pin remain. No GUI since physical
Escape; no publication. [Receipt](../../Multitool.Shared/docs/validation/nmt-nested-deflate-capture-20261016.json).

## Prior nested mobile checkpoint — October 16

Source `ba97dd2d39e8670a9f2045ea64a0421fe9dd65fe` keeps exact Shared
`692e6ace083050b91669a2fe545e95e06aa1a151`. Already supported nested J2ME
`res*.raw`, Zodiac `.dat` and DTRZ `.dz` containers now use the existing
bounded capture and stream parsers. Original occurrence, names, order, range
and compression semantics remain. Independent members survive parent retirement;
close failures retain their cleanup prerequisites. Temporary container/member disk,
metadata and explicitly requested arrays remain costs.

All 25 focused cases pass with no skips. Full isolated portable and Windows
application builds pass with 311/288 existing warnings and zero errors. The native
log has no diagnostics in the two changed runtime files. Portable compiler text
was observed but not retained by the original redirection; no portable diagnostic
clearance is claimed. A test-only token correction reused the same application.
The final focused test build took 6.86 seconds; its 171 disposable files
(72,350,416 bytes) were removed. The exact second maintained tool profile has
37 passing helper cases. Actual PDBs match all five committed source files.

Inherited staging, four intentional deletions, README, locks and pin remain.
NMT startup was observed before this component; its next inspector action was
stopped by the owner's physical Escape. No further GUI input is authorized.
Native/corpus interaction, clean recursive/platform/publish checks, quality,
licensing and the rest of M1–M6/TB1–TB6 remain open.
[Receipt](../../Multitool.Shared/docs/validation/nmt-nested-mobile-capture-20261016.json).

## Prior structured-property checkpoint — October 15

Source `f77048e669d977fd414d97cd18e93ebcca1656b4` adopts exact clean Shared
`692e6ace083050b91669a2fe545e95e06aa1a151` through normal project references.
TRG command arguments and operation tuple components now use the shared native
expandable property inspector. Complete original summaries remain visible; when
added descendants exceed the common display budget, the complete original flat
summaries remain with a localized explanation. Raw text, link identities and
existing script exports retain their original adapters.

All 15 focused script cases pass, including three new hierarchy cases, with no
skips. Full/Isolated portable application, test and Windows builds report
845/617/502 warnings and zero errors, with no diagnostics in the three changed
paths. These are scoped results, not removal of the existing warning debt.
The 6,670-input final guard, original staging/deletions, README, locked assets and
actual producer/deployment correspondence pass. No restore or canonical binary
copy was needed. The first preflight failed before compilation on a relative
evidence path; its metadata-only correction and original evidence are retained.

Native disclosure, keyboard/UIA, focus retention, language, themes and source
replacement remain untested in the actual GUI. Inherited source changes remain
outside this component commit. Clean recursive builds, platform publishes,
quality/licensing and all wider M1–M6/TB1–TB6/fidelity work remain open.
[Receipt](../../Multitool.Shared/docs/validation/nmt-structured-property-tree-20261015.json)
and [active work](../../Multitool.Shared/WORKING-STATE.md) separate this component
from complete application acceptance.

## Prior nested PAK checkpoint — October 15

Source `36247aac82cf60e7d637f3937ca707780af7f271` keeps exact clean Shared
`d83bc64371760b9411c123eb77233412745c1b8c`. The actual application archive adapter now captures
raw nested PAK/PAB inputs with bounded copy memory instead of requesting both
whole-container arrays. Exact occurrences, companion precedence and original
cleanup failures remain. Independently opened members survive parent retirement.

A confirmed older bug is repaired: compressed wrapper catalogs used decoded
offsets against encoded primary/PAB arrays. Catalogs, member reads and weak-cache
reloads now share decoded coordinates through the existing parsers and codecs.
Malformed Deflate companions reject admission; permissive LZSS behavior is retained.
Wrapper whole arrays, requested member arrays, snapshot disk and synchronous codec
and parser loops remain explicit costs.

All43distinct affected cases pass across source-bound runs,22new. The coherent
43-case run passed41; a test-only stale-cache-holder correction passed its five-case
class (three overlapping passes). Both failed predecessors are preserved; this is
not relabeled as a single43-pass run. Full portable/test/Windows builds report
311/617/288warnings,zeroerrors; only the test assembly was rebuilt for that correction.
No introduced scoped findings remain. The final5,820-input closure,33callable
reviews and actual DLL/PDB producer/deployment comparison pass.

[Receipt](../../Multitool.Shared/docs/validation/nmt-nested-pak-staging-20261015.json)
and [active work](../../Multitool.Shared/WORKING-STATE.md) retain the exact source
and remaining acceptance. Inherited staging/README, locks and Shared pin are
preserved. This is not clean recursive, native GUI, private-corpus, publish,
platform or complete M1–M6/TB1–TB6 acceptance. All other plan work remains active.

## Prior common-workflow checkpoint — October 15

Common-workflow implementation handoff: source `e06a3ac31914ad71eddfebad92baeca84b61939d`,
exact clean Shared `d83bc64371760b9411c123eb77233412745c1b8c`. NMT's common controls, scheduling,
native transport and operation owners are integrated. This checkpoint permits
independent OTV adoption while BMT remains peer-owned; NMT is not complete.

| Routes | Shared implementation in the consumer | Open work |
| --- | --- | --- |
| Shell, sources, settings | Persistent panes, window services, browser source and localization. | Native DPI/theme/picker/shutdown and wider localization acceptance. |
| Scripts | Structured workspace/content/details and retained GUI/CLI sequential export. | Parsed/decompiler graph allocations, byte-only fallbacks and format coverage. |
| Textures, bitmaps | Shared gallery/filter/cache/image controls and retained conversion. | Wider native/archive/format and memory acceptance. |
| Audio, video | Shared gallery/checks, native media, waveforms, retained preparation and executable conversions; STR/SFD process ownership extracted. | Real timing/A/V/seeks, custom codecs/tracks and remaining adapter buffers. |
| Models, levels | Native scene/world/map/inspection controls and bounded thumbnail companions. | Richer skins/materials/animation, picking/focus, actual source replacement and compatibility-backend retirement. |
| Archive, unpack, hashes | Shared presentation/actions/process owners with app readers. | Remaining format arrays, cancellation/retirement interaction and format fidelity. |

The final component streams full DDX companions for thumbnail identity instead of
allocating their complete arrays. Original resolution and v1 keys remain,
including unused/gap/tail bytes; known source bounds precede backend decoding.
Primary/non-DDX/byte-only fallback arrays and individual decoder materialization
remain explicit. All14new cases pass:78Windows-applicable passes and one unchanged
Linux-only skip. Full portable/tests/Windows311/617/288warnings,zeroerrors; three
method-order warnings are repaired with all48callable hashes unchanged. The
existing regex warning remains on identical untouched code, not a new exemption.

Committed source matches qualified output and8deployed pinned producers. Pin,
locks, inherited staging/README remain. No fresh recursive restore, GUI, publish,
platform/release acceptance or full M1–M6/TB1–TB6 completion claim.
[Current receipt](../../Multitool.Shared/docs/validation/nmt-thumbnail-companion-stream-20261015.json).
That OTV draft has since been integrated, followed by Data, native cleanup,
DLS input, original extraction and MIDI publication work. Its source-bound
receipts and canonical WORKING-STATE.md carry the current status. All NMT
fidelity, native/GUI, quality, licensing and platform/release tasks remain.

## Live media checkpoint — October 15

Source `9f457e114957f13a1dcf90d3bad88613490cebfc` keeps exact Shared `d83bc64371760b9411c123eb77233412745c1b8c`.
Current Audio/Video preview instructions, metadata and errors now use existing
Shared live localization. Captured display values refresh without media/source
work; raw replacement and clears retire stale bindings. Filenames, diagnostics
and identifiers remain source data. This is compiled integration; live language,
playback retention and clipping still require native interaction.

ADX duration metadata now uses the existing source owner. Seekable inputs read
only the 18-byte header and captured extent; payload decoding is not implied.
Forward-only inputs still use the existing bounded-memory complete disk snapshot,
and byte-only backends retain their compatibility allocation.

All34affected ADX cases pass,14new; Full portable/tests/Windows builds have
311/617/288existing warnings,zeroerrors,no changed-file findings. The initial
Windows import failure has a passing import-only successor. All32 scoped callable
bodies are unchanged by that correction; passing portable/tests output was reused.
The committed six-file source matches qualified output and eight unchanged pinned
producers. Locks, inherited staging and README are preserved. No Shared runtime,
pin, dependency, CLI convention or release change.

[Receipt](../../Multitool.Shared/docs/validation/nmt-media-details-20261015.json)
and [active matrix](../../Multitool.Shared/WORKING-STATE.md) separate implementation
from native acceptance. The route map also corrects stale STR/QB wording: their
shared process/stream implementations already exist. Prior component evidence
below retains its original source and limits; full M1–M6/TB1–TB6 remains open.

## Nested SDAT checkpoint — October 15

Source `08388e37f4fd2ad9daee1f62845e04b77b25da69` keeps exact Shared `d83bc64371760b9411c123eb77233412745c1b8c`.
Nested SDAT sound banks now use the existing captured PKR/PRE backend instead
of requesting a managed whole-container array. The original SDAT parser,
catalog order/names/occurrences and member bytes remain. Source capture is
bounded; independent member cursors survive parent retirement. Requested member
arrays and O(container-size) temporary disk remain explicit costs.

All89affected cases pass,8new, including the existing real-cart catalog/header
check. Full portable/tests/Windows builds311/617/288warnings,zeroerrors and no
changed-file findings. The initial test-only missing namespace import is fixed;
production was unchanged and its passing portable output was reused. Post-build
review is clear. All8deployed dependencies match qualified producers; pin, locks,
inherited staging and README remain preserved. No Shared API/runtime change.

[Current receipt](../../Multitool.Shared/docs/validation/nmt-nested-sdat-20261015.json)
and [active matrix](../../Multitool.Shared/WORKING-STATE.md) retain exact source
and limits. This is focused integration, not GUI, soundtrack decoding, platform
publishes or complete program acceptance. Earlier STR/SFD/native evidence below
keeps its recorded source; no previously passed cohort was repeated for reassurance.

## STR checkpoint — October 15

Source `bc56fac08b965da9ca1a9db6bce012621b0d1e33` records exact Shared `d83bc64371760b9411c123eb77233412745c1b8c`.
STR now uses Shared's owning conversion path with its original 60-second grace
after frame delivery or encoder exit. Frame decoding, black-frame substitution,
audio preparation, literal encoding options and direct-output behavior remain.
SFD and STR share one CLI cleanup boundary: failed owners stay reachable across
command error handling and retire before the next input is admitted. Pending
STR cleanup drains the process, generated files, original stream, then source.
A cleanup retry preserves a replacement output after the original was deleted.

All78 affected cases pass,21new. The diagnostic-loop style successor passes its
12 overlapping cases; the other52 scoped callable bodies are unchanged. Final
portable/Windows builds report311/288 warnings and zero errors; initial test
build617 warnings, incremental unchanged-test successor4 package warnings. No
changed-file findings remain in the final builds. Post-build review is clear.
Eight deployed dependencies match qualified producers; locks, inherited staging
and root README remain preserved. Actual pinned Core/Processing/WinUI rebuilds
are qualified; five unchanged producers and locked restore assets are reused.

[Current receipt](../../Multitool.Shared/docs/validation/nmt-str-process-ownership-20261015.json)
and [active matrix](../../Multitool.Shared/WORKING-STATE.md) retain exact evidence
and limits. This is not GUI/codec fidelity, clean recursive restore or release
acceptance. Earlier SFD/probe/PRE/native PNG results keep their recorded source.
Next candidate: use the existing captured backend for nested SDAT sound banks,
removing the managed whole-container copy. Its draft remains unapplied/unrun.

## SFD checkpoint — October 15

Source `100da11b` records exact Shared `b19cb787`. SFD encoding now delegates
process, binary input, live diagnostics and retirement to Shared. Literal
arguments, existing presets/maps, progress math and output publication remain.
Progress parsing uses fixed storage rather than complete diagnostic lines.
Pending processes retain prepared audio/output, private inputs and original
source leases until cleanup finishes. The CLI retries marked retirement before
reporting errors and retains failed owners across command exception handling;
another invocation retries cleanup before admitting a new input.

Shared's 39 affected cases pass, six new. NMT's 85 conversion cases pass, 21 new;
a test-only style successor passes its overlapping 48 cases. The final 14 CLI
cases pass, seven new: 99 distinct affected NMT cases across source-bound runs,
not one combined run. Full final portable/tests/Windows builds report
311/617/288 warnings, zero errors and no changed-file findings. The post-build
review resolves the CLI cleanup finding. Built and committed sources correspond;
all eight deployed Shared/dependency assemblies match their qualified producers.
Locks, inherited staging and root README are preserved.

[Current receipt](../../Multitool.Shared/docs/validation/nmt-sfd-process-ownership-20261015.json)
and [active matrix](../../Multitool.Shared/WORKING-STATE.md) distinguish delivery
from acceptance. This is not a fresh recursive restore/publish, GUI or codec
fidelity pass. STR still owns its encoder process locally; its 60-second grace
starts after frame delivery and must retain that policy during extraction.
Earlier probe/PRE and native PNG evidence keeps its original scope below.

## Probe and nested PRE checkpoint — October 15

Source checkpoint `c3d2fe95` includes SFD probe adoption `0773a777` and exact
Shared `e525b355`. Shared now owns complete bounded probe stdout, concurrent
pipes and process/input retirement. NMT retains its JSON and game interpretation,
public ten-second deadline and ordinary null-result behavior. SFD encoding still
has its separate process loop. Nested PRE/PRX/PRD/PRF/PRG and PKR now use one
captured backend with Shared bounded snapshots, exact occurrences, original
format gates and independent member lifetimes. Requested byte-array APIs and
O(container-size) temporary disk remain explicit limits.

All 143 affected cases pass, including 33 new, without skips. Full portable,
test and Windows builds pass with 311/617/288 warnings, zero errors and no
changed-file findings. Actual pinned Processing was rebuilt; seven unchanged
qualified dependencies and existing locked assets were reused. The final combined
source matches the built payload; the two increments were not separately built.
Native GUI, broader corpus, clean recursive/platform publishes and program-wide
quality/licensing acceptance remain open. The independent Shared cohort passes
33 cases, including eight new. Source, locks, inherited staging and README remain.

[Current source-bound receipt](../../Multitool.Shared/docs/validation/nmt-probe-pre-adoption-20261015.json)
and [active component matrix](../../Multitool.Shared/WORKING-STATE.md) hold the
current state. Earlier static native PNG capture `47681b23` remains qualified by
its own worker/source-retirement proof; it is not a new capture at this checkpoint.
The chronological entries below retain their original source and acceptance limits.


## Static DFF thumbnail route repair - October 14

DFF catalog rows all advertise potential animation. The thumbnail's old early
animation guard therefore refused every DFF before the existing strict static
branch. DFF now reaches the same single prepared-source/native admission used
by Models. Capture additionally requires no source skeletons/clips and no Shared
skins/clips, so skinned rest is never presented as an idle character portrait.
The existing strict static adapter, material/companion identity, recipe, source
leases and native cleanup remain unchanged. No second parse, smoothing pass or
geometry/material array copy is introduced.

Full locked application-only Windows build passes with 308 emitted warnings,
zero errors and no changed-file diagnostics, reusing already-qualified dependency
outputs at exact Shared `64f53d28`. All 135 existing static/skinned/companion/
topology cases pass, none skipped, using unchanged portable test output.
Post-build WinUI review is clear. Actual gallery/native pixels and replacement
remain unverified; this is not an actor-portrait completion claim. Existing
warnings, clean recursive/platform/publish checks remain open. Source, locks and
inherited staging are preserved. Receipt: Shared
`docs/validation/nmt-static-dff-thumbnails-20261014.json`.

## Hash, texture and script preview lifetimes - October 14

Hash Reviewer, Textures and Script Contents now reuse the existing Shared retained
latest-only scheduler for their complete asynchronous preparation/publication.
Local predecessor CTS/task and completion-set/TCS bookkeeping is removed.
Texture inputs retain their exact original source lease; script readers retain
independent leases through the existing factory and native content control.
Source/selection guards precede invalidation and native publication. Independent
image-channel and native-reader transitions still drain during reset/shutdown;
failed input owners stay reachable for explicit retries.

This changes lifecycle ownership, not decoding, palette provenance, mip choices,
script grammars, scan/export policy or independent inputs. Hash-only Windows
qualification was interrupted without a completion receipt; it is not counted
as passing. The combined Full locked Windows successor passes with 308 emitted
warnings, zero errors and no changed-file diagnostics. Already-qualified Windows
dependency outputs at exact Shared `64f53d28` were reused; this is not a clean
recursive build. Post-build WinUI review found no actionable issues. All 64
existing focused texture/mip/palette tests pass, none skipped, using the unchanged
portable test payload. Prior 47 scheduler passes are reused, not rerun.

Source, locks and inherited staging are preserved. Native GUI interaction,
held-channel/reset fault injection, clean recursive/platform/publish checks and
existing diagnostic debt remain open. Receipt: Shared
`docs/validation/nmt-preview-lifetimes-20261014.json`.

## Retained audio/video preparation - October 14

Audio and Video delegate selection admission, serialized preparation,
cancellation callbacks, preparation input cleanup and selected-token lifetime to
Shared `LatestOnlyJob.RunRetainedOnContextAsync`. NativeMediaSession remains the
playback owner with independent source leases. Codecs, source/row identities,
cache policy, captured autoplay versions and native controls stay in NMT.

The adapters preserve the first drain error while still attempting explicit
input cleanup. Distinct failures remain visible together. An obsolete Video
clear cannot retire a newer player. Failed-input retry runs at explicit
reset/clear/shutdown boundaries, without replaying preparation.

This checkpoint adopts exact Shared
`64f53d2899038013e26813211ba0d38ee2b8768c`. All 47 Shared scheduler cases pass,
including 20 new; all 78 focused consumer cases pass with none skipped.
Full locked Windows and portable builds emit 1,056/921 warnings and zero errors;
the final tests-only successor emits 614 warnings and zero errors, reusing the
qualified dependency outputs. There are no changed-file diagnostics. Emission
is incremental and does not clear existing warnings or advisory-feed failures.
Post-build WinUI review found no actionable issues.

Seven tests follow the extracted scheduler while retaining source/row authority,
cache, failure, native playback and drain ordering checks. Twelve other assertions
were stale against pre-adoption scanning/conversion code at `68334cca`; they now
trace the existing registered operations, retained presenter and metadata worker.
A remaining broad cleanup assertion was scoped to its actual unpublished-source
branch. Initial 66/78 and intermediate 77/78 results remain in the packet; both
have this passing successor. Production stayed unchanged through those fixes.

Named source hashes, locks and inherited staging are preserved. Native GUI
playback, codec synchronization, cancellation latency, clean recursive/platform
builds and publishes remain open. The Windows-only Hash Reviewer candidate is a
separate uncommitted change and is excluded from this qualification.
Receipt: Shared `docs/validation/nmt-retained-preview-20261014.json`.

## Single-preview PNG/GIF renders - October 14

The three single-preview/source-entry routes now use the same Shared sequencing,
confirmed-output receipts and counted completion as checked batch renders.
Original preview bytes versus source rebuilding, skeleton/world settings, output
names, success/error captions and outer source leases are preserved. Completed
views remain disclosed after later failure/cancellation; zero-frame GIFs report
an explicit skip. The private PNG helper no longer allocates a second unused list.

The Full locked Windows successor passes with 311 existing warnings, zero errors
and no introduced identities or scoped findings. The first build's S3241 finding
is fixed. Post-build WinUI review has no actionable findings. Existing 32-case
portable evidence is reused against unchanged operation/test sources and exact
Shared `6218a86a`; it is not a fresh test run. Source, locks and inherited staging
are preserved. Native GUI, rendered pixels/animation, cancellation latency, clean
recursive builds, platforms and publishes remain open. Receipt: Shared
`docs/validation/nmt-single-render-20261014.json`.

## Counted PNG/GIF batch exports - October 14

Checked Models/Levels PNG and GIF exports now use Shared `SequentialOperation`
through the portable `MeshRenderBatchOperation` adapter. The duplicate batch
loops are removed. Input occurrences remain independent even with equal names;
output planning, renderers, source leases, skeleton selection, world options and
CLI conventions remain their existing implementations.

Successful writer returns produce immediate path receipts. A later object-review
view failure or cancellation retains earlier files and discloses their relative
paths. Native terminal counts reconcile from retained results rather than queued
progress callbacks. Empty/zero-frame GIF renders count as skipped, even if an
older destination exists. Original worker, status and completion failures remain
available together by reference identity. PNG cancellation is checked before
preparation and between completed views; an in-progress draw or GIF encode still
finishes before cancellation can settle.

All 32 affected portable cases pass, including 11 new injected-renderer cases.
Full locked final portable/Windows builds report 311/311 emitted warnings, zero
errors and no new warning identities or scoped findings. Incremental outputs do
not clear existing diagnostic debt. The initial S3267 and private-parameter
CA1859 findings have corrected successors. The Windows-only cancellation/helper
changes are excluded by the portable App source rule and qualified in the actual
Windows build. Scoped WinUI review passed. Source, locks and inherited staging
are preserved; the Shared pin remains exact
`6218a86aebfe98398ae89f3bc0d8e95a150cd850`.

Native GUI, rendered pixels/animation, real cancellation latency and clean
recursive/platform/publish checks remain open. This batch checkpoint preceded
the single-preview adoption above. These tests do not establish rendering fidelity.
Receipt: Shared `docs/validation/nmt-render-batch-20261014.json`; bounded packet:
`TestOutput/nmt-render-batch-20261014`.


## Retained model actions and JAR inputs - October 14

The candidate adopts exact Shared `6218a86aebfe98398ae89f3bc0d8e95a150cd850`.
`MeshExportWorkflow` delegates admission, exact-source lease retention, stable
failure receivers, source-last cleanup and explicit retirement retries to
Shared `RetainedWorkflowOperation`. Its cache projection and seven original
messages remain application-owned. The common lifecycle implementation is no
longer duplicated in NMT.

The independent Archive pane now retains accepted JAR inputs for both listing
and extraction. Borrowed cursors remain open and reuse the existing complete
preflight, CRC/manifest/path limits, staged output publication, naming and
progress behavior. CUT/NDS retain their original composite retirement stages.
JAR declares the standard ZIP metadata wrapper's source-cause link so marked
prerequisites remain retryable before any source release. The wrapper, original
cause and markers remain intact; arbitrary inner-exception graph traversal is
not added.

All 27 focused Shared and 91 focused consumer cases pass, including nine new
Shared and 15 new JAR cases. Initial test-only analyzer findings and incorrect
ZIP exception expectations have corrected successors. The corrected consumer
test exposed a real marker-retention gap, fixed before adoption. The final Full
locked portable build has 921 emitted warnings, zero errors and no introduced
warning identities or scoped findings; dependency outputs were incremental,
so this count does not clear existing diagnostic debt. The Full locked Windows build has 522 warnings, zero errors and no introduced
warning identities or scoped findings. Scoped WinUI code review found no new
issues; native interaction acceptance is still deferred.

Source hashes, committed locks and inherited staging are preserved. Native GUI
workflow checks, clean recursive builds, platform publishes and overall M1-M6
acceptance remain open. Snapshot-deletion failure itself is not forced; known
marked-prerequisite ordering/retry is exercised. Evidence packet: canonical
Shared `TestOutput/nmt-retained-workflows-20261014`; tracked receipt:
`docs/validation/nmt-retained-workflows-20261014.json`.


## Shared PS2 upload mapping adoption - October 14

The application adopts exact Shared
`8ba069e7327c998505b51c24199d23cb373dc9c3`. The page and VRAM
mapping builders delegate the actual 8-to-32, 4-to-32 and 4-to-16 implementations
to Shared. Superseded local kernel bodies and tables are removed. Game eligibility
matrices, THAW-derived gates, caches, upload-format precedence, short-input fill
and unsupported-format copy behavior remain in NMT.

All seven extracted method bodies and six VRAM table declarations match their
donors. Shared's 20 source-compatibility cases pass; Full Media build reports
693 warnings, zero errors and no changed-file findings. Four drafted terminal
checkpoint literals were corrected before execution; kernels were unchanged.
Full locked consumer portable build passes with 1,456 warnings, zero errors and
no new warning identities or scoped findings. All 118 executed affected cases
pass; 16 opt-in cases remain unrun. Full locked Windows build passes with 522
warnings, zero errors and no new warning identities or scoped findings. Source,
locks and inherited staging are unchanged. Evidence packet: canonical Shared
`TestOutput/ps2-upload-mapping-20261014`; tracked receipt:
`docs/validation/ps2-upload-mapping-20261014.json`.

The imported builders retain THUG provenance and are excluded from Shared's root
0BSD terms. Original permission terms remain unresolved and recorded in the
scoped notice; the authored facade/tests use 0BSD. PCSX2-influenced Z/address
kernels and Bethesda's independent BoS mapping are outside this extraction.
These results do not establish new hardware/engine fidelity, GUI/GPU, clean
recursive release, bounded-cache performance or broad diagnostic clearance.

## Previous Shared GEOMETRY prefix and morph adoption - October 14

The application adopts exact Shared
`cc96c3359b4b115b2a75a3751202bbe7028e33ea`. Complete DFF geometry
channels and first morph arrays now execute Shared readers. NMT retains raw
library-word layout selection, full upper-16-bit UV count, UV0 projection,
physical-prefix salvage/default slots, signed count/allocation behavior,
first-morph truncation exceptions, later-target unchecked skips, owned arrays
and original diagnostic ordering. Geometry/material/animation admission stays
application-owned; this extraction does not widen native preview support.

All 41 new Shared cases pass; Full Media build has 693 warnings, zero errors and
no scoped findings. The initial invalid test filter executed no cases; corrected
tests passed on the same build. Full locked consumer portable build passes with
1,456 warnings, zero errors and no new warning identities or scoped findings.
All 182 executed consumer cases pass, including 19 new compatibility cases;
two opt-in cases remain unrun. Full locked Windows build passes with 522 warnings,
zero errors and no new warning identities or scoped findings. Source, locks and
inherited staging are unchanged. Evidence packet: canonical Shared
`TestOutput/renderware-geometry-20261014`; tracked receipt:
`docs/validation/renderware-geometry-20261014.json`.

This pin includes Bethesda's additive layered-material T1/L1 contracts at
`6de667a4`; their presence does not qualify layered renderer/export behavior.
BMT adapter/pin adoption, native GUI/GPU, clean recursive release, other-platform
acceptance and existing diagnostic/advisory debt remain separate open work.

## Previous Shared FRAME decoding adoption - October 14

The application adopts exact Shared
`9d68e1ba008c659a05fd5711440399f8f34ffb21`. DFF frame matrices, signed parent
indices and raw flags now use the shared bounded 56-byte decoder. NMT retains
its count limits, physical-buffer prefix salvage, exact cursors, extension and
hierarchy admission, diagnostic priority and owned frame arrays. No geometry,
skinning, winding, animation or material policy changes in this increment.

Shared's 23 focused tests pass. All 163 executed consumer cases pass, including
18 new frame compatibility cases; two opt-in cases remain unrun. Full locked
portable/Windows builds pass with 1,456/522 warnings, zero errors and no new
warning identities or changed-file findings. Shared Full Media: 693 warnings,
zero errors, no scoped findings. Tested source, locks and inherited staging are
unchanged. Packet: canonical Shared `TestOutput/renderware-frames-20261014`;
tracked receipt: `docs/validation/renderware-frames-20261014.json`.

Existing analyzer/advisory-service debt, native GUI/GPU, clean recursive release
and platform acceptance remain open. BMT adapter/pin adoption remains separate.
The geometry-prefix and morph extraction is a separate unqualified candidate.

## Previous Shared WORLD geometry adoption - October 14

The working application adopts exact Shared
`bafe4090fc75224737a9260ec664d225900fbed3`. BSP WORLD headers, bounded sector
channel decoding and iterative plane traversal now execute Shared implementations.
NMT retains its admitted counts, normal normalization/zero fallback, UV0-only
model, material interpretation, collision-plugin matching and owned arrays.
Unknown plane children still consume one of two slots, and a malformed subtree
preserves its parent's remaining sibling. Extensions start after the full
STRUCT declaration, including opaque suffixes.

Shared also exposes the separately observed 3.7.0.2/64-byte header and explicit
material-last triangle order for Bethesda. NMT continues its explicit legacy
52-byte/material-first path. That addition does not change NMT native admission
or qualify Bethesda's separate adapter.

Shared qualification: 82/82 focused cases pass, Full Media 461 warnings and
0 errors, with no changed-file findings. All 105 executed consumer cases pass,
including 12 new compatibility cases; 12 opt-in corpus cases remain unrun.
Full locked-mode portable/Windows builds pass with 1,456/522 existing warnings
and 0 errors. No introduced warning identities or changed-file findings.
Source, locks and inherited staging are preserved. Evidence is in canonical Shared
`TestOutput/renderware-world-20261014` and its tracked validation receipt.
No GUI/GPU, publish, new game/fidelity or clean-checkout claim. Existing warning
and dependency-advisory debt remains open. FRAME LIST extraction is a separate
candidate; it is not included in this exact consumer pin.


## Shared RenderWare reader adoption - October 13

The working application adopts exact Shared
`443d8b5021af47aab4b8da1dc5605579ece521e0`. DFF/BSP/TXD header reads and DFF
BinMesh structural decoding now delegate to `Slfx77.Multitool.Media.RenderWare`.
NMT retains physical-EOF salvage, header-only acceptance, mismatch outputs and
cursor behavior, original diagnostics, signed indices, supported flags, complete
list triplets and independently owned output arrays. Shared preserves raw values
for other consumers without imposing NMT's native-admission policy. Its version
unpacker does not change NMT's existing layout selection.

Shared's 34 new cases pass, including exact parent bounds, raw unsigned values,
empty batches, cancellation and allocation-free borrowed traversal. Full Media
build passed; eight test-only token diagnostics were corrected and the final
34-case rerun passed with no changed-file findings. All 101 executed consumer cases pass, including eight new compatibility cases;
12 explicit corpus cases remain unrun. Full locked-mode portable/Windows builds
pass with zero errors. The portable build reported 1,459 warnings, including
three new test-array findings; those were fixed and the tests-only rebuild
reported 614 existing warnings. Windows reports 522 warnings, with no new
identities versus its predecessor. All changed files are free of final findings.
Source, locks and inherited staging remain intact. Existing advisory-service
failures and diagnostic debt remain open. Evidence: canonical
`docs/validation/renderware-readers-20261013.json`; detailed packet:
`TestOutput/renderware-readers-20261013`.

The extraction does not qualify new strip winding, HAnim, materials, rendering,
platform-native geometry or animation. BMT adapter/pin adoption is separate;
its PSP size correction and source-copy policy remain application-owned. World,
clump and geometry layouts still need further extraction. PS2 GS/THUG-derived
mappings require their own provenance disposition. Existing native interaction,
other-platform, clean-release and diagnostic-debt gates remain open.


## Previous shared PSP texture layout checkpoint - October 13

The application adopts exact Shared `95ff7d8b68ab96958f20cc86fa0007210583f303`.
NMT's `PspGeTextureDecoder` delegates to
`Slfx77.Multitool.Media.Images.PspGeTextureLayout.SwizzledByteOffset`.
The fixed 16-byte by 8-row calculation is unchanged, including partial mip tile
tails. Existing mesh/level callers still own normalized pitch, encoded bounds,
palette, nibble order and original mip pixels. This reusable helper also allows
Bethesda to use the same address calculation; its adapter adoption is separate.

Shared's 11 address cases and 137 executed consumer cases pass; three explicit
corpus sweeps remain unrun. Actual PSP image and mip comparisons pass for Remix
and both Project 8 revisions. Full locked-mode portable and Windows builds pass
with zero errors and 1,456/522 warnings. The 331/138 newly observed warning
identities belong to Shared files unchanged since the prior pin; changed files
have no findings. Diagnostic debt and unavailable NuGet advisory-service results
remain open. The initial report checker rejected intentional `pending` corpus
cases; its correction reused the passing test report without rerunning tests.
Source/locks/inherited staging remain intact; inherited working edits were not
included in the adoption commit. Evidence: canonical Shared
`docs/validation/psp-ge-layout-20261013.json`.
The exact pin also includes four previously integrated Shared projected-animation
bound refinements since NMT's previous `8e7fe705`; their presence does not qualify
complete animated conversion. Existing native effect, HAnim and winding refusals
remain. PS2 GS and RenderWare extraction require separate implementation and
provenance review. No native GUI/GPU or clean-checkout release claim is made.

## Material checkpoint before PSP adoption — October 13

[BSP/DFF material payload reuse](neversoft-material-payload-20261013.md) retains
raw DFF alpha/FIX metadata through the existing normalized writer. Its bounded
reader preserves material-extension ordering and excludes sibling bytes. DFF's
existing texture/material alpha policy remains unchanged; the raw fields do not
qualify complete GS blend/depth behavior. The native fallback remains in place.
Exact Shared `8e7fe705` is unchanged. Full locked portable/Windows builds pass
with 921/311 warnings, zero errors and no introduced warning identities or
changed-file findings. All 219 executed cases pass, including 30 new and both
real fixtures; thirteen existing explicit corpus cases are unrun. GUI/GPU and
complete animated conversion acceptance remain open.

## October 13 XA conversion, discovery and playback increments

[Standalone XA processing and playback](xa-streaming-20261013.md) use existing
Shared source ownership and publication, retaining the exact pin below. The
committed conversion/discovery checkpoint removes complete payload and PCM
buffers. Its direct-playback successor prepares exact original-channel encoded
bytes and delegates playback to Windows first, optional FFmpeg, then bounded
application XA decoding. Shared owns the player, clock, waveform sessions and
retirement; no completed WAV is required by the new GUI route.

All 40 focused tests pass on the corrected candidate; Full locked portable and
Windows builds pass (921/311 warnings, zero errors). Three introduced analyzer
findings have passing successors; changed files have no reported diagnostics.
Native interaction and actual-corpus fidelity remain open. Encoded preparation,
replay seeking, archive OpenRead buffering and the missing application-codec
waveform cache fingerprint remain explicit limits. Earlier checkpoints and
other acceptance gaps below remain in force.

## Prior codec-cache checkpoint — October 13

The primary application now adopts exact Shared
`8e7fe705633ae390a5d8cc657ba3fdddcb800bf8`. XA/STR and qualified VID1 audio
supply the existing persistent waveform identity contract without moving playback
cursors. Full locked portable and Windows builds pass; 121 executed affected tests
pass, with one explicit corpus case not run. All 16 new cases pass again after
test-only analyzer corrections; changed files have no diagnostics. Native
interaction and corpus acceptance remain open. Details and remaining limitations:
[application-codec waveform identity](codec-waveform-identity-20261013.md).

The XA scratch successor now removes the existing group's repeated managed scratch
allocations while preserving exact PCM and predictor-history hashes in mono/stereo.
See [allocation evidence and scope](xa-kernel-allocation-20261013.md). The existing
Shared pin and all playback/conversion owners remain unchanged. Advanced Shared
fidelity, deferred native acceptance and all program obligations remain active.

The inherited mobile test-layout changes and five per-package baselines now form
a separate [preservation checkpoint](mobile-golden-checkpoint-20261013.md).
All 77 affected cases pass, including 14 new completeness checks; references are
read-only during tests. The current 52 Project 8 / 115 combined-package scope is
explicitly distinct from the historical 88 / 164 aggregate corpus. This preserves
reproducible regression coverage without claiming historical oracle parity.

## Bounded malformed STR audio - October 13

[Malformed STR scratch preparation](str-raw-streaming-20261013.md) now streams
complete raw groups across sector boundaries rather than retaining the whole
encoded soundtrack and decoded PCM. The valid XA route, stereo history, output
layout and video-only fallback result remain unchanged. Synchronous staged output
preserves existing STR ownership; bounded preflight retains source-error ordering.
All 39 affected tests pass, including nine new cases and four inherited GBC
oracle checks with corrected fixture paths and unchanged reference values.
The exact Shared pin remains `8e7fe705`. Native and release acceptance stay open.

## Nested JAR capture - October 13

[Nested JAR admission](nested-jar-capture-20261013.md) replaces its complete
managed package buffer with the existing Shared snapshot owner. The child owns
its captured input independently of its parent, preserving full-read validation,
original entry identity and retryable cleanup. Public byte reads and other nested
formats retain their current behavior. The exact Shared pin stays `8e7fe705`.
All 56 affected tests pass, including 14 new cases. Full locked portable/test
and Windows builds pass with 921 and 311 existing warnings, zero errors and no
changed-file diagnostics. Native interaction and release readiness remain open.

## Historical common implementation checkpoint — October 12

The primary application adopts exact Shared `2d7a030488c7f160999dcb4ad1fb986488a701a2`.
Shared was changed in its canonical repository; the consumer uses a clean pinned
submodule. Seven Explore panes, three independent tools and Settings use the
existing shared shell, layouts, browsing, media, status and operation components.
All five galleries delegate retained preview focus to Shared. Game-specific
schemas, codecs, source interpretation and qualified rendering remain adapters.

This batch removes the extensionless VAG classifier's complete-file allocation
through the existing bounded source probe. RIFF, named-format and Nintendo DSP
precedence, alignment, permissive raw-frame admission and invariant result fields
remain. Models/Levels selector and toggle captions, animation summaries, rig hints
and visibility messages now refresh through the retained window localization owner.
Source, selection, rig, camera, clock and job guards remain unchanged.

The coherent portable application/test build and all-reference Windows build
pass; 126 affected audio checks pass, including 15 new cases. Changed files have
no diagnostics. Existing totals of 1,456 portable/test and 1,054 Windows warnings
remain quality debt. The caption-owner correction is App-only, excluded from the
portable target and qualified by the final Windows build. The native toggle
probe compiles; it was not executed on the desktop.

The current route review found no additional missing common implementation in
its bounded registration/probe scope. This permits the next application pass;
it does not certify every adapter, all rendering or complete migration. Remaining
NMT codec/buffering, material/animation/world semantics, native interaction,
licensing/quality, clean recursive/platform publishes and release readiness stay
open. AWE acceptance and advanced Shared fidelity continue independently.

One source-bound receipt records this batch:
`Multitool.Shared/docs/validation/nmt-common-probe-localization-20261012.json`.
All six milestones and TB1–TB6 remain active. No GUI, WSL or publication occurred.

## Historical component checkpoints

**Previous common gallery-focus checkpoint (October 12):** Audio, Bitmaps and Models join Textures and Video in delegating preview focus to Shared ThumbnailGallery. Bitmap width changes silently rebind the same original occurrence; source-revision checks reject obsolete replacements. Models retain synchronous selection before reveal scrolling and keyboard focus. All five gallery browsers now use one common focus implementation, with source membership and preview callbacks kept in adapters. Exact Shared `82f2fa0a` is adopted.

Shared WinUI537/0 and actual NMT Windows1054/0 pass; no new changed-hunk findings. Three unchanged Shared loop findings remain. No portable suite was repeated for these App-only edits. Native keyboard/filter/width/reveal/replacement/shutdown checks and full program acceptance remain open. [Evidence](../../Multitool.Shared/docs/validation/shared-gallery-focus-followup-20261012.json).

**Previous Shared gallery-focus checkpoint (October 12):** Textures and Video now delegate retained preview focus to Shared ThumbnailGallery, removing their duplicate selection/restoration handlers. Source membership remains in the adapters; filtering and mode changes retain focus without replaying the same preview, while explicit source replacement clears it. Exact Shared `118eb9a8` is adopted.

Shared WinUI and actual NMT Windows builds pass with no new changed-hunk findings. Three unchanged Shared loop findings and thirteen unchanged Video style findings remain. Native interaction acceptance is pending; portable suites were not repeated for this App-only change. [Evidence](../../Multitool.Shared/docs/validation/shared-gallery-focus-20261012.json).

**Previous Shared input-retirement checkpoint (October 12):** The generic failure-marker collector now lives in Shared Core. NMT retains a 30-line adapter with its existing marker schemas and synchronous-disposal adapter. Ordered, reference-deduplicated cleanup remains deferred and retryable. Exact Shared pin `04a4559d` is adopted.

Five Shared API tests and 57 unchanged consumer cases pass; portable, test and Windows builds have no changed-file findings. Six actual CLI cases preserve 63 capability descriptors and help. Existing diagnostic debt and native/platform/release acceptance remain open.

[Evidence](../../Multitool.Shared/docs/validation/shared-input-retirement-20261012.json).

**Previous VID1 bridge retirement checkpoint (October 12):** The unused
native VID1 sample-delivery bridge and its obsolete startup predicate are
removed. Active VID1 decoding, source ownership and Shared native playback
are unchanged; Shared remains the sole native sample/seek/transport owner.
The three production seek-anchor tests and their assertions remain; only
the obsolete ten-case legacy-start theory is retired. Exact Shared
`4f881c59` and committed dependency locks are unchanged.

Full portable/test/Windows builds pass without scoped findings. The existing
affected cohort reports 27 passes, including all three retained anchor cases;
no tests were added. 6 actual CLI compatibility cases preserve
descriptors and help. Native startup, clocks, seeking, source replacement,
GUI interaction, broader fidelity and all quality/platform/release acceptance
remain open. Original staging, README, locks and peer state are preserved.
[Evidence](../../Multitool.Shared/docs/validation/nmt-vid1-bridge-retirement-20261012.json).

**Previous Scripts/Archives checkpoint (October 12):** Sectioned QB now parses
borrowed ranges without a complete encoded array. It preserves full-source
admission, declared-size boundaries, token/pointer rules and terminal position.
DTRZ reuses Shared bounded snapshots and transactional publication, validating
complete encoded and decoded members before destination creation. Pending
decoder/snapshot cleanup stays ordered before the original source; earlier
outputs survive a later member failure. Existing GUI and CLI operations adopt
these paths directly. Exact clean Shared `4f881c59` is unchanged.

Full portable/test/Windows builds pass without changed-file findings. All166
affected cases pass,25new; six explicit corpus cases remain unselected. Four
actual PS2/GC archived QB members and one tiny N-Gage DTRZ producer match known
fields or independent bytes. Three real CLI runs preserve QB output and DTRZ
partial success; six compatibility cases preserve63 descriptors/help. The
allocation cases bound workspace below2MiB for16MiB encoded QB and4MiB decoded
DTRZ fixtures. Native interaction, broader formats/fidelity and quality/platform
readiness remain open. Explicit byte/path APIs and existing StringW interpretation
remain unchanged. Original staging/README/locks and peer state are preserved.
[Evidence](../../Multitool.Shared/docs/validation/nmt-script-archive-streaming-20261012.json).

**Previous VAG/KVAG checkpoint (October 12):** This commit keeps exact clean
Shared `4f881c59`. VAGp, raw SPU, chunk-interleaved stereo and KVAG conversion
use bounded windows through the existing operation, Shared WAV/output ownership
and retained sources. GUI scan/rows/metadata/export/audition and normal or renamed
CLI use source paths. Classification reads six bytes for ordinary candidates;
competing mobile signatures and extensionless policy retain their existing gates.
KVAG DAT admission preserves its complete extent and 64 MiB mobile limit.

Full portable/test/Windows builds pass without changed-file findings. All170
affected checks pass,35 new, including one actual archived Zodiac song matching
independent FFmpeg PCM; two additional independent all-nibble checks pass.
Two actual portable CLI runs validate12 complete WAV outputs and collision
names against independent samples. Native interaction, broader codec/corpus
fidelity, remaining buffering and full quality/platform readiness remain open.
Source inputs, exact pin and original staging/README/locks/peer are preserved.
[Evidence](../../Multitool.Shared/docs/validation/nmt-vag-streaming-20261012.json).

**Previous SND checkpoint (October 12):** NMT `7f26565a` records exact clean
Shared `4f881c59`. Shared output-writer retirement replaces PCM's local lifecycle
and serves bounded SND conversion. SND retains engine state across windows, odd
sample counts, decoded-RIFF admission and original format diagnostics. Loose
path/GUI metadata and GUI export/audition/normal or renamed CLI use source routes;
explicit prepared bytes keep precedence. Forward SND uses the existing bounded
snapshot because admission requires its complete actual extent.

Locked restores and Full portable846/0, tests613/0, Windows1057/0 pass with zero
scoped findings. Shared10 checks and NMT178 ordinary/2 real-source oracle cases
pass;25 synthetic cases are new. Six CLI compatibility cases preserve63
descriptors/help;4 conversion runs produce6 exact-sample outputs. Sixteen other
explicit corpus cases are unselected. All jobs are terminal and source/pin are
committed; original staging, README, locks and peer bytes remain preserved.
Native GUI, broader fidelity, quality and platform readiness stay open.
The VAG successor above closes that source/classification gap; other workflow work remains.
[Evidence](../../Multitool.Shared/docs/validation/nmt-snd-streaming-20261012.json).

**Previous PCM metadata checkpoint (October 12):** NMT `be3d762f` keeps exact
clean Shared `6d6c50c6`. Seekable sources read only headers; forward-only sources
verify the first declared data extent through bounded reads without payload
arrays or snapshots. The existing GUI worker delegates duration to the portable
probe, retaining source leases, cancellation and publication guards. RIFF rules,
nullable duration and ordered retirement remain shared with conversion.
Full portable 311/0, tests613/0 and Windows311/0 pass with zero scoped findings.
149 affected cases/15new and six CLI compatibility cases pass; nine explicit
corpus cases are unrun. Source is committed, jobs are terminal and closed logs
are losslessly compressed. Native/corpus and all M1-M6/TB1-TB6 remain open.
The SND successor above closes that source conversion/metadata gap.
[Evidence](../../Multitool.Shared/docs/validation/nmt-pcm-metadata-20261012.json).

**Previous Xbox PCM checkpoint (October 12):** NMT `69cb456d` keeps exact
clean Shared `6d6c50c6`. GUI conversion/audition and normal/disambiguated CLI
execute bounded complete-block decoding through the existing operation.
Exact samples, RIFF rules, byte-payload precedence, decoded-size cap, errors,
stems and ordered output/input retirement remain. Full portable 311/0,
tests613/0 and Windows311/0 pass;120 affected cases/22new pass, nine explicit
corpus cases unrun. Six CLI compatibility cases and four actual conversion
runs/six exact-sample WAVs pass. Zero scoped findings; native/corpus and full
rollout remain open. The successor above closes PCM metadata; other buffering
paths remain separate.
[Evidence](../../Multitool.Shared/docs/validation/nmt-xbox-pcm-streaming-20261012.json).

**Previous Shared staging adoption (October 12):** NMT `d32be326` records
clean exact Shared `6d6c50c6`. Late-platform processing now delegates typed
bounded staging and retryable partial-file cleanup to Shared. Codec, byte/raw
routes, exact range/alias checks, strict publication and source/result ownership
remain. Full portable846/0, tests613/0 and Windows1057/0 pass with references
rebuilt;139 affected tests and six CLI cases pass. Shared46 checks pass.
Zero new scoped findings; inherited diagnostics remain. Native/corpus, quality
and platform release readiness stay open. The current successor above closes that source-conversion/dispatch gap.
[Evidence](../../Multitool.Shared/docs/validation/shared-process-input-owner-20261012.json).

**Previous conversion/audition checkpoint (October 12):** NMT `961fce26` retains
exact clean Shared1fdede08. Physical FSB and archived late-platform processing
now use bounded ranges/staging, preserving raw physical MP3/XMA and byte APIs.
Existing strict publication and ordered retirement protect inputs/outputs.
139 affected cases/16new pass, two explicit corpus sweeps unrun; portable/test/
Windows builds and six CLI cases pass. Zero new scoped findings; two inherited
exact-header warnings remain. Native/corpus and global rollout stay open; general
Core factory hardening remains backlog; the Shared process-input successor is above.
[Evidence](../../Multitool.Shared/docs/validation/nmt-late-platform-conversion-20261012.json).

Previous metadata checkpoint:

**Previous metadata checkpoint (October 12):** NMT `6b9634e5` retains exact clean
Shared `1fdede08`. Late-platform MPEG, single-stream FSB3 and XMA1 metadata uses
one strict borrowed span/stream parser. Loose/archive scans retain format and
nullable duration; XMA unknown duration is prepared without another probe.
Existing bounded ranges/snapshots and ordered retryable cleanup remain owners.

Full portable 311/0, tests613/0 and Windows311/0 pass.99 affected cases/21new pass;
two explicit corpus sweeps were not selected. Six actual CLI cases retain all63
descriptors/help. Initial new test/UI findings have passing successors; two
inherited exact FSB header comparisons remain quality debt. Native interaction,
corpus, advanced fidelity and release gates remain open. The conversion successor above removes the remaining late-platform
FSB conversion/preview buffering while preserving current conversion rules.
[Current source and next gate](../../Multitool.Shared/WORKING-STATE.md).
[Source-bound evidence](../../Multitool.Shared/docs/validation/nmt-late-platform-metadata-20261012.json).

Scripts native original-byte Contents `ae69731e` and PMF metadata `d9691763`
retain their own recorded receipts. Shared picker prerequisite `3cf83f1b` is
committed; the narrow BMT Archive Browser patch is prepared but unapplied pending
its owner's deliberate pin adoption. AllM1-M6/TB1-TB6 remain active independently
of advanced shared rendering/export work.

**Previous static-DDM checkpoint (October 12):** The central
[current component matrix](../../Multitool.Shared/docs/application-migration-workflows.md#neversoft-current-migration-october-11)
records the exact consumer checkpoint and Shared `49beb855`. Strict ordinary
static DDM now uses the Shared Blender implementation. Source-exact saved-file
checks and all 168 distinct affected checks pass; the legacy alpha heuristic is
recorded separately as a compatibility repair. Actual portable/Windows builds
have no scoped findings, and both CLI payloads preserve all 63 descriptors/help.
Native GUI interaction, renderer/animation parity and release readiness remain
open. The six milestones and TB1-TB6 are still active; specialized game paths
remain until their corresponding parity passes.

**Model/GBA registration and Viewer publication (October 11):** Models/Levels,
animated Blender and common CLI exports invoke the same registered GLB/Blender/
Both writers, preserving exact documents, options, source/rig leases, tokens and
publication observers. GBA item/batch registrations retain Viewer versus
Interchange, static-pose and naming policies. Pre-canceled batches still return
their original receipt. Confirmed first-writer outputs survive later failures.

Non-GBA animated GLB retains its existing Viewer graph and generated payload;
Shared stages its exact bytes and replaces only completed output. GBA uses the
same portable helper. Final validation protects the known main source path; failed
or canceled publication preserves the previous destination and cleans its stage.
Additional companion-alias coverage remains a separate gap.

98 focused cases plus the separately configured original Blender 5.1 smoke pass;
15 cases are new. The initial skipped smoke remains recorded. Full portable and
Windows compilation have no changed-file findings; broader warning debt remains.
Both actual CLI payloads preserve all54 preceding descriptor fields/schema/help
and report63 operations. Frozen source binding and post-build WinUI review are
recorded in the central receipt. Exact Shared `d9f9aec5` is unchanged. Native picker,
source replacement, cancellation and partial-output presentation checks remain open.
[Evidence](../../Multitool.Shared/docs/validation/nmt-model-export-registry-20261011.json).

**Blender lifecycle extraction (October 11):** NMT now executes Blender through
Shared's existing owning streaming process, with streamed standard input and
bounded diagnostic output. Helper discovery, package/importer bytes, literal
arguments and `.tmp.blend` stage naming remain. The existing owning transaction
retires the process, producer and readers before the stage and prepared inputs.
Failed retirement stays retryable in the existing GUI workflow or command owner;
animation source leases remain behind those inputs. Pane shutdown defers animation
teardown until failed export retirement succeeds, avoiding a lease-completion cycle.

All 52 selected Shared process checks and 95 NMT checks pass, including 17 new
cases and the configured original Blender 5.1 smoke. The unchanged locked-stage
regression caught exception precedence; the repair preserves the original
transaction profile. Final portable and Windows builds have no changed-file
findings. Windows required rebuilding the actual x64 Processing reference before
its application-only gate. Initial failed receipts and their passing successors
remain recorded; broader warnings and the exact 17 upstream exception are separate.
Both CLI payloads retain all 63 descriptors, schema and help. The actual Windows
CLI converts the Xbox THPS2X boombox to an 842,812-byte GLB and 1,163,148-byte
Blender file. This qualifies process integration, not visual or animation fidelity.
Exact Shared `eca28fb0`, frozen source binding and the post-build WinUI review are
recorded in [the receipt](../../Multitool.Shared/docs/validation/nmt-blender-lifecycle-20261011.json).
Native picker, replacement, cancellation, failed-cleanup retry and language/focus
acceptance remain open. No GUI interaction or release readiness is claimed.

**Static DDM shared writer adoption (October 12):** The default application Blender
exporter now adapts strictly admitted ordinary, opaque, unlit DDM into Shared's
versioned writer, package and importer. Explicit capability refusal retains the
specialized exporter; processing failures never select a fallback. Placed PSX
layouts, skins, animation and unsupported material behavior remain outside this
initial profile. Source normals are preserved; preview smoothing is not applied.

Exact Shared `49beb855` adds bounded diagnostic-only execution to the existing
streaming owner and retains generated Blender packages/stages behind pending
process retirement. Richer skinned inverse-executable ownership remains separate.
Models now preserves complete immutable per-item fidelity warnings after partial
failure/cancellation and exposes them through Shared's native details view. Its
localized selector displays at most 256 warning lines per page; navigation closes
the flyout. No source/handler/lease is held by those copied diagnostics.

Actual Windows standalone-source CLI export produces an 876,848-byte GLB and
2,805,257-byte Blender file. The temporary original DDM/DDX fixture pair is removed;
the original corpus and earlier placed CLI export remain unchanged. Saved-file
source geometry, normals, UV/color, hierarchy, material bindings and original PNG
bytes/RGBA checks pass; both configured saved-file checks now pass. The initial physical-memory
admission failure remains recorded alongside its passing retry. All 77 Shared
and 91 NMT affected cases pass without skips; 31 are new. Portable312/0,
tests620/0 and Windows332/0 have no scoped findings. Existing global debt remains.

**Deliberate compatibility repair:** Shared retains the authored opaque texture
alpha. The legacy helper incorrectly applied its PS2 luminance-transparency
heuristic solely because DDM metadata existed. For the measured first boombox
texture, all 524,288 RGB pixels are exact; 520,926 alpha values changed in the
legacy output, with maximum byte difference 255. Every RGB byte remains exact; each legacy alpha
deviation follows its explicit BT.601 rule within one byte of generated-PNG
quantization. Current output is checked against
the complete original RGBA. Legacy comparison separately requires exact RGB and
accounts for every generated-alpha deviation using the documented heuristic.
This establishes prepared-source policy, not original-game framebuffer parity.

[Actual saved-file front render](../../Multitool.Shared/TestOutput/nmt-static-ddm-blender-20261011/boombox-front-review.png)
is static Blender evidence, separate from native preview and animation acceptance.
Desktop diagnostics keyboard/resize/theme/localization, original-game rendering,
advanced formats and global/platform/release work remain open. ImageSharp stays
at 3.1.12; no upgrade or license key was introduced.
[Source-bound evidence](../../Multitool.Shared/docs/validation/nmt-static-ddm-blender-20261011.json).

**Archive, texture and bitmap registration (October 11):** Existing GUI/CLI
callers now invoke 17 archive, 15 texture and one bitmap executable registration
through Shared's registry. Format admission retains exact requests, progress,
options, counts, source/companion ownership and worker boundaries. Conditional
PAK/disc/NextGen routes keep their original dispatcher. Bitmap CLI reporting keeps
dimensions, automatic-width and mip counts, with original fail-stop exceptions.
GUI expected failures retain successful outputs and continue.

Bitmap failure normalization now carries retryable cleanup owners. A job-local
cancellation observer and terminal results preserve owners even when Shared
consumes cooperative cancellation or skips a completion callback. The native
pane drains workers and presentation before retaining failed inputs ahead of its
original source lease; explicit retry remains available. Embedded CLI commands
keep failed retirement in their own command lifetime, without a static singleton.

109 focused checks and the separately enabled original real-game TIFF regression
pass; 21 cases are new. Initial portable S6966 in a ZIP fixture and Windows S1854
on an unused assignment were repaired by narrow successor builds. Final tests
and Windows compilation have no scoped findings; existing warning debt remains.
Both actual no-GUI payloads preserve all21 preceding descriptors and help, with
54 executable entries. Actual bitmap/archive smoke outputs pass. Post-build
WinUI review and final source binding are recorded in the central receipt. Exact Shared `d9f9aec5` stays unchanged.
Native export/replacement/cleanup interaction, conditional registration, existing
buffering and broader quality/fidelity/platform/release gates remain open.
[Evidence](../../Multitool.Shared/docs/validation/nmt-extraction-bitmap-registry-20261011.json).

**Managed audio registration (October 11):** 17 existing managed format families
and companion-dependent SEQ now have executable registrations through one
format-admission adapter and the unchanged audio handler. WAV is explicitly a
copy operation; SEQ declares its VAB companion. Existing synthesis notices and
PSS codec limits remain. Common GUI/CLI inner dispatch uses the same registration
helper and builds only the matching item registry. Conditional formats retain
legacy dispatch. CLI retirement retries, GUI worker/source leases, bank/cue paths,
effective rates, payload precedence, names, results and original tokens remain.

All 94 selected checks pass without skips, including seven new registered cases
and existing decoder, CLI, retirement and script regressions. Actual portable
runtime/test (927/0) and Windows application-only (332/0) compilation have no
scoped findings. Both CLI payloads report 21 executable entries while preserving
schema, original script/video fields and help text. Post-build WinUI review found
no blocker. Exact Shared `d9f9aec5` remains unchanged. Native export/replacement,
conditional codec registration, existing buffering/cancellation limits and global
quality/platform/release acceptance remain open.
[Evidence](../../Multitool.Shared/docs/validation/nmt-managed-audio-registry-20261011.json).

**Earlier executable script checkpoint (October 11):** `ApplicationOperations`
composes the unchanged video registration with `script.export` and
`script.export.batch`. Existing QB/TRG CLI commands and the retained GUI exporter
invoke these typed registrations. One existing script handler backs item and
Shared sequential batch; sources, captured parses, leases, original tokens,
publication receipts, callbacks and output conventions retain their owners.
Capability schema/video fields remain unchanged, with two additive managed script
entries. This is an executable subset, not a complete codec or operation catalog.

All 27 selected checks pass without skips, including four new registered-script
cases and unchanged QB/TRG compatibility tests. Actual portable runtime/test
compilation (927/0) and Windows application-only compilation (332/0) have no scoped
findings. Both CLI payloads preserve root/capability help and the video descriptor
while reporting the actual script operations. Post-build WinUI review found no
blocker. Exact Shared `d9f9aec5` stays unchanged; native script export/source
replacement interaction, conditional audio registration and wider acceptance remain
open. [Evidence](../../Multitool.Shared/docs/validation/nmt-script-registry-20261011.json).

**Contextual dependency controls (October 11):** NMT adopts exact Shared
`d9f9aec5`. Its reusable native `WorkflowPathSelector` supplies wrapping path
status and localized browse/reset controls. Retained native expanders place
Blender choices beside Models/Levels export and SoundFont/FluidSynth choices
beside Audio output. The mixed global dependency drawer and source-toolbar
command are removed; global settings contain theme and language. Existing
window picker/admission/settings ownership, source, jobs and previews remain.
Expansion lasts for the session; MIDI options have a capped scrolling body.

Shared and actual Windows/portable application builds pass. The initial Windows
nullable finding was repaired; final Windows application-only (332/0) and
portable (745/0) builds have no scoped findings. Both payloads pass no-GUI CLI
smokes with unchanged root help and capability schema/operations. Scoped WinUI
review found no blocker. Native resizing, long strings/High Contrast, keyboard
focus, picker cancellation/reentry/close and retained language/preview checks
remain open, along with existing diagnostic and release obligations.
[Evidence](../../Multitool.Shared/docs/validation/nmt-workflow-dependencies-20261011.json).

**GOB browsing and extraction (October 11):** A single validated chunk copier now
feeds Shared's independent seekable snapshots and the existing transactional
publisher. Actual archive-source browsing and GUI/CLI extraction no longer create
a complete concatenated file array. Stored/decoded chunk buffers, compressed
inflate scratch, parsed indexes and nested parent-container arrays remain explicit.
The compatibility byte API, chunk order, seed-zero checksums, trailers, names,
2 GB admission and callback counts remain. Failed later extraction preserves its
prior destination and already published files. The existing publisher's conservative
protected-source alias/content guard now applies to both GOB and companion paths.

All 50 executed checks pass, including 18 new cases and streamed configuration
bytes from all three identified DS carts; four unchanged corpus sweeps remain unrun.
Portable production/test compilation passes. Four test-token findings were repaired
with a tests-only rebuild (620/0); the Windows application-only build passes (332/0),
both with no scoped findings. Shared's exact pin and qualified dependency bytes are
unchanged. Three local test functions retain descriptive comments because XML
API documentation applies to type/member declarations; their parent methods have
XML documentation. Native archive/source replacement, storage-fault interaction,
per-chunk buffering and wider platform/quality/release acceptance remain open.
[Evidence](../../Multitool.Shared/docs/validation/nmt-gob-cursors-20261011.json).

**Owning conversion integration (October 11):** NMT now adopts exact
Shared `9a15962e`. Strict and mobile audio conversion use its owning process entry;
failed retirement retains the process, output stage, prepared input and source
in that order. Original failures and caller cancellation tokens survive translation.
The actual CLI conversion boundary retries retained cleanup before reporting an
ordinary failure; a failed retry preserves its owner and stops further admission.
GUI batches retain their existing owner projection. Legacy runner and transaction
contracts, the worldzone regression and orphan regression remain unchanged.

All 148 selected checks qualify, including 28 new ownership cases and two existing
explicit real AMR/Vorbis golden-PCM conversions. Three older stage-cleanup cases
were strengthened for the accepted retention order: input stays while stage cleanup
is blocked, then both retire after the handle is released. Their original failure,
token, source and prior-output assertions remain. Initial failures are retained.
Corrected Full portable, tests-only and Windows builds pass (927/0, 620/0 and
976/0), with no scoped findings; these warning totals do not clear repository debt.
The receipt binds the frozen compiled bytes to committed source and the recorded
pin. Actual GUI replacement/fault interaction, unmarked prepared-input cleanup,
clean recursive builds, platform publishes and full program acceptance remain open.
[Evidence](../../Multitool.Shared/docs/validation/nmt-owned-conversion-20261011.json).

Earlier streaming checkpoint (`27a3742f`):
Shared `d6a3dd00` now owns the Windows jobs used by streaming decoders. Input
release follows confirmed retirement of assigned processes, the root and pending
callbacks; failed cleanup retains the same owner for retry. A naturally exited
root remains distinct from a live process-assignment failure. Seven new tests
pass; all 167 selected Shared checks qualify after two memory-watchdog-sensitive
checks pass a targeted retry under unchanged policy. Actual NMT Full portable
and Windows builds pass (1361/0 and 977/0), with no scoped findings. All 29
selected VID1 checks pass without skips, including real audio EOF/seek parity
and native video conversion. This does not establish GUI A/V timing or quality.
Ordinary conversion runner/stage ownership was still open at this earlier
checkpoint; the current integration above addresses its marked failures. Children created before job assignment and non-Windows exited-parent
orphans remain outside this guarantee. Existing warnings, clean recursive
restores, platform publishes and release acceptance remain open.
[Evidence](../../Multitool.Shared/docs/validation/nmt-streaming-job-retirement-20261011.json).

Earlier mobile checkpoint (`9911e037`): OGG, AMR and MP3 conversion reuses Shared
prepared inputs, the existing
strict PCM16 publisher and shared-backed process runner. It preserves admitted MP3
ranges, recovery notices, diagnostics and the 120-second deadline while forwarding
job cancellation and removing the complete output-WAV read. Failed output cleanup
preserves the primary exception and retained path; normal decoder failures retain
their original result. All 224 focused checks and two identified AMR/Vorbis golden
PCM conversions pass. Full portable and Windows application builds pass; seven new
test findings were repaired through a test-only rebuild, with no production rerun.
Encoded probes, managed-codec cancellation, actual mobile MP3/native playback,
injected prepared-input cleanup and stronger canceled-child shutdown guarantees
remain open. This receipt precedes the owning runner and input/stage integration above;
its original pin and bounded best-effort cleanup evidence remain historical.
[Evidence](../../Multitool.Shared/docs/validation/nmt-mobile-conversion-20261011.json).

Failed-input projection now retains async-only owners, including Mobile's actual
`MediaInputOwner` marker. Single/list markers preserve existing synchronous and
dual-interface behavior, stage order, reference deduplication and cached lookup.
The source lease remains behind incomplete retirement and failed retries. All 58
selected lifecycle checks pass, including three new regressions; two unchanged
explicit real-codec cases were excluded. Affected portable Full and Windows
builds pass without changed-file findings. This does not qualify stronger native
or child-process shutdown. Exact Shared pin remains unchanged.
[Evidence](../../Multitool.Shared/docs/validation/nmt-async-retirement-20261011.json).

Earlier capability checkpoint: the `capabilities` CLI wrote Shared's invariant JSON for NMT's actual
registered executable video operation and its declared platforms/dependencies.
It does not probe installed codecs or claim a complete codec catalog. Existing
routes retain their display banner; capability JSON has none. Borrowed output,
cancellation and culture invariance pass six focused checks. Portable and Windows
builds and actual CLI smoke checks pass; the one introduced test finding was
corrected through a test-only rebuild. Windows root help uses the existing
`--no-gui --help` route. The registry test retains inherited corrections for six
already implemented commands, with the new route bringing the count to 99.
Exact Shared pin remains unchanged; native interaction, clean builds, published
binaries and the wider program remain open.
[Evidence](../../Multitool.Shared/docs/validation/nmt-capabilities-20261011.json).

Archive video discovery now applies the original TGR/SMO admission rules through
source cursors rather than requesting complete encoded arrays. TGR reads four
bytes; seekable SMO reads sixty and its actual length. Unknown-length or forward
SMO uses Shared's bounded-memory snapshot. Other suffixes remain name-only.
Cancellation reaches the scan; failed cursor/snapshot cleanup retains its source
lease for retry. Pane shutdown drains admitted scans before preview retirement.
All 54 selected checks pass, including 20 new admission/ownership cases; two
unchanged explicit corpus sweeps were excluded. Portable production compiled;
two test-only errors were repaired through a passing tests-only build. Windows
compilation passes, with nine shifted pane diagnostics matching the preceding
build and no introduced finding. Real archive GUI replacement/shutdown, legacy
internally buffering sources and peak-memory/throughput checks remain open.
Exact Shared runtime and pin are unchanged.
[Evidence](../../Multitool.Shared/docs/validation/nmt-video-discovery-20261011.json).

Video status presentation reuses the existing Audio/Bitmap catalog labels.
Changing language refreshes the retained status cell, badge and full metadata
through Shared's existing notifications. Pending stays blank in the table and
uses its existing localized metadata label. The underlying status, sort identity,
source, checks, jobs, playback and CLI remain unchanged. One affected Windows
build and scoped WinUI review qualify implementation; actual English/pseudo
switching with a retained nonpending video row remains open.
[Evidence](../../Multitool.Shared/docs/validation/nmt-video-status-localization-20261011.json).

Previous caller checkpoint: Audio callers now omit encoded payload arrays for renamed CLI ADX/AT3/KAT/VID
and GUI ADX/uncued KAT export and ADX preparation. Existing operations preserve
output stems, PCM, errors/skips, source lifetime and cue-aware banks. Physical
GUI AT3 keeps its original preparation because the path fallback can miss late
RIFF metadata. All 62 affected checks pass, 12 new; the warmed ADX caller allocates
144,688 bytes with an 8 MiB encoded tail. This is a caller-thread regression check,
not a codec peak-memory benchmark. Portable and Windows builds pass without new
final scoped findings. Mobile detection, ATRAC fallback buffers and native
acceptance remain open. Exact Shared runtime and pin are unchanged.
[Evidence](../../Multitool.Shared/docs/validation/nmt-audio-callers-20261011.json).

DS texture previews now supply exact source palettes to Shared's existing native
inspector from the same cached bank read. Original ordered words, duplicates,
unused bit 15, parameters and bank occurrence/generation remain distinct from
expanded colors and authored or inferred transparency. Preview cancellation,
clearing and authored-level changes use the existing source lifetime and image
control; other formats retain their decoded images. All 86 affected checks pass,
including 43 new palette/preview cases. Fourteen unchanged explicit corpus sweeps
were intentionally not repeated. Native swatch interaction, source replacement,
language/theme/DPI and broader fidelity remain acceptance work; this does not
complete the application. Shared runtime and the exact pin remain unchanged.

Carved N64/GBA entry streams now reuse the existing bounded raw snapshot factory,
shared with buffered archive entries. `ReadEntry` still returns an independent
array; asset ordinals, actual payload lengths, duplicate occurrences, cancellation
and logical seek behavior remain. One Explore source owner and its existing lease
serve both entry adapters; the cursor owns only its private delete-on-close file.
Initial ROM loading/carving and explicit array APIs remain materialized.
All 58 affected checks pass, including 27 added cases and the unchanged buffered
snapshot and file-stream regressions. A warmed 8 MiB opening allocated 1,240 bytes
versus 8,388,696 for the original clone, taking 11.942 ms versus 2.085 ms. This is
one allocation/time observation, not a peak-memory or throughput guarantee;
copying/hash time and per-cursor temporary disk remain O(payload size).
Full portable928/0 and App-only Windows333/0 builds pass with no changed-file
findings; no rerun was needed. Native browsing, storage faults, broader
corpus/platform and release acceptance remain open. Exact Shared runtime and pin
are unchanged.
[Evidence](../../Multitool.Shared/docs/validation/nmt-carved-stream-20261011.json).

JAR OpenRead now captures a fully validated member through Shared's bounded
generated snapshot and the existing owning cursor. One bounded copy/CRC routine
serves both the retained array API and streaming path, preserving original
central-directory identity, size limits, extent/CRC errors, filesystem membership,
serialization and source ownership. All82 affected checks pass,13 new, including
all11 original JAR regressions and58 buffered/carved/file-stream checks affected
by the generalized capture factory. Cursors survive source retirement; malformed
members cannot publish a partial snapshot. A warmed8 MiB member opening allocates
1,808bytes versus8,389,096 through the retained array API, taking15.500ms versus
9.443ms. These compare the current two paths, not a frozen pre-change reader;
temporary disk, complete validation and decoder costs remain. At that checkpoint,
public extraction still allocated arrays; the successor below replaces that path.
The explicit array API and nested ZIP container buffering remain. Full portable
928/0 and App-only Windows333/0 introduce no changed-file finding; no gate rerun
was needed. Native, storage-fault, broader corpus/platform and release acceptance
stay open.
[Evidence](../../Multitool.Shared/docs/validation/nmt-jar-stream-20261011.json).

Public JAR extraction now preflights through the same bounded copy/CRC routine
without allocating member-sized arrays. Each member is validated into a private
snapshot before destination creation, then Shared staged publication writes the
complete final file. Original paths, limits, overwrite policy and callback order
remain. Cancellable staged replacement deliberately preserves existing final
files on prepublication failure, while earlier published files survive a later
failure or cancellation. Working buffers are bounded; the snapshot and staged
output require O(largest member) temporary disk.

Archived SFD/Bink conversion now opens the source stream and uses Shared's
`MediaProcessInputFile`, retaining the original array ceiling and filename-derived
or planned output stem. The existing path converter preserves progress, audio
mapping, cancellation and staged outputs. The source cursor closes before
conversion, and the prepared input remains owned until process drainage completes.
Retirement failures preserve the primary exception, ordered owners and any
completed conversion result; they are surfaced rather than silently discarded.
Game codecs, loose conversion and native playback retain their existing paths.

All 61 affected checks pass, including 28 new extraction/media cases, all 11
original JAR regressions and the existing stream/operation checks. Final Full
portable 928/0 and App-only Windows 333/0 introduce no changed-file findings.
Thirteen initial analyzer findings were repaired, and the synthetic helper types
now live in matching files. Converter tests exercise actual probe/runner and
publication code through deterministic seams; they do not claim new real-codec
or native playback acceptance. Exact Shared runtime/pin remain unchanged.
[Evidence](../../Multitool.Shared/docs/validation/nmt-jar-media-20261011.json).

The earlier caller-buffering candidate and mobile compressed publication are now
captured by their separate receipts above. Encoded probe/cursor work remains
separate. BMT Archive Browser picker adoption is the next coordinated candidate,
including its MainWindow constructor hunk and canonical checkout ownership.

The [route disposition](#route-disposition) separates remaining parser/codec/world
implementation from native acceptance and global quality/platform/licensing work.
Follow [WORKING-STATE](../../Multitool.Shared/WORKING-STATE.md) for active files.
Bethesda's offered BSA tools are the next coordinated adapter candidate; its
composition and pin remain peer-controlled until an exact handover is agreed.
Classic QB sources now use a bounded 64 KiB token window, retaining one grammar
and the original sectioned parser as a buffered exception. Metadata, uncached
details and GUI/CLI export pass their existing cancellation token; acquired
cursors and forward-input snapshots retire under the existing source leases.
177 affected checks pass, including 29 new cases and the existing QB corpus;
43 revised test-call cases pass again. Portable and Windows builds pass. Ten
new cancellation-call analyzer findings were repaired; inherited diagnostics
remain. Sectioned buffering, parsed-graph costs and native acceptance stay open.
VID1 readiness now respects the admitted queue capacity while preserving normal
six-frame preroll, the 500 ms deadline, exact timestamps and recovery behavior.
Audio retains the complete validation scan's headers and counts over its protected
input; initial playback and replay avoid a redundant pre-output scan while
streaming through the existing Ogg/PCM process and native player owners.
All 156 affected checks pass, including 12 added cases for small-queue playback
and seeking, immediate headers, replay bytes, backpressure and cancellation.
Full portable and Windows builds pass with zero changed-file findings; inherited
diagnostic debt remains. Native first-frame display/A/V timing and broader codec
fidelity stay open. STR metadata now reuses audio presence from its completed
frame-sector census instead of searching the sectors again. Standalone detection,
timing, grouping, XA validation, predictor history and source owners remain.
123 affected checks pass, including 20 new raw/CDXA cases and the existing
4,035-candidate video manifest with 331 accepted STR inputs. Final Full portable
928/0 and App-only Full Windows333/0 introduce no diagnostics; two initial findings
were repaired, while inherited debt remains. Native first-frame/A/V acceptance
stays open. GBA CLI exports now report confirmed writer outputs before a later
writer fails or cancels. The same observer reaches ordinary/static models;
normal success output, original errors, file/triangle counts, exits, clip order
and source ownership remain. Five new cases cover real GBA GLBs and the actual
static/animated CLI; 47 affected checks pass, with one original unconfigured-
Blender smoke skipped. Thirteen actual Khronos validations report zero issues.
The unchanged 217-clip sweep was not repeated. The current receipt records final
builds and exact source; this is not a native or animated-conversion parity claim.
[Evidence](../../Multitool.Shared/docs/validation/nmt-gba-retained-cli-20261011.json).
Seven sibling CLI commands now reuse the same reporter through the existing
ExportFiles loop. Mixed and duplicate-stem batches retain confirmed relative
outputs, continue after individual failures and preserve original counts, errors,
options and exits. Cancellation retains prior outputs and propagates its token.
Eight added cases and a repaired positive PSX fixture yield 58 affected passes,
with one existing unconfigured Blender smoke skipped. Nineteen actual GLBs pass
Khronos validation with zero issues. The positive fixture uses the existing valid
layout instead of NOPE; original success assertions remain, and a separate
malformed-layout rejection test passes. Production readers and the unchanged
worldzone regression are preserved. Eight initial test I/O analyzer findings are
fixed; final test-only620/0 and App-only Windows333/0 builds introduce none.
Production inputs are unchanged from the passing Full portable build; all18
previously qualified references remain fixed. This is not clean recursive,
Linux, GUI or publish acceptance.
[Evidence](../../Multitool.Shared/docs/validation/nmt-mesh-batch-retained-20261011.json).
Specialized DDM placed/standalone, authored PSP archive and PS2 worldzone exports
now reuse the same observer and retained-output reporter. Original error visibility,
completed-input counts, exits, companion policies and source retirement remain.
All 77 affected checks pass, including eight new cases; the existing unconfigured
Blender smoke remains skipped. Thirty-two actual GLBs pass Khronos with zero
issues. Full portable928/0 and App-only Windows333/0 introduce no changed-file
findings; the unchanged worldzone regression,18 references and exact Shared pin
remain fixed. No test rerun was needed. Native and release acceptance stay open.
[Evidence](../../Multitool.Shared/docs/validation/nmt-specialized-retained-20261011.json).
The DS palette, carved-entry and JAR integrations above supersede their earlier
next-work entries. Public extraction and other legacy eager paths remain explicit
buffering exceptions; follow the central current matrix for the next claimed work.

AWE acceptance/fidelity, M1-M6, TB1-TB6 and the two original brainstorming sources
remain in scope. Historical receipts below validate only their recorded source.

## Historical implementation checkpoints

**Raw nested archive cursor checkpoint (October 11):** `OpenRead` now uses
Shared's existing owning disk snapshot for raw buffered entries, preserving
mutation isolation, occurrences, stored extents and companion precedence.
The explicit array API and compressed adapters remain. An 8 MiB synthetic entry
allocated 8,568 managed bytes when opened, versus 8,388,696 for the old clone;
opening took 13.914 ms versus 3.510 ms. This trades private temporary disk and
copy/hash latency for bounded managed staging; parent containers remain buffered.
Full Release portable runtime314/0, App-only Windows334/0 and Tests-only620/0
pass with zero changed-file findings. All145 affected checks pass, including
18 new cases and three existing corpus compatibility cases. These are fixed
Windows-host builds against unchanged qualified project references, not clean
recursive or Linux acceptance. Exact clean `7f043f9a` and Shared runtime stay.
Native, storage-fault, global-memory, platform, quality and release acceptance
remain open. [Contract](formats/buffered-archive-streams.md),
[evidence](../../Multitool.Shared/docs/validation/nmt-buffer-raw-snapshot-20261011.json).

**Mesh failed-input retirement checkpoint (October 11):** Preview workers,
thumbnails and Models/Levels batch, PNG and GIF exports retain marked preparation
prerequisites before the original source lease. The common application projector
reuses Shared's existing ordered owner; original audio cache/order and per-item
conversion behavior remain. Cancellation and stale previews capture owners before
normalization. Export receivers belong to one admitted action; shutdown drains
workers and permits explicit source-last retry. A settled export-action error is
reported first without permanently poisoning later successful input retirement.
Full Release portable runtime314/0, final App-only Windows334/0 and
Tests-only620/0 pass;30 focused checks pass, including twelve new cases.
No changed-file finding remains; two deliberately failing test-fixture Dispose
methods have narrow S3877 exceptions. Initial loop, thumbnail and fixture findings
are retained. Exact clean `7f043f9a` and Shared runtime remain unchanged.
Actual native failure/replacement/reentry, preview task faults, cancellation
callback latches, wider buffering, quality/platform/release and M1-M6/TB1-TB6
acceptance remain open.
[Evidence](../../Multitool.Shared/docs/validation/nmt-mesh-input-retirement-20261011.json).

**Ordinary DDM companion checkpoint (October 11):** Production parsing now reuses
the existing scoped DDX snapshot, preserving complete catalog/range validation,
first-wins lookup, source-close-before-LIT ordering and original geometry/material
preparation. Used decoded textures are document-owned; the deliberate
`DdmNativeSource.DdxTextures` to `DdxTextureNames` contract change retains a complete
independent catalog without unused encoded arrays. Custom/thumbnail byte fallback
and complete identity remain. Exact clean `7f043f9a` and Shared runtime stay.
Full Release portable runtime314/0, App-only Windows334/0 and final Tests-only620/0
pass;73 focused checks pass without failures or skips, including eight new cases
and actual textured GLB readback after loose/archive input closure. No changed-file
finding remains; the initial test ambiguity and overload-order finding are retained.
The successor checkpoint above integrates failed snapshot/cursor owner transfer
through preview, thumbnail and export; native fault acceptance remains open.
Primary DDM, requested DDS/decoded images and geometry remain allocated; this is
bounded staging, not a total conversion-memory budget. Native/private-corpus/storage,
platform, quality and full M1-M6/TB1-TB6 acceptance remain open.
[Preparation contract](formats/ddm-companion-preparation.md),
[evidence](../../Multitool.Shared/docs/validation/nmt-ordinary-ddm-snapshot-20261011.json).

**DFF thumbnail companion checkpoint (October 11):** Production preparation now
observes ordered texture searches and the original archive fallback, preserving
LOD order, loose/local precedence and ambiguity. Missing, empty and changed
bytes produce separate keys without rereading inputs. Only the DFF recipe moves
to v2; DDM keys, source leases, cache bounds and native retirement remain.
Full portable runtime314/0, App-only Windows334/0 and Tests-only620/0 pass;
111 affected checks pass against fixed payloads. One inherited resolver diagnostic
remains, with zero introduced scoped findings. Exact clean `7f043f9a` stays.
Native thumbnail pixels/replacement, private-corpus parity and release work
remain open. Existing allocation-before-budget and synchronous-reader limits stay.
[Evidence](../../Multitool.Shared/docs/validation/nmt-dff-thumbnail-companions-20261011.json).

**DFF declared texture sampling checkpoint (October 11):** The production native
model adapter now retains the original sampler word and admits source-complete
nearest/linear level-zero textures, with a separate sampler per material even
when images are shared. Missing UVs, mismatched preparation, mip provenance,
masks, effects and unsupported declarations retain compatibility. Full Release
portable and App-only Windows builds pass (929/334 warnings, zero errors), with
187 affected checks passing and no changed-file findings. Exact clean Shared
`7f043f9a` stays. Native visual parity and engine dictionary precedence remain
open. The thumbnail companion gap from this checkpoint is addressed above;
preview normalization alone did not establish thumbnail integration.
[Format policy](formats/renderware-native-textures.md),
[evidence](../../Multitool.Shared/docs/validation/nmt-dff-texture-sampling-20261011.json).

**Texture shutdown retry checkpoint (October 11):** NMT `0105cfac` shares
active/successful browser disposal and permits an explicit failed-resource retry.
Shutdown clears skip scroll resets on the retiring gallery; normal source clears
retain them. Existing source-loader-before-controls cleanup and errors remain.
App-only Release Full Windows334/0 passes with one fixed committed source, six
unchanged Shared references and zero scoped findings. Exact clean `7f043f9a`
stays. Native repeated/reentrant disposal, loader-fault retry, outer-pane failure
and broader lifecycle acceptance remain open; no portable or GUI execution claim.
[Evidence](../../Multitool.Shared/docs/validation/nmt-texture-browser-retirement-20261011.json).

**Audio buffering and metadata-search checkpoint (October 11):** NMT
`9e668a2c` reuses existing Shared generated snapshots, process input and filtering;
exact clean `7f043f9a` stays. MIDI/SMAF remove whole-PCM MemoryStreams, keeping
synthesis, limits, hashes, preflight, WAV/JSON order and publication failures.
Archived/renamed ATRAC3+ retains exact fact/delay/loops without an encoded array;
prepared/physical routes and other-codec fallback remain. Search includes already-known
metadata and refreshes on its arrival without decoding hidden assets or changing selection.
Full portable929/0 and App-only Windows334/0 pass with fixed committed source,
six unchanged Shared references and zero changed-file findings. The nine new
checks plus115 unchanged anchors pass (124 total); six SMAF original-fixture checks
required explicit opt-in after an initial six-skipped/exit9 receipt, retained.
One MIDI and12 broader ATRAC explicit cases remain unrun. Native playback/search,
injected cleanup faults, inherited best-effort process-input retirement, deferred
AWE, fidelity, quality, platforms and release acceptance remain open.
[Evidence](../../Multitool.Shared/docs/validation/nmt-audio-source-buffering-20261011.json).

Next: remaining consumer integration from the workflow reconciliation.

**WAV and native pan checkpoint (October 11):** NMT `2a257502` adopts exact
Shared pin `7f043f9a`. Shared PCM16 runtime `286def6e` removes the duplicate RIFF
encoder and second whole-PCM byte array; integer samples, loops, preflight and
output policy remain. Shared pan runtime `39cd8ef1` replaces image/video gesture
copies, keeping caller admission and existing preview/player/source owners.
Clear/unload/disposal ends captured dragging; failed native release remains retryable.
Combined Release dependency/app Windows build passes (978 warnings, 0 errors),
with fixed committed source/payload hashes and no introduced scoped diagnostics.
Portable NMT build passes (1,362 warnings, 0 errors), with 10 WAV and 27 Wii DSP
checks passing. Shared has 10 WAV passes and its final WinUI-only build passes
(104 warnings, 0 errors). Initial findings and wrapper failure are retained;
CA1001 has one documented remountable-control exception. Native pointer/player
interaction, deferred AWE, full M1-M6/TB1-TB6, fidelity, quality, platform and
release acceptance remain open.
[WAV evidence](../../Multitool.Shared/docs/validation/nmt-pcm-wave-export-20261010.json),
[pan evidence](../../Multitool.Shared/docs/validation/nmt-scroll-pan-20261010.json).

Audio buffering/search adoption is recorded above.

**Window progress checkpoint (October 10):** NMT `2d7da1b3` adopts Shared's
window-owned controller through exact pin `a5e160b0`. Shared runtime `66eb51c8`
and tests/link repair `75fb08d9` are committed. All eight workflows retain their
jobs, cancellation and source ownership; the global singleton and duplicated
formatter/projection are removed. Latest-active restoration, changing totals,
indeterminate state and fractions remain. Shutdown invalidates queued display
writes before draining jobs, and detached scopes release the window.
Affected dependency/app Release Full Windows passes978/0, with fixed source/payload
hashes and no scoped NMT or introduced Shared warning signatures. Ten focused
portable tests pass; Shared WinUI104/0 and final test-only326/0 pass. Initial link,
type and test-encoding failures remain in the receipt, alongside one narrow S3877
exception for observable cleanup errors. Actual native interaction remains open.
[Evidence](../../Multitool.Shared/docs/validation/nmt-window-progress-20261010.json).

WAV and pan adoption is recorded above. Deferred AWE, full M1-M6/TB1-TB6,
fidelity, quality, platforms and release acceptance remain open.

**Independent input/settings checkpoint (October 10):** NMT `7967c71d`
uses captured native window services for six skeleton/rig/animation inputs and two
Blender/MIDI settings pickers. Original filters, strict gates, catalogs, rig choices,
status hints and preview reconciliation remain. Panel source-read/failed-release owners
and pane tasks retain complete input callbacks; rig selection occurs inside acquisition,
skeleton cancellation follows the exact source, and only the installed rig can continue.
Independent inputs stay outside Explore source admission. Existing shell admission,
closing guards and settings setters remain. Shared runtime/catalogs/CLI and exact clean
`8719c12c` stay unchanged. Generic picker helpers now have no production callers but
remain pending applicable parity.
Final App-only Release Full Windows passes334/0, three fixed committed sources/six
unchanged references and zero scoped/introduced warning signatures. Initial338/0
private-type findings were repaired without changing borrowed interface contracts.
Scoped review found no introduced blocker. Native picker/source/reentry/reconciliation/
shutdown, existing clear callbacks and complete lifecycle recovery remain open.
[Evidence](../../Multitool.Shared/docs/validation/nmt-independent-inputs-20261010.json).

Window progress extraction is recorded above. Native/fidelity/quality/platform/release
and deferred AWE acceptance remain open.

**Earlier source-opening/navigation checkpoint (October 10):** NMT `9dfe0b26` injects
an app-local chooser/continuation adapter into the existing ExploreWorkspace admission
and captured window services. Six source-opening panes retain original filters, source
policies and scans. Only the newly adopted exact snapshot can run leased continuations;
Scripts cannot fall back to the previous source after a caught opening failure.
Levels-to-Models navigation retains the existing window projection and model focus,
rejecting stale, canceled, busy or closing sources. Shared runtime/catalogs/CLI and the
exact clean `8719c12c` pin remain unchanged.
Final App-only Release Full Windows passes with 334 warnings/0 errors, eleven fixed
committed sources and six unchanged references; five inherited scoped signatures and
zero introduced signatures. Scoped review found no introduced blocker. The initial
336/0 build exposed a local-function XML comment warning, repaired before the final gate.
Native picker/source/navigation/reentry/shutdown and inherited post-publication cleanup
recovery remain open. Next: the separate character/skeleton/rig/animation input pickers;
these require their existing character leases and task drainage, outside the workspace
source gate. Deferred AWE and full M1-M6/TB1-TB6/fidelity/quality/platform/release remain open.
[Evidence](../../Multitool.Shared/docs/validation/nmt-source-actions-20261010.json).

**Model/map/animation destination checkpoint (October 10):** NMT `b7a5021a`
uses the existing captured window services for six folder and ten save calls.
Input/animation leases, checked rows, options, capture inputs, names/extensions and
confirmation branches remain. Deliberate GUI repair: selecting a save path creates
no empty placeholder, including the unwritten base for GBA's suffixed clips.
Final App-only Release Full Windows passes335/0, three fixed sources and six
unchanged references; zero scoped/introduced warning signatures and no introduced
review blocker. The initial343/0 result exposed eight optional-cancellation findings;
all ten save calls now explicitly preserve the existing uncancelable picker policy.
Exact clean Shared `8719c12c` stays. Native ownership/overwrite/cancel/shutdown/job
and GBA output checks remain open. Next: admit complete input pickers, source adoption
and selected-file continuations through the existing workspace gate. Shared runtime,
catalogs and CLI are unchanged. Deferred AWE and full M1-M6/TB1-TB6 remain open.
[Evidence](../../Multitool.Shared/docs/validation/nmt-model-map-destinations-20261010.json).

**Earlier output-folder picker checkpoint (October 10):** NMT `735f9b7d` uses the existing
window-scoped service in Bitmap, Audio, Video, Texture and Scripts callbacks. Original stock
filters, dismissal/failure behavior, manual destinations and captured jobs remain. Missing
configuration or disposal prevents opening; late results cannot update a disposed pane.
App-only Release Full Windows passes with 335 warnings/0 errors, five fixed sources and six
unchanged references; six inherited scoped warning signatures and zero introduced signatures.
Scoped WinUI review found no introduced blocker. Exact clean Shared `8719c12c` stays.
[Evidence](../../Multitool.Shared/docs/validation/nmt-window-output-pickers-20261010.json). Native picker/window ownership, dismissal, shutdown and active-job
interaction remain open. Model/map/animation destinations and their explicit path-only repair are recorded above. Deferred AWE and full
M1-M6/TB1-TB6/fidelity/quality/platform/release remain open.

**Earlier Scripts workspace checkpoint (October 10):** NMT `2bfc4082` adopts the existing
pinned Shared BrowserWorkspace. All 20 original named controls, file/node/property content,
1*/1*/1.2* widths, minima and both splitter IDs remain. The node toolbar stays in the
noncollapsible center; file and property panels use Shared collapse, cards and splitters.
Source, focus, reference and export owners remain. Borrowed localization updates the layout;
independent retirement retains its first terminal cleanup failure across retries.
App-only Release Full Windows passes with 335 warnings/0 errors, two fixed sources,
six unchanged references and zero scoped or introduced warning signatures. Scoped WinUI
review found no introduced blocker. Exact clean Shared `8719c12c` stays.
[Evidence](../../Multitool.Shared/docs/validation/nmt-shared-script-layout-20261010.json). Native layout/keyboard/focus/source/reference/export/language
interaction remains open. Output-folder picker adoption is recorded above. Deferred AWE and full M1-M6/TB1-TB6/fidelity/quality/platform/release remain open.

**Earlier Bitmap/Texture workspace checkpoint (October 10):** NMT `b0ee2a90` adopts the
existing pinned Shared BrowserWorkspace. All 40 original named controls/body content,
Bitmap's 1*/2* and Texture's 1*/1* widths, minima and splitter identities remain.
Image frame/mip/channel/zoom/filter controls, scanning overlays, manual-width options and
source/check/focus/export owners are preserved. Only file lists collapse. Independent
layout retirement retains its first terminal failure across pane retries.
App-only Release Full Windows passes with 335 warnings/0 errors, four fixed sources,
six unchanged references and zero scoped or introduced warning signatures. Scoped WinUI
review found no introduced blocker. Exact clean Shared `8719c12c` stays.
[Evidence](../../Multitool.Shared/docs/validation/nmt-shared-image-layout-20261010.json).
Native collapse/resize/keyboard/focus/source/image/language checks remain open.
Scripts adoption is recorded above; native acceptance and the full program remain open.

**Earlier Audio/Video workspace checkpoint (October 10):** NMT `655adbbc` adopts the
existing pinned Shared BrowserWorkspace in both media panes. All 45 existing named body
controls, proportional widths/minima, splitter IDs, native playback/waveform, source/check/focus
and conversion policy remain. Only the file list can collapse; central preview stays active.
Independent layout disposal retains its first terminal failure across pane retries.
App-only Release Full Windows passes with 335 warnings/0 errors, with four fixed sources, six unchanged references,
six inherited scoped warning signatures and zero introduced warning signatures; scoped WinUI review
found no introduced blocker. Exact clean Shared `8719c12c` stays. Native collapse/resize/keyboard/
focus/source/language/playback acceptance remains open.
[Evidence](../../Multitool.Shared/docs/validation/nmt-shared-media-layout-20261010.json).
Bitmap/Texture adoption is now recorded above. Deferred AWE acceptance
and full M1-M6/TB1-TB6/fidelity/quality/platform/release remain open.

**Earlier common presentation checkpoint (October 10):** `894a94a2` adopts
pinned Shared BrowserWorkspace in Models and Levels; `8c5b831b` localizes retained
Audio/Video terminal and preflight messages. The same body controls, width defaults, splitter
identities, source Reveal, counts, diagnostics and preview/job owners remain. Shared now
owns both panel controllers and width clamping through explicit layout disposal.
Both affected App-only Release Full Windows builds pass335/0, six unchanged references,
fixed sources and no introduced scoped warnings. Exact Shared `8719c12c` stays.
Native layout/focus/resize/source continuity and live language/job checks remain open.
[Evidence](../../Multitool.Shared/docs/validation/nmt-common-presentation-20261010.json).
Audio/Video workspace adoption is now recorded above; native acceptance remains open.

Updated October 10, 2026. This is an application handoff within the existing six-milestone
program, including TB1–TB6. It does not replace the plan or declare Neversoft,
native rendering, or release qualification complete.

## Integrated checkpoint and acceptance boundaries

Canonical checkout: `C:/dev/Multitool/NeversoftMultitool`.

**Presenter-owned camera retirement (October 10):** Canonical Shared `d5d419fa`,
exact clean pin `8719c12c`, adds only the retry/retention implementation over `23ea8347`.
Disposal publishes its attempt before callbacks; concurrent callers share it, and a failed
presenter attempt permits explicit retry. Existing RetiredResourceDisposal keeps failed or
deferred camera inputs until native cleanup is complete; replacement drains them first.
The older consumer's display/model-cache disposal preamble stays unchanged.
Controls and lower-level scene-controller/request failures remain reported; this is not
complete native graph recovery. Shared Windows Release Full:649 warnings/0 errors;
NMT with references:979 warnings/0 errors. Both exact sources stayed fixed, with zero
scoped findings. Actual owner-thread capture/failure/reentry/replacement/shutdown tests
remain open; unchanged portable helper tests were not repeated as native evidence.
[Evidence](../../Multitool.Shared/docs/validation/nmt-world-presenter-retirement-20261010.json).

**Placed-scene inspection framing (October 10):** NMT `384995b7`, exact clean
Shared `23ea8347`; only the borrowed camera API from canonical `048a1a58`
is added over `00a36cff`. Existing Shared Frame selected controls observe the sole camera
with exact request/input/binding identity after adoption, restoration and recomposition.
Source replacement and retirement clear borrowed controls, preserving selection/history
and camera mode. A final original-token check preserves cancellation during binding.
Windows Full with references:979/0; final App-only:335/0,
six unchanged references, three committed source identities and zero scoped findings.
Actual native framing/source/restoration/recomposition/localization/hidden-preview/shutdown
acceptance and the existing permanently cached failed-disposal attempt remain open.
[Evidence](../../Multitool.Shared/docs/validation/nmt-placed-inspection-camera-20261010.json).

**Native browser format filters (October 10):** NMT `2d7e907f`, exact clean
Shared `00a36cff` unchanged. Audio, Video, Textures, Bitmaps, Models and Levels use
Shared's checkbox dropdown alongside search, retaining preview focus and export checks.
Original root occurrences supply types/counts without lazy decoding; sixteen texture
captions are localized. Explicit mesh source Reveal enables only its target format
with revision guards. Final App-only Release Full Windows335/0; six unchanged references,
six committed source identities,16 inherited scoped findings and zero introduced.
Actual native flyout/keyboard/localization/source/focus/check/media interaction remains
open. No portable tests repeated, GUI launch, Shared runtime or pin change.
[Evidence](../../Multitool.Shared/docs/validation/nmt-browser-format-filters-20261010.json).
Inspection camera composition is integrated in the newer checkpoint above; actual native acceptance remains open.

**ADX GUI source delegation and audio retirement (October 10):** NMT `d49b535f`, exact clean
Shared `00a36cff` unchanged. Nonphysical ADX export/audition use the already qualified source
converter. Preview and export retain failed cursor/snapshot cleanup handles before their original
source leases; export captures handles before error/cancellation normalization, preserving row
continuation and own-job cancellation. Reset/shutdown retries follow worker drainage.
Existing decoder/capture methods, physical/prepared paths, stems and result fields remain.
Full portable933/0, repaired Tests-only620/0, App-only Windows335/0 and six focused passes;
four portable/six Windows references unchanged and zero final scoped findings. Initial test-helper
stack overflow and four test findings are retained with their fixes. Actual native/archive/storage/
corpus interactions and full-program acceptance remain open.
[Evidence](../../Multitool.Shared/docs/validation/nmt-adx-gui-delegation-20261010.json).

**KAT raw source conversion (October 10):** NMT `6c7c9155`, exact clean Shared `00a36cff` unchanged.
Unprepared KAT conversion and raw nonphysical GUI banks without cue sheets reuse one Shared
encoded snapshot, closing original input before existing parsing/output. Public/prepared/physical
routes, cue-sheet exports and single-sample previews remain. Full portable929/0, App-only Windows335/0
and37 focused passes (14 new); four committed/built files, six unchanged Shared references and zero
scoped findings. Earlier WAVs survive later failure/cancel. Per-entry/PCM/table allocations, actual
GUI/archive/oversized-entry, malformed-source/storage/corpus and wider acceptance remain open.
[Evidence](../../Multitool.Shared/docs/validation/nmt-kat-source-conversion-20261010.json).

**Unprepared ADX source conversion (October 10):** NMT `84942fb8`, unchanged exact Shared `00a36cff`. One bounded owning snapshot completes and closes original input before existing ADX decoding/WAV output. Public/prepared/same-stem physical routes and decoded PCM arrays remain; new cancellation reaches decoding. Full portable929/0, App-only Windows335/0 and all31 focused passes; four built/committed sources, six unchanged Shared references and zero scoped findings. Actual archive/oversized-entry, malformed-source compatibility, OS storage, native/corpus/benchmark and full-program acceptance remain open. [Evidence](../../Multitool.Shared/docs/validation/nmt-adx-source-conversion-20261010.json).

**Placed-DDM companion textures (October 10):** NMT `637120b7`, unchanged exact Shared `00a36cff`. Existing Shared snapshots retain the encoded companion while only requested first-wins texture arrays materialize; original catalog/read order, source-close precedence, companion identity and material/geometry behavior remain. Full portable930/0, final App-only Windows335/0 and 66 focused passes; six unchanged Shared references and zero introduced final scoped findings. Ordinary DDM stays eager; native/private-corpus/storage/benchmark and full-program acceptance remain open. [Evidence](../../Multitool.Shared/docs/validation/nmt-placed-ddx-snapshot-20261010.json).

**Shared image preparation (October 10):** NMT `c418ede2`, exact clean Shared `00a36cff`; canonical source `c51ab0f3`. Ordinary PNG/JPEG/GIF preview/conversion uses bounded captured input; standard PNG/BMP/GIF texture decoding delegates to Shared with existing validation and limits. Shared 70 and NMT 98 focused tests pass; final portable Full929/0, repaired Tests-only620/0 and Windows979/0. No introduced scoped findings; native/private-corpus/storage/benchmark and full-program acceptance remain open. [Evidence](../../Multitool.Shared/docs/validation/nmt-standard-image-stream-20261010.json).

**Bounded headerless VAG/KVAG admission (October 10):** NMT `7728f9c6`, unchanged exact Shared `3a0ea1e2`. GUI/CLI discovery shares bounded complete-input admission, retaining codec/alignment/metadata and source ownership rules. Full runtime 1362/0, repaired Tests-only 620/0, App-only Windows 335/0 and 101 focused passes; 103 named inputs, six unchanged Shared references and zero introduced scoped findings. Native/real-game/OS storage acceptance and the full program remain open. [Evidence](../../Multitool.Shared/docs/validation/nmt-vag-source-probe-20261010.json).

**Scripts terminal callback fence (October 10):** NMT `d6f81be9`; unchanged clean Shared `3a0ea1e2`. Existing worker-row generation closes before awaited input retirement. Confirmed completed/canceled rows, counts, jobs, leases and cleanup retries remain. App-only Full 335/0, 91 fixed inputs and six unchanged Shared references; zero introduced scoped findings. Delayed native dispatcher/retirement acceptance remains open. [Evidence](../../Multitool.Shared/docs/validation/nmt-script-terminal-fence-20261010.json).

**Late native final-decline preparation (October 10):** NMT `b5230add`, clean exact Shared `3a0ea1e2`; canonical `1f9b8f5a`. Full Shared 511/0; NMT initial Full988/0, final App-only 335/0 with six unchanged references; 35 actual windowless request/ownership checks passed, normal exit and release. Shared retains the exact original input through decoded decline and optional application preparation; NativeMediaSession remains the playback owner. NMT qualifies only sole enabled observed A/V occurrences using strict original/output inventories and native output admission. Missing observations, disabled kinds and ambiguous inventories remain refused. Native late events, actual NMT conversion/playback, clock restoration and consumer retirement remain open. [Receipt](../../Multitool.Shared/docs/validation/nmt-late-native-recovery-20261010.md).

## Historical component checkpoints

The following results and next steps describe their recorded source; they are not competing current plans.

**NMT bounded PRE browsing (October 10):** `57cba4f6`, exact clean Shared `82fec37a`.
Canonical Shared `540a0c77` supplies bounded generated snapshots; Full 326/0 and 21 focused passes.
NMT Full portable 1362/0, Windows 979/0 and 134 focused passes; no introduced scoped findings.
Full encoded capture precedes unchanged LZSS decoding; existing snapshot cursors own decoded temporary files.
Array/raw/extraction/CLI, duplicate identities and borrowed source owners remain; native/real-game/storage-fault acceptance stays open.
[Receipt](../../Multitool.Shared/docs/validation/nmt-pre-snapshot-20261010.md).
Next: remaining media fallback/lifecycle integration and native consumer acceptance; full M1-M6/TB1-TB6/fidelity/quality/platform/release remains active.

**Confirmed canceled script publication (October 10):** NMT `cbb5058b`, exact clean Shared `1de60757`.
Canonical Shared `52038f57` supplies one runtime-file backport from `3767732e`; four NMT paths adopt it.
Exact returned-result and writer-confirmed receipts preserve the canceled current row after worker drainage.
Existing token/exception identity, callback counts/progress/global/CLI and source/output ownership remain.
Shared Full 326/0 and 44 focused passes; NMT Full portable 1362/0, Windows 979/0 and 59 focused passes.
No introduced scoped findings; proven inherited findings and all historical attempts remain in the receipt.
Native row/source/retirement acceptance is open. [Receipt](../../Multitool.Shared/docs/validation/script-canceled-publication-20261010.md).
Next is the ignored PRE draft, unclaimed and unapplied. The UV oracle repair is committed at `82d15f68`; Full Gallery compilation passed, while native replay remains open. Native canceled-current-row/source replacement/retirement acceptance and late-native media fallback remain open. M1-M6/TB1-TB6/platform/quality/fidelity/release remain incomplete.

**NMT initial provider-decline fallback (October 10):** `558f9ee6` adopts clean exact Shared `3767732e`
through two successive backports affecting only two runtime files overall. Clean origin-qualified initial decline reuses the original FFmpeg
preview conversion/cache and native owner; failed cleanup and other failures retain their existing paths.
Initial Full Windows 979/0 remains historical; final Full 979/0 qualifies the hardened marker/consumer check.
167 final inputs fixed, 0 inherited controller findings and zero introduced. Shared origin 687/0
and 47 focused passes include nested/same-chain propagation; five Shared inherited findings/zero introduced remain.
Original source/staging/cancel/output/CLI policies and inherited staging/README remain.
[Receipt](../../Multitool.Shared/docs/validation/nmt-initial-provider-decline-20261010.md).
Initial ffmpeg-only fallback is implemented but actual codec/native checks remain open. Next are the separately claimed Gallery headless admission checks, pending qualification with no runtime result claimed here. Late-native provider decline and retirement recovery still require a separate owning fallback contract; no late-fallback implementation or complete playback qualification is claimed.

**NMT original-container video preview (October 10):** `4f239fe3` reuses existing Shared
Windows-first playback at clean exact `b027c8e2` for content-qualified SFD/Bink inputs. PSS/PSMF,
false content gates and STR/VID retain their prior routes; conversion/CLI and source owners remain.
Initial joint App attempt1 failed on two missing-import CS0103 errors with downstream XAML cascades.
App attempt2 passed 339/0 with one new and three inherited controller findings, all repaired.
Joint final App attempt3 passed 335/0 with 166 fixed inputs, seven unchanged
reference binaries and zero controller findings. Inherited debt remains. No new test or native execution
is claimed. FFmpeg-only/no-ffprobe, audio/tracks/seek/sizing/source/retirement, fidelity and release gaps remain.
[Receipt](../../Multitool.Shared/docs/validation/nmt-native-container-playback-20261010.md).
The structured final-provider-decline API remains an ignored, unclaimed and unapplied draft; it is not integrated and does not close the ffmpeg-only/no-ffprobe compatibility gap.

**NMT Unpack shared presentation (October 10):** `b4fd9f84` adopts clean exact Shared `b027c8e2`.
The existing native status now presents growing plans, original percentages and live application captions.
Recursive processing, discovery/retries, outputs/CLI, partial-error and cancellation policy, source owners
and drains remain. Shared Full 537/0 passed. Initial consumer Full Windows 983/0
had one new CA1859 finding, repaired by returning the existing private List directly.
Final App-only Windows 335/0 passed with 166 fixed inputs and 7 unchanged
reference binaries; no affected-file findings remain. Inherited debt persists.
No unrelated portable tests or native GUI were run. Native growth/retry/source/language/fault/retirement,
fidelity and full M1-M6/TB1-TB6/platform/release acceptance remain open.
[Receipt](../../Multitool.Shared/docs/validation/nmt-unpack-export-presentation-20261010.md).
The ordinary Windows-first video controller is claimed and applied in the same final App-only gate; its separate component checkpoint follows. Its source claim remains active.

**NMT Archive Extractor shared presentation (October 10):** `f73f797f`
adopts exact clean Shared `c2d87999`. Existing Shared native status now accepts
independent percentages and neutral processed captions; skipped entries count
as processed, with original row/global/output/CLI and source/cancel/drain policies.
Full tests-only 620/0 and 43 unchanged archive checks pass;
Initial Full Windows 982/0 qualifies the adapter/pin; final
Full App 338/0 compiles the immediate shutdown fence with
nine unchanged references. The initial source remains historical for that fix. All
145 recorded inputs stayed fixed; zero affected-file findings,
inherited debt remains. The prior status disposal fix is included. Native
failure/reentry, source/language/keyboard and actual pane acceptance remain open.
Unpack growing totals are a separate draft; M1-M6/TB1-TB6 remains incomplete.
[Receipt](../../Multitool.Shared/docs/validation/nmt-archive-export-presentation-20261010.md).

**NMT Scripts staged publication (October 10):** `e948e89e` uses pinned
Shared's existing staged writer for exact QB/TRG UTF-8 text. Parsing, names,
source ownership and result policies remain; prepublication failures preserve
existing outputs. Full portable 930/0 qualifies unchanged runtime;
final Full tests-only 620/0 repairs one test write; Windows
338/0 and 56 focused passes qualify this scope. 131
inputs fixed, zero final affected-file findings; inherited diagnostic debt remains.
Shared `94bf7f9d`, staging and README remain. QB arrays/full strings, existing
post-publication/post-handler cancellation accounting and native acceptance remain
open. [Receipt](../../Multitool.Shared/docs/validation/nmt-script-staged-publication-20261010.md).

**NMT bounded ZIP/DTRZ reads (October 10):** `9cf15d99` uses existing Shared
snapshots and one exact-size codec adapter for ZIP/DTRZ Deflate and existing PKR
zlib. Raw/array APIs, ranges, duplicate occurrences, borrowed owners and exact
diagnostics remain. Whole stored/decoded entry arrays are absent from this
OpenRead route; decoded temporary disk remains O(entry size). Full portable
933/0, final Full tests-only 620/0 and Windows 338/0 pass; 82 focused cases,
zero failures/skips, 116 fixed inputs and zero affected-file findings.
Shared `94bf7f9d`, inherited staging and README remain. Forced storage/cleanup
faults, allocation measurements, parent/PRE/QB buffering and native/full-program
acceptance remain open. [Receipt](../../Multitool.Shared/docs/validation/nmt-deflate-snapshot-20261010.md).

**NMT Scripts export presentation (October 10):** `87a67ed2` adopts pinned
Shared native count/caption/coalesced progress in the actual Scripts pane.
Original all-row membership, names/cached parses/outputs, exclusive operation,
independent source lease/drain/retry, global statuses and visible terminal
percentage remain. Source replacement clears only local display; Cancel remains
reachable. Full Windows App 338/0 passes in 290.05s,
94 fixed inputs and six unchanged reference binaries reused
from the preceding Full consumer gate. Zero introduced scoped findings; inherited
debt and native mixed/partial/cancel/source/language/reentry/shutdown checks remain
open. Exact clean Shared `94bf7f9d`, staging and README stay unchanged.
[Receipt](../../Multitool.Shared/docs/validation/nmt-script-export-presentation-20261010.md).

**NMT Models/Levels checked-export presentation (October 10):** `b4460da4`
adopts pinned Shared `NativeExportJobStatus` in both actual native panes. Existing
operation/input owners retain cancellation, complete drain, occurrence results,
partial outputs and global elapsed/first-error messages. Rendering and animated
exports keep their original percentage presentation. Full Windows 338/0
passes in 343.28s; 88 frozen inputs fixed, zero introduced
scoped findings. Exact clean Shared `94bf7f9d`, inherited staging and README remain.
No portable reassurance run; native cancel/reentry/language/resize/shutdown checks
and broader fidelity/platform/quality/release acceptance remain open.
[Receipt](../../Multitool.Shared/docs/validation/nmt-mesh-export-presentation-20261010.md).

**NMT static DFF native admission (October 10):** `35adee26` extends the
existing scene copier, native Models presenter and bounded thumbnail producer for
source-qualified static untextured DFF. Parser-owned observations reject discarded
or inconsistent declarations while preserving original parsed records and exports.
BinMesh, raw texture samplers, skin/morph/animation and unsupported effects retain
compatibility. Both DDM thumbnail recipes remain unchanged. Full portable
929/0 and Windows 338/0 pass; 130 focused passes, zero failures, one explicit corpus test unrun.
74 frozen inputs and clean exact Shared `94bf7f9d` remain fixed.
Introduced scoped findings: zero; inherited debt remains. Real static DFF and
native GUI/capture/picking/retirement qualification remain open.
[Receipt](../../Multitool.Shared/docs/validation/nmt-static-dff-native-20261010.md).

**NMT parallel Texture export presentation (October 10):** `232d2f8f`
adopts Shared's single native status implementation. Canonical Shared `c50a07ae`
and the two-file backport `94bf7f9d` preserve the prior `56ebdd27` rendering,
portable contracts and dependency tree. Existing typed Audio/Video/Bitmap clients
delegate display to the same control; Texture retains its four-worker scheduler,
occurrence slots, partial outputs, source leases and cleanup retries. Windows Full
982/0 passes in 315.75s with 61 frozen inputs fixed. Introduced
scoped findings: zero; inherited debt remains. Native interaction is queued;
portable checks were not repeated for this UI-only component.
[Receipt](../../Multitool.Shared/docs/validation/nmt-texture-export-presentation-20261010.md).

**NMT Bitmap export presentation (October 10):** `05bdbc42` adopts
the pinned Shared native presenter, retaining original ordered conversions,
source-independent cancellation, completed-row counts, output policies, terminal
percentages and failed-lease retries. Source/reset/reentry fencing suppresses only
obsolete local display. Full Windows338/0 passes in311.50s,36 frozen inputs fixed,
no changed-file findings; inherited debt remains. Shared56ebdd27/staging/README
are preserved. Native interaction is queued; no unrelated portable checks repeated.
[Receipt](../../Multitool.Shared/docs/validation/nmt-bitmap-export-presentation-20261010.md).

**NMT archived THAW bank streaming (October 10):** `2b2d050a`
uses existing Shared-backed cursors for archived conversion, child discovery and
selected audition. Physical/prepared routes, exact original-name DAT resolution,
partial outputs and source/cleanup diagnostics remain. Seekable WADs avoid a full
managed array; forward-only inputs retain bounded disk snapshots. Full portable
930/0, final test-only 620/0 and Windows 338/0 pass; 51 focused cases pass (23 new),
two explicit corpus tests are unrun. The initial test-helper S4136 is repaired;
final affected files have no findings, and inherited debt remains. Shared56ebdd27,
staging and README stay unchanged. Native/real-codec and full-program acceptance
remain open. [Receipt](../../Multitool.Shared/docs/validation/nmt-thaw-bank-streaming-20261010.md).

**NMT shared media export presentation (October 10):** `89c3590d` makes both
actual Audio/Video panes use pinned Shared native export presentation. Shared owns
localized inline captions, coalesced batch progress and the job; adapters retain
row/result policies, source ownership, global elapsed status and terminal percentages.
Audio source reset cancels/drains; Video source replacement keeps its independent
lease and reachable Cancel while clearing obsolete inline display. Per-write guards
prevent reentrant source clearing from restoring old Audio controls. Full Windows
338/0 passed; ten scoped Video findings match unchanged lines/messages in the preceding
build, with zero introduced findings. Existing diagnostic debt remains actionable.
No portable checks were repeated for this App-only change, and native interaction
is queued. Exact clean Shared `56ebdd27`, inherited staging and README remain.
[Receipt](../../Multitool.Shared/docs/validation/nmt-media-export-presentation-20261010.md).

**NMT PVR mip-preview checkpoint (October 10):** `659dcb02` exposes complete
authored square twiddled/VQ levels through the existing Shared native mip selector.
The original base pixels, PNG/thumbnail APIs and base-only fallbacks remain; VQ
stops at its authored 2x2 level. Full portable 929/0 and Windows 338/0 passed;
24 focused tests pass, including 11 new cases, with no skips or scoped findings.
Exact clean Shared `56ebdd27`, inherited staging and README remain unchanged.
Native selector/channel/zoom/localization/source-replacement acceptance is open;
no new real-game fidelity, performance or release qualification is claimed.
[Receipt](../../Multitool.Shared/docs/validation/nmt-pvr-mip-previews-20261010.md).

**NMT archived Bink conversion checkpoint (October 10):** `31f9bdfe`
captures five adapters and one focused test file. Unprepared archived DEE/SMO export
and audition reuse Shared's bounded process-input staging, strict metadata and
transactional WAV publication. Original physical/byte routes and prepared-payload
precedence remain. The source cursor closes before decoding; the asset stays borrowed.
Full portable 937/0 and Windows 338/0 qualify runtime bytes. Final test-only 620/0
repairs eight invalid local-function XML comments without executable changes;
46 focused cases pass, with five explicit corpus checks unrun/reported skipped.
Two real files produce identical first-quarter-second PCM by filename and unnamed
stream. That does not qualify full decoding, protected input.bin lifecycle or GUI.
Exact clean Shared `56ebdd27`, inherited staging and README are preserved. Broader
M1-M6/TB1-TB6, fidelity, platform, quality and release acceptance remain open.
[Receipt](../../Multitool.Shared/docs/validation/nmt-bink-conversion-20261010.md).

**Current NMT Bink metadata checkpoint (October 10):** `2fef7ca2`
captures seven runtime/test/GUI paths. Strict DEE/SMO metadata uses existing source
ownership, bounded header/index reads and one final-byte check instead of whole
payload buffering. Span admission and decoding are unchanged; packet interiors
are skipped deliberately. Forward inputs retain O(payload) snapshot disk/time.
Full Windows 338/0 and the final combined test-only build 620/0 qualify these bytes;
53 metadata cases pass (38 new/15 original), alongside 23 helper cases. Five explicit
CorpusFacts remain unrun/reported skipped. Portable runtime bytes match the earlier
Full producer, while its warning total does not qualify final helper sources.
Exact clean Shared `56ebdd27` is unchanged. No GUI, corpus/codec fidelity, broader
platform, performance, clean recursive or release acceptance is claimed; the full
six-milestone program and TB1-TB6 remain active. Scoped findings and source/payload
hashes are recorded separately for both commits.

**NMT fixture-helper checkpoint (October 10):** `9c19da46` captures
64 helper/adoption paths. Catalog identity retains precedence; explicit legacy
directories apply only without a mapping, and GBC lookup keeps case-insensitive
unique-ROM semantics. The final combined test-only Full build has 620 warnings/0 errors;
23 helper cases pass within the same 76-pass run. Initial portable 940/0 is
historical for helper bytes; intermediate 630/0 predates the final ten S8969 repairs.
Original assertions, four staged deletions and exact clean Shared `56ebdd27` remain.
Synthetic lookup success does not validate every original corpus artifact.
[Metadata receipt](../../Multitool.Shared/docs/validation/nmt-bink-metadata-20261010.md) and
[fixture helper receipt](../../Multitool.Shared/docs/validation/nmt-fixture-helpers-20261010.md).

**Previous NMT nested PKR streaming checkpoint (October 9):** Runtime **6f901ecb**
extends the existing bounded PKR snapshot to compressed nested/in-memory entries.
`BufferArchiveFileSystem.OpenRead` borrows the exact retained compressed slice,
then returns an independently owned decoded snapshot; no second stored-entry or
full decoded managed array is created on this route. Parent-container/index bytes,
weak-cache reloads, `ReadEntry` arrays, raw entries, companions and other codec
backends remain. Exact clean recorded/working Shared **56ebdd27** is unchanged.
Full portable **939/0**, Windows **338/0**;
**63 focused passes/0 failures/0 skipped**,
**0 explicitly not run**. Two source/test paths, six unchanged dependencies
and 29 locks stayed fixed; source/consumer/test/Windows payload correspondence is recorded.
No final scoped findings; inherited diagnostic debt remains.
No GUI, original-game archive fidelity, global memory/performance, clean recursive,
Linux/macOS publish or release acceptance is claimed. Other formats' buffered read
fallbacks, QB whole-payload parsing, BON1 decoded surfaces/encoder workspace and
eager DDX texture-companion dictionaries remain; DDX extraction is already bounded.
Full M1-M6/TB1-TB6 and deferred application acceptance remain active.
[Receipt](../../Multitool.Shared/docs/validation/nmt-nested-pkr-streams-20261009.md).

**Previous NMT TRG/PKR streaming checkpoint (October 9):** Runtime **f1097a6b**
reuses pinned Shared bounded snapshots for forward-only TRG encoded input and
compressed disk-backed PKR decoded input. Exact clean recorded/working Shared
**56ebdd27** is unchanged. Seekable TRG input still parses directly; cancellation
flows through existing metadata/detail/export callers without changing parser or
export membership. File-backed PKR OpenRead retains exact eager decoded-size
admission, encoded/decoded limits, original occurrence, opaque trailing padding,
read-only MemoryStream seek behavior and borrowed archive/source ownership.
Full portable **314/0**, Windows **338/0**;
**73 focused passes, 0 failures, 0 skipped**, with
**0 explicitly not run**. Fourteen source/test files and 29 locks stayed fixed;
committed-source and actual consumer/test/Windows payload hashes are recorded.
There are no final scoped findings; inherited diagnostic debt remains.
The initial focused run remains **72 passes/1 failure
of 73 cases**. The preserved MemoryStream comparison caught the
snapshot wrapper returning IOException for seek integer overflow, where the
original returns ArgumentOutOfRangeException with parameter `offset`.
Production cursor handling was repaired; the original test assertions are unchanged.
The selected successor gates qualify the repaired bytes, rather than the earlier
passing portable build or failed test run.

These snapshots bound staging memory; TRG parsed structures/QB byte parsing,
other compressed or memory-backed archive fallbacks, BON1 decoded surfaces/encoder
workspace and eager DDX texture-companion dictionaries remain. DDX extraction
already uses retained bounded ranges and staged publication.
Windows read-only sharing prevents a normal writable truncation fixture. The
source repair preserves entry-qualified container EOF; combined malformed codec
and external truncation may still change failure ordering. No GUI, original-game
fidelity, clean recursive, Linux/macOS publish or release acceptance is claimed.
Full M1-M6/TB1-TB6 and deferred application acceptance remain active.
[Receipt](../../Multitool.Shared/docs/validation/nmt-source-streams-20261009.md).

**Previous NMT Hash Reviewer checkpoint (October 9):** Runtime **97845879**
adopts existing Shared native candidate search and a retained matching projection.
Exact clean recorded/working Shared **56ebdd27** is unchanged. Original trimmed,
ordinal case-insensitive name matching, ranked candidate references, ten-row paging,
per-hash query reset, Accept/manual naming and session/export actions remain.
Added search owners retire independently after existing work drains.
Full Windows **338/0**, no changed-file findings; two App sources
and 29 locks remained fixed. Deployed Shared WinUI matches its child output.
No portable build or tests are counted: these App files are excluded from net10.0,
and unrelated tests would not qualify native search or pagination.
Filtering, page transitions, focus/preview, language and shutdown remain GUI work.
Next implementation candidate: bounded Shared snapshot for compressed-PKR OpenRead;
an ignored draft is in progress, not yet claimed or applied.
Full M1-M6/TB1-TB6 and fidelity/platform/quality/licensing/release remain active.
[Receipt](../../Multitool.Shared/docs/validation/nmt-hash-reviewer-search-20261009.md).

**Previous NMT Unpack checkpoint (October 9):** Runtime **459335f0**
adopts existing Shared native search/filter/table projection for recursive Unpack.
Exact clean recorded/working Shared **56ebdd27** is unchanged. Search uses stable
paths/type; the original complete archive list retains recursion, extraction order,
counts, progress and status. Selection remains disabled. Discovery refreshes
coalesce through one pending low-priority generation-fenced callback, with explicit
initial/terminal flush. Queries retain across accepted source/navigation/language;
canceled pickers retain the listing. Added owners retire after original jobs drain.
Full Windows **338/0**, no changed-file findings;
**14 existing Unpack/CLI contract tests pass**, no failures/skips.
Two App sources/29 locks remained fixed; actual deployed Shared WinUI matches its
child output. Portable compilation is reused from the unchanged map test binary;
these contracts do not validate native filtering or deferred UI delivery.
Interactive recursive discovery, search, cancellation and shutdown remain open.
Next common implementation gap: Hash Reviewer candidate search/pagination.
Full M1-M6/TB1-TB6 and fidelity/platform/quality/licensing/release remain active.
[Receipt](../../Multitool.Shared/docs/validation/nmt-unpack-search-20261009.md).

**Previous NMT search checkpoint (October 9):** Runtime **04ca0437**
adopts existing Shared search for Scripts file/node tables and independent Archives.
Exact recorded/working Shared **56ebdd27** remains clean and unchanged.
Original rows, node indices and export membership remain authoritative; hidden
focused details and retained queries survive projection. Explicit node navigation
reveals the original occurrence and rejects superseded queued gestures.
Archive single-row focus is new; extraction still uses the complete original listing.
Full Windows **338/0**, no changed-file findings;
**47 existing portable contract tests pass**, no failures/skips.
The existing portable payload is reused because all four changes are App/UI-only;
these tests do not validate native search/focus behavior. Four sources/29 locks
stayed fixed and deployed Shared WinUI matches its child project output.
Keyboard/filter/sort interaction, hidden focus, queued navigation, language and
loaded shutdown acceptance remain open. Next coding slice: Unpack archive search.
Full M1-M6/TB1-TB6 and fidelity/platform/quality/licensing/release remain active.
[Receipt](../../Multitool.Shared/docs/validation/nmt-script-search-20261009.md).

**Previous NMT 2D map checkpoint (October 9):** Runtime **74cb7dd1**
adopts existing Shared MapPreviewControl for GBA/GBC Levels; exact recorded/working
Shared **56ebdd27** is unchanged. The independent image preview and layer dropdown
are removed. NMT retains decoding, defaults, source ownership and PNG policies;
Shared provides native layer choices, navigation, filtering and presentation.
One lazy layer is prepared off-thread with stale-result rejection and drained
source leases. Separate layer views are retained without assuming art/collision
alignment or world coordinates. A classified unnamed-row routing repair preserves
the original GBC test and all named-row behavior.
Full portable **931/0**, Windows **338/0**;
**31 focused passes, 0 failures**, 3 explicit GBA corpus cases not run.
Each build's frozen inputs stayed fixed; deployed Shared WinUI matches the child output.
The initial 19-pass/1-failure run remains recorded. There are no scoped diagnostics;
inherited debt remains. GUI layer/source/nav/cleanup checks, full localization,
2D↔3D mapping, inspection and release acceptance remain open. Shared's nearest
filtering default is a deliberate visible change from the old enabled filtering.
Next: shared search for NMT's file/node script tables with retained hidden focus.
Full M1-M6/TB1-TB6 remains active.
[Receipt](../../Multitool.Shared/docs/validation/nmt-level-map-20261009.md).

**Previous VID metadata checkpoint (October 9):** NMT **03d1f9c0**
is committed; exact clean recorded/working Shared **56ebdd27** is unchanged.
The existing background metadata worker probes VID tracks through owned source
cursors and the existing scanner. Seekable scans skip compressed audio bodies;
forward input uses the existing bounded disk snapshot. Byte/source paths share
the longest-positive-duration rule, including unknown/malformed results.
Original errors, cancellation and caller leases remain; no new VID child list.
Full portable **931/0** and Windows
**338/0**, **43 focused passes (13 new cases)**;
6 explicit corpus tests not run. Four sources/29 locks stayed fixed;
committed-source/payload correspondence is recorded, with no scoped diagnostics.
Synthetic metadata checks do not qualify codec fidelity or interactive behavior.
Next: adopt Shared's native map presentation for NMT's GBA/GBC Levels.
Full M1-M6/TB1-TB6 and platform/quality/release acceptance remain open.
[Receipt](../../Multitool.Shared/docs/validation/nmt-vid-metadata-20261009.md).

**Previous FSB3 source checkpoint (October 9):** NMT **e0d98213** is committed,
with exact clean recorded/working Shared **56ebdd27** unchanged. Archived bank
export, child listing and selected-child audition use the original strict stream
parser/converters through borrowed source ranges or bounded disk snapshots.
Prepared payloads, physical routes, sample ordinals/names, cancellation throwing,
partial counts and staged output protection remain. The metadata worker keeps the
existing null parent duration without reading bank bytes. Source/cleanup errors
retain original identity; completed results attached to exceptions are diagnostics,
not new visible GUI counts or serialized fields.
Full portable **931/0**, Windows **338/0**, **70 focused passes (19 new cases)**;
two explicit corpus tests were not run. Six scoped sources and 29 locks remained
fixed; normalized committed-source and actual payload hashes are recorded.
Scoped review passed with no changed-file diagnostics. Inherited source/diagnostic
debt remains; these are scoped gates, not clean recursive or release validation.
No new GUI, real-codec/audio-fidelity, Linux/macOS or publish qualification.
Next: source-aware VID duration metadata through its existing stream probe.
Full M1-M6/TB1-TB6 and deferred acceptance remain active.
[Receipt](../../Multitool.Shared/docs/validation/nmt-fsb3-source-20261009.md).

**Previous VID audio source checkpoint (October 9):** NMT **c1a7280e** is committed;
exact clean recorded/working Shared **56ebdd27** remains unchanged. Archived and
renamed VID export/audition use the original scanner and one track loop through
owned source cursors. Seekable inputs remain direct; forward inputs use Shared's
existing 64 KiB/delete-on-close seekable snapshot. Prepared payloads, same-stem
physical routing, language naming/order and earlier successful outputs remain.
Source/seek-restoration failures retain original identity and secondary diagnostics.
Final Full portable **931/0** and Windows **338/0** pass;
**100 focused tests and one original GameCube conversion pass**. Seven scoped
sources/29 locks remained fixed, with committed-source/payload hashes recorded.
All 15 introduced initial findings were repaired; one test-only array-overload
assertion has a documented CA1835 exception. Existing diagnostic debt remains.
Real input hash is unchanged; WAV is PCM16, 44.1 kHz stereo with nonempty aligned
samples. This does not qualify broad codec/audio fidelity or GUI interaction.
Completed logs/draft were verified and retired, freeing **2,481,198 bytes**.
Next: archived FSB3 source routing for export, child listing and selected audition,
reusing its existing stream parser/converters. No next-component claim or edit yet.
Full M1-M6/TB1-TB6, deferred native/GUI checks and release readiness remain open.
[Receipt](../../Multitool.Shared/docs/validation/nmt-vid-audio-source-20261009.md).

**Previous WMA input checkpoint (October 9):** Canonical Shared **56ebdd27** and
NMT **8aab2dc9** are committed, with exact clean recorded/working Shared **56ebdd27**.
Unprepared WMA GUI export/audition and GUI/CLI operations use bounded source staging,
exact ASF admission and Shared process ownership/diagnostics. Prepared payloads and
legacy `.wma` injection remain. Original cursors close before decoding; private input
retires before publication, preserving prior output on cleanup failure and original
cancellation identity. Final Full portable **931/0** and Windows
**982/0**, scoped sources/locks fixed and committed/payload correspondence;
**31 Shared +46 NMT focused tests pass**. Initial reviewed cleanup edge and disposal
finding are repaired. Four unchanged Shared test findings and inherited debt remain.
Synthetic/injected evidence does not establish real WMA decoding/audio fidelity;
GUI, source-replacement and release checks remain open. Completed logs/drafts retired
after verification, freeing **4,356,523 bytes**; no GUI/WSL/backups/payload copies.
[Receipt](../../Multitool.Shared/docs/validation/nmt-wma-streaming-20261009.md).
Next: source-aware archived/renamed VID audio using its existing stream extractor;
full M1–M6/TB1–TB6 and deferred acceptance remain active.

**Previous native request-status checkpoint (October 9):** Canonical Shared
**6ba1b0ab** and NMT **dc395d12** are committed; recorded/working Shared pins
match and the child is clean. The existing native scene presenter now accepts
immutable request services without changing its constructor localization/picker
owner or legacy APIs. Scene-choice failures keep their attempt identity through
cleanup; inspection catches retain exact adopted scene/source/request authority.
Expired display authority still reaches diagnostics. NMT passes its existing
captured request status through one native admission call.
Full Shared **649 warnings/0 errors** and actual Windows consumer **982/0** builds
pass with fixed sources/locks, normalized committed correspondence, payload hashes
and exact native library copy. Existing presenter findings remain debt. Native
fault/reentrant/lifecycle interaction, other consumers' deliberate adoption and
the full M1-M6/TB1-TB6/fidelity/quality/licensing/platform/release gates remain open.
No new GUI/GPU/portable tests, restore/publish, WSL, backups or payload copies.
Completed logs and one published draft are retired after byte/hash verification,
freeing **1,803,713 bytes**; the earlier rejected cleanup was not retried.
[Receipt](../../Multitool.Shared/docs/validation/native-request-status-20261009.md).

**Previous NMT route/status checkpoint (October 9):** NMT **2fa1a324** is committed;
exact recorded/working Shared **eb59dad4** remains unchanged. Seven retained Explore
panes now use Shared registered routes and one `WorkspaceContent` grid; Archive,
Unpacker and Hash Reviewer remain independent. Settled presentation determines
which pane's retained status is visible. Source/request scopes reject obsolete
callbacks; retained jobs keep terminal authority after source replacement and
normal worker cleanup. Accepted Unpack status survives a canceled later picker,
and archive retirement diagnostics survive successful source publication.
Final Windows Release Full **338 warnings/0 errors**, 22 sources/28 locks fixed,
committed-source correspondence and actual payload hash recorded. The 10
affected-file diagnostics are retained legacy findings, not zero diagnostic debt.
First-build findings and both reviewed lifetime repairs remain in the receipt.
No new portable build (all changed files are Windows App source), GUI interaction,
test-suite rerun, backup or payload copy. Completed logs are compressed and
byte-verified, freeing **500,847 bytes**. Native route/status interaction and
Shared `NativeScenePresenter` internal request-status admission remain open;
the broader M1-M6/TB1-TB6/fidelity/quality/licensing/platform/release gates remain.
[Receipt](../../Multitool.Shared/docs/validation/nmt-settled-status-20261009.md).

**Previous NMT tool-localization checkpoint (October 9):** NMT **ba2b3c3e** is committed;
exact recorded/working Shared **eb59dad4** and Shared runtime are unchanged.
Archive pane-authored rejections use keyed messages while reader diagnostics stay
raw. Unpacker refreshes retained rows, counts, progress and terminal messages through
the existing window controller. Raw footer publication retires prior localization
bindings with Shared `SetRaw`. Ten new keys preserve prior catalog entries and
English wording. Full Windows **339 warnings/0 errors** and portable **314/0** builds
pass; five source hashes/28 locks are fixed, committed source matches the candidate,
and no affected-file findings remain. Each actual assembly passes **29 embedded
resource-format assertions**, including pseudo-localization and selected-culture
duration formatting; these do not prove native binding/interaction. No new GUI,
CLI smoke, suite, backup or payload copy. Two finished logs were byte-verified and
compressed, freeing **475,805 bytes**. Native language-change
acceptance, full shell/status adoption and the broader program/release gates remain
open. Next: register retained Explore routes, project the settled host, and inject
Shared workflow-scoped status services; preserve inactive results and reject stale
source/request publications.
[Receipt](../../Multitool.Shared/docs/validation/nmt-tool-status-localization-20261009.md).

**Previous NMT window-services checkpoint (October 9):** NMT **0a46f222** is committed;
Shared runtime and exact recorded/working pin **eb59dad4** are unchanged. Archive,
Unpacker and Hash Reviewer now borrow Shared native pickers and status callbacks
from their owning window instead of the application singleton. Archive language
subscription uses the same injected controller and unsubscribes before shutdown
drains. Original filters, inputs, revisions, jobs and Unpacker raw status text
remain intact. Actual Windows Release Full build **339 warnings/0 errors**, no
changed-file findings; **four source hashes/28 locks** stayed fixed and normalized
committed source matches the build candidate. Focused WinUI review found no
regression. No new portable or GUI checks, source/payload copies or backup;
interactive ownership/language/picker acceptance remains open. One completed log
was compressed and byte-verified, freeing **239,221 bytes**. Broader status/progress
authority, localization, full M1-M6/TB1-TB6 and release readiness remain open.
[Receipt](../../Multitool.Shared/docs/validation/nmt-window-services-20261009.md).

**Previous ASF/WMA metadata checkpoint (October 9):** Shared **eb59dad4** and NMT **dc7e6252** are committed; exact recorded/working Shared **eb59dad4**, clean child checkout. One Shared bounded reader replaces NMT's duplicated ASF parser and whole-payload admission/duration reads. Loose WAV/WMA discovery carries completed unknown duration; archives retain extension admission with deferred source-cursor inspection. Legacy object bounds, audio gates, identity/count and preroll timing stay intact. Full Shared **687/0**, portable **1364/0**, Windows **983/0**, no affected-file findings; **66 Shared +110 NMT focused cases pass**. **27 sources/28 locks** identify this scope. A sparse data object above int.MaxValue reads **279 bytes** with requests at most104 bytes and restores its borrowed cursor; synthetic evidence, not a corpus benchmark. Oversized extent overflow was repaired before build. GUI-only dispatch cleanup is excluded from the earlier portable build and covered by Windows. No new GUI/export run or player/transcoder/game-codec change. Completed logs compress with byte verification, freeing **2,059,021 bytes**. Inherited debt, OpenRead fallbacks, WMA conversion buffering and full program/release acceptance remain open. [Receipt](../../Multitool.Shared/docs/validation/nmt-asf-metadata-20261009.md).

**Previous WAV metadata checkpoint (October 9):** Shared **42deed0d**, NMT runtime **3b84947b/66421ddd** and test repair **dd2a3fcb** are committed; exact recorded/working Shared pin **42deed0d**. One Shared parser serves original-WAV export and bounded metadata inspection. Seekable inspection verifies actual endpoint/EOF and restores its borrowed cursor; forward streams drain with a fixed buffer. Loose discovery carries completed metadata, including unknown duration, avoiding a second read; archive admission remains extension-based with deferred inspection. **68 Shared +98 NMT focused cases pass**, with original exporter/CLI/scan anchors retained. The 512 MiB sparse-data test reads **45 source bytes**, requests at most16 bytes and restores position0; this is synthetic evidence. Full Shared **687/0**, all-reference portable **932/0**, all-reference Windows **984/0** followed by final Windows **339/0** and test-only **622/0**; final scoped files have no diagnostics, inherited debt remains. **22 sources/28 locks** identify the final scope. Earlier missing-import, brace-warning and stale source-contract failures are preserved. The test repair checks the existing shared job/cancellation/result guards; no controller runtime change. No new GUI or export run for this metadata-only slice; the prior WAV GUI receipt belongs to its historical payload. Logs were verified and compressed, freeing **3,755,615 bytes**. Canonical dirty-checkout builds are not clean publish/release acceptance. All waveform/fidelity/platform/quality and M1-M6/TB1-TB6 obligations remain open. [Receipt](../../Multitool.Shared/docs/validation/nmt-wav-metadata-20261009.md).

**Previous WAV export checkpoint (October 9):** Shared **48933fc4** and NMT **f68a8ea8** are committed; recorded and working Shared pins both equal **48933fc4**. Unprepared ordinary WAVE conversion uses one bounded Shared pass-through and the existing source cursor. Prepared bytes, other decoders, original metadata and trailing bytes retain their existing routes/identity. The owned cursor closes before atomic publication, including same-file replacement. Final Full Shared **455 warnings/0 errors**, NMT portable **1364/0**, Windows **983/0**; no scoped diagnostics, all **13 sources/28 locks** unchanged during selected builds. **72 focused tests pass** (30 Shared, 15 new NMT and 27 unchanged anchors). **Four actual native GUI checks pass** with the inspected WAV screenshot, native readiness, one exact export, normal exit 0/empty stderr, restored preference and released unchanged input. Actual CLI and GUI both produce the original **176,444 bytes**; those disposable exports were individually hash-verified and retired. Five logs compress losslessly from 2,749,892 to 128,070 bytes. Builds preceded the runtime commits; frozen bytes match committed blobs, not a clean-release build claim. [Receipt and actual preview](../../Multitool.Shared/docs/validation/nmt-wav-streaming-20261009.md). The type-local RCS1194 exception excludes obsolete formatter serialization; inherited analyzer debt remains. OpenRead fallbacks can still buffer. Streaming creates the stage parent before full validation, so concurrent malformed-input/destination failure ordering differs. Native WAV preview does not exercise the conversion fallback; broader fidelity and GUI acceptance remain open. All owned component jobs/windows are terminal, claims released at the mailbox checkpoint; four staged deletions and inherited source remain. Full M1-M6/TB1-TB6/platform/quality/release remain active.

**Next implementation:** Continue remaining NMT common processing and source
adapters, beginning with the recorded whole-payload WMA conversion input. The
native request-status API and NMT admission are now implemented; actual scene-choice
and inspection fault/reentrancy checks, route/status interaction, other consumer
adoption and release readiness remain separate gates. Preserve the current CLI
contracts, output planning, codec interpretation and native playback. Bethesda's
packing/world settings/probe/docs remain peer-owned; no R6 freeze.

- Previous Scan Summary component: **70ca216e5fb9a2eb3d359e6d16f6c9082f5c7d2c**, preceding thin adapter **bf94f6dc**; exact recorded/working Shared **b9542a41c1dd9179ce6e2f846a6bb714f291c928**. Shared owns native Scan Summary, virtualized constrained rows, complete accessible reasons and live existing-controller captions. Final scoped Shared Full104/0, actual all-reference Windows983/0; six sources/27 locks unchanged and no final scoped diagnostics. Two final native checks pass with inspected actual unclipped dialog capture, Continue/navigation release and normal exit0/stderr0/preferences/unchanged-input release. [Receipt and actual screenshot](../../Multitool.Shared/docs/validation/nmt-scan-summary-20261009.md). Earlier duplicate native aliases and screenshot clipping are recorded. Broader keyboard/DPI/language/large-list/Cancel/fault checks remain open; the separate GIF batch is not accepted. Full plan and inherited staging remain.
- Previous manual GIF component: **ec3b9366afd5cd1ac8fc80eb86134620b713e57c**, exact recorded/working Shared **43c2fd0399062ee4e4345d1638b6812e65e03107**. Manual GIF frames reuse Shared inspection/decoding/native selectors and existing source/latest-only ownership. Optional input is bounded independently from decoded frame budgets; unchanged first-frame thumbnails/exports and CLI behavior remain. **38 focused passes**, four explicit corpus cases unrun; final Full portable314/0 and Windows339/0, six sources/24locks match, no changed-file diagnostics. **GUI acceptance remains open:** three bounded attempts stopped before first preview; no screenshot or proven readiness cause. Retry cap reached; do not repeat that batch. [GIF receipt](../../Multitool.Shared/docs/validation/nmt-bitmap-gif-frames-20261009.md). Six-path implementation claim is released after recording this checkpoint. Earlier malformed-input failure and all native attempts are retained. Wider fidelity/quality/platform/release gates remain.
- Previous normalized Bitmap component: **90020bf861140c556a292049ea67c71c058f6ac0**, exact Shared43c2fd03. Shared17/NMT20 focused cases, Full portable1364/0 and Windows983/0, five native GUI checks pass with inspected synthetic16x16 Alpha capture, normal exit0/stderr0/preferences/unchanged-source release. [Receipt](../../Multitool.Shared/docs/validation/nmt-bitmap-normalized-preview-20261009.md). This does not qualify the later GIF selector; game/nonopaque pixels and full migration remain open.
- Previous texture component: **6fb9ceeb9ab202c0cd64d0f7638a34f7ad7a6c83**, prior channel adapter1604def9; exact Shareda99845df unchanged. Original authored N64 levels use Shared channel/mip controls, retaining viewport/checks and rejecting replaced-source options. Both Full Windows339/0, four scoped native GUI checks pass, actual synthetic2x2 preview reviewed. [Receipt](../../Multitool.Shared/docs/validation/nmt-audio-texture-mip-20261009.md). Earlier Audio1PASS1FAIL and6PASS1FAIL remain partial; no real-game pixel/nonzero-pan/all-format or release claim. Shared/NMT Bitmap normalization is delivered at90020bf8; its source claim is released. Inherited source/four staged deletions remain.
- Previous Video runtime checkpoint: `1c679fce0aa13905fd915269f7fb0c8927de29d2` (native Video browser retirement), exact Shared `a99845df58ab584a684d77e8f060c25d82e81644` unchanged. Source leases now belong to the existing Shared loader, unfinished failures remain retryable, reentrant replacement cannot republish, and the native player waits for preview retirement. Actual native probe26/0 and one original VID GUI batch3/0 pass; normal exit0/stderr0, original source release and preferences restored. Full final combined Windows35/0 and probe-only35/0;27 unchanged production findings remain debt. [Current receipt and actual capture](../../Multitool.Shared/docs/validation/nmt-video-browser-retirement-20261009.md), canonical receipt commit `e4319ddb`. Earlier probe build/bootstrap failures remain recorded. Seven logs806,095 to33,590 verifiedgzip; compact evidence about0.42MiB before receipt. Disposable probe output315,924,459bytes remains because automatic approval review rejected recursive and individually verified cleanup as blocked by policy; no removal command ran and no bypass was attempted. No new portable, full codec/A-V, outer-tab forced-fault, clean/release or full-program acceptance claim.
- Loose DDX companions reopen the existing resolved path through `DdxArchive.ReadAllEntries(path)` and close the local handle before returning independently owned arrays. Full portable931/0, Windows344/0;20 focused plus four parser/CLI passes (24 distinct, six new), no introduced findings; unchanged Regex.Replace S6444 remains debt. [Current receipt](../../Multitool.Shared/docs/validation/nmt-ddx-loose-companion-20261009.md). Four terminal logs996,508bytes to34,964 verifiedgzip, plain originals retired; about0.12MiB evidence, no GUI/exports/copies and owned jobs/compiler terminal. Eager raw texture dictionaries, archive/thumbnail byte fallback and original-game/GUI/fidelity/release gates remain.
- Previous checkpoint `d6452013`: public compressed browsing removes successful Deflate encoded copies and preserves independently owned out arrays, raw false/LZSS/companion/I/O/file-lifetime behavior. Full portable931/0 and Windows344/0, no scoped findings;139 focused cases, four retained original pairs and one real P8 filesystem case pass (144 distinct). The29 explicit cases not selected apply only to the focused run. No new GUI; the f426 Format capture below is historical. [Current receipt](../../Multitool.Shared/docs/validation/nmt-pak-compressed-browsing-20261009.md). Five terminal logs1,001,558bytes to36,356 verifiedgzip, plain originals retired; about0.12MiB evidence, no exports/payload/corpus copies and owned jobs/compiler terminal. THAW originals are available; an existing public-route original test is missing. Decoded arrays, LZSS and release gates remain.
- Earlier retained PAK/Format checkpoint `f426c3a0`: successful retained Deflate preparation removes encoded copies through existing Shared bounded reads, retaining decoded buffers and LZSS behavior. Full portable931/0 and Windows344/0 pass with no scoped findings;133 focused passes plus four original PAK/PAB pairs pass. The focused run separately records29 explicit cases not selected. One new four-check GUI run passes: Format centers align at0px at0/60percent, selection/check/native preview retained; capture reviewed, normal exit0/stderr0/preferences restored/six unchanged inputs released. [Receipt and actual capture](../../Multitool.Shared/docs/validation/nmt-pak-deflate-streaming-20261009.md). Verified terminal logs2,508,205bytes to86,323bytes, originals individually retired; about0.37MiB evidence and no exports/copies. The earlier PNG layout failure below remains historical. Decoded arrays, legacy browsing, broader GUI/fidelity and clean/release acceptance remain open.
- Active continuation: implement the diagnosed bounded WAV pass-through path through existing Shared staging and source streams, retaining compressed WAVE admission, exact bytes/cue/unknown chunks, prepared-payload precedence and source==destination compatibility. This is read-only diagnosis, not yet claimed/implemented. Startup default Textures was independently observed awaiting its native unsupported-GIF Scan Summary; the separate GIF frame batch remains exhausted/unaccepted. Peer rendering work and historical acceptance stay separate.
- Earlier PNG checkpoint `b94fa3de`: Shared PNG owns all three `ImageWriter` encoding paths, including borrowed RGB24 and staged file publication. Shared 27 tests, NMT 22 PNG/caller tests and 95 native-model tests pass; final Full Shared test 254/0, NMT portable 1364/0 (283.033 s), Windows 988/0 (274.448 s), no final scoped findings. The one reviewed controller capture shows complete File Name/xbcontrl.DDM; native scrolling, selection/check/preview retention pass, but strict numeric-column alignment remains partial (Format label −8 px; 86 px row text in a 70 px column). UIA glyph ranges are unsupported; all three bounded attempts remain recorded. Exit 0/stderr 0, preferences restored, six unchanged sources released. [Receipt and actual capture](../../Multitool.Shared/docs/validation/nmt-shared-png-20261009.md). Logs 3,083,165 bytes compress losslessly to 132,059 bytes; three verified temporary coordination drafts removed, about 0.53 MiB evidence retained, no copies/exports, owned work/compiler terminal. Inherited dirt and staged deletions remain; no clean-release or complete GUI/migration claim.
- BON1 reuses Shared's borrowed-pixel/staged PNG encoder without a second pixel copy. Existing PVR grammar, order, skips/counts, source lifetime and between-entry cancellation remain. Full portable931/0 (264.169s), Windows344/0 (294.358s);30 focused tests pass, no scoped diagnostics. Actual CLI independent RGB565 pixel checks and five actual GUI checks pass; exit0/stderr0, unchanged source released, preferences unchanged. [Receipt and actual Archive screenshot](../../Multitool.Shared/docs/validation/nmt-bon1-shared-png-20261009.md). Four exports/408bytes individually removed,995866bytes logs compressed losslessly to33477; about0.22MiB evidence, owned jobs/compiler terminal. Decoded/encoder workspace remains; the ImageWriter callers are addressed by the later checkpoint above. No corpus/alpha/encoded-byte or clean-release claim. That three-path component retained exact Shared087390b9 and inherited staging.
- Earlier runtime lineage: `6fc78ae8` (retained Archive/Hash Reviewer live display localization), following `c0793ecf` (retained DDX and bounded staged extraction), following `d72a462b` (Archive terminal progress), `1a564a47` (retained compressed PRE and bounded exact-size LZSS), `dc909ca5` (retained PAK/PAB preparation and bounded raw parsing/extraction), `4d307c79` (retained WAD/HED companions), `2649a009` (retained PRE/PKR/BON inputs) and `16c72969` (retained ZIP caller inputs), `cbae6716` (bounded QZip extraction), `d3ac1fbd` (placed meshes in Models and native thumbnails), `0a81e6d7` (ranked native placed-DDM), `17030f26` (native static placed-DDM Levels), `7cbd1fa1` (streaming VID1 playback audio), `6e880b79` (indexed VID1 conversion), `86d7a475` (indexed VID1 playback video), `5c851feb` (bounded VID1 playback PCM), `0ac4a9db` (bounded STR playback), `87d829dc` (bounded conversion audio), `fe196a9b` (STR streaming), `e0527d8b` (mesh batch results), `f988e3e8`
  (common DS output) and `c9fd68f5` (table adoption and Texture spacing).
- Current recorded and working Shared submodule: `b9542a41c1dd9179ce6e2f846a6bb714f291c928`, adopted at `70ca216e` after initial scan-summary pin164b36c1 atbf94f6dc. Earlier component results below retain their original recorded sources and pins.
- Earlier Shared adoption at `014df367` (pin `087390b9`) carries world-layer lowering, authored static visibility and native thumbnail revision8. Full portable1364/0 (245.732s), Windows988/0 (271.032s),95 focused cases and six actual GUI checks pass; no diagnostic on a changed production line. Models/Orbit, navigation retention, Maps/Fly, same-source refresh and restored browser preferences pass. Both actual native captures were reviewed; exit0/stderr0 releases six unchanged original inputs. [Receipt and captures](../../Multitool.Shared/docs/validation/nmt-shared-adoption-20261009.md). Two earlier transient-automation failures are retained; no application fix or repeated build. About0.59MiB evidence/helpers, no corpus/payload copies/exports; three completed logs losslessly compressed and originals individually removed, owned jobs/compiler terminal. This validates the exact Shared pin in the inherited dirty checkout, not clean recursive/release acceptance. Controller and Earth are frontend props; coarse Maps eligibility, picking/source navigation and broader fidelity remain open. BON1 streams encoded PVR from its retained input; `42858eca` removed its duplicate ImageSharp pixel copy. Decoded surfaces and encoder workspace remain.
- Tool localization uses existing Shared bindings without rebuilding rows/jobs/previews. Full Windows344/0 (234.232s), portable314/0 (98.661s);24 new catalog keys, no scoped diagnostics. Actual GUI attempt3:8 passes/1 failure of9 reached/13 planned. Loaded Hash Reviewer preview, filter, page2, manual input and live language retention pass. Archive English extraction/100% passes; repeated Settings.Language discovery prevented localized Archive terminal acceptance. The two repair/rerun limit was reached. Existing navigation clears global status, so the harness status-retention expectation also needs correction. Original preferences restored; normal exit0/stderr0 releases five unchanged inputs. [Receipt](../../Multitool.Shared/docs/validation/nmt-tool-localization-20261009.md). Four disposable outputs/32bytes removed; logs losslessly compressed. Broader localization/acceptance remain open.
- DDX GUI/CLI now retain the selected original input and copy entries through Shared bounded ranges/staged publication. Original table, bytes, duplicate order and entry cancellation remain. Full portable931/0 and Windows344/0;69 focused passes include17 new cases. Nine actual GUI checks pass; four exact outputs/56bytes, 100% rows, replacement and normal exit0/stderr0 release both inputs. [Receipt and actual screen](../../Multitool.Shared/docs/validation/nmt-ddx-retention-20261009.md). Exports removed individually; owned GUI/compiler terminal. Synthetic DDX coverage does not establish original-corpus rendering parity. ReadAllEntries remains buffered. Dynamic tool localization is implemented with the acceptance boundaries above; full plan and release gates remain open.
- Archive progress is captured before reporting/dispatch and reconciled before awaited retirement. Failures and cancellation retain the processed prefix; late callbacks cannot regress terminal rows. Original skip/count semantics and callback-free success remain. All55 focused cases pass, including seven new actual-helper cases; nine explicit corpus cases remain unrun. Full portable931/0 and Windows344/0 pass with existing diagnostic debt and no scoped findings. Nine actual GUI checks verify failed-second-entry and normal completion, exact50/100 UIA progress, three outputs/15bytes, source replacement and exit0/stderr0 releasing both unchanged inputs. [Receipt and actual failed-row capture](../../Multitool.Shared/docs/validation/nmt-archive-progress-20261009.md). Outputs removed individually; owned jobs/GUI/compiler terminal. No Shared runtime/pin change. This does not qualify every format skip policy, interactive cancellation timing, clean recursive builds or release readiness. DDX extraction and dynamic tool localization are addressed above; broader acceptance remains open.
- Compressed PRE v2/v3/v4 now retains GUI/CLI inputs and uses Shared bounded ranges/staged publication with one exact-size span/stream LZSS state machine. Full portable932/0, then final incremental622/0 after repairing one test-only xUnit2031; Windows344/0 with no final scoped findings. All122 distinct focused/original cases and eight actual GUI checks pass;35 outputs/604,231bytes match independent hashes. Original Ware580,612bytes/33entries and the tiny synthetic v4 remain unchanged/released; GUI58564 exits0/stderr0. [Receipt and actual Archive capture](../../Multitool.Shared/docs/validation/nmt-compressed-pre-20261009.md). This is scoped source plus actual dirty-consumer payload validation; clean recursive/release gates remain open. Exports removed, logs losslessly compressed, evidence about0.24MiB; owned sessions and compiler52592 terminal. Whole-archive wrappers, BON1 decoded surfaces/encoder workspace and eager DDX texture-companion dictionaries (archive extraction is already bounded), loaded partial-failure races, dynamic localization and wider fidelity/quality/release remain open.
- PAK/PAB GUI and CLI retain one preparation through Shared child leases, serialized access and ordered retirement. Raw parser/copy buffers are bounded; original layouts, discovery, naming, preflight, callbacks and CLI boundaries remain. Final Full Windows344/0 and test-only622/0;130 distinct focused/original-pair cases and ten actual GUI checks pass. All15outputs/267,836bytes match independent hashes; normal exit0/stderr0 releases all four GUI inputs. [Receipt and actual capture](../../Multitool.Shared/docs/validation/nmt-pak-companions-20261009.md). Companion path/presence is captured during listing; its handle first opens during nonempty extraction. Deflate/LZSS wrapper buffering, earlier companion replacement and wider gates remain open. Disposable exports removed and build logs compressed losslessly; about0.31MiB evidence remains. Owned jobs/compiler terminal; no Shared runtime/pin change.
- WAD/HED caller ownership is committed at `4d307c79`: exact selected companions, shared child leases and ordered retryable retirement; bounded staged raw copies preserve existing formats, paths, provenance and cancellation. Full Windows344/0, coherent portable931/0 and final test-only622/0; 136 focused cases plus the real 4,706-entry index-union case pass. Ten actual GUI checks pass, 41 outputs match independent hashes, normal exit0/stderr0 releases all eight inputs. [Receipt and actual capture](../../Multitool.Shared/docs/validation/nmt-wad-companions-20261009.md). Two case-sensitive-directory checks and loaded GUI failure races remain open. Disposable outputs removed; about1.64MiB evidence retained; owned jobs/compiler terminal.
- PRE/PKR/BON now share ZIP's retained input/child ownership across GUI/CLI listing and extraction. Plain PRE/BON3/4 raw copies and PKR zlib/CRC use Shared bounded ranges/staged publication, preserving format/output/cancellation policies and failed destinations. Full portable931/0, Windows344/0;83 focused passes/3 explicit unrun and13 actual GUI checks pass. Original PRE/BON and synthetic stored/zlib PKR outputs match independent hashes; normal exit0/stderr0 releases all three inputs. [Current archive receipt and actual screenshot](../../Multitool.Shared/docs/validation/nmt-single-input-archives-20261009.md). Compressed PRE and selected WAD/PAK companions are addressed above; BON1 decoded surfaces/encoder workspace remains after the later shared-PNG extraction above. Seven disposable exports (28,988bytes) removed; evidence about1.12MiB; owned jobs/compiler terminal.
- ZIP caller listing/extraction now share the original input and pre-queue Shared child leases. Replaced/unpublished inputs and failed retirement remain owned through drainage and retry. Final Full portable **622/0** (incremental after test-only repairs), Windows **344/0**, **44 focused passes** and **nine actual GUI checks** pass, including both original THAW fixtures and exact exports. Normal close **exit0/stderr0**, both final inputs released. [Receipt and actual screenshots](../../Multitool.Shared/docs/validation/nmt-zip-input-retention-20261009.md). Earlier bounded QZip extraction evidence remains at `cbae6716`; the broader corpus sweep and other path-based archive formats remain open.
- Placed DDMs now appear in Models as well as Maps, preserving original rows/checks and placement. Models reuses Shared native placed-scene presentation with Orbit; Maps retains Fly. Native thumbnails use the same composition and observed companion reads. Final Full portable931/0, Windows344/0;95 focused tests and six actual GUI checks pass. Reviewed controller/thumbnail captures, exit0 and empty stderr are in the [placed-model receipt](../../Multitool.Shared/docs/validation/nmt-placed-models-20261009.md). Missing/invalid claimed PSX placement now fails explicitly instead of silently dropping placement. Pointer picking/source reveal and broader fidelity/release remain open.
- Earlier ranked checkpoint `0a81e6d7` retains compatibility ordering, mesh-local separation and view-depth rules. Its Full portable314/0, Windows988/0,74 focused passes/one explicit case unrun and six actual GUI checks are historical evidence at that source. [Ranked receipt](../../Multitool.Shared/docs/validation/nmt-native-ranked-ddm-20261009.md).
- Levels now composes Shared native world presentation, camera and inspection
  directly for admitted static placed DDMs. Original placements, identities and
  source leases remain; unsupported rendering uses the existing compatibility
  viewer. Final Full-profile Windows344/0 and incremental portable314/0;60 focused
  cases pass, one explicit corpus case unrun. Six actual GUI checks pass, with
  native Earth and compatibility controller captures. Normal close is observed
  with empty stderr; exit code was unavailable. Pointer picking, loaded source
  replacement and PNG capture acceptance remain open. [Receipt and renders](../../Multitool.Shared/docs/validation/nmt-native-placed-ddm-20261008.md).
- Streaming VID1 playback now starts from one complete PCM frame rather than
  completed scratch files. Shared owns bounded stdin/stdout/PCM and retirement;
  replay seeks retain original byte-floor timing and discover audio extent at EOF.
  Full portable931/0, Windows988/0;46 focused plus unchanged real all-samples/seek
  parity pass. Shared22 streaming/24 fixed-range cases pass. Live GUI A/V and
  measured latency remain open. [Playback receipt](../../Multitool.Shared/docs/validation/nmt-vid1-streaming-playback-20261008.md).
- Indexed VID1 MP4/PNG conversion and probing use retained packet reads and Shared
  bounded process stdin. Original ordering, audio tracks, output policy and source
  retirement remain. Full portable931/0, Windows988/0;31 Shared and114 NMT cases pass,
  with30 explicit corpus cases unrun. All61 actual atvi MP4/PNG outputs match the prior
  binary byte-for-byte. [Conversion receipt](../../Multitool.Shared/docs/validation/nmt-vid1-indexed-conversion-20261008.md).
  GUI A/V and the eager diagnostic MPEG4 rebuild remain open; playback preparation is addressed above.
- Indexed VID1 playback reads packets on demand with inherited sprite state and
  separate Shared video/audio cursors over the same retained handle. Full portable931/0,
  Windows344/0;106 distinct cases pass, including real packet/pixel/PCM and seek checks.
  One full parser census and live GUI acceptance remain open. [Indexed playback receipt](../../Multitool.Shared/docs/validation/nmt-vid1-indexed-playback-20261008.md).
- Earlier checkpoint5c851feb used Shared's bounded PCM stream over one session-owned
  scratch file, with streamed metadata/packet preparation and process cancellation.
  Full portable932/0, Windows345/0, 42 focused cases and one actual atvi sample/seek
  parity case pass. Desktop discovery timed out, so no new GUI acceptance is claimed.
  Compressed playback video is addressed above; scratch preparation is superseded by7cbd1fa1 above. [Separate VID1 receipt](../../Multitool.Shared/docs/validation/nmt-audio-streaming-20261008.md#vid1-playback-follow-up).
- STR native playback now uses one sector of pending PCM and continuous predictor
  history. Full portable932/0, Windows345/0 and 39 focused cases pass without
  introduced findings. Existing Shared ownership and seek rounding are retained.
  Actual loaded GUI A/V checks remain open; the [audio receipt](../../Multitool.Shared/docs/validation/nmt-audio-streaming-20261008.md#str-playback-follow-up)
  separates this payload from conversion evidence.
- Bounded STR/XA and VID1 conversion audio: Full portable/test932/0,
  Windows345/0, 97 focused passes and 11 explicit corpus cases unrun. Six real
  WAV outputs match the preceding payload byte-for-byte. New analyzer findings
  are resolved; existing debt remains. VID1 playback PCM and compressed video are addressed above; broader GUI/encoder
  retirement remains open.
  [Audio receipt](../../Multitool.Shared/docs/validation/nmt-audio-streaming-20261008.md).
- STR conversion final Full portable/test932/0, Windows345/0 and43 focused
  cases pass, without changed-file findings. This increment has no new GUI
  acceptance; its conversion-audio buffering is superseded by `87d829dc` above.
  STR playback buffering is addressed above; broader encoder-retirement races remain open.
  [Receipt](../../Multitool.Shared/docs/validation/nmt-str-streaming-20261008.md).
- Mesh-batch Full portable/test build933/0 and Windows346/0 pass with no
  introduced component findings;12 focused cases pass without skips. Existing
  diagnostic debt remains. The preceding actual table GUI used its recorded991/0
  Windows payload; it does not validate the new mesh batch interaction.
- Actual Texture default/narrow layout, horizontal header reachability,
  List/Thumbnail checks, Settings/source/pane/scroll retention, and normal
  shutdown passed; exit code 0, empty stderr. DS checks passed 34 focused cases;
  six explicit corpus cases were not run.

The [table receipt](../../Multitool.Shared/docs/validation/table-horizontal-20261008.md)
retains the failed first consumer check, its repair, the 59 native checks, and
actual screenshots. The [DS receipt](../../Multitool.Shared/docs/validation/nmt-nds-texture-output-20261008.md)
records the separate portable and caller-policy evidence. Neither result
revalidates every earlier component at the latest pin.

| Component | Implementation and integration | Acceptance |
| --- | --- | --- |
| VID1 indexed playback video | Committed `86d7a475`: original codec and queue read indexed packets through Shared retained ranges; sprite inheritance, B-frame order, seek and input ownership preserved. | 106 distinct passes; Full portable931/0, Windows344/0; no new findings. Full parser census and live GUI A/V/retirement remain open; audio preparation latency and eager conversion are separate. |
| VID1 native playback PCM | Committed `5c851feb`: Shared seekable PCM over owned scratch, bounded packet preparation and process retirement; original first-track/sample/seek policy retained. | 42 focused plus one real atvi sample/seek parity case pass; Full portable932/0, Windows345/0; no new findings. Desktop helper unavailable; loaded GUI checks and preparation latency remain open; compressed video is addressed above. |
| STR native playback PCM | Committed `0ac4a9db`: bounded sector cursor in the existing Shared decoded-media adapter, header-only admission and exact replay history. | 39 focused passes; Full portable932/0, Windows345/0; no introduced findings. Actual loaded GUI A/V checks remain open; seeks deliberately replay from origin. |
| Conversion audio buffering and process cancellation | Committed `87d829dc`: STR/XA sector decoding and VID1 packet streaming; existing Shared process runner and caller cancellation. Language/channel policy and successful outputs retained. | 97 focused passes; Full portable932/0, Windows345/0; six actual WAVs byte-identical. VID1 playback PCM and compressed video are covered above; malformed-XA legacy buffering and loaded GUI races remain open. |
| STR conversion/probe buffering | Committed `fe196a9b`: one retained sector reader, metadata scan and frame-by-frame pipe delivery replace whole-input/all-frame materialization. Existing output policy and XA channel selection remain. | 43 focused passes; Full portable/test932/0 and Windows345/0. Conversion audio is covered by `87d829dc` above; playback is covered by `0ac4a9db` above; live encoder-retirement races and wider real-game A/V acceptance remain. |
| Models/Levels conversion batch | Committed `e0527d8b`: `MeshConverterTabBatchRunner.ConvertAsync` reuses Shared sequencing through `MeshConversionBatchOperation`, retaining confirmed per-occurrence outcomes and reconciling original rows before queued-update retirement. Existing source leases, conversion service and PNG/GIF paths remain. | Full portable933/0, Windows346/0 and12 focused cases pass. Late cancellation, mixed errors, zero outputs, foreign cancellation and observer failure are covered in the portable adapter; forced GUI dispatcher/source-replacement and destination-picker acceptance remain open. [Receipt](../../Multitool.Shared/docs/validation/nmt-mesh-batch-20261008.md). |

## Route disposition

The [central workflow matrix](../../Multitool.Shared/docs/application-migration-workflows.md#neversoft-current-migration-october-11)
is the component ledger. The [application component receipts](foundation-reconciliation-20261007.md)
retain each component's source, integration evidence, failures, and acceptance
limits; they are the references for the concise route map below.

| Route | Adopted common behavior and source-bound component evidence | Remaining adapter, fidelity or acceptance work |
| --- | --- | --- |
| Shell, Explore, settings | **Adopted.** Shared shell/source controls and theme/language settings; one window source session, persistent panes, complete-action tracking and awaited shutdown. | Broader theme/DPI/localization checks and forced late-picker/shutdown races. Remaining domain strings are not covered by shell localization alone. |
| Data / Scripts | **Adopted; parser/schema adapters retained.** Shared structured details, latest-only preparation, retained archive occurrences and sequential export; common QB/TRG processing used by GUI and CLI; forward-only TRG uses Shared bounded encoded snapshots with existing parser/export cancellation. | Wider archive/large-input interaction and pseudo-localization clipping remain acceptance work. Current QB GUI/CLI and TRG parsing use streams; required parsed/decompiler graph allocations and custom ReadBytes-only source fallbacks remain explicit limits. |
| Assets / Textures | **Adopted.** Current `c2e9757c` qualifies six complete scan-status resources through the existing captured authority; [scoped receipt](validation/texture-scan-localization-20261023.json). Shared List/Thumbnail/search/checks/cache/image presentation, retained source/export ownership, portable processing and terminal-result reconciliation. PSX, NGC and DS caller paths reuse common processing with their original policies. `0105cfac` repairs explicit browser-shutdown retry without resetting a retired gallery. | Wider format/companion/cache coverage and decoder buffering. Four-worker processing remains intentional. Current table evidence is scoped to the exercised consumer paths. |
| Assets / Bitmaps | **Adopted.** Shared gallery/filter/cache/image presentation and sequential conversion over exact original rows and retained sources; common GUI/CLI conversion. | Broader GUI and archive acceptance, decoder latency and whole-image allocation limits. |
| Assets / Audio | **Adopted common playback ownership; codec adapters retained.** Shared lazy hierarchical browsing, native playback, waveform, Windows-first admission, source retirement, portable decoder dispatch and sequential jobs; DEE/SMO metadata uses bounded header/index probing with existing source ownership. `9e668a2c` adopts bounded MIDI/SMAF PCM, source-based archived ATRAC3+ and known-metadata search at its recorded exact Shared `7f043f9a`. Initial and late provider fallback are connected. `5725b5c7` at exact Shared `55aa9d7e` adds streaming Xbox PCM playback through the existing provider chain and original-input staging predicate, shared by playback and waveform requests. All 50 ordinary cases / 29 methods and one explicit CarBrakeSqueal PCM oracle pass, with portable/Tests/Windows Full builds and zero affected findings; later Xbox GUI observations remain narrower than consolidated waveform/transport/listening acceptance. The centered Shared slider has a qualified Windows integration, but the latest mono GUI attempt never reached `Audio.Files`; no new centered pixels or seek acceptance are claimed. [Scoped result](validation/xbox-range-playback-20261022.json), [centered-slider integration](validation/waveform-seek-center-20261022.json). | Broader artwork/archive/codec coverage, large-batch cancellation and remaining other encoded-payload paths; MIDI/SMAF whole-PCM buffering is replaced, with native synthesis acceptance still open; skipped packet interiors and unrun Bink corpus/GUI checks. |
| Assets / Video | **Adopted common playback ownership; codec adapters retained.** Current `5718b657` qualifies four complete status resources with original arguments; [scoped receipt](validation/video-status-localization-20261023.json). Shared gallery/posters, native media ownership, custom STR/VID1 adapters and owned sequential conversion; SFD metadata and encoding now delegate process/input ownership to Shared, with complete bounded probe output, fixed-memory live progress parsing and retained failure cleanup in GUI/CLI. STR encoding now uses Shared's owning after-input process runner (`bc56fac0`), retaining its 60-second post-frame-or-parent-exit clock and shared GUI/CLI cleanup boundary. STR conversion/probing streams sector/frame access; conversion audio uses bounded STR/XA sectors and VID1 packets. | Broader real-game timing/A/V/seek/track and loaded replacement/cancellation evidence; decode-before-play latency; VID1 video reads indexed packets and PCM uses a retained bounded stream. Malformed STR audio now uses fixed carried raw groups with staged output; the earlier whole-payload fallback was removed in `e7b0ce62`. |
| Assets / Models | **Conditionally adopted; fidelity exceptions retain compatibility.** Shared scanner/gallery/cache/leases/jobs and native scene/world presentation; already displayed ordinary static Models export PNG through Shared native capture without a GLB intermediate, retaining original framing and per-output receipts. `d3ac1fbd` makes placed DDMs available as meshes, retaining original placement/checks, Orbit and native thumbnails. Static DFF preview normalization includes source-complete declared nearest/linear level-zero textures; thumbnail preparation observes original companion discovery and fallback with DFF recipev2. The early potentially-animatable DFF gate is repaired; strict static scenes now reach capture, while actual skins/clips remain refused as idle portraits. The DFF rest-skin adapter preserves complete source palettes and weights through Shared, including multiple atomic occurrences with one identical verified palette. Bounded BinMesh list/strip admission retains source material order and oriented corner occurrences. Both retained real SKNs still require compatibility for unmatched winding and unqualified plugins, so real-game native skin parity remains open. Unsupported materials/samplers, morphs and animation retain compatibility paths. | Earlier six routing/thumbnail/navigation/replacement checks and95 focused tests remain historical evidence. DFF samplers pass187 affected checks; companion identity/preparation passes111 checks and portable/Windows compilation. The subsequent topology/multi-atomic batch passes194 executed checks (42 new; one explicit corpus case unrun), with Full locked portable/Windows builds and no introduced warning identities. Native thumbnail pixels/replacement, wider visual parity and engine dictionary precedence remain open. Actual GUI conversion, richer materials/animation, actor artwork and compatibility retirement remain open. |
| Maps / Levels | **Conditionally adopted; world/schema adapters retained.** Reuses the same scanner/rows/checks/leases and Shared native world composition; ranked opaque DDMs retain original placements and Fly. Richer unsupported rendering keeps compatibility. | Existing map eligibility remains deliberately available: PSX placement alone does not establish semantic world role. Actual pointer picking/source reveal and broader fidelity remain open. |
| Independent Archive / Unpack / Hash Reviewer | **Adopted; extraction adapters retained.** Shared action/latest-only ownership and shutdown drain; common archive dispatcher and existing unpack processing; ZIP/DDX/plain and compressed PRE/PKR/BON/WAD/PAK retained caller inputs, bounded raw extraction and exact-size LZSS; Shared BrowserWorkspace layout, image preview and candidate search/paging projection for Hash Reviewer; shared visibility-only Archive/Unpack search. File-backed compressed PKR OpenRead uses a Shared bounded decoded snapshot with eager length admission and preserved cursor behavior. Nested PKR and PRE-family admission use one captured backend with Shared bounded snapshots, preserved full-input gates/occurrences, and independent raw/zlib/LZSS member cursors; O(container-size) temporary disk, catalog metadata, requested array APIs and other parent allocations remain. Nested GOB admission now uses bounded Shared capture; NDS mesh/texture CLI readers forward streams and retain child-before-parent cleanup. `83f3ce74` streams GFC index admission and nested companion capture; `202cc1f4` replaces required encoded/decoded chunk arrays in streamed reads and sniffing with bounded snapshots and full chunk-integrity admission. Parsed index tables and explicitly requested compatibility arrays remain. [GFC result](../../Multitool.Shared/docs/validation/nmt-gfc-source-streaming-20261018.json), [chunk result](validation/gob-chunk-streaming-20261019.json). Native replacement, allocation benchmarks and wider platform/release acceptance remain open. Independent inputs remain separate from Explore. | Retained DDX delivered atc0793ecf with69 focused passes/nine actual GUI checks; Archive terminal progress atd72a462b with failed-second-entry GUI and delayed/canceled/rejected callback tests pass. Compressed PRE delivered at1a564a47; PAK/PAB atdc909ca5 retains companion handles after first nonempty extraction. Other formats' buffered/compressed archive read fallbacks, BON1 decoded surfaces/encoder workspace and remaining public eager DDX helpers and custom/thumbnail byte fallback (ordinary and placed DDM now use scoped snapshots; archive extraction is already bounded), native failed-input retirement/replacement acceptance, earlier companion replacement, other loaded cancellation/picker shutdown races, dynamic localization and wider fidelity/quality/release checks remain. Exact-owned separate PickerHost automation works for Archive; loaded Hash Reviewer language/preview retention passes. Archive live-language acceptance remains open after repeated Settings lookup failure. |

### Portable CLI boundary

`Program.BuildRootCommand` adds its factory-produced commands directly to the root; the non-Windows project excludes App/XAML. Eight representative CLI files were inspected, not every command or nested option: Audio, Archive, Unpack, QB, TRG, SFD, STR and VID. Audio/video batches reuse Shared sequencing and Core conversion; Archive uses retained inputs and `ArchiveExtractionOperation`; Unpack uses `RecursiveUnpacker`; QB/TRG share `ScriptExportOperation` and `ScriptOutputPathPlanner`. Discovery, format admission, banners/statistics, options and exit policies remain legitimate CLI adapters. No second executable-operation framework was identified in this sample. Specialized inspection/animation commands do not imply missing GUI destinations.

### Prior continuation boundary

A bounded registration/delegation reconciliation confirms ten panes: seven Explore
routes plus independent Archive, Unpack and Hash Reviewer; Settings is separate.
Animation controls remain part of Models. The connected common owners do not
require another generic framework pass before unrelated adoption can advance.
The table and remaining-work list retain concrete format, localization and native
adapter work; this is not a declaration that NMT implementation or acceptance is complete.

Exact current application commits and the clean recorded/working Shared pin are
maintained in the central component matrix. Active source edits are listed in
WORKING-STATE; historical clean-source checks do not validate later edits. Inherited
modified/untracked tests and root build/document inputs still need reconciliation;
preserve their staging, four intentional staged deletions and README. Scoped
receipts freeze affected source and built payloads rather than proving the complete
compiled-input closure or a clean locked recursive build/publish. Full M1-M6/TB1-TB6,
quality, platforms and release qualification remain open.


## Work that remains after this handoff

- **Implementation limits:** remove required whole-payload and whole-PCM buffering
  without reducing decoder behavior; address legacy archive reopening while
  preserving format-specific naming and companion rules; finish uncovered common
  behavior and domain localization. These are unfinished implementation, not
  merely missing receipts.
- **Rendering and conversion fidelity:** Shared native capability gaps and NMT
  game adapters remain separate work. Preserve compatibility viewers/capture
  paths until qualified replacements cover materials, animation, world behavior,
  inspection and output fidelity. Static DDM evidence does not qualify other
  formats or animated GLB/Blender exports.
- **Acceptance:** retain pending source replacement, delayed dispatcher/picker,
  cancellation/cleanup retry, duplicate identity, bounded-memory, keyboard,
  theme/DPI and localized-layout checks. A passing portable operation does not
  establish its GUI interaction.
- **Quality and release:** callable reviews, documentation, dependency graphs,
  duplication/analyzer remediation, ownership/licensing, clean locked recursive
  builds, Windows publishes, Linux published-binary checks and applicable macOS
  checks remain open. Follow the [release documentation policy](release-policy.md);
  this handoff makes no stable-release claim.

## Continuation

Use this committed common-workflow checkpoint to advance unrelated work on the
next application while retaining NMT's explicit implementation and acceptance
items in the central ledger. Coordinate Bethesda ownership before editing its
application or pin. This handoff does not close all common implementation gaps. Advanced renderer fidelity and unavailable desktop
acceptance do not require holding all other application work behind NMT.

Use the canonical [active-work record](../../Multitool.Shared/WORKING-STATE.md)
and [coordination mailbox](../../Multitool.Shared/INTER-SESSION.md) for current
ownership. Preserve the four original staged SampleGenerator deletions and
unrelated working changes; this checkpoint is not a clean-tree claim. Use named
Git checkpoints, keep evidence bounded, and do not start WSL, create routine
backups, or publish as part of ordinary continuation.

## Next native viewer work

Static placed-DDM admission and integration are committed at `17030f26`. Next,
exercise actual pointer inspection/source reveal and source replacement when
foreground input is available; the portable duplicate-placement and stale-source
checks already pass. Complete PNG export acceptance through the retained lazy
compatibility payload. These pending checks do not prevent independent implementation.

Before admitting further DDM worlds, implement or qualify ranked material passes,
sky/visibility and other native metadata against Shared's renderer capabilities.
Keep the current strict fallback and existing 2D/export paths. Do not claim full
world fidelity or retryable device cleanup from this static pilot. Other formats,
animation, maps, media, quality and release gates remain in the central matrix.
