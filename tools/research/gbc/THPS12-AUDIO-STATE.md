# THPS1/2 native audio state and update order

`python tools/research/gbc/inspect_thps12_audio_state.py` writes hash-gated,
instruction-aligned source excerpts and exact lookup bytes to
`TestOutput/gbc-thps12-audio-state/state-evidence.json`. It also compares literal
translations of the rate and pitch arithmetic with closed forms over every
possible input: 65,536 rate/accumulator pairs and 65,536 pitch words per title.
Those checks support the arithmetic translation; they are not an emulator oracle
or evidence of complete audio reproduction.

`python tools/research/gbc/thps12_audio_instruction_probe.py` additionally executes
the actual cartridge instructions in a bounded SM83 subset runner and compares
state and register writes with separately expressed arithmetic/state models.
It writes `instruction-checks.json` beside the excerpts. Run the table census,
control-flow census, and state census first. This runner has no clock, interrupts,
cartridge mapper or APU and fails on unsupported instructions.

All banked addresses below refer to THPS1. THPS2 adds five bytes to these driver
addresses and subtracts `1000` from the state addresses. Both audio-bank copies
are checked byte-for-byte. The fixed-bank interrupt and idle routines have their
own addresses, listed separately.

## Scheduling and arbitration

The VBlank vector `000:0040` jumps to THPS1 `023C` or THPS2 `0267`. The ordinary
and nested-interrupt return paths call `000:3F90` once, at THPS1 `0304/0325` or
THPS2 `032B/0350`. That ten-byte routine increments `DEF2` by one and `DEF3` by
three, with byte wraparound. The timer vector `000:0050` is just `RETI`.

The idle loops call the selected audio bank's `4002` veneer at fixed-bank THPS1
`022A` or THPS2 `025B`. The banked routine `404C` drains pending work in this
order: if `DEF2` is nonzero, decrement it and run `4067`; if `DEF3` is nonzero,
decrement it, run `41AF`, and repeat. It returns when the second counter is zero.
Consequently a backlog interleaves passes while both counters remain nonzero;
it does not process all first-counter work before all second-counter work.

`4067` consumes pending effect selection, advances each **rate-zero effect**
sequence once, then processes modulation, envelope and channel-control cycling
before writing each effect channel's hardware registers. It next consumes pending
music selection and global fade, processes the corresponding music channel state,
and writes music hardware only where the corresponding effect channel is inactive.
The music branch requires global `DEE0 == 80`. Music state can therefore keep
evolving while an effect owns its hardware channel.

The modulation call is specific to the first pulse, second pulse and wave
channels. Noise skips it in both groups: THPS1 `40FB` and `4180` proceed directly
to envelope processing. A generic four-channel modulation loop would change
retained noise state that the source leaves untouched.

`41AF` updates the four effect rate/accumulator pairs at `DEE8..DEEF`. When its
global music gate is open it also updates the pair `DEF0/DEF1`; an advancing music
rate updates all four music sequence interpreters. The exact `4216` arithmetic is:

```text
boundary = oldAccumulator <= rate
newAccumulator = (oldAccumulator - rate + (boundary ? 225 : 0)) modulo 256
advanceSequence = boundary and rate != 0
```

For rate zero and accumulator zero, the accumulator becomes 225 and no sequence
advance occurs. Rate-zero effects receive their advance from `4067`; there is no
equivalent rate-zero music advance. Wait counters decrement inside `4704`,
including immediately after a new wait command. This proves the source update
relationship, not exact APU write times within a frame. VBlank enqueue time,
idle-loop execution latency, backlog, and register-write cycles still need a
native trace before sample timing is claimed.

When an effect ends, `488C` clears its activity and resets its envelope/modulation.
With the effect context flag `DEF6 == 0`, it also clears global bit 6 and marks
the underlying active music channel's output flags `C1`, `AB`, or `9B` according
to its mode. This forces the appropriate music registers to be restored.

## Channel state

Each channel occupies `21` bytes. Music and effect channel structures have the
same layout; the base groups are `DF7C` and `DEF8`.

| Offset | Source use |
|---|---|
| `00` | Activity/mode and pending hardware-update bits. |
| `01`, `02` | Sequence wait and note-release counters. |
| `03..04` | Next sequence address. |
| `05`, `06` | Byte loop counters. |
| `07..08` | One retained return address. |
| `09`, `0A` | Channel-control cycle configuration and counter. |
| `0B`, `0C` | Routing/channel identity and pulse duty or wave selector. |
| `0D..10` | Modulation phase, initial delay, step counter, signed script offset. |
| `11..12` | Modulation script base address. |
| `13..14` | Modulation pitch delta. |
| `15..16` | Base pitch value. |
| `17..18`, `19..1A` | Additional pitch offsets. |
| `1B` | Cached upper hardware frequency bits. |
| `1C` | Current volume in high nibble; target volume in low nibble. |
| `1D`, `1E`, `1F` | Envelope phase, table-byte offset/configuration, and counter. |
| `20` | Packed delayed-release configuration. |

Descriptor selection clears only selected fields. In particular, it leaves the
loop/return state, modulation pointer, base pitch, and some instrument settings
retained. Production playback must model source initialization and command order;
it cannot assume every field is zero for every newly selected descriptor.

Audio initialization itself differs between titles. THPS1 `400E..4013` uses
`LD BC,011C; LD [HL+],A; DEC BC; JR NZ` after `XOR A`. The 16-bit decrement leaves
the zero flag set, so the loop clears only `DEE4`. THPS2 replaces this with two
`DEC B` loops and clears all 284 bytes `CEE4..CFFF`. The instruction probe seeds
this span with `5A` and verifies the distinction. Calling the audio initializer
must therefore be separate from creating cold machine memory.

## Modulation and envelope

`4226..42B4` runs the pitch modulation state machine. Command `D6/D7` initializes
it with an initial delay and a pointer read at `4CCF + operandByte` (a **byte
offset**, not a multiplied pointer index). Note start at `44AC` changes an armed
phase to `81`. With a nonzero delay, the next update clears the script offset and
pitch delta and initializes the delay counter. A delay of zero skips those
clears; zero and one both execute immediately, but preserve different prior state.
Phases `82` and `83` perform delay and script execution. The script address is the stored base plus
the **signed byte** at channel offset `10`.

The modulation subcommands are separate from the main sequence bytecode:

| Script byte | Behavior |
|---|---|
| `01 count delta` | Each update adds signed delta to the 16-bit modulation amount. Increment the byte counter; on equality with count, clear it and advance the script offset by three. |
| `02 offset` | Add the offset byte to the script offset and immediately decode again, without yielding. |
| `03 count` | Increment the byte counter; on equality clear it and advance the script offset by two. Yield without changing pitch. |
| Other | Set phase `80`, leaving the modulation armed but inactive until another note start. |

All counters and script offsets wrap as bytes. Count zero means equality after
256 updates. An immediate-jump cycle needs an explicit bound in a future reader.
The main command walker does not traverse these modulation scripts. The state
census now follows the scripts referenced by observed `D6/D7` commands separately:
THPS1 uses table offsets `00/02/04/06`, and THPS2 uses `00/04/06`. Each referenced
script reads exactly 11 bytes and cycles over 8 or 12 modulation updates after
the initial delay. These are invocation counts, not milliseconds. The report
retains each script's physical source range and hash, including separate banks.

`42B5..436D` updates software volume only when `(channelFlags & E0) == 80`.
Envelope phases 1, 2 and 4 implement rising, falling and release behavior; phase
3 holds. Its lookup address is `4BCF + ((configuration + phase) modulo 256)`.
The envelope counter advances by `10` each update, compares with the lookup
byte's high nibble, and changes volume only on equality. The low nibble supplies
the step. Phase 1 rises toward the target nibble; phase 2 falls toward the target
minus the following lookup byte, clamped at zero; phase 4 falls toward zero.

When a fall reaches zero, offset `20` can select a delayed release: the counter
is initialized from `value & FC`, phase becomes `80`, and volume becomes
`(value & 03) + 1`. Phase `80` decrements that counter until zero, then clears the
envelope and volume. A zero initial byte counter wraps through 255; it must not be
treated as immediate completion. Gate release at `44A0` selects phase 4 unless
the hardware-envelope mode is active. Seeded instruction checks and the native
drain comparisons below cover these state transitions; they do not establish
exhaustive reachability under every possible game request history.

The bounded instruction probe currently passes the following per-title checks:

| Check | THPS1 | THPS2 |
|---|---:|---:|
| Actual rate routine versus formula | 65,536 | 65,536 |
| Pitch routine, all 192 remainders at selected quotient boundaries | 1,600 | 1,600 |
| Software envelope state transitions | 9,600 | 9,600 |
| Hardware envelope write sequences | 384 | 384 |
| Modulation state transitions | 11,522 | 8,642 |
| Effect stop/music restoration combinations | 8 | 8 |
| Completed drains with 1, 2, or 8 VBlank enqueues | 3 | 3 |

The drain cases execute native descriptor and command processing and verify
respectively 1/3, 2/6, and 8/24 first-counter/rate passes. Source execution and
translated models agree on these bounded cases. Independent BizHawk state and
register comparison subsequently passed for the retained drain pairs below.

## Pitch and hardware output

`465A..46A7` sums the four 16-bit words at offsets `13`, `15`, `17`, and `19`,
with 16-bit wraparound. Repeated subtraction of 192 produces a remainder and an
**8-bit** quotient. The remainder selects one of 192 little-endian period words
at `4A40..4BBF`; the quotient is the right-shift count. The hardware frequency
value is `(2048 - shiftedPeriod) & 07FF`. The byte quotient wraps at pitch 49152,
so that input has the same conversion as zero. This edge is retained by the
arithmetic model rather than silently widened.

The output routines are `44F3` (first pulse), `4519` (second pulse), `4530` (wave),
and `4545` (noise). They preserve activity/mode bits and consume update flags for
routing, duty/wave, trigger, pitch and volume. `45EC` maintains the `FF25` routing
shadow. `4629` disables the wave channel, copies 16 bytes from
`4C4F + 16 * (waveSelector & 0F)` into `FF30..FF3F`, then restores its control
registers. The bounded region before `4CCF` contains eight such waves; the routine
itself does not enforce an eight-wave limit.

`46B3` writes pulse/noise envelope registers and retriggers their high control
register. It selects software-volume or hardware-envelope behavior from the
channel mode/trigger flags and applies global attenuation from `DEE7`.
`46E9` converts software wave volume to the hardware level field. The first
pulse and noise also have preset-register paths at `457D` and `4563`; their table
bases are `4C10` and `4C22`. Those paths must be included in the eventual renderer.

Remaining timing work needs a bounded capture of `3F90`, `4067`, `41AF`, `4704`,
channel state before/after, and exact writes `FF10..FF26` plus `FF30..FF3F` with
CPU cycle counts. In particular, initially empty idle calls can receive new work
from VBlank before returning. Such interrupt-crossing work needs explicit phase
or enqueue evidence before portable replay. The existing nonzero boot WAVs establish
a working emulator capture pipeline, not PCM agreement with the state sequencer.

The completed-drain hook is THPS1 `405D` or THPS2 `4062`, the conditional return
after testing the second work counter. Capture only when CPU A is zero. Preserve
all 288 driver-state bytes `DEE0..DFFF` or `CEE0..CFFF`, both pending counters,
the selected bank, and ordered hardware writes. The fixed-bank return sites
`022D`/`025E` are an alternative with additional interrupt-latency uncertainty.

The implemented [production state sequencer API](THPS12-SEQUENCER-PROPOSAL.md) keeps
this state/event layer separate from APU and PCM work.

The first [native completed-drain comparison](BIZHAWK.md#confirmed-thps12-audio-driver-oracle)
now agrees on 1,066 complete state snapshots and 2,929 ordered register writes
across the two titles. Effect overlap and native music restoration were also
observed. THPS2's restoration is included in matched drain 210; THPS1's first
restoration occurred outside the paired drains and was not compared. Both the
bounded source instruction runner and the separately translated production
sequencer match all retained native state bytes and ordered writes. A second
source-derived fixture set covers 91 logical music/effect scenarios and 10,920
enqueue/drain steps, including cold initialization and stop slots. Its expected
values come from the validated instruction runner, not additional emulator captures.
Exact interrupt/cycle scheduling, request timing and APU/PCM rendering remain open.
