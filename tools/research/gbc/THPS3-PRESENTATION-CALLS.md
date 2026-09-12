# THPS3 presentation call-site reconciliation

The seven fixed calls and two task roots listed in
[the applicability audit](GBC-MESH-VIDEO-APPLICABILITY.md) resolve to picture,
menu, HUD, camera and tile-transfer consumers. They are not seven unidentified
assets. This bounded follow-up does not establish complete presentation
coverage or cartridge-wide mesh/video absence.

The read-only audit pins the existing reports, current level export code and
original cartridge SHA256
`1320a14ccfcd0e36a578620ea943da13655f85ed2a99f31eb96bd43b7bde57ec`.
It records 25 named bodies, 923 body-local instruction entries / 872 distinct
instruction locations. Calls remain explicit boundaries unless a separately
named body is included. It executes **zero original instructions and zero
native calls**, creates no rasters and changes no compiled code or fixtures.

```powershell
python -B tools/research/gbc/audit_thps3_presentation_calls.py --output TestOutput/gbc-thps3-presentation-calls-new
```

Retained output `TestOutput/gbc-thps3-presentation-calls-01/audit.json` is
**278,897 bytes**, SHA256
`4df6d2bef3904a44fb6910a345592671d7bd931b15c978fcee7c450ed2636300`.
`selected-bodies.txt` lists only decoded instruction boundaries; inline tables
are retained separately as data. Original inputs retain bytes, hash and mtime.

## The listed callers

Addresses are hexadecimal bank:CPU addresses; selectors and counts are decimal.
Each fixed caller has an immediately preceding literal mapper selection:
`LD A,bank; LDH [FF8B],A; LD [2150],A`.

| Fixed caller | Selected entry | Actual immediate consumer family and bounded descendants |
|---|---|---|
| `2569` | `1:4C94` | Startup pictures and title. Its optional `1:6E50` path creates task `1:6E5D`, which reads ordinary bitmap selectors 0, 1, 2 from `1:6E93` with waits, ending at `FF`. `1:4CB1` then supplies C=0 to the existing high-color loader `1E90`. B=2 is a separate parameter, not selector 2. |
| `2573` | `1:4CC4` | Common menu setup `1:4EC3`, then literal task `1:5486` through `1468` with C=1, B=`FF`. |
| `258B` | `1:4CDB` | The same menu setup, then literal task `1:5C6C`. Its retained level-menu descendants already establish the nine-level selector domain. |
| `25EB` | `1:4D09` | Results/progression branches on `D4B7`, updates `D4B9`, and can create task `1:64CB`. Its `1:4D99` branch reaches the already-owned C=1 high-color picture through `1:4DF2 -> 4E13`. |
| `25C0` | `3:4000` | Level-specific raw tile replacement through the DMA queue, detailed below. It does not call the map copier `34DA`. |
| `2663` | `1:4000` | HUD initialization: source tile uploads, tile/attribute buffer initialization and palette data. `1:40B0/4101` use the existing compression/copy helpers; this is a raster family. |
| `2EC1` | `2:73D5` | Coordinate clamp against four bounds at `C9C6..C9CD`, returning a coordinate pair used at `C9B7..C9BA`. It has no image payload decoder. |

The adjacent fixed call `257F -> 1:4CF2` uses the same literal bank selection
and common menu setup, creating task `1:58BF`. It is retained as an adjacent
helper, without changing the original seven-call count.

Common menu setup `1:4EC3` selects six existing-codec streams: four tile
destinations at `9000`, `8800`, `8B20`, `8BA0` and two 360-byte tile/attribute
map buffers at banked WRAM `D000/D168`. Its printer `1:4E7A` builds tile IDs and
attributes in `C800/C880` and sends them through `0F0A`. The common run loop
`1:4E31` calls the scheduler and presentation path; that loop does not imply
complete ownership of every created menu task or its later inputs.

## The two task roots

`2635` supplies HL=`709D`, C=2, B=6 to `1468`. Task `2:709D` derives and smooths
camera targets, writing `C9BB..C9BE` and yielding through `141A`. The helper
`2:7138` obtains position data through the mutable actor pointer `D78E` and
uses the same `73D5` clamp. `2:7163` dispatches on `DAD4`: the local
`CP 09 / JR C / XOR A` before `7178: RST00` bounds every byte input to nine
entries at `7179..718A`. These cases supply coordinate offsets and smoothing
parameters, not picture frames. Actor state and task resumption remain inputs.

`2647` supplies HL=`4151`, C=1, B=`FF`. Task `1:4151` handles HUD updates,
countdown and results. `1:432D -> 4137` uploads the two-row HUD tile/attribute
buffers at `DAE0/DB08` to map `9E00` through `0F22`. Its countdown calls
`1:4231`, already covered by [runtime text research](THPS3-RUNTIME-SPRITES.md):
source strings, style 2 and the existing text compositor remain separate from
the task's waits and game state. The literal banked call at `1:41A6` selects
`2:777C`, the already-owned balance-disable routine. The final `1:41FA` path
uses `14CE` to reset the current task stack and jump to literal `1:4303`;
it is not a normal function return. B above remains a raw task parameter.

## Tile animation ownership missing from the current level export

`3:4000` returns early when `C9A2` or `C9B4` is nonzero. Otherwise `DB47`
selects nine inline words at `3:400E..401F`. The declared domain comes from
the existing nine-level source binding; this consumer has no local range
guard. Levels 5–8 select `3:4020: RET`. Levels 0–4 reach producer `3:4097`.

The producer writes an eight-byte DMA queue record:

`[tileCount-1, WRAM bank 1, ROM bank 6, VRAM bank 0, source low, source high, 00, 90]`.

Here the first byte counts 16-byte DMA blocks, which are individual 8×8 2bpp
tiles. Fixed consumer `0CB0..0D07` reads the queued bank values and source /
destination addresses into `FF70`, `2150`, `FF4F` and `FF51..FF55`, then
restores the saved mapping. All selected payloads replace the prefix at
**VRAM bank 0, `9000`**.

| Level | Source-bounded selectors | Raw bank-6 payloads | Bytes per payload |
|---:|---|---|---:|
| 0, Rio | `D4B3` bit 3 | `4FC0`, `4FE0` | 32 |
| 1, Foundry | `C9DC=0`; otherwise `(D4B3 >> 1) & 7` | `5080`; `5100`, `5180`, `5200`, `5280`, `5300`, `5380`, `5400`, `5480` | 128 |
| 2, Canada | Retained source task writes `C9DC=0,1,2` | `5540`, `5580`, `55C0` | 64 |
| 3, Airport | `D4B3` bit 3 | `5630`, `5660` | 48 |
| 4, Suburbia | `D4B3` bit 3 | `56D0`, `5710` | 64 |

This gives **18 distinct source payloads / 1,632 bytes**. Fixed setup
`2B80..2B89` clears `C9DC`. The already-retained level-task graph identifies
`3:40F9` writing 1 for level 1 and level-2 writes at `41CE/41DC/41E6/41F4`
writing 1, 0, 2, 0. The latter bound the three declared Canada contexts;
the consumer itself would accept other byte values, and this audit does not
claim a complete census of every mutable producer.

The current `GbcThps3LevelCatalog` owns two initial compressed tile pools per
level, the maps, dictionaries and palette. `gbc-levels` exports those initial
streams, and `gbc-map-copies` uses them when rendering supplied map changes.
Neither interface declares the bank-6 tile-animation selectors or payload
owners. None of the 18 raw ranges overlaps the 72 existing compressed stream
ranges or their palette/dictionary ranges. All 18 payloads differ from their
level's decoded initial tile prefix, totaling **1,594 differing bytes**.
The internally retained complete cartridge snapshot is not a structured asset
binding or an export of these animation contexts.

The next bounded proof can execute `3:4000` with explicit level, counter,
`C9DC`, gate bytes and queue state, comparing the exact eight-byte queue record
for all 18 contexts plus early returns and selector boundaries. Treat queue
publication separately from the fixed consumer's ordered hardware writes and
DMA effect. Independent asset previews can replace the proven tile prefix in
the initial level tile pool and use its existing source map, attributes and
palette. Such previews would show isolated source-selected tile states; they
would not establish live scheduling, trigger satisfaction or palette effects.

## Remaining indirect boundaries

Fixed `25F1` dispatches directly from mutable `D4B9`. The seven words at
`25F2..25FF` select `2600,2600,2600,2595,256C,2584,2578`. They are data,
not the ordinary instructions reported by the initial linear walk. There is
no local bounds check; this small reconciliation does not close all writers.

The indirect `155F` path is specifically an optional presentation hook: `1544`
reads its bank and entry from mutable `D6EF..D6F1`. Its full producer census
remains open. Task scheduling through `13B9`, caller-specific banked calls
through `1358`, and current-task transfers through `14CE` are separate
boundaries. The named menu tasks and their input/controller descendants still
need bounded ownership work where not already covered.

Ordinary bitmap 6 and high-color selector 2 remain naturally unbound by this
audit. The identified consumers support raster/HUD/camera/tile classifications
for these entry points; they do not justify a whole-cartridge absence claim
for mesh or encoded-video resources.
