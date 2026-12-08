# THPS1/THPS2 terrain asset export

`gbc-terrain` exports the original terrain values and the cartridge ranges
that identify their owners. The manifest describes each format separately;
it does not assign collision meanings to undocumented word bits or generate
a geometry surface from them.

```powershell
NeversoftMultitool gbc-terrain path/to/thps1.gbc -o TestOutput/thps1-terrain
NeversoftMultitool gbc-terrain path/to/thps2.gbc -o TestOutput/thps2-terrain
NeversoftMultitool gbc-terrain path/to/thps2.gbc --level 2 -o TestOutput/thps2-stage2-terrain
```

The command accepts only the verified cartridge identities supported by the
terrain Core. `--level` is optional and uses global selectors: THPS1 0..4,
THPS2 0..6. A default export includes every level. Each output contains
`gbc-terrain-manifest.json` plus deduplicated exact ranges under `sources/`.
Source records retain bank/address, physical ROM offset, byte length and
SHA-256. Overlapping ranges are preserved as separate owners when needed.

## Formats and boundaries

- THPS1: five tables of 512 little-endian words, indexed by tile number and
  attribute bit 3. The two rows correspond to tile banks 0 and 1. Runtime
  C32C high-byte suppression is not applied. Each level retains its authored
  map descriptor, grid, chunk pointer table, referenced chunk data and
  metatile prefix, with the original map/chunk selectors and lookup code.
- THPS2 global stages 1/3/5: sixteen columns per level, each containing a
  32x32 word grid. File and value order is the original byte order. The
  native row is `31 - ((vertical & 255) >> 3)` and the local column is
  `(horizontal & 255) >> 3`; `horizontal >> 8` selects the column table.
  The vertical high byte is ignored by the original helper.
- THPS2 global stages 0/2/4/6: independently bounded prefixes of
  2,824/2,400/3,480/4,304 words. The following counted records delimit the
  prefixes and are retained as separate source evidence. Camera scripts,
  camera commands and their selectors are also retained. Camera maxima do
  not authorize height reads: stages 2 and 4 exceed their height prefixes.
- THPS2's optional `thps2Segments` catalog describes nine counted-record
  families on global stages 0/2/4/6. The 100 stage/list bindings refer to
  92 unique owners containing 258 pair/triple records. Eight exact aliases
  retain shared `countedListIndex` values. Count headers, far pointers and
  every typed record retain their exact original source ranges.
- The same catalog includes the 543-record indexed path on global stage 4.
  Each five-byte record retains its selector byte and two raw words. The
  original first/last anchors bound the prefix at end-exclusive bank11:6E69.
  Gate, caller and post-read exit evidence is retained separately. Selecting
  another stage excludes the path; selecting a grid stage omits the entire
  segment catalog.

The manifest contains **2,560 THPS1 words** or **62,160 THPS2 words**
(49,152 grid words plus 13,008 height words). It makes no claim that every
source coordinate is reachable through ordinary controller flow. Explicit
native terrain calls remain available through the separate Core query APIs.
Segment words and path records are counted separately from these grid/profile
totals; they do not redefine their dimensions or coordinate ordering.

## Publication and verification

The complete export is prepared within 4,096-file and 32 MiB bounds before
publication. Every destination is checked, including the final manifest.
The ROM remains open read-only through publication; it and adjacent inputs
are protected by the shared transactional output writer. Individual files
publish transactionally. Cancellation or I/O failure during publication can
leave already completed output files; this is not an atomic directory swap.

Eight focused CLI cases cover both full catalogs, four selected-level
exports, source/word identity, segment aliases/path selection, provenance links, invalid inputs and complete
destination preflight. The actual CLI verifier independently traverses the
THPS1 map/chunk graph and reuses the original THPS2 source-ownership parsers:

```powershell
python -B tools/research/gbc/validate_gbc_terrain_cli.py --cli path/to/NeversoftMultitool.dll --expected-cli-sha256 HASH --output TestOutput/terrain-actual-run
```

The validator executes six commands, checks every word, typed record, binding and source
file, rejects missing or extra files, and verifies unchanged ROM and CLI
bytes and modification times. Source query proofs are separate:
[THPS1 terrain](THPS1-COLLISION.md), [THPS2 grids](THPS2-TERRAIN-GRID.md),
[THPS2 height profiles](THPS2-HEIGHT-PROFILES.md), and
[THPS2 counted records and path](THPS2-SEGMENTS.md).

The earlier grid/profile integration build passed with zero warnings/errors in 37.72 seconds.
All seven CLI cases passed, together with four height-profile, six audio CLI
and two registry facts: **19 tests, zero failures/skips, 15.178 seconds**.
Logs: `TestOutput/gbc-integration/gbc-catalog-build-02.log` and
`gbc-catalog-tests.log`.

Before the segment extension, all five actual exports independently passed: **655 files / 2,222,101 bytes /
84,016 word values**, in 10.778 seconds. This includes both complete catalogs
and the selected-level overlap; the unique default values remain 64,720.
Original ROM and executing CLI hashes/mtime were unchanged. Report:
`TestOutput/gbc-integration/terrain-cli-production-01/verification.json`.
The verified CLI SHA-256 is
`092417f3b4d37272306d2b2e03199d4bd35bf49ab3456460869bae42c0762fc7`.

The segment extension passed all eight terrain CLI cases and four segment
Core facts. Its fresh build passed with zero warnings/errors in 17.82 seconds.
The unrelated audio fixture correction was subsequently verified separately;
terrain production code and its reference binaries remain unchanged.

All six actual exports independently passed in 38.190 seconds: **2,561 files /
3,579,418 bytes / 87,496 grid/profile words**, with 150 segment bindings,
377 counted records and 1,086 path records across overlapping selected exports.
The full THPS2 catalog has 1,226 files, including 92 unique lists / 258 records
and 543 path records. All protected ROM, CLI, reference and source-parser
hashes/mtime stayed unchanged. Report:
`TestOutput/gbc-integration/terrain-cli-segments-01/verification.json`.
Executing CLI SHA-256:
`b2b5e01ef40f7c3738a8a9c2273d48346c5ed2338aeae55ab1ced318579d0ea8`.
Earlier binaries and reports remain unchanged.
