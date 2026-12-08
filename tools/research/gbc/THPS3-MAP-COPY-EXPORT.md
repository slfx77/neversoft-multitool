# THPS3 isolated map-copy exports

`gbc-map-copies` applies the source-owned THPS3 map copies to an explicit
projection of the initial level maps. It exports the resulting visual map,
collision map and two corresponding images, together with the sources and
ordered operations needed to inspect the change.

```powershell
dotnet run --project src/NeversoftMultitool -- gbc-map-copies path/to/game.gbc -o TestOutput/map-copies
dotnet run --project src/NeversoftMultitool -- gbc-map-copies path/to/game.gbc --context 20 -o TestOutput/map-copy-sequence
```

Contexts0..19 each apply one authored ten-byte descriptor independently to its
level's initial maps. Context20 applies all53 descriptors constructed by the
level2 producer in source order. Every generated step explicitly installs its
descriptor at C9D2 before the copy. The default export therefore contains21
contexts,73 steps and42 images. A selected export preserves the original
context index and includes only that context's previews and level asset owners.

`gbc-map-copies-manifest.json` retains all20 authored descriptors,15 trigger
aliases, task bindings, the generated program and its53 descriptors. A
deduplicated source inventory exports their original code/data ranges and each
selected level's descriptors, compressed map/tile streams, dictionary prefixes,
palettes, name and setup sources. Both shared collision diagnostic sources are
also retained. All ranges carry original cartridge offsets and SHA-256 hashes.

Each context has nine files:

- `initial-wram.bin` and `resulting-wram.bin` contain complete32KiB projections.
- `descriptors.bin` contains its ordered ten-byte descriptors.
- `initial-visual-map-u16le.bin` and `initial-collision-map-u8.bin` retain the initial logical maps.
- `visual-map-u16le.bin` and `collision-map-u8.bin` retain the resulting logical maps.
- `background.png` and `collision-diagnostic.png` use the level's original artwork and authored palette.

Each step records its before/after WRAM hashes, cell count, descriptor address,
explicit preparation flag, input/output bank, returned registers and stack
delta. Its ordered action ledger preserves repeated bank selections, map reads
and map writes, including unchanged writes. Both PNG-byte hashes and decoded
RGBA hashes are retained separately.

The input is the exact verified THPS3 cartridge. Initial WRAM contains decoded
map banks2..7, the authored map width and level selector; unrelated bytes are
zero. This is a source projection, not a restored running game. Trigger gates,
task allocation, scheduler timing, redraw/camera service, live sprites and
palette effects are not executed. Collision images use the game's diagnostic
artwork; the export does not simulate collision response.

The complete export is prepared and all destinations checked before the first
file is published. The batch is bounded to32MiB and4096 files. Original and
adjacent source files are protected, and each output write is transactional.
An invalid descriptor, unsupported cartridge, cancellation, destination conflict
or source alias cannot cause earlier files to be published during preflight.

The [copy proof](THPS3-MAP-COPY.md) supplies113 original copy calls and120 gate
checks, complete WRAM/register/action comparisons and21 independent resulting
raster contexts. [The task audit](THPS3-MAP-TASKS.md) binds the copy owners to
level tasks while keeping scheduler execution outside the claim.

`validate_gbc_map_copies_cli.py` runs the actual default command and selected
contexts0/20, compares every copy step with unchanged original34DA instructions,
checks complete source/file membership and compares decoded PNG pixels against
the pinned independent renderer fixture. It preserves executing binaries and
dependencies, original cartridge, proof inputs and imported verifier helpers.
The coordinated build passed with zero warnings/errors. All52 focused checks
passed, covering the new copy/renderer/CLI and full audio timer paths plus the
existing affected level/audio paths. Build artifacts are retained under
`TestOutput/gbc-map-timer-build`; the executing CLI SHA-256 is
`eb0d548b5a94caf77848b4c88c08137db8854402f5f3fe85da0354e44220d054`.

Actual CLI verification passed in17.265 seconds. The default export contains
380 files,190 unique source ranges,73 steps/900 cells,10,873 ordered actions
and42 PNGs covering79,913,984 pixels. Including selected0/20, the verifier
checked640 files/15,322,603 bytes,127 original calls/1,010,900 instructions,
21,151 ordered actions and46 PNGs/86,335,488 pixels. All26 protected original,
dependency and verification inputs retained their bytes, hashes and timestamps.
The report is `TestOutput/gbc-map-copies-cli-01/verification.json`, SHA-256
`673c18962de9a4f89e1d1cb9a6c437d2b61ce47861f8ffd8afb98062d8d5c721`.
