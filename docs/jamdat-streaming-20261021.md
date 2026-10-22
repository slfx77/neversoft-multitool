# JAMDAT streamed coordinates — source candidate

The JAMDAT browser and retained extraction jobs previously joined all numeric
chunks into a weakly cached array, up to the existing 64 MiB format limit. The
candidate reads the member table and requested members through the exact captured
chunk streams instead. The physical format probe also uses streamed listing, so
opening the browser does not first perform the old complete join.

This is uncommitted, unbuilt source in the canonical checkout. No passing test,
GUI, performance, corpus or release result is claimed for it. The application
remains on `main` at `cea2b42a` with exact Shared pin `e98f885c`; the branch switch
preserved the working status and staged changes. The older ownership qualification
remains evidence for its recorded source, rather than this candidate.

`JamdatChunkReadStream` interprets JAMDAT's fixed numeric chunk coordinates and
borrows existing Shared ranges. It owns no source handles. Existing Shared input
ownership retains companions, serializes operations, and retries failed cleanup
before closing the original primary. The browser reuses
`CapturedArchiveFileSystem` and its independent requested-member snapshots.

Chunk count, exact extents, aliases, count encoding, ordered offsets, member names
and output containment retain their original rules. Metadata and destination
validation finish before extraction creates outputs. Source positions are restored
on success, failure and cancellation; logical metadata stays available during
read cancellation so restoration does not mask the original exception.

Two behavior changes are deliberate:

- Listing validates chunk extents and metadata without reading opaque payloads.
  Payload I/O failures are therefore observed when their members are read.
- Streamed extraction publishes each member through the existing transactional
  writer. A failed or canceled current member remains unpublished, preserving any
  previous destination and earlier completed members and callbacks.

Explicit joined-data APIs remain available. `ReadData`, the byte-array parser and
extraction overload can still allocate the complete joined representation. The
public path-based `ReadEntry` now allocates only its verified requested member
through the captured filesystem. A new physical 8 MiB fixture regression checks
this API with a 4 MiB allocation limit after warm-up; it remains unexecuted.

With `K` chunks and `M` members, streamed admission uses `O(K + M)` metadata memory
and reads at most 131,087 metadata bytes, including repeated headers. Extraction
adds a 16 KiB copy buffer, the existing writer buffer, and temporary disk for the
current member. These are source bounds, not measured process-memory or speed
results.

New regression tests cover large virtual input, tables crossing chunks, short
reads, malformed metadata/extents, cancellation, prior destinations, and member
cursors surviving filesystem retirement. Existing rename, companion-selection,
cleanup-order and retry assertions remain. The admission read-failure fixture now
places its table across a companion boundary, preserving the same failure and
cleanup assertions under metadata-only listing.

Next: run the affected JAMDAT tests and focused real-title fixture, the deck-art
cohort, and the relevant portable/test/Windows builds in one serial batch when the
game and peer build window permit. The previous prepared deck batch remains
historical preparation; its whole-application source/status assumptions need
reconciliation before execution. Native and release acceptance remain separate.
