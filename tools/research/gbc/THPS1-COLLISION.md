# THPS1 terrain lookup ownership

The original tile-classification calls are identified and checked against a
separate model. `GbcThps1TerrainCatalog` and `GbcThps1TerrainLookup` now implement
the bounded source-owned contract; their four focused facts await the next
coordinated build. Native call-boundary proof, movement response and complete
collision implementation remain separate work.

The exact 1 MiB cartridge SHA-256 is
`a365aa4da19001f6894ce64ba1cf184e9144362353cdf3db3eae49ac8a8a347c`.

## Actual consumers

Fixed-bank `3215` queries the currently mapped WRAM tile/attribute ring. Fixed
`32B7` queries the authored grid, chunk and metatile dictionary from explicit
world coordinates. Both reach the same classifier at `323A`, which writes the
two result bytes at `C448/C449`. These calls appear in the bank-5 player/rival
controller's terrain checks at `59D5/59ED`, `5A1E/5A36`, `60E0/60F6`,
`6101/6117`, `6121/614B`, `616A/617D`, and `66E8/6700/670D/6725`.

For example, original `5:611A..6161` selects the world query for a nonzero
`C31C`, or the current-ring query for the zero context. It copies the previous
`C421/C422` to `C423/C424` and the new `C448/C449` into `C421/C422`. Original
`5:66D9..6734` makes a side query and compares the high result byte with
`10`, `20`, and `30`. This establishes gameplay ownership beyond a renderer's
use of the same tile data. Exact names for individual class bits and response
rules remain separate research.

The camera/ring generator at `0E16` is not classified as a collision routine.
The separate packed three-bit reader at `33BE` uses level data selected through
`7:456A`; its caller `5:47A3` dispatches rival controller behavior. That data is
also kept separate from the proven terrain table.

## Classification source

Bank 7 `543C..5445` contains five little-endian roots:

| Level selector C446 | Class table | Bytes |
|---:|---:|---:|
| 0 | `7:5446` | 1,024 |
| 1 | `7:5846` | 1,024 |
| 2 | `7:5C46` | 1,024 |
| 3 | `7:6046` | 1,024 |
| 4 | `7:6446` | 1,024 |

Each table contains 512 little-endian words. The exact index is
`tile + ((attribute & 8) != 0 ? 256 : 0)`. Other attribute bits do not affect
the classification; in particular, source tile flips do not transform the
returned class. The classifier writes both source bytes, then clears only
`C449` when `C32C` is nonzero. The raw source word and effective output should
remain separately visible.

Normal classification saves `C021` in `FFFA`, selects bank 7, and restores the
ROM bank from that shadow. Thus mismatched incoming actual/shadow banks finish
with the actual bank equal to the incoming shadow. This is an explicit native
side effect, distinct from source identity. No WRAM or VRAM bank is selected.

## Ring entry 3215

Inputs B/C are byte coordinates in the same hardware-offset space as the
object's X/Y. Its normal ring offset is:

```text
xAligned = (C1FD + B - 8) & F8
yAligned = (C1F7 + C - 16) & F8
offset = yAligned * 4 + xAligned / 8
tile = mapped WRAM[D000 + offset]
attribute = mapped WRAM[D400 + offset]
```

The original stores the offset at `C008/C009`, writes the tile to `FFFB`, and
then executes the common classifier. The ring represents current mutable WRAM;
an authored map must not silently replace it. Its physical bank is whichever
bank the caller mapped into D000, with native selector zero aliasing bank 1.

Before the normal path, any nonzero `C1FE` combined with `xAligned == 0`
returns `C448=0,C449=10`. This path does not read the ring, change scratch or
banks, update `C008/C009`, or apply the `C32C` override. It is not a general
coordinate clamp.

## World entry 32B7

This entry reads X at `C40D/C40E` and Y at `C405/C406`. A selects offsets:

| A | Subtract X | Subtract Y |
|---:|---:|---:|
| 0 | 8 | 24 |
| 1 | 16 | 16 |
| 2 | 0 | 16 |
| 3 | 8 | 16 |
| 4..255 | 0 | 24 |

Subtraction wraps as 16-bit arithmetic. Low Y/X bytes are written to
`FFFC/FFFD` before the horizontal check. If the resulting X high byte is
neither zero nor one, the call returns `C448=0,C449=10` without applying the
override or selecting a bank. Unlike the ring border path, this early exit has
already changed those two scratch bytes.

The normal path uses these live source bindings:

- `C1DD..C1DF`: grid address and bank from the scrolling descriptor.
- `C1E4/C1E5`: bank-7 chunk pointer table address.
- `C1E0..C1E2`: metatile dictionary address and bank.

The outer index is `(2 * high(Y) + high(X)) & FF`. The width is hardcoded to
two by this consumer, matching all five authored levels. The grid byte selects
the chunk pointer at `chunkTable + (chunkId * 3 & FF)`. The chunk cell is
`(Y & F0) | ((X & F0) >> 4)`; low and high metatile-index bytes are read 256
bytes apart. The metatile's eight-byte attribute/tile record and X/Y bit 3
select one pair. The common classifier then handles that tile and attribute.
The saved incoming bank shadow is additionally retained at `FFFE`.

There is **no vertical bounds check** in this original entry. A production
source-owned API should reject an unbacked grid or dictionary lookup with its
attempted address, rather than clamp Y or treat following ROM data as part of
the level. The raw instruction routine and a bounded authored-map API therefore
have an explicit difference in their accepted inputs. Current proofs of this
path keep normal lookups within the owned map; out-of-range X returns are
checked separately.

## Retained inputs and independent proof

No retained THPS1 probe hooks `3215`, `32B7`, `323A`, or `3279`. Existing level
captures bracket background loading or end-of-frame snapshots; sprite probes
bracket other operations. They cannot establish a native lookup return.

`thps1_collision.py` uses the five existing `thps1-level-selector-00..04`
frame-3000 WRAM/IO snapshots as declared inputs, with each identity retained in
the report. All map descriptors agree with their source level. Every captured
FF70 value is `F8`, selecting physical WRAM bank 1 through the zero alias.
Explicit source cases change inputs without modifying the retained files or
ROM. Expected CPU bytes are produced by original instructions and checked
against a separate model; model output never feeds instruction execution.

The current proof passes **7,519 calls / 773,625 original instructions**:
5,120 table/override cases cover all 2,560 source words, 1,998 world/edge cases,
120 ring/edge cases, all 256 attribute values, and 25 world-override cases with
distinct actual/shadow bank inputs. There are 7,439 classified results, 65 world horizontal
border results and 15 ring border results. Every call checks all 8 KiB fixed
and mapped WRAM, final five scratch bytes, final ROM bank, balanced direct-call
return and the restricted ordered writes. The maximum call executes 160
instructions and writes 22 retained non-stack bytes, including original mapper
writes at instruction `000B` to address `2100`. Original GPRs and selected
source reads are retained for a future portable fixture. **Native observed
lookup calls: zero.**

```powershell
python -B tools/research/gbc/thps1_collision.py --golden tests/NeversoftMultitool.Tests/GoldenFiles/GbcThps1TerrainLookup.json
```

Output is `TestOutput/gbc-thps1-collision/lookup-proof.json`; code excerpts are
retained beside it. The compact portable fixture `GbcThps1TerrainLookup.json`
is **5,592,823 bytes**, SHA-256
`9947387f52c26817e834caf07f6807ba1a921b779a17e6df1a8745f805432e75`.
It retains five input-ring seeds, per-call control snapshots and ring patches,
packed original reads/writes, and exact source-table bytes. Original GPRs remain
in the larger research report; the Core API promises state and source-read/write
semantics rather than general CPU register emulation.

## Core API and remaining native proof

The immutable ROM-gated catalog retains five source-owned 512-word tables,
their roots, original consumer bytes and the existing level catalog's owned
map sources. Pure `Classify(level, tile, attribute, override)` results expose
raw source bytes, source identity and effective `C448/C449` separately.

Distinct explicit-call `QueryRing` and `QueryWorld` operations copy a 31-byte
native control input: the 30 addresses in `NativeAddresses` order, followed by
the actual ROM bank. The ring operation additionally takes
the caller's 1,024 tile bytes and 1,024 attribute bytes; camera and B/C bytes;
level and override; and incoming bank/scratch/result/offset state. The world
operation takes its explicit sample and the catalog's proven map bindings,
with X/Y and incoming bank/scratch/result state in that control snapshot.
Results retain the exact border
outcome, attempted/resolved coordinates, ring or ROM source ownership, ordered
writes, and resulting shared state. No operation advances physics or assumes
that the ring matches an authored map. Both operations are pure with copied
result state, cancellation, a maximum 12 data reads and maximum 32 native writes.
Four facts cover every original call, all source words, source ownership,
border bypasses, unbacked world positions, explicit budgets and immutable views.
All four passed in the final 25-fact terrain/audio/OAM suite, with zero
failures/skips (6.739 seconds) after a clean build. The raw class and authored
map sources now also export through `gbc-terrain`; full and selected actual
exports passed independent source verification. See
[terrain export](THPS12-TERRAIN-EXPORT.md).

A short native capture can add direct call-boundary verification. Hook entry `3215`
and `32B7`; record A/B/C and all GPRs, PC/SP, full fixed WRAM, the selected 4 KiB
bank, `FFFA..FFFE`, FF70, and an identifying mapped-ROM prefix. The actual
return word at SP identifies the matching exit; hooks must support the shared
tail-call return rather than assuming one fixed caller. Retain only balanced
entry/return pairs, distinguish nested interrupts, and verify original bytes
and exact input/output state. Existing natural gameplay input schedules can
provide both player and rival queries without changing the game. This capture
has not been prepared or started.
