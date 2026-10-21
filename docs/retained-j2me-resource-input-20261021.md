# Retained J2ME resource input: scoped qualification

Tools/Archives previously reopened eligible `res*.raw` inputs for probing,
listing and extraction after selection. It now captures one original cursor
through the existing retained archive owner. The name-only gate rejects
`table.raw`, `res1.raw`, leading-zero aliases and out-of-range bundle names
without source reads. Borrowed operations preserve position and lifetime;
invalid directories remain unsupported while read/access failures retain
load-failed handling.

Public path APIs and CLI behavior remain. The extraction body is byte-identical
after moving into one private helper: output-path preflight, literal names and
ordering, optional OTA naming, 81,920-byte copy blocks, callbacks and partial-file
cancellation behavior are unchanged. Marked failures use the existing generic
prerequisite owner before source or child-lease release.

All thirteen new cases across seven J2ME methods pass. They cover missing/replaced
names, cached listing identity, exact output, admitted-lease retirement, invalid
names/directory, cancellation before listing and during a real copy, and failed
prerequisite transfer/retry. The copy test preserves the existing partial first
block, then retries the same lease. Injected markers establish consumer retention
only. Memory-backed originals with real output files do not establish physical
Windows source sharing.

The completed batch passed **94 cases / 53 methods**, including all 24 new
J2ME/JAMDAT cases / 14 methods. The sole NotRun is the explicit
`ImportedThawCorpus_ContainsTwoValidatedBundleFamilies` case; there were zero
failures or other results. Process 51424 exited 0 without timeout; output drained
and the execution lease released. The
[aggregate receipt](validation/retained-mobile-archive-20261021.json) binds source
freeze `46230bb6…`, actual XML and compiled products.

Full compilation passed: Runtime 313 warnings / 0 errors in 6m14.38, Tests R2
644 / 0 in 4m56.27, and Windows 293 / 0 in 9m02.92. No owned runtime diagnostics
occurred in four portable Core files or all five Windows runtime files.
Historical Tests R1 remains 645 / 0 in 4m49.67. Its J2ME `S6966` was repaired by
the sole statement change to `await cancellation.CancelAsync();`; current test
hash `1a94e4ba…` preserves assertions/counts and has no R2 diagnostic. JAMDAT's
exact forced-GC `S1215` is the only current owned raw finding and retains its
narrow unsuppressed test exception.

Source/PDB bindings distinguish verified physical sources / virtual generated
documents: Runtime 1,975 / 2,040, Tests R2 1,417 / 1, Windows 2,120 / 2,076.
The test-directory runtime matches qualified portable product `A038d74…`.
Windows compilation includes the GUI adapter; GUI interaction was not executed.

This follows DTRZ implementation `f5b0a2be` and evidence baseline `746c1211`;
these historical baselines do not describe an eventual handoff commit. Exact
Shared pin `e98f885cb9a4e659680d50d58382bb49a8f2eaca` is unchanged. The aggregate
receipt records preservation of all 312 inherited status rows, four staged
SampleGenerator deletions and README bytes; root owns final Git checks.

The [callable review](complexity/retained-j2me-resource-input-20261021.json)
retains source/artifact hashes, R1 history and cost limits. Metadata parsing has
no mid-pass cancellation; individual source, filesystem, callback or retirement
calls have no finite elapsed bound. Scoped managed-fixture and compile gates
pass. GUI, physical-sharing, imported corpus, platform/native and release gates
remain open; application migration is not complete.
