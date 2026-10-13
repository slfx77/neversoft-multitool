# Retained CUT/NDS snapshot admission cancellation

The retained CUT/NDS browser route now forwards its existing operation token to
`ArchiveSnapshotPreparation.Initialize(CancellationToken)`. Canceling while a
large original is being captured stops at the existing Shared copy boundaries,
before any listing is published or extraction lease is admitted. The holder was
already owned before capture; cancellation leaves that same holder responsible
for original-source retirement and explicit retry after a failed close.

This is admission-only cancellation. A completed snapshot and an already admitted
job do not retain the listing token. They remain usable after that token is
canceled and the browser releases its root reference. Extraction uses its own
operation token. The existing CUT/NDS parsers, output policy, pending-prerequisite
ordering and Shared reference counting are unchanged.

The direct physical CUT/NDS/SDAT preparation routes still use
`CancellationToken.None`. Their recursive callers do not all retain failed
admission prerequisites yet. This change does not claim cancellation inside those
routes or inside the synchronous parsing grammar. Callers must retain a failing
`RetainedArchiveInput` or job lease until its explicit retirement succeeds.

## Scoped source and callable review

The source freeze is bound to application base `2aa65e87d53ff4783b4d94a13aeeeb6e908856eb`
and Shared pin `8e7fe705633ae390a5d8cc657ba3fdddcb800bf8`.

| Path | SHA-256 of qualified successor bytes |
| --- | --- |
| `src/NeversoftMultitool/Core/Formats/Archives/RetainedArchiveInput.cs` | `7f07aff404b53141f333cf7f714d037102101f3df10ec774cc4e80a58d62e211` |
| `tests/NeversoftMultitool.Tests/Core/Formats/Archives/RetainedSnapshotCancellationTests.cs` | `cf8363b5a67349e556fd20c9bb16cae7a1c4ec303f4ce3fa5cce0481ed514eb9` |

`TryLoadListing`, `Extract` and `PrepareSnapshot` only forward the caller token
through the existing holder. They add no retained token, data copy or lifetime
owner. Capture remains O(encoded bytes) I/O with the existing bounded copy buffer;
reuse of a completed capture remains O(1) before the existing parser/extractor.
These are analytical costs, not benchmark measurements.

The three new test callables each run for CUT and NDS: pre-canceled admission
performs no reads and publishes no listing/job; cancellation after a short read
stops before complete capture and preserves the exact failed-close exception plus
same-owner retry; a completed job extracts independently known member bytes after
listing cancellation and root retirement. `BuildArchive`, `Format`, `InputPath`
and `RetireAsync` reuse existing fixtures, route metadata and the original async
retirement contract. No new production seam or parser fixture was introduced.

## Qualification

Initial Full locked portable compilation completed with 923 warnings and zero
errors in 4:54.94; all 63 focused cases passed, including the six new cases.
Two new test-only S6966 warnings required awaiting `CancelAsync()` in place of
direct `Cancel()` calls. The original logs and source manifest remain retained.
The corrected test project compiled with Full analyzers and
`BuildProjectReferences=false`, reusing the exact captured runtime DLL hashes:
614 warnings, zero errors, 1:55.16. The same 63 cases passed again, with no skips
or failures: 20 CUT streaming, 20 NDS streaming, 10 extraction operation,
7 extraction progress and all 6 new retained-cancellation cases.

The single Full locked Windows build completed with 311 warnings and zero errors
in 4:27.66. Final source-scoped diagnostics and new whole-log diagnostic identities
are both zero against the immediate qualified localization predecessor; the two
corrected test locations use their fresh test compilation evidence. Existing
NuGet audit-service availability warnings remain recorded in the full logs.
Independent source review found no concrete API, cancellation, ownership or
fixture-assertion issue.

Evidence is retained under canonical Shared
`TestOutput/nmt-retained-snapshot-cancellation-20261013/`; `source.json` binds the
initial candidate and `source-successor.json` binds the test-only correction,
unchanged runtime source/payloads and inherited staged diff. `qualification.json`
records terminal phase results, all six new case names, exact payload hashes and
evidence pointers. The inherited staged binary diff remains
`c523fba7798c1ed37018f0483ef729ca6712a0f9daa051f9b3d2435709fb5bf4`.
Native GUI behavior and broad corpus validation are outside this increment.
