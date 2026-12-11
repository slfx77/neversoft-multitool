# Remaining THPS1 group 0/1 initializer bindings

Initializer 2 supplies the next bounded candidate: **group 0 frame 6**, with
two explicit original creators, a complete surviving transfer-4 tile range and
fixed palette 6. This audit reads the retained sprite/timeline census and the
original ROM. It runs no emulator, original helper or renderer and changes no
compiled code or existing fixture/reference.

The retained structural partitions contain 50 group-0 and 66 group-1 selectors.
The existing 386-frame catalog owns 20 distinct group-1 geometries in specific
menu contexts; the new initializer-4 family owns group-0 frames 7–10. The other
92 structural selectors are a finite geometry inventory, not a claim that all
are reachable or that each has a distinct source-bound artwork context.
The report reconciles all 40 group-0/1 initializers from the existing 50-record
initializer table. Its nominal script frame sets deliberately exclude external
controller writes; equality of geometry alone does not establish a new context.

## Initializer 2 candidate

| Owner | Original source |
| --- | --- |
| Initializer pointer and record | `02:51F3` → `02:5269`, 11 bytes `C0 00 06 06 00 01 30 01 05 00 00` |
| Frame pointer and two pieces | `02:4217` → `02:42B1`, 11 bytes |
| Script 5 | `02:5483` → `02:5554`, `02 08 0E`: wait eight object updates, clear |
| Explicit creators | `05:5137` and `05:5F1A`, both `CALL 3179` with `A=2` |
| Slot selector | `05:603A..604A`, table `00:2B3D..2B4C`; both callers pass `C=0` |
| Tile upload | Transfer 4 at `07:4034`: `11:4000..41BF` → `VRAM0:8300..84BF` |
| Frame's complete tile owner | Final tiles `48/4A`: `11:4180..41BF` → `VRAM0:8480..84BF`, 64 bytes |
| Fixed palette | Palette 6 at `04:5911..5918`, copied into the fixed last four gameplay palettes |

The source helper indexes the eight-word object table with `C31C*4+C`.
For the bounded owner IDs 0–3 and `C=0`, the selected objects are `C823`,
`C846`, `C869` and `C88C`. The caller's owner bounds and scheduler remain
explicit preconditions. Post-initializer code writes only object byte 29
(`C31C*2`) and byte 31 (raw `08` or `F8`), leaving frame, tile and palette fields
intact. The initializer retains group 0, base 6, offset 0, tile addend `30`
and palette addend 6; both resulting piece attributes are 6.

All five retained gameplay setup scripts were checked in source transfer order.
Transfer 4 remains the final owner of every byte of the selected 64-byte range
after per-level transfers and the final UI transfer. Gameplay OBJ selector 2
and the fixed palette copy establish palette 6, including the source's
full-brightness repack. Live palette effects and object placement are separate.

The existing 14-context native sprite census contains no frame-6 observation.
This is a bounded statement about that retained census, not all captures or
the game's runtime behavior. Original and native helper call counts are zero
for this audit. A separate proof should execute the initializer and assembler,
preserve unwritten object fields/stale OAM, and check an independent 16×16
raster before a future catalog addition.

## Concrete remaining gaps

| Templates | Remaining owner or producer |
| --- | --- |
| 1 | Creator `05:4058` and fixed object `C95E` are known; draw-enable/frame controller writes still need a bounded trace. |
| 3 | `05:5F45..5F55` immediately copies the current owner's palette. Initializer palette 0 is not a fixed final palette binding. |
| 5 | `05:5C51..5C59` writes offset from `C005`; another creator writes base 39/47 and offset from `C007` at `05:63F5..6408`. Initial frame 20 is insufficient. |
| 7–16 | Level-object selector consumers and per-level final transfer ownership need explicit links. The retained census observes several of these geometries. |
| 17 | `05:6ABC` explicitly creates frame 22 with bank-1 attributes; its object/level setup needs a separate final-owner check. |
| 25 | `05:7016` creates the same group-0 frames 7–10 with tile addend `10` and script 40. Initializer 4's tile/palette context cannot be substituted. |
| Group-1 initializers | Existing menu contexts cover only their exact frame/artwork/palette combinations. Other bank-6 creators need their own display-script, transfer and palette links. |

The artifact includes all nominal frame sets and their overlap with already
owned geometry; it retains unresolved contexts instead of treating template
defaults as universal runtime state.

`thps1_generic_remaining_audit.py` produced
`TestOutput/gbc-thps1-generic-remaining-audit-01/audit.json`, **124,147 bytes**,
SHA256 `f01713e1046e5d3ed9a44040ce693d8ff0cd56dbabc7a8b9acee04d9c176a892`.
The report pins every input and candidate source range, retains the 40-row
matrix and all five ordered transfer checks, and confirms original input hashes
and modification times stayed unchanged. `source.txt` retains the bounded
creator and differing-controller disassemblies. This closes one next candidate,
with no whole-ROM reachability or asset-absence claim.

## Separate initializer-2 proof and Core

`make_thps1_template2_sprite_reference.py` now retains the independent proof at
`TestOutput/gbc-thps1-template2-sprite-proof-02/proof.json`. Its portable
`GbcThps1Template2Sprites.json` is identical: **101,252 bytes**, SHA256
`5efe3b5140bfc619cc6780053dabd771e139be8f76bec4620d18650c9d522a4a`.
The original `-01` proof remains unchanged; `-02` only clarifies that no
*compiled* renderer runs. Every source, original call, setup and raster field
is identical between those retained versions.

The proof executes one direct original initializer call (88 instructions),
the two exact creator fragments for each of four bounded owner IDs (eight
fragments, 113 instructions each), and one original OAM helper call (143
instructions): **10 bounded executions / 1,135 instructions**. It checks the
complete 8 KiB WRAM against independently projected field writes, preserves
unwritten initializer bytes and the original unused OAM canaries, and checks
ordered writes, bank restoration, stack and capacity/scratch outcomes.
Creator fragments start and stop at declared instruction boundaries; they do
not claim a fully executed caller/controller. Byte 31 is retained as raw
`08`/`F8`, without assigning it an unproved signed semantic.

The normalized OAM prefix is `10 08 48 06 10 10 4A 06`; unused asset entries
are canonical `F0 00 00 00`, separately from original stale OAM. The independent
16×16 raster contains **256 pixels / 176 opaque pixels**, SHA256
`5a5d780ef6ebf9e1d29f306b97d2743b9e31bd0c657b2baede8ac0417215bff1`.
Raw and full-brightness palette-6 bytes are both `00 00 1F 00 06 00 FF 02`.
All **35 source ranges / 1,454 bytes** and five setup bindings are retained.
Native calls and framebuffer claims remain zero. Independent review passed.

The separate `GbcThps1Template2SpriteCatalog` retains the one native frame,
signed source bounds, palette projection, exact source owners, script commands
and two creator fragments. `ReadTileUpload` exposes only the consumed 64 bytes
for VRAM0:8480; `CompleteTileUpload` retains the original 448-byte source for
VRAM0:8300. The API never conflates the preview's zero-filled unused VRAM with
a complete game state. Three focused facts cover source/creator metadata,
original OAM and pixels, ownership, invalid inputs and cancellation. Core,
fixtures and facade changes are frozen for the next coordinated build.
