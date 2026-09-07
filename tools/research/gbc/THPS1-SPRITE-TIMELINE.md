# THPS1 complete source object-program census

`thps1_sprite_timeline.py` extends the five bounded clips recorded in
[THPS1-SPRITES.md](THPS1-SPRITES.md). It is research only. The exact source ROM
is gated by SHA-256
`a365aa4da19001f6894ce64ba1cf184e9144362353cdf3db3eae49ac8a8a347c`.
The source/state proof is independent of the subsequent C# promotion.
`GbcThps1SpriteTimelineTests.cs` checks that promotion against the generated
golden, without changing the existing five-clip sprite catalog.

```powershell
python -B tools/research/gbc/thps1_sprite_timeline.py --output TestOutput/gbc-thps1-sprite-timeline --old-trace TestOutput/gbc-bizhawk/thps1-sprite-script-01 --paired-trace TestOutput/gbc-bizhawk/thps1-timeline-pairs-01 --golden tests/NeversoftMultitool.Tests/GoldenFiles/GbcThps1SpriteTimeline.json
```

Resolver `00:2C7C` selects bank 2 and indexes a word table at `02:5479`.
The first pointed source program is at `02:5529`, exactly 176 bytes later:
**88 selectors, 87 distinct ROM pointers and one null**. This is a structural
source bound, not a global proof that every possible byte selector is valid.
Dispatcher `00:2CA2` uses 36 original handler pointers at `00:2F5B..2FA2`;
the next routine begins at `2FA3`.

Walking all non-null roots, literal jumps and call continuations reaches
**872 command records**. Their exact extents cover every byte of
`02:5529..5BD5` once, with no gaps or overlapping operands: **1,709 bytes**.
The next independently consumed source table is the separate duration/frame
timer table at `02:5BD6`. Twenty-one opcode kinds occur. Call and return
handlers exist but are unused by this complete source union. Eight jump
records and two counted-loop pairs occur.

The explicit control walker retains the native single return-pointer slot,
single loop-start pointer and byte loop counter, including zero-to-255
decrement wrapping. Starting from each source root gives 72 stops, seven
object clears, eight repeated control states and one null. These paths assume
external consumers are ready and skip wait timing. They establish source
control structure; they are not gameplay animation playback.

The source dispatcher owns 35-byte objects. General-script state is byte
`0E`, pointer bytes `0F/10`, wait byte `11`, loop counter/start `12..14`, and
single return pointer `15/16`. The separate simple timer uses `17..1C`.
Timed movement commands use signed 4.4 byte velocities, unlike THPS2's wider
movement operands. Opcode `3E` can write camera velocity state for object kind
4 and uses ordinary object velocities for other kinds. These differences
prevent reusing THPS2 bytecode lengths or blindly translating its state model.

Artwork remains asynchronous. `2E` requests a source frame through the
object's slot at offset `1D`; helper `2896..28B1` updates the requested-frame
record and returns Z, so the dispatcher continues to the next command even
when upload/application will occur later. Opcode `42` instead waits while
`C433` is nonzero before writing the requested artwork mode to `C435`.
Transfer submission and palette flash/restore commands have their own ready
flags. The model preserves those boundaries: a requested frame does not
become an applied or displayed frame during this general-script call.

All 717 retained natural dispatcher observations from
`thps1-sprite-script-01` associate with exact command addresses and structural
program owners in the full census. The report retains every association.
These are the prior observations, distinct from the new paired proof below.
The existing five clip goldens and observed timing claims are unchanged.

## Paired native proof

The completed private probe is retained at
`TestOutput/gbc-bizhawk/thps1-timeline-pairs-01`. Its generator is
`run_thps1_timeline_probe.py`; original ROM/config hashes were unchanged and
the isolated process exited. Reproducing comparisons requires no restart.

Each call records registers at entry `2C7C` and return `2BD7`, all 8,192
System Bus bytes `C000..DFFF`, 256 bytes `FF00..FFFF`, ROM/WRAM banks, and
actual dispatch addresses at `2CA2`. The original-instruction runner starts
from each captured before-state and executes the original ROM bytes.
**All 683 calls match all 8 KiB WRAM bytes, A/B/C/D/E/F/H/L/SP, exit PC,
ROM bank and command order: 30,203 instructions and 756 dispatches. No call
was excluded.** Hardware IO clock values are retained but are not compared
to the clockless runner; this does not emulate whole-machine timing.

Objects observed: `C93B` (98 calls), `C981` (132), `C9A4` (163), `C9C7`
(173), `CA53` (117). Nine opcode kinds have natural/controlled native
observations: `00/02/0A/0C/0E/16/18/2E/34`. The other twelve used kinds have
original-instruction coverage below, without claiming natural observations.
The two native sound-helper calls match their full WRAM effects. The compact
model emits ordered sound requests instead of implementing that service.

There are 612 unmodified calls and 71 controlled program-4 calls. At frame
3300, hook `2BD2` writes only object `C9A4` state `0E=1`, selector `0F=4`,
wait `11=0`. Subsequent calls restore VM bytes `0E..16` only from the
**previous actual native after-state**, never a model. A controller override
at frame 3329 is the only later changed restoration. Both logged input rows
retain complete before/after objects; the validator audits their writes and
checks every intervening VM transition. The loop stops at frame 3370 after
71 calls. Other changes between calls remain explicit external inputs:
492 calls have changed contract bytes since that object's preceding call.
Those changes are retained, not synthesized by a scheduler.

## Compact contract and exact boundaries

The independent model covers the complete 35-byte object plus **152 globals**:

| Bytes | Meaning at this boundary |
| --- | --- |
| `C041` | Transfer busy; submission opcode `2A` is unused in this source union |
| `C078` | Shared graphics-work mask; busy input to palette commands |
| `C10C/C10D` | Palette producer state and slot |
| `C158..C1D7` | 64 active and 64 restoration palette bytes |
| `C1F3/C1F4/C1F9/C1FA` | Y/X signed 8.8 camera velocities |
| `C433..C442` | Four complete 4-byte art-request records |

Golden `contractAddresses` explicitly order the 187 bytes by absolute address;
separate object strings are retained. For these objects, globals precede the
object. C# deliberately stores the object first, then ascending globals.
Tests map by independent addresses and do not assume identical layouts.

Initialization changes state 1 to 2, resolves the selector and clears wait;
loop/return fields remain unchanged. State 0 lies outside this entry boundary
because the caller skips it. Stop clears VM state without persisting an
advanced pointer; delete clears object flags without clearing VM state.
Wait yields even when decrement reaches zero and retains the command PC while
waiting. Velocities are assigned only when the incoming wait counter is zero.
Loop count wraps from 0 to 255. Kind-4 `3E` sign-extends each source 4.4 byte
and shifts left four bits into camera 8.8 words; other kinds receive ordinary
object velocity bytes.

Art helper `2896` writes the frame byte before setting slot state 1. Repeated
requests leave both unchanged and still continue. Mode command `42` checks
**global `C433`**, independently of object slot `1D`, then writes `C435`;
it does not itself set busy. Palette `44/46` waits on either `C078` or `C10C`.
When ready it sets `C10D`, flashes the second color to `7FFF` or restores eight
bytes, then sets `C10C=4`. Art is bounded to four slots; restoration is also
checked for all eight palette slots. Sound calls original `3F9A`, conditionally
on visibility for `3C`.

`C021` bank mirror, `C212/C213` object scratch, HRAM scratch, call stack and
audio internals lie outside the compact model; applicable effects remain
covered by the full native WRAM/register check. Movement callbacks, simple
timers, physics, art application, palette/transfer consumption and controllers
execute outside `2C7C..2BD7` and are not synthesized.

## Complete source cases and fixture provenance

**1,279 source cases execute 87,469 original instructions**. Handler and
bytecode bytes remain unmodified. Cases use retained native operation 405 at
frame 3300 plus explicitly recorded input-byte changes:

| Category | Count |
| --- | ---: |
| Every source command start | 872 |
| Every non-null selector | 87 |
| Wait/camera counter edges | 48 |
| Both loop-end counter edges | 8 |
| Palette busy flags | 16 |
| Palette slots | 12 |
| Same/different art requests across four slots/busy states | 32 |
| Global mode busy states across four object slots | 16 |
| Sound visibility/helper busy inputs | 8 |
| Complete source loop sequences | 180 |

Selector 4 takes 71 calls; selector 42 takes 109. Each next WRAM input is the
previous **original-instruction** result, never model state. Direct-call entry
registers and HRAM return stack reset from the declared seed. No physics or
art consumer is inserted. Source operands and slot selection permit both
sequences to finish under those explicit conditions. Counter inputs include
0/1/2/255. No zero-duration plain wait occurs in this exact source union; no
modified-ROM duration is claimed.

Durable outputs under `TestOutput/gbc-thps1-sprite-timeline`:

- `timeline.json`: complete census, provenance and summaries.
- `native-pair-comparison.json`: full native before/after WRAM, original PCs,
  complete objects/contracts, native file hashes, input audit and external changes.
- `source-instruction-cases.json`: seed bus/IO/registers, explicit input changes,
  full before/after WRAM, original PCs and ordered writes for every source case.

`tests/NeversoftMultitool.Tests/GoldenFiles/GbcThps1SpriteTimeline.json`
contains the full source census and **1,962 compact cases**, SHA-256
`41beae078e8713097826cdb874545f85eaa59d9645dbec947a9d3cdd9604b130`.
Expected bytes come from original-instruction or actual native after-states,
never the semantic model. Ordered writes retain original PCs; sound calls
retain entry/return PC, selector and command order. Outcome names are model
annotations whose final state and dispatch order are checked independently.
Six focused promotion tests cover the census, every case, sequential loops,
immutable copies, budgets and transactional rollback. The coordinating root
owns builds; research scripts do not run them.
