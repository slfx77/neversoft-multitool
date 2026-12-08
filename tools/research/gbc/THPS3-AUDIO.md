# THPS3 GBC audio source and streamed-wave evidence

`thps3_audio.py` requires the exact imported THPS3 cartridge hash
`1320a14ccfcd0e36a578620ea943da13655f85ed2a99f31eb96bd43b7bde57ec`.
It inventories source selectors, both sequence drivers and eight wave streams;
checks the complete stream copies against original instructions; and exports
exact wave-RAM blocks plus unpacked digital nibbles under `TestOutput/gbc-thps3-audio`.
The production `GbcThps3AudioCatalog` and `GbcThps3WaveStream` now implement
the bounded catalog and untimed wave request/timer state. Separate bank3F and
bank3D sequence interpreters now retain complete native state and ordered
untimed writes. `GbcThps3AudioProgram` adds explicit game queue and mode
operations over restored state, separate startup cartridge-control effects,
and an explicit complete timer bus with caller-supplied FF8B/STAT observations.
Interrupt scheduling and an independent PCM renderer remain unfinished.

```text
python tools/research/gbc/thps3_audio.py
python tools/research/gbc/thps3_audio.py --native-run TestOutput/gbc-bizhawk/thps3-wave-stream-02
```

The report records raw descriptor bytes, physical offsets, source hashes and
read extents. The final command verifies a real retained native capture without
deriving expected events from its exported register values.

## Game selections and two drivers

The 43 two-byte records at fixed-bank `2140..2195` feed `21EA`. That routine
first compares the logical selector with `C976`; an equal value returns. Flag
bit 0 chooses the enable byte `C974` instead of `C975`. If enabled, an entry with
bit 0 clear becomes the retained logical selection. Queue B is
`(flags & 80) | ((flags >> 1) & 1)` and queue C is the second record byte.
`21C6` appends C/B to the queue at `C97F`, bounded to 16 records by `C97C`.

The consumer `2259` selects a driver through `2294`: `C977 != 0` selects bank
`3D`; zero selects bank `3F`. The `RST00` dispatch words at `227A..2283` select
`22E2`, `22EE`, `22FA`, `2309`, or `232B` using queue B masked with `7F`.
The first two call `4000` or `4003` with E=C. Before either call, `22B2` compares
queue bit 7 with the current mode, stops/updates the old driver, disables timer
interrupts when leaving mode3D, changes `C977`, selects the new bank, conditionally
initializes its timer, and initializes its sequence0. A single bank3D profile
would miss the ordinary music driver and would misinterpret shared RAM.

| Entry or table | Bank3D | Bank3F |
|---|---|---|
| Primary selection `4000` | Veneer to `45EE` | Veneer to `4754` |
| Secondary selection `4003` | Veneer to `46B4` | Veneer to `4878` |
| Sequence update `4006` | Veneer to `400C` | Actual routine begins at `4006` |
| `4009` | Timer initializer veneer to `4753` | Ordinary sequence code; **not** an initializer |
| Four-channel descriptors, stride14 | `485A..4A19`, 32 records | `4A07..4A68`, 7 records |
| Pattern pointer table | `4A1A` | `4A69` |
| Secondary effect records, stride4 | Verified slot 31 at `4850`; following six bytes unresolved | `4987..4A06`, 32 records |

Each primary descriptor starts with a rate divider and channel mask. Pointers
for active pulse1/pulse2/wave/noise channels follow in packed mask order. A clear
mask bit preserves that channel's state. Bank3F additionally consumes two words
when the wave bit is set: a wave-control/envelope pointer and a 16-byte wave-RAM
source. Bank3D leaves the corresponding descriptor tail unread. The tool retains
those differences and unread bytes explicitly. Primary selections are not all
music: many bank3D entries are short effects.

Secondary records contain `{u8 priority,u16 initialPattern,u8 channel}`; native channel
value2 selects pulse2 and value3 selects noise. They retain an effect state apart
from the underlying channel and apply a priority comparison before replacing it.
The pointer starts directly at duration/event bytes: bank3F effect2 at `588D`
begins `1E 30 34 00` (duration30, note`30`, instrument`34`, pattern end). It is
stored in `C458/C459`, unlike the primary channel order-list pointers. The public
secondary field is `PatternAddress`; the initial catalog called it `OrderAddress`
before this source trace established the distinction. Raw source addresses and
hashes were unchanged by the correction.
Bank3D's secondary routine branches to streamed waves for E below 31, but its
actual wave table has eight records. Values 8..30 would walk into payload bytes;
the comparison constant 31 is not a table count. E>=31 uses the other table, whose
only verified bounded record here is slot 31. No unsupported slots are invented.

Primary update uses per-channel divider and event counters. Order-list pairs
provide a transposition byte and pattern-table index; the pattern interpreter
then consumes duration/event bytes. Its leading `00` requests the next order
pair, while leading `FF` reads a little-endian order-list redirection. Event values
`FF`, `FE`, and `FD` have special hold/retrigger/envelope behavior; ordinary events
also select instrument data. The branches differ by channel and driver. The
current report retains the starts and source instruction excerpts; it does not
claim complete command/loop extents, equivalent rates across drivers, or full
sequence state translation.

Normal VBlank vector `0040 -> 0771` calls the queue/update consumer at `07D1`.
The custom display loop also calls it at `1F6F`. Its update calls must be retained
as native invocations rather than assigned an unconditional display-frame clock.

## Eight direct wave streams

Bank3D `4724` addresses six-byte records at `54BE + E*6`. Each record is
`{u8 priority,u16 source,u16 blockCount,u8 bank}`. The first referenced payload is
at `3D:54EE`, exactly after eight records, independently closing the table.

| Slot | Priority | Source | Blocks | Exact copied bytes |
|---|---:|---|---:|---:|
| 0 | 0 | `3D:54EE` | 1 | 16 |
| 1 | 0 | `3D:54FE` | 253 | 4,048 |
| 2 | 0 | `3D:64C6` | 217 | 3,472 |
| 3 | 0 | `3E:4000` | 188 | 3,008 |
| 4 | 0 | `3E:4BB4` | 189 | 3,024 |
| 5 | 1 | `3E:5780` | 117 | 1,872 |
| 6 | 1 | `3E:5EC4` | 253 | 4,048 |
| 7 | 1 | `3E:6E88` | 244 | 3,904 |

A priority 0 request returns if `C46E` is already nonzero; priority 1 can replace
it. `476C` stores sample bank at `C46A`, pointer at `C46B/C46C`, remaining blocks
at `C467/C468`, and sets `C469`. It enables wave routing, sets `NR31=80`,
`NR32=20`, `NR33=00`, and enables the timer interrupt in IE. The setup uses DI/EI
around pointer/count publication; its order matters if interrupts are modeled.

The timer path `0050 -> 095E` only streams while `C977` is nonzero. It returns
without a copy if the count is zero. Otherwise it decrements the count, clears
`C469/C46E` when this is the final block, advances the source pointer by 16, changes
the ROM bank, and writes the **unmodified source bytes** to `FF30..FF3F`.
The exact audio-write order for every copied block is:

1. `NR51=BB`, `NR30=00`, another `NR30=00` through `[DE]`.
2. Sixteen source bytes to wave RAM in ascending address order.
3. `NR30=FF` through `[DE]`, `NR30=80`, `NR34=87`, `NR51=FF`.
4. Restore the saved FF8B shadow through the mapper. On the final block, write
   `NR51=BB` again. Explicit actual mapping and FF8B can differ at entry.

All eight streams end by count; this route has no loop command. Some exact
count-driven read spans overlap a following source payload by 8 or 12 bytes.
The final block is still copied and retriggered before channel3 is unpanned.
Consequently neither the next source pointer nor `blockCount*32` establishes an
audible sample duration. The tool reports the copied span and overlaps directly.

The `.wave-ram-blocks.bin` files preserve packed source bytes. The
`.u4-memory-order.bin` files expand upper then lower nibbles as values 0..15.
These are digital wave-memory values, not signed PCM. Wave RAM holds 32 four-bit
values, but a trigger initially exposes the retained sample buffer and first
reads sample index 1. A renderer must preserve that access behavior and DAC/mixer
state. [Pan Docs audio registers](https://github.com/gbdev/pandocs/blob/master/src/Audio_Registers.md)

## Timing and representative native comparison

`4753` writes TIMA=TMA=`E0` and TAC=`04`. The reload difference is 32 timer
increments. With CGB double speed, this timer selection nominally requests 256
interrupts/second. `NR33=00` and `NR34=87` select wave period value`700`, whose
nominal digital sample rate is 8,192 values/second. These agree at 32 values per
nominal block, but that arithmetic does not fix actual write times.
[Pan Docs timer registers](https://github.com/gbdev/pandocs/blob/master/src/Timer_and_Divider_Registers.md),
[CGB speed control](https://github.com/gbdev/pandocs/blob/master/src/CGB_Registers.md),
[wave period registers](https://github.com/gbdev/pandocs/blob/master/src/Audio_Registers.md)

The original timer routine executes EI before changing the sample bank, and its
epilogue waits on two STAT conditions at `09FF/0A05`. Interrupt
latency, routing changes, DAC toggles, retriggers, sample-buffer ordering and final
unpan all affect audible output. No equally spaced block renderer is validated.

`thps3-wave-stream-02` is a private hidden BizHawk run using the original ROM and
unchanged vendored configuration. A single native `21EA` call had A changed from 2
to the source-owned game selector 40 at frame 1238. The original enable gates were
`01/01`; original code queued B=`81`, C=`06`, selected the driver and streamed
slot 6. No queue, source pointer, count, PC or SP was edited.

- All253 blocks completed at frame 1297. The comparison matches all 5,825 ordered
  APU writes: five setup writes and 5,820 timer writes, including repeated writes
  and the final unpan.
- The setup's eight native state bytes and 253 complete eight-byte timer states
  match 30,398 executed source instructions. Replay starts from the retained
  pre-setup state and NR51; each timer call supplies only the observed interrupted
  ROM bank. Counts, pointers and output values are never reconstructed.
- Independently expressed source assertions cover all 1,462 blocks across all
  eight streams, including zero-count no-op, final flags and bank restoration.
- Exact native callbacks sample A before verified `E0/E2/12/77` writes. Wave RAM
  bus reads are not used as a raw-event oracle.
- Native block-entry counter deltas have median 8,192, minimum 7,525 and maximum
  8,763; only 93 of 252 deltas equal 8,192. The installed managed `Gameboy` wrapper
  exposes clock rate 2,097,152 and 35,112 counter units/frame, so the log preserves
  these wrapper units rather than labeling them CPU T-cycles. Current KEY1
  backing snapshots are`FE`; exact independent speed/PPU state remains relevant
  before a portable cycle model is implemented.
- The captured mixed WAV is nonzero, stereo16-bit/44.1kHz. It is native emulator
  output for the whole run, not a decoded standalone clip or PCM parity result.

The earlier `thps3-wave-stream-01` also completed 253 blocks and 5,825 writes. It
lacked the retained pre-setup NR51 field and is not used for full setup replay.

Reproduce with a fresh run directory:

```powershell
$rom = "Sample/Builds/Tony Hawk's Pro Skater 3 (GBC - Variants)/Variants/1320a14ccfcd0e36a578620ea943da13655f85ed2a99f31eb96bd43b7bde57ec/game.gbc"
python tools/research/gbc/run_bizhawk_probe.py $rom --output TestOutput/gbc-bizhawk/thps3-wave-stream-03 --thps3-audio-stream --frames 1800 --capture-every 300 --timeout 120 --audio
python tools/research/gbc/thps3_audio.py --native-run TestOutput/gbc-bizhawk/thps3-wave-stream-03
```

## Production catalog and timer inspection

`GbcThps3AudioCatalog.Load` accepts only the exact one-MiB cartridge hash above
and validates the cartridge header. Its immutable descriptors retain all 43 game
selectors, both primary tables, both bounded secondary tables, the unread
descriptor bytes and the six unresolved bank3D secondary-tail bytes. Copy getters
expose the original tables, descriptors, count-driven packed streams and unsigned
memory-order nibbles. A source pointer is never extended to its next neighbor.

`GbcThps3WaveStream.Restore` retains all eight bytes at `C467..C46E` plus a write
ordinal. `RequestStream(slot, preSetupNr51)` runs the original priority gate and
setup semantics. `ServiceTimer(interruptedBank, streamingModeEnabled)` performs
one explicit timer service, returning its source block, restored bank, immutable
state and ordered APU writes. Each write identifies phase, executing instruction,
code bank and mapped bank. All public operations roll back state and ordinal on
bounds, cancellation or source-validation failure. Active pointer/count pairs
must resolve within a catalog resource; disabled-mode and zero-count no-ops retain
all bytes, including stale pointers and the opaque `C46D` byte.

The helper does not execute the game selection queue, driver switching, timer
register initialization, IE/DI/EI or nested interrupts. Its explicit inputs retain
those boundaries rather than assigning a clock to the timer steps.

`gbc-audio-streams` exports all eight resources, or one selected resource:

```powershell
NeversoftMultitool gbc-audio-streams $rom -o TestOutput/gbc-integration/thps3-audio-streams
NeversoftMultitool gbc-audio-streams $rom --stream 6 -o TestOutput/gbc-integration/thps3-stream-06
python tools/research/gbc/validate_audio_streams_export.py TestOutput/gbc-integration/thps3-audio-streams
```

The manifest contains source hashes, full catalog descriptors, selected streams,
artifact hashes and the exact inspection policy. Each resource starts independently
with eight zeroed bytes and write ordinal zero, requests once with `NR51=FF`, then
services exactly its stored block count with interrupted bank `3D` and streaming
mode enabled. These are declared inspection inputs, not inferred native timing.
Per-resource output contains `descriptor.bin`, `wave-ram-blocks.bin`,
`u4-memory-order.bin`, `final-state.bin` and `timer-events.json`. The trace records
initial/requested/final states, setup writes and every timer step. Shared raw
selector tables and both driver tables accompany the manifest; no WAV is exported.

The complete eight-resource plan contains 47 files, 1,462 timer steps and 33,674
APU writes. The command bounds the complete batch to 65,536 events and 32 MiB,
preflights every destination and source alias before materializing, finishes all
serialization before publication, and uses transactional source-protecting writes.

The independent `GbcThps3Audio.json` fixture is generated from original instructions
and the separate retained native capture. It covers all 1,462 source timer blocks,
72 priority/routing/canary cases and the native 253-block / 5,825-write observation.
The actual-export verifier independently executes `4009`, the real `4003` request
gate and each `095E` timer call, comparing full catalog/source/output membership
and exact state/register metadata. It preserves the explicit fixed `STAT=1`
epilogue input and narrow `2150` bank mapping; it supplies no cycle or APU model.

The coordinated GBC suite passed all 152 tests with no failures or skips after
the secondary `PatternAddress` metadata correction and shared bitmap additions.
The corrected eight-resource export at
`TestOutput/gbc-integration/thps3-audio-streams-pattern-metadata` contains
47 files / 8,808,902 bytes.
Its independent verifier matched every source/table/nibble artifact, catalog and
header field, eight-byte state, and all 33,674 ordered events against 176,165
original instructions. The report is
`TestOutput/gbc-integration/thps3-audio-streams-pattern-metadata-native-validation.json`; both the
cartridge and exported inputs remained unchanged. This source-instruction replay
is distinct from the retained 253-block native emulator comparison above.

## Remaining sequence and renderer work

`GbcThps3AudioProgram` now provides explicit `SelectGameSound` and
`ProcessQueuedRequests` operations preserving all driver bytes `C400..C46E`,
enable/mode/queue bytes `C974..C99E`, selected bank, routing and timer inputs. The
two driver modes share addresses with different meanings; switching mode must
execute the original stop/update/interrupt/init sequence. Scheduling, CH3 trigger/
access semantics, DAC mixing and filtering need independent validation before a
WAV API is added.

The separate [bank3F sequence investigation](THPS3-SEQUENCES.md) now closes the
order/pattern control graphs, checks typed parameter readers, and validates an
independently expressed 111-byte state model against original instructions and
native music/effect observations. Its bounded production sequencer and shared
audio-events CLI preserve immutable snapshots and ordered untimed writes;
the sequence document records their validation status. The separate
[bank3D investigation](THPS3-SEQUENCES-3D.md) adds all111-byte source/native
sequence parity, explicit current NR51/IE inputs, DI/EI metadata and checked
shared-stream boundaries. Its subsequent source pass closes all 51 primary
channel graphs, the secondary graph and 98 typed parameter graphs, with 648
full-state original/arithmetic boundary checks. The separate
[fixed-bank wrapper investigation](THPS3-AUDIO-WRAPPER.md) checks queue policy
and the native bank3F-to-bank3D handoff against a separately expressed model.
Its Restore-based `GbcThps3AudioProgram` is exposed through `gbc-audio-program`.
The startup `DEC [0000]` path now emits separate cartridge-control writes with
shared global ordinals, cumulative bounds and transactional rollback. Eight
native DEC address/order pairs and the pinned MBC5 implementation support that
boundary; `E0` is explicitly instruction/read-derived because the native write
callback has no value arguments. Native entry IF and the later observed IF read
remain distinct inputs, with no inferred transition. Five startup and seven CLI
facts pass, and four actual exports plus five rejection cases pass alongside
the prior bank3D/wrapper tests. The wrapper document records exact counts,
artifacts and source-read qualifications.

The complete [timer operation](THPS3-AUDIO-TIMER.md) is now available through
the same restored program and strict CLI `timer` inputs. It retains actual
mapping separately from explicit FF8B, consumes both STAT loops exactly, and
returns all27/28 active bus writes with checked global ordinals and untimed
source EI/RETI boundaries. All1,413 retained native timer scopes and25 source
cases are in the new production golden. The coordinated52-fact suite passes,
including ten new timer facts and21 existing audio regressions. Ten actual
exports and seven rejection cases pass with1,832 bus writes,322 STAT reads and
16 interrupt actions compared against original instructions. Previous wave
helper/export behavior remains intact. Native invocation timing, channel3
internal playback state and the APU/renderer work remain separate.
