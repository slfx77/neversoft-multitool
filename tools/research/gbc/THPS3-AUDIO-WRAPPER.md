# THPS3 fixed-bank audio selectors, queue and driver handoffs

This investigation covers fixed-ROM `2196..233A` for cartridge SHA256
`1320a14ccfcd0e36a578620ea943da13655f85ed2a99f31eb96bd43b7bde57ec`.
It complements the implemented [bank3F](THPS3-SEQUENCES.md) and
[bank3D](THPS3-SEQUENCES-3D.md) sequence operations. The bounded production
wrapper is implemented as `GbcThps3AudioProgram` and exposed by the explicit
restored-state `gbc-audio-program` CLI. Actual exports match independently
executed original instructions, including separate startup cartridge-control
writes with caller-supplied hardware read values.

## Owned boundary

Every operation retains **154 bytes**: the 111 driver bytes `C400..C46E`
and 43 wrapper bytes `C974..C99E`. Current NR51, IE, IF and ROM mapping are
explicit additional inputs. The shared driver region carries different
meanings in each mode; switching must pass the actual retained bytes through
the old and new driver calls. No zero-filled startup state is inferred.

| Bytes | Source role |
|---|---|
| `C974`, `C975` | Effect and music enable bytes; source tests zero/nonzero |
| `C976` | Retained logical selector; equality checked before enable gates |
| `C977` | Driver mode; mapping uses zero/nonzero, switch equality uses bit7 |
| `C978` | Pause byte |
| `C979..C97A` | Retained context, preserved by the bounded wrapper |
| `C97B`, `C97C` | Queue publication flag and record count |
| `C97D..C97E` | Append pointer |
| `C97F..C99E` | Sixteen two-byte records, stored value C then command B |

`21EA` accepts the 43 cataloged logical selectors. Table flag0 chooses the
enable byte; only a clear flag0 updates `C976`. Command B is
`(flags & 80) | ((flags >> 1) & 1)`, and C is the second table byte. `21C6`
returns when count equals16 before reading the append pointer. Otherwise it
clears the publication flag, increments the count, writes C/B, advances the
pointer and sets the flag. **A newly retained selector can survive a full
queue's append rejection**, because selector retention happens first.
Malformed restored counts/pointers require a separate rejection boundary;
the source's literal equality check is not a count-normalization policy.

`2259` maps the driver with ordered `FF8B` then `2150` writes. It drains a
published nonempty queue in stored order using the five source dispatch
targets, resets count and append pointer while preserving payload and the
publication flag, then calls one driver update unless paused. Entry mapping
may be a game bank: the drain owns the initial driver map.

| Command `B & 7F` | Literal behavior |
|---|---|
| 0 | Switch if bit7 differs, select primary C, clear pause |
| 1 | Switch if bit7 differs, request secondary C, clear pause |
| 2 | If already paused, return; otherwise primary0 and clear pause |
| 3 | In bank3D, primary0 without changing pause. In bank3F, set pause and write its six mute registers |
| 4 | In bank3D, return. In bank3F, clear pause and write NR50=`FF` |

`2227`, `223B` and `224A` enqueue commands2,3,4. The stop enqueue also writes
retained selector=`FF`, even if append rejected the full queue.

`22B2` preserves this exact switch order: old primary0, old update, clear
timer bits in IE/IF if leaving nonzero mode, install `B & 80`, map the new
driver, initialize the timer if entering bank3D, then new primary0. The
old update can itself request a stream; the wrapper cannot skip it as an
alleged stop optimization. Original initialization at `2196` resets the
wrapper queue/pause/selector, maps bank3D, initializes its timer and selects
primary0, while retaining unowned driver bytes.

## Independent original and arithmetic checks

`thps3_audio_wrapper.py` executes original SM83 instructions with an explicit
mapper and a private stack. Mutable reads/writes are bounded to owned state
and hardware. It retains every nested driver entry and all154 before/after
bytes. `thps3_audio_wrapper_model.py` separately expresses wrapper arithmetic
and composes the already checked 3D/3F semantic models; it executes no SM83
instructions. Original outputs supply all expected values.

`validate_thps3_audio_wrapper_model.py` passes **2,522 source cases**,
**266,735 original instructions** and **8,880 ordered hardware/mapper writes**:

| Case family | Count |
|---|---:|
| All43 selectors × both modes × four enable pairs × equal/different retained selector × counts0/15/16 | 2,064 |
| Append boundaries and seven command bytes | 42 |
| Stop/pause/resume enqueue boundaries | 18 |
| Initialization and queue reset | 4 |
| Both switch directions and equality, with explicit NR51/IE/IF combinations | 192 |
| Mode/pause-dependent direct control dispatch | 18 |
| Published/unpublished, paused and ordered mixed-mode queue drains, including sixteen records | 168 |
| Timer IE/IF bit clears | 16 |

All154 bytes, resulting mapping/hardware, write order and every nested driver
input match. Inputs use retained native profiles with explicit branch seeds
and queue canaries. This establishes source semantics, not native reachability
of every combination or hardware timing. Original cases and comparison metadata
are retained in `TestOutput/gbc-thps3-sequences-3d/wrapper-model-validation.json`.

## Native captures

`run_thps3_audio_wrapper_probe.py` launches a copied, hidden installed BizHawk
runtime with the registered ROM and original gameplay inputs. It makes no
selector, register, memory or CPU intervention. ROM and vendor config bytes,
hashes and timestamps are checked unchanged. Fresh capture roots carry `.keep`.
Bank/fingerprint-gated callbacks pair Select, Append, Drain, Switch, both
sequence drivers, shared stream setup and timer scopes using SP/saved return.
They retain all154 bytes, AF/BC/DE/HL, exact hardware read inputs, instruction
bytes, ordered mapper/hardware writes and interrupt observations.

| Capture | Windows / stop | Complete native scopes | Original-source comparison |
|---|---|---:|---|
| `thps3-audio-wrapper-01` | 1200..1260, 2400..2460, 3000 onward; 240 drains at frame3120 | 1,019; 16,482 raw writes; 26,298 observations; 84.910s | 1,012 uninterrupted scopes, 256,294 instructions, 19,008 compared write instances; seven interrupted timer parents excluded |
| `thps3-audio-wrapper-02` | 2460 onward; 240 drains | 1,376; 2,881 raw writes; 18,776 observations; 119.123s | 1,374 uninterrupted scopes, 211,824 instructions, 5,242 compared write instances; Drain70 and Update77 excluded |
| `thps3-audio-wrapper-03` | Startup onward; 240 drains | 521; 3,671 raw LD-observed writes; 5,131 observations; 94.797s | 504 supported uninterrupted scopes, 196,570 instructions, 6,611 compared write instances; two interrupted scopes and fifteen zero-pointer scopes excluded |

All three completed with every recorded scope paired. Parent and child scopes are
replayed separately, so compared write instances must not be presented as
unique raw writes. All nonexcluded scopes match the full154 bytes, GPRs,
hardware inputs/outputs and source write order. The native stack/return
pair is checked; original replay stops before the captured RET/RETI using a
private stack rather than executing the caller. Timer STAT values come from
the native CPU's post-read A. Interrupt-bearing parents retain explicit
exclusions; their captured outputs are never copied into predictions.

Run01 observes only equal-mode switches. Retained gameplay RAM established
mode0 at frame2475 and mode80 by frame2700, motivating the distinct run02
window. **Switch71 at frame2494 changes bank3F to bank3D and matches all154
bytes plus its 38 ordered writes.** Its enclosing Drain70 and nested Update77
contain timer interrupts and remain exclusions. The uninterrupted Switch is
checked independently. This does not claim complete interrupted-parent parity.

The separate arithmetic model also matches **737 native wrapper scopes**
across those runs: 711 drains,13 appends,12 switches and one logical selector.
That includes the actual forward mode-changing switch. Original and semantic
checks both retain native DI/EI instructions at their exact relative write
ordinals; those are untimed actions, not an interrupt scheduling claim.

Startup run03 observes the reverse switch at **frame20 / Switch51**, but it
does **not** establish complete native parity for that switch. Initial native
`C45F/C460` is `0000`. At bank3D `4541: DEC [HL]`, the original source reads
immutable ROM byte `E1` at `0000` and sends `E0` to cartridge control. This
boundary occurs in seven Drain scopes, seven Update scopes and the reverse
Switch. At that stage the sequencer rejected the zero underlying pointer;
the native probe observes LD hardware writes and did not capture this DEC bus
write. All15 scopes remain exclusions in that original report. Drain3 and Update4 also
contain timer interrupts and remain separate exclusions. Neither ROM mutation
nor a fictitious `C45F=FF` startup default is used to force parity.

The later dedicated startup capture and explicit cartridge-control output are
documented below. The initial capture/report remain unchanged as historical
evidence. No PCM or fixed frame/update clock is inferred.

```powershell
python -B tools/research/gbc/run_thps3_audio_wrapper_probe.py --output TestOutput/gbc-bizhawk/thps3-audio-wrapper-new --window 2460:3000
python -B tools/research/gbc/compare_thps3_audio_wrapper_native.py TestOutput/gbc-bizhawk/thps3-audio-wrapper-new
python -B tools/research/gbc/validate_thps3_audio_wrapper_model.py
```

## Bounded production implementation

The separate `GbcThps3AudioProgram` provides immutable Restore/CaptureState
over all154 bytes, mapper context and one global write ordinal. It requires
caller-supplied current NR51/IE/IF per operation. `SelectGameSound`,
`EnqueueStop`, `EnqueuePause`, `EnqueueResume` and `ProcessQueuedRequests`
preserve source gates, retained bytes, mapper writes and driver call order.
`Initialize` executes original2196 against restored state. It preserves
uninitialized driver pointers and supplies no native cold factory. Additional
explicit boundaries are `ResetQueuedRequests`, `AppendRequest` and
`SwitchDriver`. Raw append retains the C/B record; dispatch/driver selector
ownership is checked on drain.

Results return append/selector dispositions, exact ordered hardware/mapper writes,
nested driver boundaries and interrupt actions. Driver metadata needs the
actual executing bank so matching CPU PCs in3D and3F remain distinct. The
publication/count/pointer boundary is retained; malformed ownership rejects
the complete call before committing changed state. Queue overflow remains the original equality gate,
including its already-performed retained-selector change.

One transactional working state covers a complete drain or switch. The checked
111-byte sequencers are reused through explicit restored snapshots, preserving
both profiles' retained bytes during a handoff. A borrowed timer/stream
boundary includes the full154 bytes, selected mapping and global ordinal.
Returning it merges only the stream8 bytes and returned ordinal after verifying the
borrowed state is still current. IE/IF/NR51 remain caller hardware inputs.
Servicing an interrupt or advancing an APU clock remains a separate action;
the present wrapper evidence does not establish event scheduling. The bridge
does not synthesize mapper writes or timing from the wave helper's APU-only
write result; external hardware service and its emitted write ordinal remain
the caller's responsibility.

The portable `GbcThps3AudioProgram.json` contains **2,488 original public-operation
cases**, **737 native wrapper cases**, **1,413 native stream-return boundaries**
and every initial native exclusion. Eight historical supported-entry startup
cases retain the earlier cartridge-control rejection metadata. Current negative
tests derive unowned pointer0001 inputs from them; the separate startup fixture
below checks the now-supported zero-pointer path.
The remaining34 research cases cover internal control/timer-disable helpers
whose behavior is exercised through public queue/switch operations.
The fixture is **7,447,721 bytes**, SHA256
`fcf9960c7a2cbebc87828d6508b5bc5af9b6109a32c7151d5a93a42247680fd0`.
`build_thps3_audio_program_golden.py` consumes retained original CPU output
and raw native pairs; the arithmetic model generates no expected values.

Nine focused C# facts check all portable cases, nested driver snapshots,
hardware/mapper output ordering, native DI/EI write ordinals, full-queue
selector retention, equality-before-enable, mutable buffer isolation, stale
stream returns after wrapper-only or ordinal-only changes, bounds/cancellation,
malformed queue rejection and native startup rollback. The coordinated Core
build passed with zero warnings/errors in **63.18s**. The final coordinated
run passed **25 facts**, including all **nine audio facts**, with zero failures
or skips in **6.739s**, following a zero-warning/error rebuild in **18.21s**.
The final test log is `TestOutput/gbc-integration/gbc-terrain-tests-02.log`.

## Restored program CLI

`gbc-audio-program` accepts a verified THPS3 ROM, the exact 154-byte restored
state, current mapped bank, explicit operations JSON and an optional initial
global write ordinal (default zero). The existing `gbc-audio-events` defaults
and outputs are unchanged.

```powershell
dotnet NeversoftMultitool.dll gbc-audio-program game.gbc --state restored.bin --mapped-bank 0x3F --operations operations.json --write-ordinal 100 --output TestOutput/audio-program
```

The state file concatenates `C400..C46E` followed by `C974..C99E`. Mapped bank
accepts decimal or `0x` notation and must be within 0..63. The JSON schema is
version 1, with 1..3,600 ordered operation objects. For example, a single
explicit switch has this shape; its three hardware values must describe the
caller's actual boundary:

```json
{
  "schemaVersion": 1,
  "operations": [
    {
      "operation": "switch",
      "mode": "3d",
      "hardware": { "nr51": 255, "interruptEnable": 1, "interruptFlags": 224 }
    }
  ]
}
```

Every operation requires all three hardware bytes. Exact case-sensitive names
are `initialize`, `resetQueue`, `append`, `select`, `stop`, `pause`, `resume`,
`switch` and `drain`. `append` requires byte `command` and `value`; `select`
requires `selector` in 0..42; `switch` requires mode `3d` or `3f`. Other
operations have no operands beyond hardware. Duplicate/unknown fields,
irrelevant operands, missing hardware, non-integer numbers, comments and
trailing commas are rejected. Each declared operation executes once; queue
publication, drains, timer service and clocks are never added implicitly.

The fixed output contains eleven artifacts:

- `initial-state.bin` and `final-state.bin`, both 154 bytes.
- `operations-input.json`, preserving the exact submitted bytes.
- `gbc-audio-program.json`, containing every operation's full before/after
  state, mapping, hardware, global write ordinal, queue dispositions, ordered
  writes, nested driver snapshots, stream requests and untimed DI/EI actions.
- `gbc-audio-program-manifest.json`, with input/artifact hashes, state layout,
  bounds, source policies, initial/final metadata and catalog provenance.
- Six raw source tables under `sources/`: game selectors (86 bytes), bank3D
  primary/secondary (448/4), bank3F primary/secondary (98/128), and stream
  descriptors (48).

Source ranges describe allowed immutable inputs, not inferred consumed or
exclusive extents. Semantic source-read counts are not exported as CPU read
counts. DI/EI records retain source PC, driver-call index and global
`afterWriteOrdinal`; they establish order without scheduling interrupts.
Mapped-bank metadata changes on the `2150` cartridge write, not the preceding
`FF8B` shadow write. Stream requests remain explicit boundaries.

The command caps input JSON at 1 MiB, total writes at 65,536 and serialized
outputs at 32 MiB. It inventories adjacent files from all three input
directories, holds sources read-only and preflights every fixed destination.
All operations, bounds and serialization finish before publication begins.
Existing source aliases, including byte-identical destination files, reject;
normal validation or execution failure publishes no partial export. Each
prepared artifact is then installed transactionally; this does not claim
whole-directory atomicity after an external I/O failure.

Six CLI facts cover native switch state/writes, explicit hardware between
operations, strict schema and bounds, late failure/startup rollback,
cancellation, source protection, complete destination preflight and public
options. The coordinated CLI build passed with zero warnings/errors in
**37.72s**; all **19 coordinated facts**, including these **six CLI facts**,
passed with zero failures/skips in **15.178s**.

## Actual CLI validation

`thps3_audio_program_observer.py` records independently executed original
SM83 operations, including paired driver returns, exact queue branches,
hardware/mapper writes and DI/EI instructions. It does not use the arithmetic
model or exported snapshots to generate expected results.
`validate_thps3_audio_program_export.py` starts from separately supplied
state, mapping, ordinal and operations, chains only original outputs, and
compares every exported operation, all 154 state bytes and all eleven
artifacts. Source tables, catalog metadata, artifact hashes and unchanged
input identities are checked separately.

`run_thps3_audio_program_exports.py` prepares explicit native and continuous
warm inputs, invokes the actual executable and verifies positive and negative
cases. The retained run is `TestOutput/gbc-audio-program-cli-01`, with `.keep`
and `actual-cli-validation.json`. All checks passed against executable SHA256
`092417f3b4d37272306d2b2e03199d4bd35bf49ab3456460869bae42c0762fc7`.

| Actual export | Operations | Artifacts / bytes | Original instructions | Ordered writes |
|---|---:|---:|---:|---:|
| Native forward Switch71, initial ordinal 100 | 1 | 11 / 171,297 | 894 | 38 |
| Continuous restored program using both drivers, initial ordinal 200 | 145 | 11 / 1,055,549 | 44,624 | 1,574 |

The first export also matches the raw native Switch71 final154 bytes and all
38 writes. It contains no DI/EI actions. The continuous program exercises
queue reset, raw append, logical select, stop/pause/resume, both warm switch
directions, stream requests, both drivers' selectors and 120 explicit drains.
Its **six DI/EI actions** match source PCs `3D:478F` / `3D:47A1`, driver-call
indices and global after-write ordinals: pairs at **208** (index1), **217**
(index0) and **433** (index1). These are untimed boundaries, not PCM or nested
interrupt scheduling evidence.

Against that baseline executable, startup zero-pointer, late invalid dispatch
and byte-identical destination cases reject with no partial publication; the preexisting
destination remains unchanged. The ROM, executable, portable golden and every
input retain their bytes, hashes, sizes and timestamps. No emulator or build
is invoked by the actual export runner.

```powershell
python -B tools/research/gbc/run_thps3_audio_program_exports.py --dll TestOutput/gbc-catalog-build/bin/NeversoftMultitool/debug_net10.0/NeversoftMultitool.dll --output TestOutput/gbc-audio-program-cli-new
```

## Startup cartridge-control evidence and implementation

`prove_thps3_audio_startup_control.py` independently continues only the fifteen
zero-pointer exclusions from retained startup run03. Its original-instruction
CPU accepts exactly bank3D `4541: DEC [0000]`, verifies both underlying-pointer
bytes are zero, and records the resulting cartridge-control write separately
from the old probe's LD writes. It does not assign the result to ROM memory.
Every other previously unowned write remains an error.

The retained report is
`TestOutput/gbc-thps3-startup-control-01/startup-control-source-proof.json`
(with `.keep`). All **15 scopes** pass: seven drains, seven updates and one
switch, using **6,482 original instructions** and matching **250 native LD-write
instances**. Full154 bytes, AF/BC/DE/HL, mapping, NR51/IE/IF, consumed hardware
observations and LD-relative DI/EI order all match. Fixed ROM remains byte-for-byte
unchanged. Parent and child cases overlap; the fifteen source cartridge-write
instances correspond to seven native update boundaries at frames14..20.
Drain3 and Update4 retain their interrupt exclusions.

The exact source path is `4541 → 4542 → 4544 → 45E3`. `DEC [HL]` reads immutable
`E1`, computes `E0` and attempts a write to address `0000`. DEC clears Z/H, sets
N and preserves carry; retained cases change F from `70` to `50`. Consequently
`4542: JR Z` is not taken and `4544: JP 45E3` skips the underlying decoder.
The common tail still reads `C461` and, when it is `FF`, sets only `C45F` to
`FF`. A zero-pointer implementation must preserve that tail. It must not
decrement `C45F`, mutate ROM or decode an invented underlying channel.

This establishes the reverse startup **Switch51** final state and its **38 LD
writes** against retained native boundaries. Its additional DEC is source bus
ordinal8 (after seven LD writes), making 39 original bus writes for that
scope. **The DEC value and bus position remain original-instruction evidence;
the old native probe did not record that bus write.** This report does not
retroactively change the earlier native comparator's exclusions. The later
capture and current implementation extend that boundary explicitly.

The implemented API extension is an explicit `CartridgeControlWrite`
record, separate from register/APU output, with the same global ordinal plus
source bank, instruction PC, target address and value. The wrapper adds its
phase, mapping and driver-call index. Its result exposes the ordered collection
alongside existing register writes; a caller can merge by the unique global
ordinal. The total write bound, rollback, returned ordinal, borrowed-stream
staleness checks and DI/EI `AfterWriteOrdinal` count both collections. The CLI
exports `cartridgeControlWrites` separately, and its manifest `eventCount`
includes both collections within the existing cumulative limit of 65,536.
The source byte comes from the already verified immutable bank0 memory, with
normal source-read accounting. Only underlying pointer `0000` gains this exact
path; other unowned pointers remain transactional errors. No current external
RAM-enable input is needed because this owned path writes cartridge control
without reading external cartridge RAM. Applying that output to external
hardware remains the caller's responsibility.

`run_thps3_audio_startup_probe.py` completed a dedicated copied, hidden BizHawk
capture at **frame21 in 18.538s**, under frame24/240-second hard limits. It used
no selector/register/memory intervention. The retained `.keep` root is
`TestOutput/gbc-bizhawk/thps3-audio-startup-01`. All **57 scopes** pair. There
are **185 physical LD writes**, **eight DEC pairs** at frames13..20, and
**14 address0000 write-watch hits**. Eight hits belong to the DEC pairs; six
other hits remain separately recorded, outside those pairs.

Bank/fingerprint-gated observations at `4541`, `4542`, `4544` and `45E3` retain
all154 bytes, PC/SP/HL, full GPRs and ROM byte `E1`. Every pair contains an
actual address0000 write callback between the before/after execute boundaries.
The installed Gambatte callback provides **zero arguments**, retained as such;
**`E0` remains instruction/read-derived, not a raw callback value**. Its
intermediate callback observes F=`10`; the post-instruction execute observation
observes completed F=`50`. The validator compares completed CPU boundaries
without treating the intermediate callback as an instruction result.

`compare_thps3_audio_startup_native.py` passes **55 uninterrupted complete
scopes**, **9,582 original instructions**, **353 LD-write instances** and
**15 cartridge-write instances**. Full154, GPRs, mapping, observed hardware
reads, hardware/mapper output, mixed bus order and DI/EI ordinals match.
Those per-scope write counts overlap between parents and children. Seven
cartridge-bearing updates belong to the fifteen complete scopes at
frames14..20. The eighth DEC pair, at frame13, is locally uninterrupted and
matches its three original DEC/skip instructions, while its enclosing Drain3
and Update4 remain interrupt exclusions. The report is
`startup-native-comparison.json`; no complete interrupted-parent parity is
claimed.

The installed executable identifies as BizHawk `2.6.3+167bfeb4…`; its release
pins Gambatte commit `41625838dfcd4904c4f143cce9b7a118b9f6edc3`. The pinned
[`Mbc5::romWrite` implementation](https://github.com/pokemon-speedrunning/gambatte-core/blob/41625838dfcd4904c4f143cce9b7a118b9f6edc3/libgambatte/src/mem/cartridge.cpp#L419)
routes address0000 to RAM enable and enables it only for data `0A`.
Therefore `E0` disables external RAM access without changing ROM mapping or
ROM bytes. This is an inference from the pinned implementation, not an extra
callback payload. The submodule metadata, source, URLs and hashes are retained
under `primary-sources/`; the source file SHA256 is
`dd8f0c6cc574f5c37333378473ddfb0d24a793fe4a30a9dc5bd89a14f6658bb8`.

The hardware-input boundary needs a separate qualification: **Drain50 and
Switch51 observe IF=`E1` at entry, but their sole later IF read at
`22AB → 22AD` observes `E0`**. The bounded API does not reproduce that external
transition. The portable fixture preserves `nativeEntryHardware` and the raw
read observations separately, and supplies explicit operation IF=`E0` for
these cases. Independent original replay with those literal inputs and no
per-instruction substitutions matches the final154 bytes, hardware outputs
and mixed bus writes. This establishes the operation with supplied read
values, not native entry-hardware evolution or an interrupt schedule.

`GbcThps3AudioStartup.json` contains fifteen native cases, two original common
tail cases and a three-call continuous program whose later DI/EI actions count
an earlier cartridge write. It is **101,741 bytes**, SHA256
`b445aad42bba2ca3364ece2a95997ffe727504eaa33508feafd89a51ea1d96e1`.
The earlier 89,171-byte fixture is retained as
`gbc-thps3-startup-control-01/GbcThps3AudioStartup-entry-hardware-historical.json`
to preserve the diagnosed entry/read distinction. No production hardware
transition was added to make that fixture pass.

The corrected coordinated build passes with zero warnings/errors in **36.38s**.
All **five startup Core facts and seven audio-program CLI facts** pass with
zero failures/skips in **4.524s**; the existing **eight bank3D and nine wrapper
facts** already passed against the same production change. The latest log is
`TestOutput/gbc-integration/gbc-startup-read-tests.log`, with retained CTRF under
`startup-read-test-results`. The facts cover native state/write parity with
explicit read inputs, both common-tail outcomes, mixed bus ordering, later
DI/EI ordinals, cumulative write/read/ordinal rollback, immutable result
collections, stale stream returns and actual CLI event totals.

## Actual CLI validation with cartridge effects

`run_thps3_audio_startup_exports.py` invokes the immutable CLI with SHA256
`b2b5e01ef40f7c3738a8a9c2273d48346c5ed2338aeae55ab1ced318579d0ea8`.
`StartupObservedProgramCpu` independently executes the original instructions
and records the exact cartridge effect separately. The existing strict artifact
validator compares every operation's full state, hardware, dispositions,
nested calls, both write collections, global ordinals and DI/EI actions.

All four positive exports pass in `TestOutput/gbc-audio-startup-cli-01`, each
with eleven artifacts; `actual-cli-validation.json` records input/executable
identity checks and the five rejection cases.

| Actual export | Operations | Output bytes | Original instructions | Bus writes / cartridge writes |
|---|---:|---:|---:|---:|
| Native reverse switch, explicit observed IF read E0, initial ordinal100 | 1 | 171,045 | 856 | 39 / 1 |
| Startup followed by a stream request, initial ordinal200 | 3 | 173,972 | 775 | 36 / 2 |
| Prior native forward input | 1 | 171,516 | 894 | 38 / 0 |
| Prior continuous warm input using both drivers | 145 | 1,061,096 | 44,624 | 1,574 / 0 |

The reverse switch's cartridge event is ordinal108; its DI/EI pair is after
ordinal106. The continuous startup case's later DI/EI pair is after ordinal226,
including the previous call's cartridge write. The prior warm input retains
its six actions at ordinals208,217,433. All **ten DI/EI actions** match.
Earlier export trees remain untouched; the warmed inputs are replayed from
their preserved source files with new outputs.

Pointer0001, ordinal overflow, late invalid dispatch and a byte-identical
destination reject without partial output. A further cumulative-limit case
first proves **1,725 valid alternating switches**, **1,506,770 original
instructions** and **65,551 bus writes** (one cartridge effect), then confirms
the actual CLI rejects at its 65,536-write bound without publication. All ROM,
golden, input, prior prepared-source and executable identities remain unchanged.

## Complete explicit timer bus operation

`GbcThps3AudioProgram.ServiceTimer` now provides the explicit full timer-service bus result for original
`095E..0A0C`, composed with the restored program state. The current wave helper
returns 23 APU writes for a normal block or 24 for the final block. The source
also performs four mapper/shadow writes at `099A`, `099C`, `09EE`, `09F0` and an
untimed EI at `0998`. A complete service therefore needs 27/28 bus ordinals,
with the interrupted bank restored before the final-block routing write. The
program must receive that complete returned ordinal, rather than treating the
existing APU-only count as the whole bus sequence.

Retained wrapper runs01..03 already contain **1,413 supported native Timer
scopes**: **925 zero-count**, **486 ordinary active** and **two final-block**
calls, across eleven observed FF8B shadow values. The exact STAT-read observations
contain at most30 reads per scope. These counts come from reading the existing
reports/traces, without new emulator execution. Disabled-mode cases can be
bounded original-source fixtures; this retained native set contains none.

The new [complete timer proof](THPS3-AUDIO-TIMER.md) matches all1,413 scopes:
133,606 original instructions,13,178 bus writes and21,216 exact STAT reads.
The1,952 additional bus writes are the FF8B/mapper effects omitted from the
current APU-only helper. Seven interrupted Timer parents remain exclusions.
A separate semantic model also matches2,360 source cases with all1,462
descriptor blocks, all256 mode/STAT byte values and all64 actual mappings.

The contract must keep actual mapping and FF8B shadow distinct: the native
column named `bank` contains FF8B, not independent entry-mapping evidence.
Original source saves/restores that shadow, which can differ from the actual
entry mapping in an explicit caller state. The retained native replay declares
its initial mapping equal to observed FF8B; divergent values have separate
original-source proof. EI0998 is source-derived because the old native probe
did not hook it, and the native end snapshot is before RETI0A0C.

The additive API accepts full restored program state/mapping/ordinal,
explicit FF8B and finite STAT reads, consumes both polling loops exactly, and
returns all mapper/APU bus effects with global ordinals. Forty-three research
candidate cases and24 rejection descriptions are retained under the new
`TestOutput/gbc-thps3-timer-bus-01` root. Production `GbcThps3AudioTimer.json`
additionally carries the entire1,413 native scope set,25 source cases and a
six-operation original program with cartridge effects, timer writes and later
driver DI/EI. Only the original stream8 bytes change within the full154 snapshot.

Strict `gbc-audio-program` JSON accepts `timer` with explicit `bankShadow`,
`statReadValues` and the existing three-byte hardware object. Timer writes and
EI carry `driverCallIndex:-1`; the result separately identifies the unexecuted
RETI boundary. No-timer JSON shape and export defaults remain stable. Ten new
Core/CLI facts and21 existing audio facts pass in the coordinated52-fact suite
(17.047s, zero failures/skips); the corrected build has zero warnings/errors.

The actual timer CLI verifier passes ten exports and seven rejection cases:
110 artifacts,2,620,274 bytes,159 operations,1,832 bus writes and48,417 original
instructions. It matches all16 DI/EI actions and322 STAT observations across
eight explicit timers. The valid cumulative prefix reaches65,547 writes across
2,441 original operations, then the actual CLI rejects without partial output.
The complete [timer document](THPS3-AUDIO-TIMER.md) records the portable golden,
immutable CLI hash, exact source/native qualifications and final report under
`TestOutput/gbc-audio-timer-cli-01`. Timing/PCM remains separate; no additional
emulator execution was needed.

```powershell
python -B tools/research/gbc/prove_thps3_audio_startup_control.py --output TestOutput/gbc-thps3-startup-control-new
python -B tools/research/gbc/run_thps3_audio_startup_probe.py --output TestOutput/gbc-bizhawk/thps3-audio-startup-new
python -B tools/research/gbc/compare_thps3_audio_startup_native.py TestOutput/gbc-bizhawk/thps3-audio-startup-new
python -B tools/research/gbc/run_thps3_audio_startup_exports.py --dll TestOutput/gbc-segment-build/bin/NeversoftMultitool/debug_net10.0/NeversoftMultitool.dll --output TestOutput/gbc-audio-startup-cli-new
```
