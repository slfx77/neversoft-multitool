# Scripts shared destination checkpoint

October 12, 2026. Continues NMT `4b18e0d2`, adopting exact canonical Shared
`d16f3e877dac595ae1ad47bdb86cb174aa04b916` through the existing submodule.

Scripts instantiates Shared's existing `OutputFolderControl` in place of its
separate label, read-only destination and wide Browse button. The shared native
control supplies editing, picking, validation, localization and automation IDs.
Cancel and Export retain their original command positions and handlers.

The shared control reports changed path values once. Programmatic assignments
notify before returning, preventing a delayed native notification from treating
an automatic default as a manual edit. Caption/language changes retain the path.
Scripts follows the input default until a typed or explicit picked destination
overrides it; explicitly picking the same default still preserves that choice.

Export validates and captures the current destination before admitting the
existing source-bound job. Later edits affect subsequent exports. Picker admission
and late-result checks use Shared; disposal detaches the pane's subscriptions.
Existing portable export handlers, CLI commands and output conventions are unchanged.

Canonical Shared Full WinUI build passes:104 warnings/0 errors. NMT's actual
all-reference Full Windows build passes:1054 warnings/0 errors. Both frozen
scopes have no changed-file findings; repository diagnostic debt remains.
No portable rebuild, new mirrored tests, corpus sweep or GUI launch was performed
for this GUI-only change. Native interaction still needs typed/invalid paths,
automatic defaults, same-path picking, source replacement, active-job editing,
picker/window closure, live language, keyboard access, themes and resizing/DPI.

Original staging, README,46 locks and raw peer coordination bytes are preserved.
The next source-integrity task is the identified NDS listing/read handle-generation
gap. Remaining NMT workflows, M1-M6/TB1-TB6, fidelity, quality/licensing, platform
publishes and release readiness stay open. No public publication is included.
