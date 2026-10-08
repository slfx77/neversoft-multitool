# Shared NMT video browsing candidate

This complete-source candidate descends from
`b342410992723f10ca98211ba2d4188ae729adfb`. Its exact Shared gitlink and reviewed
source hashes are recorded in [video-browser-candidate.json](video-browser-candidate.json).
The original application checkout, staged changes and released README are retained.
This is an implementation checkpoint, not build or release acceptance.

The actual video pane now instantiates Shared's `BrowserFilterToolbar` and
`ThumbnailGallery`. It defaults to List mode and stores explicit mode choices
under this application's `Browser.Video.ViewMode` workflow preference. The
existing filename, folder, duration, resolution, size and status column schema
remains in the application template. Its sorting, resizing, fit and cell-copy
implementation lives in Shared, used by all existing NMT table declarations
through the small compatibility facade. The natural comparer and grouping marker
also forward to Shared's portable implementation.

`VideoBrowserTile` borrows the exact `SfdFileEntry`. Both layouts write its
existing conversion check; batch conversion and check-all still receive the
original `_items`, including entries hidden by search. `VideoBrowserPresentation`
uses Shared's retained filter projection over filename, relative path and complete
source path. It keeps preview focus separately and restores a visible focus after
the sorted projection's queued update. Search, language and mode changes do not
request the same preview again. Source replacement explicitly clears focus.

The thumbnail caption retains known timing and shows an explicit unknown duration
otherwise. Full accessible tooltips include every original column, complete paths,
status and the independent conversion check. Legacy duration/resolution sort fields
and operation status strings retain their original values. Language updates refresh
the retained metadata through the window's existing localization controller without
reloading the player. Existing media controls, zoom/pan, conversion options, output
selection and playback controllers are preserved.

**Video posters are not implemented in this candidate.** Video tiles show a video
symbol and never start thumbnail decoding (`CanRequestThumbnail=false`). No new
whole-file reads or unbounded poster work are introduced. Cached posters, valid
source fingerprints, the accepted 512 MiB disk budget and source/companion
invalidation remain required TB2 work. Existing archive sniffing, preview staging
and conversion still have whole-entry buffering paths. GUI/CLI operation unification,
streaming and complete source/job drain ownership remain open.

Archive scan results now return to the captured UI continuation and publish before
the serialized Explore loader releases its load lease. The old detached publication
callback is removed. Publication after tab disposal is rejected, and background
probe callbacks reject cancellation/disposal before updating metadata. This does not
make the existing synchronous probes cancellable inside their reader/process call.

Window shutdown starts video cleanup and stops the other panes before awaiting
accepted browser-preference writes. The shared native playback lifecycle still stops
media on pane departure. Actual unloading initiates final cleanup; navigation retains
the pane. Browser teardown detaches the shared table, source observers, custom header
and template before draining preferences. It also clears its explicit table-host
composition references after retiring the shared table owner.

The separate table extraction preserves 55 mapped donor method bodies and explicitly
reviews its native adaptations. It records three inherited limitations: default
equality in subscription reconciliation, nontransitive ordering for arbitrary mixed
formatted strings, and normalized unusual property-path notification matching. Current
video entries use reference equality, homogeneous legacy columns and explicit simple
property names. These limitations remain actionable quality work, not generic API
correctness guarantees.

The [video callable review](complexity/video-browser-nmt-v1.json) covers 66 authored
callables. Source comparison preserves 41 existing video/window method bodies,
17 named XAML subtrees, and all seven separately identified source/processing owners.
The table extraction independently preserves all 220 tracked CLI files. Existing
resource values are unchanged; three table keys move to Shared and seven display-only
video metadata/preference keys are added. Independent source reviews checked native
composition, forwarding, queued focus restoration, scan publication and shutdown.

No new SDK build, test runner, native UI or published binary was executed. All 34 new
portable table/comparer cases remain **UNRUN**. XML and syntax-node checks do not prove
generated XAML binding or runtime behavior. Available memory remained below the shared
coordinator's 4 GiB admission requirement. Required acceptance remains:

- Locked recursive restore, GUI/CLI builds, platform publishes, dependency notices
  and existing CLI suites at this exact consumer commit and Shared pin.
- Native pointer/Space/automation check gestures without preview changes; full
  metadata access, keyboard traversal, themes and immediate localization.
- Saved Thumbnail startup followed by List, aligned columns at different pane
  widths, sort/filter/mode combinations and independent scroll positions.
- Duplicate paths/labels, hidden focus, conversion checks and active conversion
  status updates while filtering or changing modes.
- Source replacement, loading/probing cancellation, pane departure, shutdown and
  preference failures, with existing preview/output behavior preserved.
- Actual cached posters and the remaining browser, playback, native viewer, map,
  dialogue, operation and quality requirements in the full program.

No public push or publication is part of this checkpoint. Repacking, recovery,
private fixtures and all other application workflows retain their existing scope.
