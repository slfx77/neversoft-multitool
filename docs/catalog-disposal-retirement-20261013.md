# Successful catalog disposal retries

This component closes the successful-disposal limitation recorded by the
[failed-admission component](catalog-admission-retirement-20261013.md).
Source-rig and script catalogs retain one existing Shared `MediaInputOwner` over
their original archive instances in reverse discovery order. Public
`IDisposable`, candidate ordering and deferred source identities are unchanged.

A failed child cleanup stops before its parents. The same catalog can be
explicitly disposed again to retry that stage; children already released are
not disposed twice. The existing early disposed guard remains active during an
attempt, including reentrant callbacks, and resets only when that attempt fails.
Completed disposal remains a no-op on later calls. This preserves the previous
reentrancy behavior and adds no new thread-safety guarantee.
Callers must retain the original catalog after a failed disposal and explicitly
retry it; abandoning that owner still abandons its unfinished cleanup.

The synchronous bridge is extracted from existing `AssetInputRetirement` and
shared by successful disposal and failed-admission cleanup. It waits for one
fresh awaited cleanup attempt. Callers with a nondefault synchronization context
or scheduler queue only retirement to the default scheduler, so a blocked caller
need not pump continuations. Original cleanup exceptions propagate unchanged;
there is no automatic retry or replacement lifetime framework.

Eight focused cases are defined: failure at each of three reverse-order archive
positions for both catalog types, plus two bounded nonpumping-context cases in
which a child calls the same catalog's `Dispose` reentrantly before failing.
They check original exception identity, parent ordering, completed-child
nonrepetition, stable candidate metadata and subsequent no-op disposal. The
existing observable test archive gains only an optional disposal callback.

Full Release qualification used the repository's isolated build wrapper with
one MSBuild node and locked restore. Portable compilation completed with 921
warnings, zero errors in 5:06.58; Windows compilation completed with 311 warnings,
zero errors in 5:45.06. The combined eight-class cohort selected 88 cases:
87 passed, including all eight new disposal cases. The existing private-corpus
case `ArchiveSourceRigCatalogTests.RealThawGcCompoundArchive_RigMapsAfterCatalogDisposal`
was explicitly not run and is not counted as passed.

There were zero diagnostics in the nine changed compiled/resource files and
zero new diagnostic identities across the complete portable/Windows logs versus
the previous catalog-admission successor. Existing NU1900 vulnerability-service
availability warnings were retained without changing audit settings. This run
also qualified the separately owned scan-status localization files and existing
catalog/pseudo-localization coverage; it did not exercise a native window.

The exact source, commands, terminal logs, test report and payload hashes are in
`C:/dev/Multitool/Multitool.Shared/TestOutput/nmt-catalog-disposal-20261013/qualification.json`.
The build base was `1d76b6d69cadf8718948c1986a6a282c7501189c`; the unchanged Shared
pin was `8e7fe705633ae390a5d8cc657ba3fdddcb800bf8`. Inherited staging was preserved.
CUT/NDS/SDAT snapshot cancellation policies, parser/decoder cancellation,
abandoned cleanup owners and broader consumer acceptance remain outside this
component.

## Source-bound callable review

These are SHA-256 hashes of the exact qualified checkout bytes, before Git line
ending normalization. Only the five changed disposal code/test files are listed;
the combined qualification manifest separately binds the four localization files.

| File | Qualified SHA-256 |
| --- | --- |
| `src/NeversoftMultitool/Core/Formats/AssetInputRetirement.cs` | `b0b5fc51d6505bf15dfecfb3c29486c1818fc6b99826bb1f10d0f6ebb6739c68` |
| `src/NeversoftMultitool/Core/Formats/Animation/ArchiveSourceRigCatalog.cs` | `7e2b438310abba0223cc120dbe049ae46046f491cbc9319c472e28195eb099f1` |
| `src/NeversoftMultitool/Core/Formats/Script/ScriptArchiveCatalog.cs` | `a1989aba1bef93303424ad76ffacef539cf628696c7a912021e19c100b5cca5b` |
| `tests/NeversoftMultitool.Tests/Core/Formats/Animation/ArchiveAnimationCatalogTestArchive.cs` | `1127baf720cdafff76ca8fcfe58621eca50e49650ccb1cb1264852d23986b7ab` |
| `tests/NeversoftMultitool.Tests/Core/Formats/Archives/CatalogDisposalRetirementTests.cs` | `230548611a54c8eb84da6eac87184c71d306d8c4ff4f5c9f8e20cace98ee8fbc` |

The following costs are analytical, not benchmarks. Let `n` be the number of
owned archives, `k` the unfinished stages visited by one attempt, and `c` the
number of candidate metadata rows. Every external archive `Dispose` cost is
additional and is not assumed constant or bounded. A failed attempt stops at its
first unfinished failure; later attempts skip the already completed stages.

| Changed callable | Cost and bounded behavior |
| --- | --- |
| Both catalog constructors | O(n) adapter creation and owner validation/copy, O(n) retained references; no archive payload copies. |
| Both catalogs' `CreateRetirementResources` | One reverse O(n) pass and O(n) adapter/array storage, preserving original instances and order. |
| Both catalogs' `Dispose` | O(1) guard/reset plus O(k) owner traversal and external cleanup costs. Completed disposal is O(1); no automatic retry. |
| Both catalogs' `RetireFailedDiscovery` | O(n) resource projection plus existing failed-admission marker lookup and cleanup costs; no changed error ordering. |
| `AssetInputRetirement.RetireFailedAdmission` | Existing O(n) owner copy and delegated exception-marker projection; its changed call reuses the common bridge. Marked cleanup remains deferred. |
| `AssetInputRetirement.RetireOwner` | O(1) bridge state and scheduling per attempt, plus O(k) Shared traversal and external cleanup costs; no second owner or source snapshot. |
| `ArchiveAnimationCatalogTestArchive.Dispose` | Amortized O(1) observation plus optional callback cost and one configured failure check. `OnDispose` stores only a callback reference. |
| `FailedDisposalResumesAtOriginalArchive` | Three original fixture archives and two candidates; checks the failed stage, retry and subsequent no-op for each of six routes/stages. |
| `ReentrantDisposalAndRetryDoNotRequireContextPumping`, `ExerciseReentrantDisposal` | One background worker and one fixed three-archive fixture per route; independent ten-second wait exposes a deadlock without blocking the test host indefinitely. |
| `OpenFixture` | Constructs three archives and fixed metadata; calls the real catalog admission API with the test token. No file payloads or external handles. |
| `CandidateNames` | O(c) metadata enumeration and O(c) result array; no source reads. |
| `Drain` | At most two explicit fixture disposal attempts, including the one deliberate failure if an earlier assertion skipped it. |
| `NonPumpingContext.Post` | O(1) atomic observation; does not execute or queue a continuation. |

Source review and the focused executed cases support ordered explicit retry and
reentrancy preservation. They do not establish new thread-safety guarantees,
bounded external cleanup latency or automatic recovery after callers abandon a
failing catalog.
