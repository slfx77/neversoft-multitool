# Shared Explore adoption (unreleased)

This isolated development snapshot adopts exact
`Slfx77.Multitool.Core/Media/WinUI` prerelease `0.1.0-preview.20260909.5` packages.
It is not a stable release or a new game-support claim. The original checkout
and root README were not edited by this work.

The window now has one Explore source shared by Data (scripts), Maps (levels),
and Assets (textures, bitmaps, meshes/characters, audio, video). Folder/archive
pickers in the retained native views also publish that source. Opening a single
script publishes its containing folder and selects the script locally. Each
native view scans lazily once per source; Levels and Meshes share their existing
scan session. Replacing or refreshing a source clears discovery and previews.
Native controls remain in the visual tree so switching panes retains their
view state and renderer lifetime.

`ExploreArchiveSource` adapts directory-qualified native archive entries to the
shared source/lease contracts. Raw ROMs remain eligible for the existing
format-specific scanners. Archive Extractor, Game Unpacker and Hash Reviewer
remain independent tools. NMT does not provide Bethesda's recovery workflow.

Global Settings contains portable per-user theme/language preferences. English
and the system-language fallback are currently available; this change does not
translate every legacy control. Existing Blender/SoundFont/FluidSynth options
are reached from Explore's contextual **Export and audio tools** action.

The generic model exporter now passes its complete assembled glTF graph to the
shared Media writer for byte encoding and atomic file commit. Its source-family
geometry builders, material policies, animation/skinning, native extras,
normal smoothing and render backends remain local. This is a glTF intermediate
boundary, not the final format-neutral Core mesh contract or complete exporter
consolidation. Existing method signatures remain unchanged. NMT file exports
forward their request cancellation token to the shared writer; the existing
viewer API retains its original cancellation behavior.

## Verification record — 2026-09-09

Tests and captures were performed in the isolated snapshot with the exact .3
packages from the sibling shared repository's local feed. No public package or
application release was published.

- Windows `net10.0-windows10.0.19041.0` Release compile: zero errors, 164 existing
  warnings. The initial catalog packaging failure was corrected with
  `WithCulture=false`; a focused embedded-resource regression check was added.
- Shared Media tests: 8 passed with zero build warnings/errors. They round-trip
  hierarchy, skin, morph and transform animation, unlit/material/native extras,
  and check stream ownership, mid-write cancellation, atomic replacement and
  invalid output names. These are exporter-boundary tests, not GUI coverage.
- NMT portable tests: 63 passed, zero failed or skipped (3 new archive/session/
  catalog tests and 60 existing GLB, authored-normal, native metadata, skin,
  topology and singular-bind regressions). The portable `net10.0` CLI help and
  real fixture export also returned zero on Windows; its GLB was byte-identical
  to the Windows-target CLI output below. This is not Linux verification.
- GUI folder and JAR opening: UI Automation checked that the common header and
  the visible native input field retained the same canonical source in Data,
  Maps and Assets. The JAR was a synthetic native-container fixture containing
  the same model/texture pair under `models/pigeon/` and a valid manifest.
- GUI native mesh preview: selected **Meshes and characters**, then
  `Anl_Pigeon.skin.xbx`. The textured pigeon rendered in the existing viewport;
  the list and viewport both reported 45 triangles. This is one model-preview
  case, not a broad platform or animation claim.
- CLI: Windows `--no-gui --help` and `mesh <fixture> --format glb -o <owned-output>`
  both returned zero. Export produced `Anl_Pigeon.glb`, 12,248 bytes, with 45
  triangles, one material and one embedded image. Header/JSON structure and
  counts were independently checked. Its SHA-256 was
  `1ff16db1ebdcb694296e3018c6df7be1f7a9c2bdd26cf05b392255df7a189e6f`.
- Theme/language controls accepted Light and English via UI Automation and the
  harness restored their previous values. Screenshot review found a translucent
  settings overlay; Settings now hides the browse/tool page while retaining the
  native controls. The corrected Windows build and final screenshot both passed;
  the settings page is readable on its own. The final smoke also selected each
  independent tool and returned to Explore without a crash.
- A GUI export attempt could not locate the native Convert button through the
  current WebView2-heavy UI Automation tree. It is not counted as a successful
  GUI export; the successful file export above is explicitly CLI-only.

The native fixture was copied from
`Sample/Builds/Tony Hawk's Underground 2 (2004-10-5, PC - Final)/Installed/Tony Hawk's Underground 2/Game/Data/models/Animals/Anl_Pigeon/`.
Input SHA-256 values:

| File | SHA-256 |
| --- | --- |
| `Anl_Pigeon.skin.xbx` | `05c7a47ef0b69d3b36b7c6baf0311c0e284d25686e3fe7c08688623231759744` |
| `Anl_Pigeon.tex.xbx` | `1e8221ec2653911ab6a8507502f43237fc6b56bb0cdffe852a7ac251e5798271` |

Ignored supplemental artifacts in the sibling shared repository are under
`TestOutput/nmt-explore-smoke/` (screenshots, UIA source audits, stdout, input
hashes and export structure), `TestOutput/nmt-explore-windows-build.log`, and
`TestOutput/nmt-cli-*.log`. The repository's
`tools/validation/gui/gui_smoke_screenshot.ps1` supports shared source controls,
per-view source audits and native category selection. It scopes interactions to
the launched process, verifies picker paths, restores preferences, and closes
its owned instance.

The broader method documentation/complexity review, legacy-string localization,
source-recursion policy, application-wide parser/exporter extraction and full
game/platform GUI matrix remain separate staged work.

## Portable workflow settings increment

The `.5` package increment adds a separate portable `workflow.json` for Blender,
SoundFont, FluidSynth, and player-volume options. Recognized strings from the
former Windows registry key are imported once with read-only access; the legacy
key remains intact. Removing a portable option does not reimport it on a later
launch. Explicit CLI paths retain their existing precedence and default behavior.
The options remain beside Explore's export and audio workflows, separate from
global theme/language preferences. Thirteen focused Windows tests pass, including
actual migration from a test-owned registry key. The final combined-target build
passes with zero errors and 328 existing analyzer warnings (164 per target).
The final test build passes with zero errors and 357 existing test warnings;
the modified workflow tests add none. Its focused executable passes all 13 tests
with no skips. Logs are shared `TestOutput/nmt-workflow-windows-build.log`,
`nmt-workflow-tests-final-build.log`, and `nmt-workflow-final-tests.log`.
The final Linux source snapshot passed 12 tests and explicitly skipped the Windows
registry test. Its app/test build completed with zero errors and 522 existing
warnings; no warning refers to the changed workflow tests. The immutable-script
host phase returned zero. Evidence is shared
`TestOutput/linux-acceptance/acceptance-20260909-workflow-v5-final/`.

The prior `.3` Explore/export snapshot also passed Linux acceptance: 63 focused
tests without skips, followed by a trimmed self-contained published binary. Its
pigeon GLB is byte-identical to the Windows output described above. These checks
are tied to that immutable source snapshot and do not silently count as tests of
later settings changes. Full commands and source/binary hashes are in the shared
repository's `docs/linux-validation.md`.
