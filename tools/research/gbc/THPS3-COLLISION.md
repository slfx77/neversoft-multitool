# THPS3 GBC collision consumer investigation

This is a bounded source transcription of the verified THPS3 GBC cartridge,
SHA-256 `1320a14ccfcd0e36a578620ea943da13655f85ed2a99f31eb96bd43b7bde57ec`.
The verified bounded contracts are now available in `GbcThps3Collision`; they
do not form a full collision simulator. The raw maps/dictionaries and native
diagnostic masks belong to the partial level catalog documented in
[THPS3-LEVELS.md](THPS3-LEVELS.md).

`thps3_collision.py` retains the precise query, class filtering, column-mask
search and vertical-search behavior. It writes source excerpts, raw masks,
source span families and natural-call comparisons to
`TestOutput/gbc-thps3/collision/`. No original game code is executed by this
Python script; native execution comes from separately recorded BizHawk runs.

## Raw word query: fixed 347E

BC is x, DE is y. Both are 16-bit values. A set high bit clamps that coordinate
to zero; otherwise x is capped by the u16 at `C9CE` and y by `C9D0`. The caller's
BC/DE are restored before returning, so clamping affects lookup only.

The loader establishes `C9CE = width*16 - 1` and
`C9D0 = height*16 - 1 - D812:u16`. The latter is not simply the full map height.
For the observed Foundry state these caps are 2175 and 767.

`33F9` selects byte index `(y>>4)*width + (x>>4)` in WRAM banks 6/7. `33DB`
multiplies the byte by eight and adds the dictionary base at `C9B1/2`, selecting
the ROM bank at `C9B0`. Bits 3 of x and y select one of the four u16 words.
Returned HL contains `shape | (plane<<8)`. All authored dictionary bases are
eight-byte aligned, so the native low-byte-only increments for selecting a
quadrant do not wrap unexpectedly.

The verifier reads the **live** WRAM grid, checks the dictionary pointer against
the selected ROM descriptor, and reports whether that grid byte still matches
the initial independently decompressed map. This preserves the distinction
between initial assets and native map mutation.

## Plane and class filtering: bank 2, 6695

The caller stores its plane argument at `D7D0`. The consumer compares the word's
high byte against `D7D0 & 3`. The full high byte is compared; it is not masked.
A mismatch returns A=0 without changing the per-search flags.

For a matching plane:

| Raw low byte | Returned A | Memory side effect |
|---|---:|---|
| `00..07`, `09..35` hex | Original low byte | None |
| `08` | 1 | Set `D7CC=1` |
| `36..3B` | 1 | Set `D7D1` to the original class |
| `3C` and higher | 0 | Set `D7CD = class - 3B` |

Only `00..3D` occur in the authored dictionaries. Names such as rail, wall,
water or trigger are not assigned merely from these numbers.

These memory flags are sticky across queries within one vertical search.
`6619` clears `D7CC`, `D7CD`, `D7CE`, `D7D1` once on entry. After its first query
it copies `D7CD` to `D7CE`; later queries can change `D7CD` but do not replace
that initial marker. Helper `5F33` invokes the same search and then tests the
latched `D7CE`, showing that the distinction is consumed by gameplay code.

## Column masks: bank 2, 66C3

The source contains 62 16-byte diagnostic tiles at fixed `3AB4..3E93`. For each
row, the collision column test ORs the two tile planes and tests one bit from
`80,40,20,10,08,04,02,01`, selected by x&7. It starts at row zero. It returns at
the first occupied row, or advances DE by eight after an empty column.

For a hit at row r, the observed register contract is:

- A and C are the selected bit; B is `8-r`.
- DE is original y+r; HL is `3AB4+shape*16+(r+1)*2`.
- F is `20` hex, from AND with a nonzero result.

For a complete miss, A/B are zero, C remains the selected bit, DE advances by
eight, HL reaches the mask's exclusive end, and F is `C0` after the final DEC B.

These tiles are **not a universal solid/empty collision raster**. Class 1, for
example, has holes in the center of its diagnostic tile, but the vertical
consumer bypasses that bitmap. Class 8 has its own diagnostic design yet is
normalized to class 1 with a side effect before this stage. The ordinary first
mask path processes classes `02..07` and `0A..0F`.

## Vertical search: bank 2, 6619

The repeatable `thps3_vertical_collision.py` now executes the unmodified routine
and its query/mask callees with original ROM banking and explicit eight-bank
WRAM storage. It compares every A/F/BC/DE/HL result and sticky flag for the five
retained natural returns, and checks a separate semantic transcription over
3,777 source inputs across all nine initial maps. Of these, 3,751 return within
the declared budget and 26 reach that budget without a result. The combined
proof executes 2,302,138 original instructions. No additional emulator run or
synthetic floor is used.

Portable expectations in `GbcThps3VerticalCollision.json` retain original
registers, per-query raw words/classes/flags and all column-helper results.
Expected values come from the instruction runner; the separate Python model
is checked against those values. The source cases include the first occurrence
of each authored shape/plane combination in every map, three x positions per
combination, wrapped/clamped coordinates and explicit height reduction.
Production `SearchVertical` and three focused regression tests are compiled;
the larger integration test run is pending. `gbc-collision --vertical` is also
compiled and all nine collision-command tests pass. Twenty-four actual exports
match 32,364 original instructions, 162 queries, six masks and applicable
anchors (464,327 bytes). The independent verifier is
`validate_thps3_vertical_export.py`; its report is
`TestOutput/gbc-integration/thps3-vertical-collision-01-validation.json`.

The retained mask-miss continuation is not reached by these initial-map inputs:
OR-ing every row of each ordinary mask (`02..07`, `0A..0F`) gives `FF`, so every
column has a hit. Classes 1/9 bypass masks; the other initial classes are
filtered or take the larger-class early return. The code preserves the original
miss branch without claiming that the supplied authored maps exercise it.

```powershell
python -B tools/research/gbc/thps3_vertical_collision.py --golden tests/NeversoftMultitool.Tests/GoldenFiles/GbcThps3VerticalCollision.json
```

The observed entity caller at `4118..412B` supplies x from `D79D/9E`, y from
`D7A0/A1`, and plane from `D7A6`. The search subtracts 64 from x and y using
16-bit wrap, then aligns y down to eight pixels. Its initial lookup is therefore
in map coordinates; world coordinates are not passed straight into the grid.

If the initial filtered class is 1, the search moves up in steps of eight until
the class changes. If it reaches class 0 it moves back down one step and resolves
as class 1. If the initial class is 0, it moves down by eight until a nonzero
class appears. A class at least `10` hex returns immediately at `6675`, before
restoring the 64-pixel y offset.

Classes 1 and 9 resolve directly. Other classes enter the column-mask test. A
mask hit resolves at its returned row. A mask miss advances eight pixels and
queries the next cell; the branch at `668C` goes to `6676`, bypassing the earlier
`>=10` test. The transcription retains that asymmetry. Normal resolution adds
64 back to y; returned BC retains x-minus-64. Research queries are bounded to
512 combined lookup/mask steps; exceeding the bound does not invent a floor.

Eight direct CALL sites for `6619` exist in the source-backed bank 2 code:
`412B`, `44FB`, `4A19`, `4BDE`, `5057`, `573D`, `5F38`, `5F9B`. Most explicitly
branch on returned A being at least `10`. The `412B` caller is directly observed
below; no claim is made that all eight callers were exercised.

## Larger class families: bank 2, 584A

The early-return classes are not ordinary independent 8x8 mask cells. Their
consumer stores the class in `D7B9`, a span in `D7BA`, an orientation in `D7BB`,
and reconstructs an anchor at `D7BC..D7BF`:

| Class interval (hex, inclusive) | Span | Orientation | Segment count |
|---|---:|---:|---:|
| `10..18` | 72 | 0 | 9 |
| `19..21` | 72 | 1 | 9 |
| `22..27` | 48 | 0 | 6 |
| `28..2D` | 48 | 1 | 6 |
| `2E..31` | 32 | 0 | 4 |
| `32..35` | 32 | 1 | 4 |

Let d be eight times the class's index within its interval. For orientation 0,
anchor x is `align8(x)-d`; for orientation 1 it is `(align8(x)|7)+d`.
Anchor y is `align8(y)-(span-8-d)`. The consumer adds 64 to both results before
storing them. Later `58F2` scales a math result by the same 72/48/32 span.
The subsequent integer span-position calculation at `58F2`, its axis/sign
handling and its complete bank-4 lookup table are now independently verified
and implemented in `GbcThps3SpanPosition`; see
[THPS3-SPAN-POSITION.md](THPS3-SPAN-POSITION.md). Full movement and a gameplay
label for each class remain separate work.

## Observed natural calls

All four runs completed with unchanged original ROM/config hashes and no
register, selector or memory intervention. Menu input was Start at frame 1200,
then A at 1500/1800/2100/2400, each held for eight frames. Movement runs additionally
held Left during 3000..3599 and Down during 3600..4199.

| Capture | Exact watch | Verified result |
|---|---|---|
| `thps3-collision-query-01` | `6698`, immediately after raw query returns | 16 exact ROM-backed shape/plane words; all initial map cells agree; plane 0, classes 0/1 |
| `thps3-collision-mask-entry-01` paired with `thps3-collision-mask-return-01` | `66C3` and `6684` | 16 exact A/B/C/DE/HL/F returns for classes 2/3, collectively covering every first-hit row 0..7 |
| `thps3-collision-solver-return-01` | `412E` | Five complete vertical-search A/BC/DE/HL returns and all four memory flags, classes 1/2 |

The last exact-address watch also captured 11 audio executions at **bank 3D**,
CPU address `412E`. They are explicitly listed and excluded. A CPU address alone
does not identify cartridge code. Five source-valid bank-2 returns remain:

| Frame | Input x/y | Class | Resolved y |
|---|---|---:|---:|
| 3146 | 1912 / 728 | 1 | 728 |
| 3148 | 1908 / 728 | 2 | 731 |
| 3150 | 1904 / 731 | 2 | 735 |
| 3152 | 1900 / 735 | 2 | 739 |
| 3154 | 1895 / 739 | 2 | 744 |

Reproduce the comparisons without relaunching the emulator:

```powershell
python tools/research/gbc/thps3_collision.py "path/to/game.gbc" --query-capture TestOutput/gbc-bizhawk/thps3-collision-query-01 --mask-entry-capture TestOutput/gbc-bizhawk/thps3-collision-mask-entry-01 --mask-return-capture TestOutput/gbc-bizhawk/thps3-collision-mask-return-01 --solver-return-capture TestOutput/gbc-bizhawk/thps3-collision-solver-return-01
```

The controlled cases below supplement these natural calls for other planes,
marker classes, complete mask misses, and larger-family anchors. They do not
replace natural gameplay observations. The raw diagnostic export remains
explicitly partial.

## Controlled cases and reproducible provenance

`thps3_collision_cases.py` derives 30 deterministic cases from the original
decompressed collision grids and dictionary words. The first suitable source
cell is chosen for each required class/plane; the selected level descriptor,
compressed map descriptor, decoded map byte offset, dictionary index, quadrant,
ROM bank, CPU address, physical offset, and original two-byte word are retained.
No replacement grid cell or dictionary word is invented.

The separate `bizhawk_thps3_collision_probe.lua` executes one case per isolated
process through `run_bizhawk_probe.py --thps3-collision-case ID`. It changes A
once at the native `2E68` level loader, then changes BC/DE once at bank 2's raw
query wrapper `6695` to select the authored cell. D7D0 is set to `A0|plane` (or
the next plane for mismatch cases), which also tests the source's `&3` mask.
Flag canaries are D7CC=41, D7CD=52, D7CE=63, D7D1=74 hex. They distinguish writes
from sticky preservation and are deliberate test state, not claimed game state.

The empty-mask case instead supplies A=0 and the authored class-0 cell's BC/DE
at a naturally reached `66C3` call. This directly tests the callee's complete
miss branch. It does **not** assert that the ordinary vertical path selects
class 0 for that call. Span cases use the original `412B -> 6619` caller and
continue through its own `CP10 / CALL584A` branch after the injected raw query.
Both ends of each of the six source class families are selected.

Each run records every register/state edit, including before/after values and
frame/core counter, in `interventions.tsv`. `collision.tsv` and complete WRAM/IO
dumps retain before, injected, raw-query return, and consumer return states.
Span cases additionally retain classifier return and anchor-consumer entry.
The probe changes no PC, SP, authored map/dictionary bytes, or ROM. It terminates
at the next frame boundary after the requested return, with a 3,400-frame and
120-second process bound. Menu presses are the natural schedule above; the
class-0 mask case also needs the Left movement after frame 3000.

The independent verifier regenerates the selected cell from the original ROM,
checks the loaded descriptor and dimensions, checks the actual live grid byte,
requires lookup clamping to preserve the point, compares the raw native HL word,
and verifies every return register/flag and applicable memory side effect.
It checks that input preparation changed only the five declared WRAM flag bytes
and the listed CPU inputs, that PC/SP were retained, and that the private executed
ROM and original inputs retain their hashes. Bank identity is checked by both
the FF8B mirror and the original code fingerprint at 6695.

List cases without launching an emulator:

```powershell
python tools/research/gbc/thps3_collision_cases.py "path/to/game.gbc"
```

Run missing cases serially, or omit `--run` to verify retained captures only:

```powershell
python tools/research/gbc/thps3_collision_cases.py "path/to/game.gbc" --capture-root TestOutput/gbc-bizhawk/thps3-collision-controlled-01 --run
```

Use `--case plane-0-match` (repeatable) and a separate `--output` to select a
bounded subset. Existing run directories are verified rather than overwritten.
For a fresh rerun, supply a new capture root. Reports stay under `TestOutput`.

## Controlled native results

All **30 isolated runs** in `thps3-collision-controlled-01` completed and passed
the final read-only verifier. Original ROM/config hashes and each private executed
ROM remained unchanged. All selected live map cells still matched their original
decompressed ROM bytes. The durable report is
`TestOutput/gbc-thps3/collision/controlled-cases.json`; it also hashes every retained
trace, edit log, memory snapshot, private Lua script and configuration.

| Cases | Native observations matched |
|---|---|
| Four planes, matching and mismatching active plane | Eight exact raw words and classifier A/F/BC/DE/HL returns; mismatch preserves all four flag canaries |
| Classes 08 and 36..3D hex | Nine exact raw words, classifier returns and marker/sticky state effects; equality flags for 08/36 remain distinct from the other normalized classes |
| Authored class-0 cell, direct mask callee | Complete empty-column return: A/B=0, DE advances eight, HL reaches mask end, F=C0 |
| First and last segment of all six larger families | Twelve exact raw words and classifier returns, twelve original caller transitions into 584A, and twelve exact anchor bytes plus A/F/BC/DE/HL returns |

This is **29 raw-query/classifier comparisons, one mask return, and twelve anchor
returns**. The twelve span paths also prove that 663C/663F copy the initial D7CD
canary (52) into D7CE while preserving the other flags. This is a recorded latch
test using deliberate state; it is not a claim that an authored marker class was
followed through its entire vertical search.

Anchor return flags cover both Z-set and Z-clear outcomes. The final Z flag
comes from the high-byte subtraction before the two 16-bit additions, so it can
remain set even when the restored world y has a nonzero high byte. Arithmetic
wrap and half-carry outcomes remain source-derived; an independent scan of all
initial authored larger-family cells found no input anchor with final H/C set.

The next unverified behavior is downstream gameplay use of these anchors and
marker flags, including the math beyond 58F2, interactions between callers,
dynamic map changes and complete movement/object collision. The bounded query,
classifier, mask and anchor contracts now have native evidence; this does not
establish a complete collision simulator or give semantic object names to the
numeric classes.

## Core and CLI contracts

`GbcThps3Collision` consumes the immutable, hash-gated `GbcThps3LevelCatalog`.
Its `Query(level, mapX, mapY, heightReductionD812)` uses only the original logical
collision grid and required dictionary prefix. Returned provenance includes the
compressed map source and decoded byte offset, WRAM bank/address, dictionary
word bank/CPU address/physical offset/length/hash, and both original and clamped
coordinates. D812 values that would wrap the cap outside the authored map are
rejected before lookup. The Core API deliberately requires this state argument.

`Classify(rawWord, activePlaneD7D0, SearchFlags)` returns native A/F/HL and a new
immutable flag value; it does not clear caller state or apply the separate
initial marker latch. `TestColumn(shape, mapX, mapY)` exposes the bounded direct
callee and source mask range, including misses. `ReconstructAnchor(class, x, y)`
accepts only 10..35 hex and retains native A/F/BC/DE/HL, span/orientation/segment,
the local anchor and all seven stored anchor bytes. No vertical-search or general
movement API is introduced. Failed queries and unsupported classes cannot mutate
caller flags or catalog buffers.

`gbc-collision` exports one JSON inspection with query, classifier result and an
anchor only when the filtered class belongs to a larger family. Level and map
x/y are required. Optional D812, active plane and four sticky flags default to
zero; every defaulted option and resolved input value is recorded. A zero D812
means the full original map height, not a reconstruction of current game state.
For example, this selected Foundry point has raw class 10 hex on plane 2:

```powershell
NeversoftMultitool gbc-collision "path/to/game.gbc" --level 1 --x 2099 --y 312 --height-reduction 32 --active-plane 2 -o TestOutput/gbc-collision/foundry-anchor.json
```

State overrides are `--flag-cc`, `--flag-cd`, `--flag-ce`, `--flag-d1` (byte values).
Arguments use decimal integers; the address labels in help/documentation are
hexadecimal. `-o` names a JSON file. The command materializes at most 64 KiB and
uses the shared transactional writer with source and adjacent-file protection.
It does not silently derive actor coordinates or apply movement/collision math.

`make_thps3_collision_native_golden.py` copies actual TSV registers and WRAM bytes
into `GoldenFiles/GbcThps3CollisionNative.json`, without calling the Python
collision model or production code to generate expected results. Core tests use
all 30 controlled cases, 16 natural raw queries, 16 natural mask returns and the
five natural caller returns. The latter are checked by a deliberately bounded
test-only composition of the promoted query/classifier/column contracts. Static
classifier and anchor expectations run even without the cartridge fixture.

`validate_thps3_collision_export.py` independently checks actual CLI JSON against
the same direct native observations. With `--cli` it executes an already-built
CLI serially for all 30 controlled inputs; it never performs a build. Omit that
option to check retained outputs. The export root must have fresh filenames for
a new execution, and the verification report stays separate from those exports.

The coordinated build passed all **13 collision Core/CLI tests**. The actual
cross-platform CLI then exported all 30 controlled inspections to
`TestOutput/gbc-integration/thps3-collision-native-export/`; the independent
verifier passed 29 native raw/classifier comparisons, 12 native anchor comparisons
and the additional source-backed class-0 query. The report and per-file hashes
are retained in
`TestOutput/gbc-thps3/collision/production-export-verification.json`.
