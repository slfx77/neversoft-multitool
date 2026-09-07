# THPS1 and THPS2 source audio tables

Run `python tools/research/gbc/inspect_thps12_audio_tables.py` after importing the
cartridges. The hash-gated census writes exact pointer tables, nine-byte source
descriptors, channel commands, bank selection, and source excerpts to
`TestOutput/gbc-thps12-audio-tables`. The production catalog and state sequencer
now preserve these selections and translate the reviewed command/state behavior.
Independent audio rendering and exact register-write cycle placement remain unfinished.

Both titles carry **two** copies of their audio driver, with different music data.
The earlier bank-one comparison establishes the shared implementation but covers
only one of these source banks. Every nonblank music slot must resolve through
the game's own fixed-bank selector:

| Source operation | THPS1 | THPS2 |
|---|---|---|
| Music request routine | `000:129F` | `000:129A` |
| Selected music byte | `C4F5`, mirrored to `DEE1` | `C643`, mirrored to `CEE1` |
| Selected audio bank shadow | `C4F6` | `C644` |
| Bank lookup address | `000:12B5` | `000:12B3` |
| Audio driver banks | `001`, `008` | `001`, `002` |
| Physical music pointer table in each bank | `4D2A..4D47`, 15 pointers | `4D2F..4D4C`, 15 pointers |
| Effect pointer table in each bank | `4D48..4D81`, 29 pointers | `4D4D..4D8C`, 32 pointers |
| First effect descriptor | `4D82` | `4D8D` |
| All-zero stop descriptor | `4D21` | `4D26` |

THPS1 music slot 1 uses bank 8; slots 2–14 use bank 1. THPS2 slots 1–7 use
bank 1 and slots 8–14 use bank 2. Each title therefore has **14 nonempty music
descriptors plus slot 0's stop operation**. THPS2's selector 0 deliberately keeps
the current bank; the identical stop descriptor exists in both banks. THPS1's
selector 0 chooses bank 1.

The physical music table extent follows the two independently source-referenced
table bases. Each effect table ends exactly at its first subsequent descriptor,
and its count agrees with the source-referenced priority table's 29 or 32 bytes
at `000:3FD4`. That priority table contains zero for every in-table effect slot.
There are 28 nonempty effects in THPS1 and 31 in THPS2, plus the stop slot.

There is no native index bounds check in the music lookup. THPS1 has three extra
`01` bytes between the first 15 bank-selection bytes and the helper at `12C7`.
Those bytes are retained as an uninterpreted tail. They do not extend the physical
music table: indexing beyond 14 reads the following effect table, so the census
does not invent three extra songs from that overlap.

The complete 3,361-byte prefix before THPS1's stop descriptor is byte-identical
in banks 1 and 8; the equivalent 3,366-byte THPS2 prefix is identical in banks 1
and 2. A scan of all cartridge banks finds exactly those matches. The effect
tables, descriptors, and sequence region up to the first music descriptor are
also byte-identical across each game's two audio banks: 1,513 bytes in THPS1 and
1,427 bytes in THPS2. Keep bank provenance while sharing their immutable data.

## Descriptor and selection behavior

The common loader is THPS1 `001:4437..449F`, relocated by five bytes in THPS2.
It doubles the selector in the **8-bit A register**, adds the resulting byte
offset to the table, and reads a little-endian descriptor pointer. Setting bit 7
on a pending selector therefore does not change its table offset. A descriptor
contains one rate byte followed by four little-endian channel words:

- High byte `FF`: preserve the existing channel. The native check tests the
  high byte, so `FFxx` must not be treated as an ordinary pointer.
- Word `0000`: stop the selected channel if it is active.
- Other word: initialize that channel's sequence at this address in the selected
  audio bank, resetting the native state fields.

The loader handles four channel structures, advancing by `21` bytes each.
THPS1 uses `DEF8` for the effect group and `DF7C` for the music group; THPS2
relocates those to `CEF8` and `CF7C`. It records which channels started and uses
the descriptor's rate byte for their timing state. That rate byte is not a
standalone frames-per-second or beats-per-minute value. The reducer at
THPS1 `4216..4225` subtracts the rate from an 8-bit accumulator and adds `E1`
after its zero/borrow boundary. The enclosing native schedule adds one frame pass
and three rate passes per explicit VBlank enqueue, with byte wrap and interleaved
backlog processing. This state schedule does not imply sample timestamps.

The effect request routine at `000:3F9A..3FD3` looks up each effect's priority,
compares it with the active selection and repeat flags, then writes `DEE2` or
`CEE2`. Effects and music retain separate channel state while sharing the four
hardware channels. The production sequencer preserves this state and selection
behavior, including stop and keep operations and music state beneath active effects.

## Reviewed sequence control-flow evidence

`python tools/research/gbc/trace_thps12_audio_control.py --self-test` checks 14
bounded cases. Running without that flag writes `control-flow.json`,
`opcode-evidence.json`, and instruction-aligned dispatcher and handler excerpts
under `TestOutput/gbc-thps12-audio-control`. The tool checks the cartridge hashes
and the actual dispatch pointers in all four audio banks before walking data.
Independent native-instruction review verified every successor edge and stop/repeat
outcome in the generated graph. The production sequencer implements the reviewed
handlers. The catalog continues to export start pointers without claiming a
contiguous sequence length, and an APU renderer remains separate work.

The THPS1 dispatcher at `4716` uses the high nibble for opcodes below `C0`.
For opcodes `C0` and above it masks with `3E`, so each even command and its odd
alias share a handler. The short table at `474A` contains 12 pointers; the long
table at `4853` contains 28 pointers and ends at the first handler, `488B`.
`F8..FF` would index beyond that table and remain unsupported. All addresses
in the following table are CPU addresses within a THPS1 audio bank. THPS2
relocates each handler and referenced driver table by five bytes.

| Opcode or pair | Handler | Total command bytes | Source effect relevant to decoding |
|---|---|---|---|
| `00..4F` | `4762` | 1 | Set channel value at offsets `15/16` from opcode shifted left four bits. |
| `50..5F` | `4781` | 1 | Adjust low nibble at channel offset `1C`. |
| `60..6F` | `47B2` | 1 | Set channel offset `15` from low nibble and change mode flags. |
| `70..7F` | `47C5` | 1 | Change channel control bits; consumes no following byte. |
| `80..8F` | `4805` | 1 | Wait from duration table; release counter is duration plus one. |
| `90..9F` | `4811` | 1 | Same wait; release counter is max(duration minus two, one). |
| `A0..AF` | `481E` | 1 | Same wait; release counter is max(duration divided by two, one). |
| `B0..BF` | `4831` | 1 | Same wait; release counter is zero. |
| `C0/C1` | `488B` | 1 | End channel. |
| `C2/C3`, `C4/C5` | `48C3`, `48CE` | 2 | Assign first or second byte loop counter. |
| `C6/C7`, `C8/C9` | `48D6`, `48DB` | 3 | Decrement respective byte counter; jump to little-endian address while nonzero. |
| `CA/CB` | `48E8` | 3 | Store return address in one channel slot, then jump. |
| `CC/CD` | `48F6` | 3 | Jump to little-endian address. |
| `CE/CF` | `48F9` | 1 | Jump to retained return slot. |
| `D0/D1` | `4904` | 2 | Literal wait counter. |
| `D2/D3`, `D4/D5` | `490F`, `4924` | 2, 1 | Set sign-extended byte at `19/1A`, or clear it. |
| `D6/D7`, `D8/D9` | `4929`, `494E` | 3, 1 | Initialize modulation using a byte offset into table `4CCF`, or clear modulation state. |
| `DA/DB` | `495A` | 3 or 4 | Add word at `17/18`; peek following byte and consume it only if bit 7 is clear. A consumed nonzero byte also sets wait and release counters. |
| `DC/DD` | `4985` | 2 | Set channel offset `1E` and clear a mode flag. |
| `DE/DF` | `4994` | 2 | Adjust low nibble at `1C`. |
| `E0/E1`, `E2/E3` | `49A7`, `49B2` | 2, 1 | Set channel offset `20`, or clear it. |
| `E4/E5` | `49B5` | 2 | Set channel offset `09`; clear `0A`. |
| `E6/E7`, `E8/E9` | `49C2`, `49D2` | 3 | Set or add word at `15/16`. |
| `EA/EB`, `EC/ED` | `49E5`, `49F0` | 2 | Set or add byte at `15`. |
| `EE/EF`, `F0/F1` | `49FC`, `4A10` | 2 | Change channel offset `1C`; set output-update flag. |
| `F2/F3` | `4A1A` | 2 | Set global music rate byte. |
| `F4/F5` | `4A23` | 2 | Set channel offset `1E` and change mode flags. |
| `F6/F7` | `4A34` | 1 | Set global state bit 6. |

The 16 duration bytes at `4BC0` are
`96,72,64,48,36,32,24,18,16,12,9,8,6,4,3,2`. The dispatcher immediately
decrements a newly assigned wait at `4734`; these are interpreter counts,
not milliseconds or audio samples.

Control state consists of the sequence pointer, two byte loop counters, and one
return address. Descriptor initialization does **not** reset those counters or
the return address, so the walker starts them unknown and fails if a command
reads them before assignment. A zero counter wraps to 255 on its first decrement.
A nested call overwrites the single return slot; there is no return stack.
The assertions cover these behaviors, odd aliases, both optional-byte outcomes,
unknown initial state, unavailable dispatch entries, and bank boundaries.

All 322 distinct source starts currently close: THPS1 has 156 starts, with 117
ending and 39 repeating a control state; THPS2 has 166 starts, with 110 ending
and 56 repeating. Their walks visit 116,139 control states and 27,320 distinct
command locations counted per start. No walk needs unknown prior control state
or reaches the 250,000-state bound. The generated referenced ranges retain only
bytes actually read by these paths, including the `DA/DB` peek, with source
offsets and hashes. They are not lengths inferred from the next descriptor.

These graph results establish bounded source control flow. They do not establish
sequence duration, hardware timing, complete sound identity, or independent audio
playback. Shared global state, effect arbitration, rate accumulators, modulation,
envelopes and ordered APU register writes are implemented in the production state
sequencer and validated separately from the graph.

[Native state and scheduling evidence](THPS12-AUDIO-STATE.md) records the
source-derived rate, envelope, modulation and pitch findings, native comparison
results and remaining timing/interrupt requirements.

## Production inspection command

```text
NeversoftMultitool gbc-audio-events game.gbc --music 1 --effect 2 --vblanks 120 -o TestOutput/gbc-audio-events
```

`--music` is required and accepts slots 0..14. Slot 0 is the native stop request.
`--effect` is optional and accepts 0..28 for THPS1 or 0..31 for THPS2. The command
starts from zeroed driver bytes, runs the native initializer in bank 1, calls
`SelectMusic` and optional `RequestEffect` once before step 0, then performs one
VBlank enqueue and complete drain per step. The production request function applies
the native effect priority/repeat gate; its result is exported. These inputs differ
from the deliberately bypassed request gates in the research captures and source
fixture builders.

The five output files are `gbc-audio-events-manifest.json`,
`gbc-audio-events.json`, `initial-state.bin`, `requested-state.bin`, and
`final-state.bin`. The manifest includes both source audio banks, every catalog
descriptor, exact table/source offsets and hashes, selected descriptors, request
result, and state metadata. Each state binary preserves all 288 driver bytes.
The event file retains native initialization writes and every ordered write with
zero-based step, frame/rate phase, mapped bank and available handler/channel context.
Repeated and trigger writes are retained. Step counts and phases are untimed;
the command emits no PCM or cycle timestamps.

The default is 120 steps; the accepted range is 1..3,600. The whole batch is capped
at 65,536 register events including initialization and 32 MiB of serialized output.
All fixed destinations and adjacent source aliases are checked before sequencing;
all bounded files are materialized before publication through the shared source-safe
transactional file helper. Invalid slots, unknown ROMs and destination conflicts
produce no newly published files.

`validate_audio_events_export.py` independently executes the original native
initializer, fixed-bank music selector and effect request routine, then the
explicit native enqueue/drain sequence. It reads the CLI output and source ROM
without changing either. It does not seed accepted pending selectors, and leaves
the shared instruction runner's mapper/interrupt limitations intact.

```text
python tools/research/gbc/validate_audio_events_export.py TestOutput/gbc-integration/thps1-audio-events
python tools/research/gbc/validate_audio_events_export.py TestOutput/gbc-integration/thps2-audio-events
```

Both actual music-1/effect-2 exports pass all 120 steps: THPS1 has 275 ordered
register writes from 120,725 original instructions; THPS2 has 448 writes from
130,635 instructions. All initial/requested/final 288-byte states and per-step
state hashes, phase/bank metadata and ordinals match. Adjacent validation reports
retain actual request writes, source-range checks, per-step results and input
hashes. This adds actual request-gate execution to the broader seeded-slot fixture
coverage; it remains untimed source validation, separate from the BizHawk captures.
