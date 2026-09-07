# Non-GBA corpus metadata inventory

Run from the repository with PowerShell 7 or later (verified on 7.6.5):

```powershell
pwsh -NoProfile -File tools/validation/support/corpus_inventory.ps1
pwsh -NoProfile -File tools/validation/support/corpus_inventory_selftest.ps1
```

The inventory defaults to `Sample/Builds`. It includes every file extension in
every immediate build directory except names containing a standalone `GBA`
token. Excluded build contents are not traversed. Mobile and GBC directories
are included; root-level files are reported separately.

By default, each run creates a fresh `TestOutput/corpus_inventory_<UTC>_<GUID>` directory:

- `manifest.jsonl`: ordinally sorted source-relative paths, byte lengths and
  UTC modification times; UTF-8 without BOM, LF line endings.
- `summary.json`: build/file/byte totals, exclusions, limits, timestamps and
  SHA-256 of the manifest artifact.
- `failure.json`: an incomplete run's error, when output creation succeeded.

Accept only a valid summary with `complete=true` and no failure report. Output
leaves are never reused. Explicit output paths must be fresh leaves below the
repository's `TestOutput`, outside the source, with existing parents. Included
reparse points and reparse ancestors are rejected. Metadata access errors and
file/directory/depth limits fail explicitly instead of silently skipping files.
All output and synthetic fixtures are retained; neither script deletes files.

On Windows, internal extended-length paths preserve literal trailing spaces and
dots in enumerated names. Such names remain unchanged in the manifest. Supplied
source/output roots must use ordinary paths without trailing-space/dot components;
external device/extended path forms are rejected before normalization so they
cannot bypass source/output containment checks.

This records metadata, not a filesystem-atomic or content-authenticated
snapshot. Source payloads are not opened. Keep the source quiescent; the
manifest hash fingerprints the generated manifest bytes. Equal length
and modification time do not prove equal file content. Checks do not defend
against concurrent hostile path replacement. Empty-directory paths and
alternate data streams are not recorded.

Keep prior manifests when changing corpus generation or adding builds. A new
manifest enables later path-level comparisons; it cannot retrospectively
attribute a count discrepancy when the old inventory retained only totals.
