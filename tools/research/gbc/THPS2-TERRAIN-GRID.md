# THPS2 group-0 terrain grids

`GbcThps2TerrainGrid` owns the three terrain grids selected for global levels
1, 3 and 5. It provides immutable source records, a direct coordinate query and
the exact eleven-byte native projection of original `2E0D`. Five focused facts
are ready for the next coordinated build; C# execution is not yet verified.

## Source ownership and coordinates

The seven-level selector table `6:4BBB` binds global IDs 1/3/5 to group 0,
selectors 0/1/2. Original `5:74BB` gates initializer `2DE8` on `C5F2 == 0`.
That initializer copies one `{address16LE, bank8}` root from `8:6DF3` into
`C5F8..C5FA`. The three roots are `8:6E08`, `8:6E38` and `8:6E68`.

Each has sixteen far pointers, each owning one 2,048-byte column. The three
grids therefore retain 48 source columns and 98,304 source bytes. Each column
holds 32 by 32 little-endian words and covers 256 horizontal input units.
The authored backgrounds are 4,096 pixels wide; the lookup itself selects a
column using `C00B`. The public API accepts only the source-owned horizontal
domain 0..4095.

Original `2E0D` receives horizontal input at `C00A/C00B`, vertical input at
`C008/C009`, and the initialized root at `C5F8..C5FA`. Within the chosen column,
the byte offset is:

```text
(248 - (vertical & 248)) * 8 + ((horizontal & 248) >> 2)
```

Only the vertical low byte participates. Its high byte is ignored, and rows are
reversed. These are native lookup coordinates; the catalog does not equate them
with background pixels. Controller `5:4000` first derives a projected vertical
coordinate from the skater, camera and height state. Its calls at `405B`, `4074`
and `408D` sample center and neighboring horizontal positions.

The returned two-byte word is written to `C5FB/C5FC`. Values retain their raw
bits; class meanings and collision responses require the downstream controller
consumers. Four group-1 stages use a different height/segment representation
and are rejected by this grid API.

## Native projection

The eleven bytes are, in order, `C008..C00B`, `C021`, `C5F8..C5FC`, and `FFFA`.
The actual incoming ROM bank is a separate argument and can differ from the
shadow at `C021`. `QueryNative` validates the registered root and horizontal
column before returning any state. It writes the result word and `FFFA`, leaving
the remaining projected bytes unchanged. The final actual bank equals the
incoming shadow, as in the original routine.

All twelve ordered native writes are retained: saved shadow to `FFFA`, three
writes for each of the three mapper selections, and the two result bytes.
Each selection writes `C021`, `2000` and `3000` at original `12C2/12C5/12C9`.
The mapped bank progresses through the root-table bank, column-data bank and
saved shadow. The result owns a copied immutable state; invalid input and
cancellation do not mutate caller bytes.

## Independent verification

`thps2_terrain_grid.py` executes the original ROM instructions and separately
checks the coordinate model. **49,536 source calls / 3,665,664 instructions**
pass: every one of the 49,152 cells plus 384 subcell/wrapping and independent
bank-shadow cases. The proof compares the result, all fixed WRAM, bank and
scratch effects, final source pointer and ordered writes. The interpreter's
ordinary write ledger remains separate from the terrain projection ledger.

The native run `TestOutput/gbc-bizhawk/thps2-terrain-grid-01` additionally records
**720 paired calls / 52,560 original instructions**, from entry `2E0D` through
the boundary immediately before `RET` at `2E63`. All 4 KiB fixed WRAM, GPRs,
PC/SP, final scratch and mapped-bank prefixes match. Total original replay is
**3,718,224 instructions**. The single omitted native instruction is each final
`RET`; the source calls include it.

The hidden native run made one recorded stage-selector intervention at `1C45`,
setting `C5F2/C5F5/C5F6` to `0/0/1` before the original loader. Queries were
observed over frames 3180..3300. This establishes native helper parity after
source-owned selection; it is not a natural menu-selection observation. The
run completed in 34.392 seconds, with original ROM/configuration bytes, sizes
and modification times unchanged.

The initial Python completion validator looked for the plural filename
`terrain-grids.tsv`; Lua had correctly written `terrain-grid.tsv`. The runner
is corrected. The original `run.json` is preserved and
`completion-audit.json` independently verifies all 720 pairs and unchanged
originals. No emulator rerun was needed. The full instruction replay also
reads the actual singular trace and passes.

```powershell
python -B tools/research/gbc/thps2_terrain_grid.py --capture TestOutput/gbc-bizhawk/thps2-terrain-grid-01 --golden tests/NeversoftMultitool.Tests/GoldenFiles/GbcThps2TerrainGrid.json
```

The portable golden is **874,666 bytes**, SHA-256
`f4866e5815f9c8d8051dc28655b0840d5b5c7555689a7413e1b11251c40b8a97`.
Five focused facts cover all source regions, every original cell result,
384 native-projection edge cases, all 720 observed native calls, and ownership,
input bounds, cancellation and immutability.

All five facts passed in the final 25-fact integration run (zero failures or
skips, 6.739 seconds) after a build with zero warnings/errors. Logs are
`TestOutput/gbc-integration/gbc-terrain-build-02.log` and
`gbc-terrain-tests-02.log`.

## Remaining work

`gbc-terrain` now exports all three grids and their source selectors; full
and selected exports pass independent source verification. The four group-1
height profiles also have a separate verified Core and export route. See
[terrain export](THPS12-TERRAIN-EXPORT.md) and
[height profiles](THPS2-HEIGHT-PROFILES.md).

Collision responses, semantic class names, projected-to-world placement,
group-1 segment families, and app integration remain open.
This catalog does not run actor updates or infer a complete collision surface.
