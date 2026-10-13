# Shared output-folder controls

Audio, Video, Bitmap, Texture and Archive now join Scripts in using Shared's
`OutputFolderControl`. The duplicated labels, read-only path fields, wide Browse
buttons and `_outputDir` storage are removed. Native editing, picker admission,
validation and live localization come from one maintained control.

Each pane preserves automatic output-to-input defaults until a manual edit or
picker choice. Choosing the same automatic path still marks it manual. Export
and conversion handlers normalize and capture the destination before job
admission; subsequent edits affect the next job. Existing source leases, checked
selection, options, partial-success rules and cancellation remain unchanged.
New subscriptions detach before asynchronous retirement; Archive retains its
source/output revision checks and independent picker-action drain.

Shared keeps its two-argument initialization API and adds an explicit-identifier
overload. Bitmap retains `Bitmaps.OutputPath` and `Bitmaps.OutputBrowse` on the
native inner controls. The exact Shared pin is `2f7d09ae`.

Canonical WinUI and all-reference NMT Windows builds pass. Post-build scoped
WinUI review passes for all five panes. Nine Video findings match the prior
build; no diagnostic was introduced. Native typed/default/same-path picking,
active-job destination retention, navigation/language, keyboard, theme, DPI and
shutdown interaction remains queued. No portable code, codec, parser, job
algorithm or CLI changed; no routine tests, corpus sweep or GUI launch ran.

The source-bound receipt is in canonical Shared at
`docs/validation/nmt-output-folders-20261012.json`. This component does not complete
the migration or broader quality, fidelity, licensing and platform/release gates.
