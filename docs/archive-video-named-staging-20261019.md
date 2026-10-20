# Archive video named staging — October 19, 2026

The named-staging adapter now passes focused qualification with exact recorded
and working Shared pin `0a2093e6128c780b231929c943c49313ffd60e4c`. R2 at NMT
`68fd5753` passed all **26 cases / 12 methods** after a Full Release portable
build (943 warnings / 0 errors, 4m57.59s). The Windows-only successor passed
with **293 warnings / 0 errors in 6m13.19s** and passive correspondence across
**13 PE/PDB pairs, 7 source documents and 15 occurrences**.

That Windows result binds the frozen preview-controller bytes
`e30b52ad9935a1e0466991f8da870c68cbcb4b340f17b843ba2475ca99f1c7cd`,
which were an uncommitted identifier correction over HEAD `68fd5753` during
qualification. The R2 portable/test receipts remain in place under freeze
`f24b8c10`; they were not rewritten or repeated. R3 freeze `3fbfced2` verifies
that only this Windows-only App file differs among the 17 frozen source/config
inputs; the 25 locks, HEAD, pin and staged index match. The portable project
excludes App source. All ten actual executed test payloads match the bound
app/test/Core/Media/Processing artifacts. PID 51408 exited normally with code 0,
was absent, released its lease and did not time out.

`ArchiveVideoTempFile` delegates bounded copying, private-file protection and
ordered cleanup to Shared's existing `MediaProcessInputFile.CreateWithFileNameAsync`.
Original leaf spelling, case, compound suffixes, VID1 filename variants, current
cursor position and borrowed source ownership remain. Preview failure projection
keeps retained prerequisites ahead of the original cursor, stage and source
lease; it preserves original failures/cancellation without immediately retrying
just-failed cleanup. This adopts the named-input API from `7882515f`, without
adopting unrelated gallery, renderer or Original-export changes.

The existing Shared owner deliberately rejects unsafe/malformed Unicode leaves,
preserves unexpected children during exact-file/empty-directory cleanup and
retains a read-only sharing handle. Those are documented compatibility boundaries;
actual native decoder sharing is still open. Synchronous disposal keeps its
best-effort I/O policy; asynchronous retirement remains observable and retryable.

The preserved first attempt built portable with 1479 warnings / 0 errors, then
passed 24 of 26 cases. Both failures were fixture-finally deletion after a
successful retry had already removed the parent; the repair guards that deletion
without changing assertions. R2 then passed all 26 cases but its Windows build
failed with primary CS0136 and 392 XAML cascades. R3 renames only the conflicting
catch local and its two uses; both failed attempts remain retained.

Native preview/source replacement, GUI interaction, decoder sharing, real-codec
fidelity, measured performance, platform publishes and release acceptance remain
open. Earlier video and 267-case receipts keep their original source/pin scope.
See the [actual receipt manifest](validation/archive-video-named-staging-20261019.json)
and [18-callable review](complexity/archive-video-named-staging-20261019.json).
