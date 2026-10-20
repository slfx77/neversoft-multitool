# Archive video named staging — October 19, 2026

Source candidate only: this NMT change has not been built or executed. The
intended Shared compatibility pin is `0a2093e6128c780b231929c943c49313ffd60e4c`,
parented at the existing `9dc5490d` and containing only the separately qualified
named-input API, its tests and scoped review from `7882515f`. Root has moved the
working submodule deliberately; the consumer checkpoint and qualification remain
separate. No gallery, rendering or Original-export changes are adopted here.

`ArchiveVideoTempFile` now delegates copying, private-file protection and ordered
storage cleanup to `MediaProcessInputFile.CreateWithFileNameAsync`. The existing
archive-path-to-leaf extraction preserves spelling, case, compound `.bik.xen`
suffixes and VID1 filename variants. Existing workflow parents, borrowed current
position, cancellation and stream admission remain; `long.MaxValue` avoids
introducing an encoded-array ceiling. Source cursors and leases remain caller
owned. Synchronous cleanup keeps its best-effort I/O policy, while asynchronous
cleanup retains observable failures for explicit retry. Context-bound synchronous
bridges use the existing retirement helper/default scheduler so yielded cleanup
does not depend on a blocked UI caller.

Preview preparation bridges failed Shared/WindowsFirst/input retirement ahead
of the original cursor, completed stage and source lease. An independently failed
cursor close retains its own marked prerequisites and secondary diagnostic;
neither close nor failed upstream cleanup is immediately retried. Ordinary
preparation errors retain their existing presentation and cancellation policy.
These source-last changes are ownership repairs, not new codec or fallback rules.

Two deliberate compatibility differences follow from the existing Shared owner:
portable filename preflight rejects malformed Unicode and other unsafe leaves;
exact-file/empty-directory retirement preserves unexpected children instead of
recursively removing them. The retained read-only file handle can also expose
incompatible decoder sharing requests; actual native codec acceptance remains
open. Private random directory spelling changes, while the original file leaf
and caller-owned workflow parent remain.

Four additive cases in the existing streamed-stage tests cover borrowed remainder
and compound naming, synchronous/asynchronous unexpected-child cleanup with
explicit retry, and failed upstream retirement before staged-file deletion. All
prior staging tests are preserved, including actual VID1 filename classification.
The first portable build completed with 1479 warnings/0 errors in 5m31.22s.
Its 26-case staging cohort ran 24 passes and two failures: both unexpected-child
cases reached a final fixture cleanup that attempted `File.Delete` after the
successful retry had already removed its parent. The corrected candidate guards
that fixture-only final deletion with `File.Exists`; every assertion remains.
Explicit `CancellationToken.None` on scheduling preserves the original token
inside preparation, and one scoped S6966 test pragma preserves deliberate public
synchronous-disposal coverage. This corrected source is unbuilt/unexecuted; the
failed receipts remain historical. Current portable regressions, actual consumer
Windows build, payload/source correspondence, GUI replacement, native decoder
sharing and final platform/release acceptance remain open. Earlier video receipts
qualify only their recorded source.

[Scoped callable review](complexity/archive-video-named-staging-20261019.json).
