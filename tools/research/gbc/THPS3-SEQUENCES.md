# THPS3 bank3F sequence state and control proof

This investigation is separate from the production packed-wave timer helper.
It uses the exact cartridge hash documented in [THPS3-AUDIO.md](THPS3-AUDIO.md)
and executes original SM83 instructions as an independent source reference.
An independently expressed state model supplies the reference for the bounded
production translation. Neither implements a cycle clock or APU renderer.

```powershell
python tools/research/gbc/thps3_sequences.py --updates 1200 --output TestOutput/gbc-thps3-sequences-1200
python tools/research/gbc/thps3_sequence_graphs.py
python tools/research/gbc/thps3_parameter_graphs.py
python tools/research/gbc/validate_thps3_sequence_model.py
python tools/research/gbc/compare_thps3_sequences_native.py TestOutput/gbc-bizhawk/thps3-sequence-natural-03
python tools/research/gbc/compare_thps3_sequences_native.py TestOutput/gbc-bizhawk/thps3-sequence-effect-01
```

## Exact entry points and state

Bank3F `4000 -> 4754` selects a primary descriptor, `4003 -> 4878` requests a
secondary effect, and `4006` runs one update. Their complete returns are `4877`,
`48D9` and `4753`. Bank3F `4009` is an ordinary instruction inside the update,
unlike the bank3D timer initializer veneer at that address.

The retained native region is all 111 bytes at `C400..C46E`:

| Bytes | Source-owned role |
|---|---|
| `C400..C416` | Pulse1, 23 bytes |
| `C417..C42D` | Pulse2, 23 bytes |
| `C42E..C445` | Wave, 24 bytes |
| `C446..C455` | Noise, 16 bytes |
| `C456..C461` | Secondary counters/cursor and selected underlying channel |
| `C462..C465` | Four primary rate dividers |
| `C466` | Retained secondary priority |
| `C467..C469` | Wave-memory control counter and pointer |
| `C46A..C46B` | Retained wave period bytes |
| `C46C` | Pulse1 order-loop marker, cleared by primary selection |
| `C46D..C46E` | Retained bytes with no bank3F read/write observed; preserve them |

Both pulse layouts begin with divider, event-duration counter, little-endian
pattern cursor, transposition, and little-endian order cursor at offsets `0..6`.
Offsets `7/8` are envelope values, `9` requests an envelope/trigger update, and
`A` is duty/length. The remaining bytes retain three parameter-stream counters
and pointers, a 16-bit accumulated pitch, and a base note. Wave and noise have
different layouts; a uniform four-channel stride would corrupt them.

The main update proceeds through pulse1 (`4006..418D`), pulse2 (`418E..435E`),
wave (`435F..44F5`), noise (`44F6..4659`), advancement of the underlying music
channel during a secondary effect (`465A..4712`), and wave-memory control
(`4713..4753`). New ordinary events can skip that channel's parameter-update
tail on the same invocation. Retain that branch order in a translation.

The broad source run observed 1,403 executed instruction starts and 316 data
readers. No hardware/APU data read occurred. Every mutable non-stack read stayed
inside the 111-byte region. Primary slot5 also read immutable fixed-ROM bytes
`0000..0006` through zero/retained pulse2 parameter pointers at readers
`42DA`, `42E6`, `42E8`, `4300`, `430C`, `431E` and `432A`. The source census
retains those exact reads; a bank-local-only parameter reader would change
behavior. This remains a context to check in a dedicated native slot5 capture.

The research `externalReads` field means outside bank3F data and the 111-byte
region; its slot5 entries are fixed ROM, not external mutable hardware inputs.

## Order and event grammar

Primary descriptors supply channel **order-list** pointers. Initialization puts
each active pattern cursor at the `00` sentinel `48F6`. On an event boundary:

- A leading pattern byte `00` fetches the next two-byte order pair
  `{transposition, patternIndex}`. The pattern pointer comes from `4A69+2*index`.
- A leading `FF` reads a little-endian replacement **order-list** address and
  consumes its first pair in the same invocation. Pulse1 also sets `C46C=FF`.
- The resulting nonzero/non-`FF` duration is followed by an event byte. Ordinary
  events consume one more instrument-index byte. Pulse/noise `FD/FE/FF` and wave
  `FE/FF` consume no instrument index. Wave has no `FD` dispatch, so that byte is
  an ordinary note there; no wave `FD` occurs in the current closed corpus.

Secondary descriptors supply an initial **pattern/event-stream** pointer,
stored directly at `C458/C459`. For example, effect2 starts at `588D` with
`1E 30 34 00 00 00`: duration30, event`30`, instrument`34`, then termination.
Its leading `00` reads two following bytes. If the high byte is zero the effect
ends; otherwise the two bytes redirect directly to another pattern. The low
byte is not checked on the termination branch. Effect30 ends in `00 0B 58`,
which loops back to `580B`. This explains why it stayed active in the 1,200-step
source trace. A hypothetical secondary leading-`FF` route needs retained order
state; no such entry was reached in these 32 complete source graphs.

`thps3_sequence_graphs.py` closes all 28 primary channel graphs with 3,813
distinct control states and all 32 secondary graphs with 137 states. Thirty-one
secondary graphs terminate and slot30 repeats. Every successor/termination is
checked by executing original `4006` instructions with explicit event-boundary
cursor/counter seeds: 1,957,805 instructions. Exact consumed source ranges and
hashes are retained in `control-flow.json`. This check proves pointer grammar
and event extents; it does not reproduce the complete sequencer's retained
instrument state or assign update counts to an audible loop.

## Instruments and parameter expiry

The source uses an 84-entry pattern-pointer table at `4A69`, a 62-entry shared
instrument-pointer table at `4B11`, and a 19-entry noise-pointer table at `4B8D`.
Their consumers and channel usage determine the descriptor interpretation:

| Channel | Descriptor bytes | Fields in source order |
|---|---:|---|
| Pulse1 / pulse2 | 9 | Duty/length, envelopeA, envelopeB, note-offset pointer, pitch-delta pointer, pitch-mode pointer |
| Wave | 10 | Level pointer, alternate-level pointer, note-offset pointer, pitch-delta pointer, pitch-mode pointer |
| Noise | 7 | Immediate length, envelopeA, envelopeB, polynomial pointer, control pointer |

The wave descriptor's second word is copied to `C438/C439`. Wave event `FE`
installs it as the active level pointer and resets its counter to1. It is an
alternate level script, not an unused envelope or PCM address.

There are 50 actual channel/instrument interpretations in the closed event
graphs. Their 154 parameter graphs contain 496 conditional expiry successors,
including ten alternate wave-level scripts activated by `FE`;
seven shared wave-memory scripts contain 440 more. `thps3_parameter_graphs.py`
checks every descriptor's installed native fields and every expiry successor
against original instructions, retaining exact source ranges and hashes in
`parameter-flow.json`. Including the earlier event graph and one forced boundary
probe, it executes 2,425,580 original instructions.

Pointers retain the current payload address. Each reached parameter tail
decrements its byte counter. On `1 -> 0`, it skips the current payload (one or
two bytes), reads the next duration, and follows one little-endian redirect if
that duration is zero. It then retains the new payload pointer and duration.
Counter0 wraps to255; a redirected duration0 remains0. A new ordinary event
installs counters1 and jumps past the parameter tail in that update. Initial
payload pointers can therefore deliberately precede the first actual payload
and need not mark a standalone asset start.

Exactly one graph requires its event lifetime to bound ownership: pulse2
instrument57's pitch stream starts at `59A5`, advances through deltas `FFFE`,
`FFFB`, `FFF6`, then holds `FFEC` for255 reached tails at `59B1`. Forcing that
hold to expire follows the zero redirect at `59B3` into fixed ROM0000. A separate
explicit seeded probe confirms native counter225 and pointer0001; it does not
classify fixed ROM code as part of the instrument. All39 retained source traces
show this instrument only in effects12/14/17/20/21, with 150 long-hold boundary
snapshots and counters223..255. No actual captured input reaches expiry1 there.
This bounded observation does not prove every possible overlapping request has
the same lifetime.

## Independent complete state model

`thps3_sequence_model.py` expresses primary selection, the exact secondary gate,
four distinct channel tails, background music cursor advancement during effects,
and shared wave-memory control as state operations. It executes no SM83 code.
Input is all111 native bytes; output is the full new state and ordered
`{source PC, APU register, value}` writes. Source reads resolve exact bank3F or
fixed ROM. All111 driver fields are preserved and updated separately. Payload
pointers into mutable memory, including aliases of the driver state, fail
explicitly: those aliases would require native instruction-level read/write
ordering, beyond this bounded ROM-data translation. No actual retained payload
reader uses RAM; primary5's low addresses are immutable fixed ROM. A failed
operation restores its input state.

Pulse/wave pitch accumulation wraps at16 bits. Note plus stream offset wraps at
8 bits before indexing the period table at `48F7`. Mode0 uses accumulated pitch
alone; mode2 adds it to the table period; other modes use the table period alone.
The emitted high period byte is masked to three bits. Parameter tails run each
time control reaches them, independently of whether the slower event divider
expires. Noise has its own polynomial/control scripts, without pulse pitch math.

Envelope commands preserve register ordering and channel-specific branches.
Pulse `FD` can emit the current envelope twice in one update through its action
and pending-trigger tail. Noise `FE` writes envelope/trigger and skips its
parameter tail; noise `FD` only sets the pending flag and also skips that tail.
Noise's ordinary tail writes `FF20=80` after a pending trigger and `FF20=00`
otherwise. Wave `FE` swaps level scripts and continues its parameter tail.
Shared wave-memory control writes only when its separate counter expires:
disable DAC, write one source register/value pair, re-enable DAC, and retrigger
using the retained masked period. These are untimed writes, not rendered sound.

The bounded validator retains three independent evidence sets in
`model-validation.json`:

| Evidence | Compared scope | Result |
|---|---|---|
| Hashed original-instruction sweeps | 50,750 calls across7 primary +32 secondary scenarios | All111 bytes and670,780 ordered writes match; both implementations read exactly the same4,368 immutable source addresses |
| Raw native music/effect pairs | 844 operations across natural03 and effect01 | All111 bytes and11,116 ordered writes match; no excluded pair or outside write |
| Fresh explicit source-state cases | 3,813 primary edges,137 secondary edges,496 parameter edges,440 wave-memory edges,1 forced fixed-ROM case,21 warm initializations,480 priority cases,12 pitch cases,3 counter cases,4 explicit `FD` cases | 48,381 writes /2,432,686 original instructions match |

Four further assertions prove failed-operation rollback for invalid selectors
and unsupported mutable source pointers. The four `FD` source cases use the
immutable bytes `3F:4C80 = 29 FD 29` as explicitly restored pattern context;
they do not classify those bytes as an authored `FD` event. The actual closed
event corpus has no `FD`, so these source-controlled cases exercise branches
that the natural songs/effects do not reach.

The model does not claim CPU return-register equivalence: the separate original
instruction versus BizHawk comparator above proves that context. Its arithmetic
and pointer proof also does not establish wall-clock update scheduling, hardware
envelope behavior or PCM.

## Production API and event export

`GbcThps3AudioSequencer` preserves the native region through copied, read-only
snapshots and returns ordered writes with source PC, code/mapped bank, phase and
monotonic ordinal. Its operations are `CreateCold`, `Restore`, `CaptureState`,
`InvokeNativeInitialize`, `SelectPrimary`, `RequestSecondary`, and `AdvanceUpdate`.
Cold initialization starts with explicitly zeroed driver bytes and invokes
primary0. Warm initialization invokes primary0 against the retained state;
untouched bytes such as `C46D/C46E` remain unchanged. **Primary0 initializes; it
is not a stop command.** Selectors are direct bank3F entries, outside the game
enable/queue/mode wrapper. No register shadow or deferred selector is required
by these three entry points because they never read hardware or queue a request.

Each operation bounds source reads and register writes. Cancellation, unsupported
mutable payload pointers, write-ordinal exhaustion and failed bounds restore
all111 bytes and the starting ordinal. The catalog supplies a private verified
32KiB fixed-ROM/bank3F view; it does not expose the full cartridge.

`GbcThps3AudioSequences.json` contains expectations from raw native observations
and original SM83 instructions, with no translated model in the builder. Focused
production coverage comprises844 native pairs,39 continuous source scenarios /
8,630 calls, and522 warm/priority/pitch/counter/envelope/fixed-ROM cases. The
separate research verifier retains the larger 50,750-call and5,407-case proof.
The first production compile succeeded; coordinated behavior-test results are
recorded after that test run completes.

The shared `gbc-audio-events` command accepts THPS3 `--music 0..6` and optional
`--effect 0..31`. Preferred `--steps` retains `--vblanks` as an alias for existing
callers. THPS1/2 still enqueue and drain their frame/rate work per step; THPS3
calls `AdvanceUpdate` once per explicit update. Its manifest uses `updates` and
does not assign a frame/cycle duration.

The fixed five-file plan contains initial/requested/final111-byte snapshots,
`gbc-audio-events.json`, and its manifest. JSON retains native initialization,
primary-selection and optional gated-secondary writes, plus full hex/hash state
after every update. The manifest includes all7 primary/32 secondary descriptors
and the exact hashes of allowed ROM source ranges. Those ranges are explicitly
not labeled consumed or exclusive asset extents. Publication follows full-plan
preflight, source-alias protection and bounded serialization (65,536 events and
32MiB total), then transactional file writes.

```powershell
dotnet TestOutput/gbc-build/bin/NeversoftMultitool/debug_net10.0/NeversoftMultitool.dll gbc-audio-events $rom --music 1 --effect 2 --steps 120 -o TestOutput/gbc-integration/thps3-audio-events
python tools/research/gbc/validate_thps3_audio_events_export.py TestOutput/gbc-integration/thps3-audio-events
```

The actual-export validator executes original4000/4003/4006 instructions and
checks all states, ordered writes, source-read counts, catalog/header/source
metadata and complete output membership. It imports no translated state model.

## Priority and restoration

The secondary gate at `4881` accepts immediately if `C45F==FF`. Otherwise it
computes the byte expression `(oldPriority - 1 - requestedPriority) & 80` and
accepts when that bit is nonzero. Preserve the wrapping arithmetic, rather than
substituting an unproved comparison for arbitrary restored state bytes.

`C45F/C460` points at pulse2 (`C417`) or noise (`C446`). The selected channel
uses the secondary counters and pattern cursor while generating register writes.
The original primary counters/order/pattern cursor advance separately in the
late `465A` path. On effect termination `C461` becomes `FF`, and `4710` changes
the low target byte `C45F` to `FF`; the high byte remains retained. Replacement
and termination also set source-specific envelope/trigger fields. This is more
than restoring a frozen copy of the channel's pre-effect state.

## Bounded source and native observations

The source sweep covers all seven primary slots and 32 secondary slots, each
secondary over primary1 after 120 explicit updates. There are 46,800 post-request
updates, plus 3,840 prefix updates: 20,772,476 original instructions and 670,780
ordered APU writes. Gzip JSON retains every full state, CPU result and event;
39 traces occupy 10,771,445 compressed bytes / 107,895,406 decoded bytes. The
census records each hash and decoded extent. No full 111-byte/CPU/APU-output
state repeated within a scenario's 1,200 updates. This does not contradict the
smaller command-control graph closure above.

The hidden private BizHawk captures retain exact entry/return SP, caller return
address, all AF/BC/DE/HL inputs/results, 111 state bytes, queue/mode context,
wrapper cycle counters and A sampled before verified APU-writing instructions.
Every complete pair is replayed from its recorded input state; counters and
pointers are never reconstructed. No pair was excluded and no APU write fell
outside an operation in the retained runs below.

| Capture | Native context | Matched operations / writes | Original instructions |
|---|---|---:|---:|
| `thps3-sequence-natural-03` | Primary1 at frame619; 500 updates from frame600, no selector intervention | 501 / 6,614 | 204,417 |
| `thps3-sequence-effect-01` | Primary1 already active; gated effect2 and restoration | 343 / 4,502 | 140,262 |
| `thps3-sequence-natural-01` | Earlier boot/primary0 window, **not primary1 music** | 502 / 6,558 | 205,024 |
| `thps3-sequence-natural-02` | Later active music window plus natural Start effect; primary selection occurred before capture | 501 / 6,630 | 205,256 |

The controlled effect run changes one actual `21EA` selector argument from
25 to 23 at frame1520. The original enable gate, queue and effect priority gate
then accept effect2 at frame1521. Pulse2 restoration occurs at frame1551, on the
31st subsequent update, inside a matched operation. The ordinary A button also
queues effect2 at frame1501; both native secondary requests are captured and
replayed, so the controlled request is a real overlapping/repeated request.
The run continues for 120 updates after the controlled acceptance. No queue,
driver RAM, PC, SP or ROM was edited.

Reproduce with a fresh directory and the canonical `$rom` path from the audio
document:

```powershell
python tools/research/gbc/run_bizhawk_probe.py $rom --output TestOutput/gbc-bizhawk/thps3-sequence-natural-04 --thps3-sequence-oracle natural --frames 1800 --timeout 180 --audio
python tools/research/gbc/run_bizhawk_probe.py $rom --output TestOutput/gbc-bizhawk/thps3-sequence-effect-02 --thps3-sequence-oracle effect --frames 1800 --timeout 180 --audio
```

The WAV files are native mixed-run recordings, not portable PCM render parity.
Bank3D
sequence translation, queue/mode switching, interrupt scheduling, CH3 access and
DAC/mixing/filtering remain separate requirements for complete music playback.
