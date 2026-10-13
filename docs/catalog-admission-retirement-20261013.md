# Catalog failed-admission retirement

This component repairs failed nested admission in the animation, source-rig and
script catalogs. An archive that never publishes a child can still own its parent
entry cursor or capture scratch. The catalogs now retain that unfinished cleanup
before already returned children and their parents, then forward their existing
request/scan token into nested admission. Public catalog signatures, candidate
policies, ordering and successful results remain unchanged.

The qualified source is based on NMT `1ee5ac27c37c381dfbae2f285b0d03bd529f614f`
and retains exact Shared `8e7fe705633ae390a5d8cc657ba3fdddcb800bf8`. The corrected
successor completed the scoped qualification below. The [callable inventory](catalog-admission-retirement-complexity-20261013.json)
binds four runtime files and the new test file to their exact working-byte SHA256
values; these match `source-successor.json`. The inventory includes the new
awaited runtime and assertion retirement helpers.

## Ownership and cancellation

Known `StreamingMediaProcess.RetirementDataKey` and
`SeekableInputSnapshot.InputRetirement` prerequisites are projected through the
existing `AssetInputRetirement`/Shared ownership machinery. Their owner precedes
reversed returned-child/root owners. A marked admission has already attempted
cleanup, so failure handling retains it for an explicit retry. A failed stage
blocks later stages; successful stages are not repeated.

Animation discovery freezes that complete owner before its worker becomes
terminal. Both the catalog's existing `DisposeAsync` path and the original
exception expose the same owner. This preserves independent scan failure and
retirement handling without releasing a parent while its failed child input is
still live.

The synchronous source-rig and script factories project their source lists into
reversed archive adapters. The new method on existing `AssetInputRetirement`
handles their common failure policy. Without an existing pending prerequisite,
it attempts cleanup immediately. A cleanup error is recorded under the caller's
`DiscoveryCleanupFailure` key, and the unfinished owner is attached to the
original discovery exception. That original exception remains primary. When a
caller has a synchronization context or nondefault scheduler, only retirement is
queued to the default scheduler before the synchronous wait; source admission
and discovery stay in their existing flow.

The three formerly deferred catalog token forwards are now enabled only after
this ownership repair. Returned children are still registered before subsequent
cancellation checks. Tokens affect admission; they are not attached to retained
snapshots or published jobs. JAR copy checks are bounded by the existing capture
loop. ZIP metadata validation remains checked before/after its synchronous walk,
and nested non-JAR parsers retain their previous boundaries.

## Focused cases and qualification

`CatalogAdmissionRetirementTests` defines 13 cases:

- Six real fragmented nested-JAR I/O/cancellation failures across the three
  catalogs, including original error/token identity and cursor-before-parent
  retirement through failed and successful retries.
- Three prerequisite/returned-child/root ordering cases, with separate cleanup
  failures and no repetition of completed stages.
- Two synchronous factory cases preserving an unmarked original discovery error
  when immediate root cleanup fails.
- Two nonpumping synchronization-context cases, each observed through a separate
  background worker completion with a ten-second timeout. These fixtures hold
  no external handles.

The initial applied candidate completed Release/Full portable compilation with
926 warnings, zero errors and an elapsed time of 4:49.93. Its selected test cohort
passed 64 cases with zero failures, including all 13 new cases. One existing
explicit private-corpus test,
`RealThawGcCompoundArchive_RigMapsAfterCatalogDisposal`, was not run because of
explicit test filtering. The console reports that case as skipped; the CTRF
report classifies it as pending. This is not a complete corpus run. Initial
Release/Full Windows compilation completed with 314 warnings, zero errors and an
elapsed time of 4:26.57.

Those results belong to the earlier candidate. Five introduced diagnostic
identities were then corrected in one source batch: runtime and assertion
S5034 paths now use private awaited `Task` bridges, the two CA1859 projection
parameters use their concrete `List` types, and the S3928 invalid-route lambda
uses `InvalidOperationException`. Each retirement bridge consumes one fresh
`ValueTask`; neither changes ownership order or adds automatic retries.

The corrected successor completes sequential Release/Full portable compilation
with 921 warnings, zero errors and an elapsed time of 5:06.43, followed by the
focused tests and Release/Full Windows compilation with 311 warnings, zero errors
and an elapsed time of 4:12.99. The focused cohort passes 64 cases with zero
failures, including all 13 new cases. The same explicit private-corpus case is
not run; it is excluded from the passed count.

No diagnostic remains in the five changed runtime/test filenames. Comparing the
complete portable and Windows logs against the initial candidate, including
project and restore diagnostics, finds no new warning/error identities. Existing
diagnostic debt remains. The source hashes match the completed receipt, and the
actual test-copy application matches the portable application payload. Current
callable hashes and signatures bind this corrected successor; initial build/test
results and the five-finding correction history remain separate in the inventory.

Exact evidence is retained under canonical Shared
`TestOutput/nmt-catalog-retirement-20261013/`. `source.json`, `commands.json`,
`portable.log`, `tests.json`, `tests.log` and `windows.log` retain the initial
candidate. `source-successor.json`, `commands-successor.json` and the
`*-successor` logs/results bind the completed qualification.
`qualification-successor.json` records terminal phases, exact source/payload
hashes, test outcomes and the complete-log diagnostic comparison. `qualify.ps1`
is the recorded runner. The prepared patch and baseline manifest remain as preparation
evidence; neither substitutes for the qualified source hashes. This document
supersedes the catalog deferral described in the
[prior nested-JAR checkpoint](nested-jar-capture-20261013.md) for this qualified component.

## Bounds and remaining work

The repair adds owner/reference bookkeeping proportional to registered archives
and recognized failure prerequisites. It creates no new payload-sized cache or
capture. Existing archive metadata, parent buffers and pending snapshot disk
remain retained until cleanup completes. Costs in the callable inventory are
analytical, not benchmark measurements.

CUT, NDS ROM and SDAT extraction retain their explicit noncancellable snapshot
preparation with `Initialize(CancellationToken.None)`. Their source-first
admission contract is unchanged.

Successful synchronous source-rig and script catalog disposal is also unchanged:
those paths set their disposed flag before reverse child cleanup. A failure in
that disposal path does not gain a new retry guarantee from this component. The
new guarantee concerns failed discovery/admission and the owner retained on its
original exception. Callers must keep that owner and explicitly retire/retry it;
this does not add automatic recovery for abandoned exceptions.

Native interaction, broader corpus acceptance, parser preemption, performance
benchmarks and overall application acceptance remain outside this qualification.
