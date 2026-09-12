# THPS1 static map 2: explicit caller audit

**Map 2 remains raw-only.** It is not selected by any member of the closed
explicit script/native/correlated owner set examined here. This strengthens
the existing missing-owner result without asserting cartridge-wide
unreachability or unused data. No palette, tile upload or rendered image can
be assigned to it from the available source bindings.

This 2026-09-09 audit reads the original cartridge and retained reports/captures.
It runs no original instructions, emulator or build and changes no Core code.
The ROM retains its bytes and modification time, SHA256
`a365aa4da19001f6894ce64ba1cf184e9144362353cdf3db3eae49ac8a8a347c`.
Addresses below use hexadecimal bank:CPU notation; map IDs are decimal.

## Exact raw asset

Descriptor `7:4362` is `0000403f00403e02`. Shape 2 selects a 20x18 tile
rectangle at origin 0,0. Its 180-byte split-index map is `3F:4000..40B3`;
the required dictionary prefix contains records 0..40 at `3E:4000..4147`,
328 bytes. The prefix SHA256 is
`bf76de15fa17ba44f1f74ccd780a9f9240707609b06017ed4fea8f31a4a21e58`.

The rectangle references 96 distinct tile IDs in VRAM bank 0, using palette
slots 0,2,3,4,5,6,7. These attribute fields do not identify the tile-upload
owner or the selected 64-byte palette. The current catalog correctly exports
the raw descriptor/map/dictionary and expanded tile/attribute planes while
rejecting a standalone raster for this map.

## Closed explicit caller set

The static map writer at `0B34` copies A to mode `C1D8`, B to map `C1D9`,
C to destination and D to tile addend. Entry `0AF5` selects static mode 0;
`0AF1` selects static mode 2. The separate `0AF8` initializer selects scrolling
mode 1. The script map handler `1C29` dispatches among those entries according
to its fourth operand.

The full original ROM contains exactly ten `CALL 0AF1` instructions and two
`CALL 0AF5` instructions. The examined instruction sites are:

| Static entry | Callers and owned map domain |
|---|---|
| `0AF1` | `0:1C42` is the script handler. Native calls at `5:793E`, `6:5152`, `6:57A5`, `6:5EF3`, `6:5FF0`, `6:6336`, `6:6648`, `6:69DA`, `6:6C33` select respectively 27/28, 24, 40, 39, 48, 49, 41/42, 43/44, 47. |
| `0AF5` | `0:1C34` is the script handler. `5:44CB` consumes the existing correlated selector tables, whose owned map domain is 4 and 6..20. |

No domain includes map 2. In particular, `6:6C33` is already the known map-47
callback, not an additional unresolved literal map caller.

The ROM also contains exactly 29 `CALL 1D35` and two `JP 1D35` script-start
instructions. Every site is accounted for by immediate DE arms or four bounded
pointer arrays: `0:2234` (five), `6:4E04` (four), `6:544C` (five) and `6:56AC`
(three). All arms resolve to **50 distinct roots**: the existing 45-root
display-script census plus the five 28-byte level setup scripts.

The retained 45 scripts contain no walker stop and no literal static map-2
command. Their static map operands cover 25 distinct IDs. The five additional
level scripts invoke `2135/213C`, which selects maps 1..5 through `0AF8`.
Their map ID 2 is therefore a scrolling map, with a different descriptor
table. It does not bind static descriptor `7:4362`.

The known non-CGB fallback is also accounted for: `24F5` tests `C02B` against
11 and selects script `2508` on the non-CGB path. Its command at `250F` selects
static map **21**, with transfer 68 and palette 0. There is no evidence that
static map 2 is this fallback image.

Together the owned paths retain the existing 103 static selector contexts and
52 distinct rendered maps. No new static owner is added by this audit.

## Retained observations and next boundary

All **617** retained THPS1 WRAM snapshots were inspected and hashed. There
are 119 mode-0 snapshots, 14 mode-2 snapshots and 484 scrolling snapshots.
None has static mode 0/2 with map ID 2. The three snapshots whose map ID is 2
are scrolling mode 1. Seven retained traces contain 719 rows but no static
helper boundary at `0AF1`, `0AF5`, `0B34`, `0B9A` or `1C29`. These absences
describe the retained observations only, not every possible game state.

The unresolved boundary is indirect execution or mutable state beyond the
owned paths: display-script native callbacks at `1CEE/1D0B`, and any
unclassified producer of the live script/map state. The explicit-call census
does not prove those producers cannot set B=2 before an indirect call, alter
`C1D8/C1D9`, or supply another live script pointer at `C216/C217`.

If later control-flow work produces such a candidate, the exact distinguishing
boundary is `0B34` with **B=2 and A=0 or 2**, followed by static loader `0BA4`
with **HL=4362 and selected bank 7**. Capture the incoming bank, return stack,
script pointer, transfer queue and BG palette selector/state there. A graphics
or palette candidate chosen solely because it fills the referenced tile IDs
would not establish ownership. A new emulator run is not required merely to
repeat the current raw-only conclusion.

The retained [audit.json](../../../TestOutput/gbc-thps1-map2-owner-audit-01/audit.json)
is 161,346 bytes, SHA256
`c17c237666bac0952f9fcf08d4a39dd3b66746f0683b53eb90f34c54510d3876`.
It pins the earlier graphics report, every explicit script-start site/root,
raw owners, selector source bytes and all inspected capture/trace hashes.
Reproduce into a fresh directory:

```powershell
python -B tools/research/gbc/thps1_map2_owner_audit.py --output TestOutput/gbc-thps1-map2-owner-audit-02
```
