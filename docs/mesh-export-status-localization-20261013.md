# Models and Levels export status localization

The existing Models and Levels panes now retain resource keys for their remaining
export errors, cancellation/empty messages, invalid worldzone scale feedback and
the Models checked-conversion prompt. Levels' PNG completion messages capture
their dimensions and output filename as values. The original operation lease,
cancellation checks and captured status authority still control publication.

Levels' 2D map status uses the same completed document and source/request guards.
Its layer caption is an existing Shared `ResourceArgument`, resolved by the
window's current localization controller; the source name and numeric dimensions
remain captured display arguments. The four known layer kinds have resource
labels, with the original label fallback for an unknown kind. No source,
document, renderer or selection is captured by the new caption helper.

The render button and output-size guidance use existing `Localization.Bind`
declarations. Switching 2D/3D or changing render settings replaces the same
control/property binding, including before the control acquires its inherited
localization owner. Language changes update the captured caption without
starting an export, rendering again or changing selection. Output stems,
extensions, picker behavior, projection values and source ownership are unchanged.
This is a bounded status/caption move, not a claim that every domain label or
native interaction in either pane is qualified.

## Qualification

The exact source and payload evidence is retained at
`C:/dev/Multitool/Multitool.Shared/TestOutput/nmt-export-status-localization-20261013/qualification.json`.
The build base is `7d5dd3bae5d8c598114a663424eefa90f9acfb0f`; Shared remains pinned
to `8e7fe705633ae390a5d8cc657ba3fdddcb800bf8`. Inherited staging was preserved.

Full Release isolated builds used one MSBuild node and locked restore:

| Phase | Result |
| --- | --- |
| Portable application/test compilation | 921 warnings, zero errors; 7:49.48 |
| Windows application compilation | 311 warnings, zero errors; 6:01.69 |
| Existing focused tests | 24 passed, zero skipped or failed: 12 script-document, 3 Explore source/catalog, 9 level-map adapter cases |
| Resource validation | 667 unique keys, including 15 new keys; zero duplicates or malformed .NET composite formats |
| Diagnostic comparison | Zero changed-file diagnostics and zero new identities across complete portable/Windows logs versus the preceding qualified component |

Resource checks used `System.Text.Json.JsonDocument` and
`System.Text.CompositeFormat.Parse`; source review matched placeholder positions
and numeric formats to the call sites. No mirrored resource tests were added.
Existing NU1900 audit-service availability warnings remain in the logs, with no
package, pin or audit-setting change. Independent scoped WinUI review found no
introduced binding or authority issue. No native GUI, live language-switch,
layout or full corpus validation occurred.

## Changed callable review

The hashes below identify exact qualified checkout bytes before Git line-ending
normalization. Costs are analytical only; no performance benchmark is claimed.

| File | SHA-256 |
| --- | --- |
| `src/NeversoftMultitool/App/Tabs/LevelsTab.xaml.cs` | `351e3b04a88e829003a2c862dfb5b126b320bc3c1dfdaf095121952fa20df543` |
| `src/NeversoftMultitool/App/Tabs/MeshConverterTab.xaml.cs` | `ff4909d4528f2d2bc50bf22b6c76b2887423aae7d813be8fa3181a94143950db` |
| `src/NeversoftMultitool/Resources/Explore.en-US.json` | `b55f8a65be39aa6547d3a1eacfb6e0bc2877058ce970d5c33a35ddc4b8147a7c` |

| Changed callable | Review and cost boundary |
| --- | --- |
| Both pane constructors | Existing export-failure callbacks now capture one resource key and the original error string. Workflow construction and ownership are unchanged. |
| `LevelsTab.UpdateRenderButtons` | Retains the existing item scan and availability rules; each branch replaces one existing caption binding. Shared lookup/binding work is delegated, not claimed constant. |
| `LevelsTab.UpdateOutputSizeText` | Preserves the existing selection check and size arithmetic; binds either a fixed prompt or three scalar values. |
| `LevelsTab.RenderTwoDimensionalAsync` | Keeps existing render work, request guards and O(layers) raster-presence query. Captures only a name, a layer caption and two dimensions for status. |
| `LevelsTab.MapLayerCaption` | O(1) switch over four kinds, allocating one immutable resource argument; fallback uses the original label policy. |
| `LevelsTab.ExportCheckedLevelsAsync`, `LevelsTab.RenderPngAsync` | Existing O(entries) selection capture and external conversion/render work are unchanged; invalid-scale branches retain a key instead of a formatted string. |
| `LevelsTab.ExportTwoDimensionalAsync` | Existing render/write, locks, input lifetime and cancellation remain. Success uses the same cancellation-aware operation publication method with three captured values; empty/cancel/error paths use their original guards. |
| `MeshConverterTab.ExportCheckedModelsAsync` | Existing O(entries) checked-row capture and export workflow are unchanged; the empty selection branch captures the checked-conversion prompt key. |

Localized display adds no source reader, cancellation source, event owner or
projection. Native interaction and remaining domain-label localization are
separate acceptance work.
