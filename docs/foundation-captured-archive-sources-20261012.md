# Retained archive browsing sources

PRE, compressed PRE, PKR, DDX, BON, ZIP and CUT now join NDS in the existing
captured-handle filesystem. Each route invokes its existing stream reader and
retains that same file handle for member reads. This closes the listing-to-read
pathname replacement gap without new parsers, complete archive arrays or snapshots.
CUT retains its original naming path; empty plain PRE still returns null after
closing the unpublished filesystem. Marked cleanup failures retain their owners.

WAD/PAK companions, specialized formats, nested routes, public APIs, CLI behavior
and exact Shared `d16f3e87` pin are unchanged. The internal test opener now covers
all eight eligible readers. Two existing fixture builders became internal for
reuse; their assertions and encoded layouts are unchanged.

The focused cohort passed 139 cases, including eight new cases. Each new factory
case replaces the filename with a valid archive containing different metadata
and payloads, then checks independent original names/ranges and both read APIs.
The empty-PRE case verifies null rejection and handle release. Fifteen explicit
corpus cases remain unrun; parser grammars were not changed.

Full portable application/reference/test and Windows results are recorded in
canonical Shared's `docs/validation/nmt-captured-archive-sources-20261012.json`.
Original staging, README, locks and peer coordination remain preserved. Native
interaction, remaining adapters and all broader fidelity, quality, licensing and
platform/release acceptance remain open. This increment does not complete NMT.
