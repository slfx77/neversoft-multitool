# Shared video batch execution

This candidate pins Shared `e283a950bf815dab3d2ba297095da350cb2e01f1`.
It includes the reviewed 0BSD changes for the owner's image-buffer helper and
native image/thumbnail controls. Other scoped and third-party notices retain
their terms pending their respective audits. Implementation bodies are unchanged
by the licensing edits.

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
Archive posters remain disabled because the shared path-based asset reference
cannot distinguish duplicate occurrences. Whole-payload archive staging, direct
STR/VID materialization and broader bounded streaming remain outstanding. This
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
filesystem. All these new cases remain unrun. Source/callable reviews accompany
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

Both focused test requests timed out below the coordinator's 4 GiB free-memory
admission threshold; no tests ran. Native GUI cancellation, reentrancy, source
replacement, queued progress and shutdown checks also remain unrun. The portable
target does not compile the GUI. No GUI or release readiness is claimed from
source review or the portable build.

Separate retained native command checks produced bounded posters from real SFD,
Bink and PSMF fixtures. Their exact source/profile evidence is in Shared's
`TestOutput/ffmpeg-game-poster-v1/RESULTS.md`. These external codec/PAM/dimension
checks do not execute this managed job, establish golden-pixel fidelity or
complete application acceptance. PSS/SMO checks and other supported revisions
remain outstanding. All accepted program milestones remain active; publication
is a separate operation.
