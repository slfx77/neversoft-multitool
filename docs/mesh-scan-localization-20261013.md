# Models and Levels scan localization

The existing window localization controller now owns Models/Levels scan
summaries, progress, cancellation and failure messages. Counts stay numeric until
display, and archive names and error details remain raw formatting arguments.
Folder and archive summaries have complete resource messages so translations can
reorder their contents. Levels empty guidance updates through the same retained
control bindings; no pane, scan, source, selection or preview is recreated.

The shared-per-window scan session keeps its original generation and cancellation
checks. Its internal callbacks now publish a result action or a resource key and
arguments rather than preformatted English. The existing scope still decides
whether each message may be displayed. Public CLI/output contracts do not change.

## Validation

Qualification runs together with the catalog-disposal change, using the unchanged
exact Shared pin `8e7fe705`. The Full locked portable/test build passes with 921
existing warnings and zero errors; 87 selected cases pass and one existing
explicit private-corpus case is not run. Existing catalog/pseudo-localization
checks are included. No additional tests were added for the resource move.
The Full locked Windows build also passes with 311 existing warnings and zero
errors. Neither build introduces scoped or whole-log diagnostic identities.
Existing NU1900 service-availability warnings remain in the recorded evidence.
Scoped post-build source review found no actionable defect in these changes.
Canonical combined evidence: `docs/validation/nmt-catalog-disposal-and-scan-localization-20261013.json`
in the Shared repository.

Native language changes during and after scanning, empty-state remount, and
navigation/selection continuity remain deferred; compilation alone does not
establish those checks. This is one domain-string slice, not complete NMT
localization or release readiness.

## Changed-callable review

The hashes below identify reviewed file bytes, rather than claiming unchanged
historical reviews still qualify them.

| Callable | Time and auxiliary space | Assumptions and external costs |
| --- | --- | --- |
| Models/Levels `ReportScanResult` | O(n) time through the existing two slice counts; O(1) message storage | n is catalog membership; original `CountIn` scans remain. Resource formatting and status dispatch belong to Shared. |
| Models/Levels `LoadScanAsync`, `OnScanSessionChanged` | Unchanged scan, projection and publication costs | New callbacks capture keys/counts at the original publication point; retained source/worker costs remain in existing owners. |
| Levels `UpdateUiState` | O(n) row-state queries; O(1) additional binding state | Existing row checks and UI update costs remain; two existing target-property bindings are replaced, not accumulated. |
| MeshTabScanSession `LoadAsync`, `PrepareAsync` | Unchanged source traversal and decoder costs; O(1) added data per status update | n is discovered entries; payload I/O and parser allocations depend on the application readers. Shared scheduling bounds are unchanged. |

- `src/NeversoftMultitool/App/Tabs/MeshConverterTab.xaml.cs`: `a805a1b2f5723f3486b1b27fa0ff69b806ec4e2e89769a7d65383637ac13ca1c`
- `src/NeversoftMultitool/App/Tabs/LevelsTab.xaml.cs`: `bf7b61e70447a27d6855fedfb074216e0a4db5048dfab115845b5ddbce3f6456`
- `src/NeversoftMultitool/App/Tabs/MeshTabScanSession.cs`: `4f3b73b9bb398af8815f9cad6a15e70cc34e2f7d9379c1fda3823eee38c751b2`
- `src/NeversoftMultitool/Resources/Explore.en-US.json`: `4f5eebf963381ee00146f3f2cca83a343d6f94fdac321f13007dee5854e15647`
