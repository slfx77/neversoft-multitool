# Mesh scan source retirement

Source candidate after NMT `0a52eaa4`, unchanged exact Shared
`15d3458e67a4feb407f10175684ff40049069606`: **unbuilt / unexecuted**.
Earlier mesh, Audio or Texture evidence does not qualify this change.

The existing session remains shared by Levels and Meshes & Characters. Its raw
pending queue retains unpublished preparation roots and detached catalogs before
callbacks. Successful publication removes its preparing root as before. Existing pre-scan and failed-preparation boundaries remain. Cancellation drains
only jobs it captured: a Changed callback can admit a newer scan. The active
preparation set therefore excludes those new roots from cleanup until their
worker settles; a failed preparation becomes eligible before its own cleanup.
This deliberately repairs the inherited reentrant-cancellation lifetime hazard.

Eligible roots transfer to pinned Shared RetainedAsyncDisposal. Older failures
receive one explicit retry, then fresh handles receive their first attempt. New
failures remain for a later call. A task marker published before disposal callbacks
coalesces overlapping/reentrant retirement. Independent failures keep the existing
aggregate. Source and admitted job/preview leases retain their existing owners.

Discovery, confirmation, progress suppression, row order, pane slicing, export
identities and AcquireSourceLease are unchanged. No new scan, decoder, worker,
processing service, pin or automatic retry is added.

Windows compilation/source correspondence and actual interrupted scan, failed
preparation, held-job lease, replacement, reentrant callback and shutdown checks
remain open. The scoped callable record covers four changed/new methods, one eligibility-filter lambda and four
declarations; broader quality and tool audits remain separate. No geometry,
material, animation, conversion or performance acceptance is claimed.


## Qualification — October 20, 2026

Committed source935/exact15d now passes the scoped112-case test successor and
Windows293/0 build with actual source binding. The four changed Windows drivers
report no warnings. The probe build failed WMC1006; native Audio9 did not run,
and other native lifecycle gates remain open. Earlier unbuilt and historical
results above retain their original source scope.
[Exact results and limits](../../Multitool.Shared/docs/foundation-source-qualification-20261020.md).
