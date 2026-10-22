# Filename-preserving archive-video retirement

October 21, 2026. Source implementation only; no build, test or native result is claimed here.

Archived STR, VID, PSS and the other filename-preserving conversion routes already stage through Shared. Their conversion adapter formerly called the stage's legacy best-effort synchronous disposal, which swallowed file/directory cleanup failures, then released the original cursor. The failed stage could become unreachable.

The adapter now uses the existing `MediaInputOwner(stage, cursor)` and synchronous retirement bridge. It attempts ordinary cleanup once. Failure retains that same ordered owner under the existing input-retirement marker, before releasing the cursor. Explicit retry resumes at the failed prerequisite; successfully retired stages are not repeated. The original archive source and its lease remain borrowed.

A marked converter/preparation failure retains private input behind its existing process and input prerequisites without retrying them. Distinct markers retire process, existing input, private stage, then original cursor. Identical process/input references are retained once. All markers publish before the caller asks for its cached retirement projection. No new owner framework, codec path, cache, pin or output planner is introduced.

Original converter exceptions and cancellation tokens remain primary; secondary cleanup errors remain attached. A returned success or ordinary failure result, including any confirmed output, survives later cleanup failure through `ConversionResultDataKey`. Deliberate compatibility repair: cleanup failures previously swallowed now escape with their retry owner. This is not a codec fallback, and it changes no CLI name, option, default or output naming. Existing GUI failure capture retains the marked exception before cancellation normalization.

The implementation changes `VideoConversionOperation.cs` only. The stage's synchronous compatibility API elsewhere remains best effort. Encoded SFD/Bink staging and decoder mathematics are unchanged.

Eight authored regressions in four methods cover returned success/failure, exact thrown failure/cancellation, input-only/distinct/identical prerequisite markers, original-cursor cleanup failure, ordered retry and idempotence. Tiny four-byte input and three-byte output use existing deterministic converter seams and a test-owned foreign-file sentinel; no installed encoder or game fixture is required. The prerequisite fixture is deliberately nonidempotent so duplicate disposal is observable. All assertions remain unexecuted.

Memory and processing costs remain the existing bounded 64KiB copy workspace and O(encoded bytes) temporary stage disk/I/O. The repair adds fixed-size owner/exception bookkeeping and one yielded retirement bridge, with no new payload arrays or input copies. Codec execution, filesystem calls and cleanup scheduling remain external costs, without a claimed wall-clock bound. One original cleanup attempt is followed only by caller-directed retries.

The scoped M6 review is [video-stage-retirement-20261021.json](complexity/video-stage-retirement-20261021.json). It covers the two affected runtime callables and every callable in the new test file; it does not requalify unchanged methods, codecs, native playback, complete GUI shutdown or release readiness. Focused qualification joins the one current deck/JAMDAT/physical-audio batch after a free game/peer window is reserved.
