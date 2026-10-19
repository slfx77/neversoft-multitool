# NMT GOB chunk streaming

The scoped candidate passed portable and Windows builds, its exact synthetic and
real-cart test cohorts, and actual PE/PDB/source correspondence. The
[combined receipt](validation/gob-chunk-streaming-20261019.json) retains original
source and payload hashes. Checkpoint publication and release readiness remain
separate from this local qualification.

The candidate is limited to `GobArchive.cs`, `GobCodec.cs`, the documentation in
`GobArchiveFileSystem.cs`, and `GobChunkStreamingTests.cs`. Qualification baseline HEAD is
`500f0674abad22473d9072b3833a02a122e7d055`, Shared pin is
`9dc5490df1f82923ed7563bda6a2322c495c5a4c`, and the unchanged parent freeze is
`e0c8a523a3a4590c31a91f94d82273bda80166f7ab2a57b71043b2cfd57523e9`.

## Implemented behavior

The copy and content-prefix paths capture and validate a complete chunk before
publishing that chunk's bytes to the borrowed destination. Encoded seed-zero Adler
checks, compressed framing/trailer validation, exact decoded lengths, bounded
cancellation and original ownership behavior remain explicit. Content sniffing
retains at most a 256-byte prefix after complete chunk validation. Chunk working
buffers are 64 KiB; stored and decoded data use bounded private snapshots.

This is not a claim that every archive operation avoids whole-file arrays.
`ReadFile`/`ReadEntry` compatibility APIs still return complete owned logical-file
arrays, GFC tables remain in memory, and snapshots use proportional temporary
storage. No process-memory or throughput benchmark has been completed here.

## Recorded qualification

| Gate | Actual result | Evidence |
| --- | --- | --- |
| Portable Full Release, isolated, locked/no-restore | 937 warnings, 0 errors; MSBuild elapsed 5m40.11s | `portable-build.log` and `.log.json` |
| Focused synthetic cohort | 106/106 passed, 0 failed/skipped; terminal process and released lease | `case-result.json`, `cases.json` |
| Existing explicit DS corpus cohort | 7/7 passed, 0 failed/skipped; terminal process and released lease | `corpus/case-result.json`, `corpus/cases.json` |
| Windows Full Release, isolated, locked/no-restore, Platform=x64 | 1,033 warnings, 0 errors; MSBuild elapsed 8m33.74s | `windows-build.log` and `.log.json` |
| Actual component PE/PDB/source binding | 10/10 occurrences; both executed test payloads match | `source-correspondence.json` |

The seven corpus cases are three existing methods over American Sk8land,
Downhill Jam and Proving Ground DS: nested entry/snapshot equivalence, complete
file/chunk reconstruction, and independently named content classification. The
receipts identify their actual cases and payload hashes. These tests do not claim
coverage of every possible header/revision, GUI interaction, native rendering,
published binaries or other operating systems. Current diagnostic debt remains;
Windows warnings include vulnerability-data retrieval failures.

Neither build log reports a diagnostic against any of the four owned component
files. This does not clear the diagnostic debt elsewhere in the build graphs.

The actual Windows application bound by the verifier is under
`src/NeversoftMultitool/bin/x64/Release/net10.0-windows10.0.19041.0/win-x64/`.
Three production sources bind in the portable, Windows and test-deployed
application PDBs, and the new test source binds in the test PDB: ten document
occurrences in total. The PE CodeView identifiers match their PDBs, and both
executed cohorts used the same bound test/application payloads. The combined
receipt preserves each source hash, assembly/PDB hash and PDB identifier.
