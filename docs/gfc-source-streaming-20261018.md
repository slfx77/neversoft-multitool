# GFC index stream admission

October 18, 2026 application checkpoint. Current source and evidence are
retained in canonical Shared under
`TestOutput/nmt-gfc-source-streaming-20261018`.

GFC parsing accepts a borrowed readable, seekable stream at its current position.
A fixed-buffer pass verifies its complete reported extent and actual EOF before
allocating chunk/file tables. A second pass parses records using the same strict
field and chain validation as the span API. The original 2 GiB encoded-index
limit remains. Parsed tables and the owner map still scale with their counts;
this removes an extra complete encoded byte array, not all allocations.
A parent using a legacy materializing implementation of `OpenRead` can still
buffer internally; the filesystem adapter itself no longer requests `ReadEntry`.

Nested GOB admission captures its original primary before resolving the exact
same-directory companion. The companion now opens through the parent stream API,
uses the existing independent bounded capture, and retires its original cursor
before parsing. Its capture retires before child publication. Failed retirement
retains the companion before primary/source owners for explicit retry. A blocked
caller context does not have to pump the synchronous cleanup operation.

Physical index readers use the borrowed stream parser. Existing byte APIs,
chunk codecs, name resolution, lengths, relative identities and child read
ownership remain. Nested admission temporarily uses O(GOB + GFC bytes) disk;
existing per-chunk decoding arrays are unchanged.

All 92 synthetic cases pass, including 49 new cases, with no skips. Three
existing cartridge opening checks also pass without skips: American Sk8land,
Downhill Jam and Proving Ground. They exercise the production nested filesystem,
file counts and sample reads; they are not full reconstruction or export checks.
The final Full portable/test build has 625 existing warnings, zero errors and no
changed-file findings. The Full Windows build has 293 existing warnings and zero errors, with no
changed-file findings. All 17 source/PDB occurrences and test deployment match.

Initial builds exposed five test-only analyzer findings. The first diagnostic
filter missed three mixed-case xUnit rule IDs; the corrected filter and original
results are retained. Constant fixture data, conditional syntax and three test
cancellation arguments were repaired without runtime or assertion changes.
GUI, full cartridge reconstruction, platform and release acceptance remain open.
