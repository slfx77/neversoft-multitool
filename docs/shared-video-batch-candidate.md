# Shared video batch execution

This candidate pins Shared `99a2568e726a92b16b4f4efdcd4b794cd90bb45c`.
It includes the reviewed 0BSD change for the owner's image-buffer helper while
retaining other scoped and third-party notices pending their respective audits.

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
loose-file Explore `BrowserLease` independently of browsing cancellation. The
existing `OperationCoordinator` rejects obsolete progress and terminal callbacks.
Per-file completion also rejects delayed progress from a finished item. The
execution task is published before row notifications can reenter activation or
shutdown. Cancellation keeps conversion busy until the worker terminates. Window
shutdown cancels and awaits that retained task before releasing job ownership.
Cancellation no longer falls through to a 100-percent "Converted" summary.

Archive conversion still borrows the separately opened legacy `ArchiveAssetBackend`
and uses existing whole-payload reads. Keeping those source references in the job
does not repair that backend's ownership or make it the Explore snapshot's source.
Archive streaming and explicit backend retirement remain outstanding. This
increment also retains application-owned job controls and status strings; broader
shared presentation, live localization and audio/other-command operation adoption
are unfinished. Source leases preserve resource lifetime, not immutable external
filesystem contents. Existing output transactions remain converter-owned.

Validation is split deliberately. Ten new Shared and six new NMT portable cases exercise
ordered execution, exact-token cancellation, request/result identities and
retained successful outputs. Existing CLI, converter cancellation and output-stem
regression tests remain unchanged. Source/callable reviews accompany the changes.
Current SDK execution and native GUI cancellation, reentrancy, source replacement,
queued progress and shutdown checks remain unrun until build admission succeeds.
No GUI or release readiness is claimed from source review.

Separate retained native command checks produced bounded posters from real SFD,
Bink and PSMF fixtures. Their exact source/profile evidence is in Shared's
`TestOutput/ffmpeg-game-poster-v1/RESULTS.md`. These external codec/PAM/dimension
checks do not execute this managed job, establish golden-pixel fidelity or
complete application acceptance. PSS/SMO checks and other supported revisions
remain outstanding. All accepted program milestones remain active; publication
is a separate operation.
