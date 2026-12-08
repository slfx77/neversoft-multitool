# THPS3 complete timer bus boundary

Status: **complete explicit timer Core/CLI operation implemented and verified**.
The original-source and retained-native proof below was promoted into an
additive operation. Existing wave/sequence/startup fixtures and export defaults
remain intact; this timer pass required no new emulator capture.

`thps3_audio_timer.py` contains a guarded original-instruction runner and a
separately expressed state transform for fixed-bank `095E..0A0C`.
`prove_thps3_audio_timer.py` compares them with the retained native timer scopes
and explicit source cases. The runner stops at the source RETI instruction;
there is no clock, IME model, interrupt scheduling, APU or PCM synthesis.

The cartridge remains the verified 1 MiB THPS3 GBC image, SHA256
`1320a14ccfcd0e36a578620ea943da13655f85ed2a99f31eb96bd43b7bde57ec`.
New evidence is retained by `.keep` under
`TestOutput/gbc-thps3-timer-bus-01/`. Existing source, native and wave/sequence
reports remain unchanged.

## Complete operation

The restored state is driver111 (`C400..C46E`) followed by context43
(`C974..C99E`). Only shared stream8 at `C467..C46E` can change. The mode test at
`095F` checks the literal byte `C977` for zero; every nonzero byte enables the
count test, including values other than `80`.

Disabled mode and zero count emit no bus writes and preserve all154 bytes.
They still execute both STAT loops. An invalid stream bank/pointer or stale
FF8B value is not an active-source validation error on these paths: the
original does not dereference the stream or restore the mapper there.

An active call validates the exact pending catalog block, decrements the
remaining count, and advances the pointer16 bytes. The final block clears
`C469` and `C46E`; `C46D` remains retained. The exact source transfer order is:

| Source | Effect |
|---|---|
| `0992` | Read and save explicit FF8B shadow |
| `0998` | EI action before any timer bus write |
| `099A`, `099C` | Write sample bank to FF8B, then mapper address2150 |
| `09A9`, `09AC`, `09AE` | FF25=BB, FF1A=00, FF1A=00 |
| `09B0..09DD` | Copy16 source bytes to FF30..FF3F, in order |
| `09DF`, `09E2`, `09E6`, `09EA` | FF1A=FF, FF1A=80, FF1E=87, FF25=FF |
| `09EE`, `09F0` | Write saved shadow to FF8B, then mapper2150 |
| `09F9..09FC`, final block only | Read the current NR51 and write `NR51 & BB` |

In this uninterrupted source operation, the last NR51 read sees its own
preceding writeFF, so the final value is BB. No external routing transition is
invented. There are **27 normal bus writes** (23 APU + four shadow/mapper)
or **28 final writes** (24 APU + four shadow/mapper). The last final-block APU
write occurs after restoration. Every bus write shares the same global ordinal;
EI and the RETI boundary do not increment it.

Every path consumes explicit byte observations from both source STAT loops:

1. Read at `09FF` until `(value & 03) != 0`.
2. Read at `0A05` until `(value & 02) == 0`.

The list must terminate both loops and be consumed exactly. There is no
default STAT value, retry count interpreted as elapsed time, or synthetic LCD
progression. The original restores AF/BC/DE/HL before boundary`0A0C`.

## Actual mapping and FF8B are separate

The retained native probe's column named `bank` contains a read of **FF8B**.
It does not independently capture the actual cartridge window at timer entry.
The probe fingerprints window data for banked driver entry, but timer entry is
fixed-bank `095E` and has no such mapping observation.

Accordingly, this proof declares the replay's initial actual mapping equal to
the observed shadow, and labels that declaration in every native candidate.
It proves the raw FF8B observations and mapper bus values; it does not relabel
the shadow column as native evidence of actual entry mapping. Source-only cases
separately prove divergent mapping/shadow inputs across all64 actual mappings.

For a divergent active input, writing FF8B first leaves the previous actual
mapping intact; the following2150 write changes it. The final mapper write
restores the **saved FF8B value**, which can differ from the actual entry
mapping. A disabled or exhausted call preserves both distinct values.
`MappedBank` on an event follows the existing wrapper convention: mapping
**after that write**. A shadow write alone does not remap ROM.

This inference is consistent with the already retained pinned Gambatte MBC5
source: `romWrite` at address2150 updates the low ROM-bank register, and
`setRombank` masks by `rombanks-1`. For the verified64-bank image and writes
below64, the effective bank is the written value. Provenance remains under
`gbc-bizhawk/thps3-audio-startup-01/primary-sources/`; this step did not fetch a
new emulator or source version. The first contract deliberately rejects an
active saved shadow above63 rather than widening the mapper contract. Such a
shadow remains accepted and preserved on disabled/exhausted paths.

## Retained native proof

The new proof uses exactly the successful Timer scope identifiers from wrapper
captures01..03, checking source identities, paired entry/exit boundaries,
contiguous physical event/write ordinals, original write instruction bytes,
full154 output, GPR restoration, NR51, IE/IF boundary preservation, FF8B,
ordered bus values, and the source site of every STAT observation.

| Measure | Result |
|---|---:|
| Uninterrupted native Timer scopes | 1,413 |
| Original instructions executed | 133,606 |
| Complete bus writes | 13,178 |
| APU-only subset retained by the earlier helper | 11,226 |
| Additional FF8B/mapper writes | 1,952 |
| Exact native STAT read observations | 21,216 |
| Maximum STAT reads in one native scope | 30 |
| Exhausted / normal / final scopes | 925 / 486 / 2 |
| Distinct observed FF8B values | 11 |

There are no disabled-mode native scopes in this set. Seven interrupted Timer
parents in run01 remain explicit exclusions: operations
`740,784,828,872,916,960,1005`. Nested evidence is retained; no output state is
copied over an interrupted parent to claim parity. The startup capture's
duplicate timer observations are not counted again.

There are488 active source EI actions. The old probe did **not** hook EI at
`0998`, so their ordering is original-source evidence, not a direct native EI
callback. The native after snapshot occurs before RETI at`0A0C`; the retained
terminal opcode and restored register state do not establish RETI completion,
IME timing or interrupt nesting.

## Additional original-source proof and candidates

The separate semantic model matches **2,360 source-only cases**, executing
**283,161 original instructions**, producing **61,014 bus writes** and
consuming **8,090 explicit STAT observations**. Coverage includes:

- Every one of the1,462 exact descriptor blocks, with all154 bytes compared.
- All256 literal mode bytes, preserving the source zero/nonzero test.
- All64 actual mappings, including divergent FF8B and mapping inputs.
- Disabled/exhausted cases with deliberately unread invalid stream fields and
  FF8B=FF, preserving those bytes and actual mapping.
- All256 STAT byte values in each loop, a terminating256-read list, and a
  final operation ending exactly at `ulong.MaxValue` bus ordinal.

Twenty-four invalid input contracts reject without mutating caller bytes:
state length, mapping/shadow/hardware byte ranges, missing/excess/invalid STAT
values, incomplete loops, unused trailing observations, active restore-shadow
range, invalid active source extent/alignment/count, write bounds and ordinal
overflow. These are semantic contract checks; they do not claim that hardware
itself rejects those caller states.

`timer-contract-candidates.json` has **43 portable cases**:18 native candidates
and25 source-only candidates, plus the24 rejection descriptions. It is
**910,932 bytes**, SHA256
`8efa7d661d3feddf9a6020ec06c13fdf2ecf108036c208af1770993be7b5a4f5`.
Each positive case retains initial154 state, distinct mapping and shadow,
NR51, literal STAT reads, starting global ordinal, exact output state/events,
source EI/return boundaries and original reads. Native candidates additionally
retain the raw entry/exit/read/write rows and mapping/action qualifications.
These are research candidates under TestOutput, not altered production goldens.

## Additive Core and CLI operation

`GbcThps3AudioProgram.Timer.cs` implements this explicit restored operation:

```csharp
OperationResult ServiceTimer(
    byte bankShadow,
    IReadOnlyList<byte> statReadValues,
    HardwareInputs hardware,
    TimerExecutionBounds? bounds = null,
    CancellationToken cancellationToken = default);
```

The existing program supplies its full154 state, actual mapped bank and global
ordinal. `bankShadow` remains explicit per invocation because current program
snapshots do not own FF8B. `HardwareInputs` retains caller-supplied NR51/IE/IF;
only NR51 can change in this operation. No caller chooses a second mode flag:
the operation reads restored `C977` itself.

`WorkPhase.Timer` is appended to the existing enum. The existing
`OperationResult` has an additive nullable `Timer` property of type
`TimerDetails`. The result retains the full program snapshot,
hardware outputs and ordered register writes using the existing after-write
mapping convention. `TimerDetails` contains final FF8B, disposition
(`Disabled`, `Exhausted`, `Transfer`, `FinalTransfer`), exact source block,
consumed STAT read values/sites and a separate untimed RETI boundary. The
existing EI action record uses the global `AfterWriteOrdinal`. There is no
nested driver call: use `DriverCallIndex=-1`, the existing fixed-bank write
convention, for timer writes and actions.

Result collections are immutable, the explicit read input is copied, and
global ordinal increments are checked. The whole operation rolls back all154
bytes, actual mapping and ordinal on read exhaustion, output/source bounds,
invalid active block, overflow or cancellation; failed results are not
published. Default timer bounds are256 STAT reads,28 bus writes and16
sample-source reads. Caller bounds allow2..256 STAT reads,1..65,536 bus writes
and1..1,000,000 source reads. The operation requires at least two observations,
terminates both loops and consumes the list exactly. The existing catalog owns
descriptor validation; only an active path resolves a pending block. Disabled
mode exits before reading the count; exhausted mode exits before reading the
bank/pointer. Both still validate/consume the explicit STAT list.

The direct program operation avoids a stale borrowed-stream merge and
correctly update actual mapping when the saved shadow differs from entry
mapping. If a separate borrow API is preferred, its immutable boundary must
bind all154 bytes, actual mapping and global ordinal, preserve the additional
explicit shadow, reject stale returns, verify the unchanged146 bytes, and merge
the returned actual mapping and complete bus ordinal. Returning only eight
stream bytes plus the old23/24 APU count is insufficient for this contract.

`gbc-audio-program` now accepts a strict `timer` operation requiring
`bankShadow` and `statReadValues` alongside the existing hardware object:

```json
{"operation":"timer","bankShadow":61,"statReadValues":[0,3,2,1],
 "hardware":{"nr51":255,"interruptEnable":7,"interruptFlags":225}}
```

Missing, unknown, duplicate, irrelevant or non-byte operands reject. Polling
failure in a later operation prevents publication of the complete export.
All27/28 timer bus writes count toward the cumulative65,536-event limit along
with earlier wrapper cartridge/mapper/APU effects. Timer JSON exposes the
complete consumed read sites, final FF8B, source block, untimed EI and
before-RETI boundary. Timer writes/actions use `driverCallIndex:-1`.

The fixed eleven artifact names and32 MiB output cap are unchanged. A program
containing a timer declares bank3E in its allowed immutable input ranges because
wave payloads can reside there. Programs without timer operations retain their
previous JSON shape, policies and allowed ranges: nullable new fields are
omitted. The existing `GbcThps3WaveStream.ServiceTimer`, old export defaults,
and prior wave/sequence/startup goldens remain unchanged. No service times or
native interrupted-parent schedule are implied.

## Portable production coverage

The new `GbcThps3AudioTimer.json` carries **all1,413 retained native scopes** and
**25 source candidates**, plus one six-operation continuous original program.
Its native policy declares entry actual mapping equal to the observed FF8B;
the source cases retain divergent values. Single-call fixture materialization
executes137,006 original instructions,13,731 bus writes and21,550 exact STAT
reads. The golden is13,060,346 bytes, SHA256
`90a35815d2dbfccbb95fbb2d2149a39de46d7a81fd5f9111579bde4f7ea93540`.
Provenance is retained in `gbc-thps3-timer-golden-01/timer-golden-proof.json`.

The continuous program executes three cartridge-control effects, one27-write
timer service and a later stream request/drain. Starting at ordinal200, timer
EI occurs after236, the timer ends at263, later driver DI/EI occurs after271,
and the program ends at281. Those totals include every mapper/shadow write.

Six new Core facts cover the complete native set, source cases, mixed-operation
ordinals, late polling/source/write/overflow rollback, unread early-exit fields,
immutable results and invalidation of older stream boundaries. Four new CLI
facts compare complete native/continuous JSON, strict timer operands and
no-publication failure behavior. The coordinated build passes with zero
warnings/errors in28.43s. All **52 integration facts** pass with zero failures
or skips in17.047s, including these ten facts and21 existing audio regression
facts. The immutable build is `TestOutput/gbc-map-timer-build`, CLI SHA256
`eb0d548b5a94caf77848b4c88c08137db8854402f5f3fe85da0354e44220d054`.

## Actual CLI verification

`run_thps3_audio_timer_exports.py` passed against the immutable `eb0d548b…`
build. `thps3_audio_timer_observer.py` executes the original timer instructions;
other operations use the retained startup-aware original wrapper observer.
The actual validator compares every field of each operation, including all154
bytes, mapping, hardware, bus writes, global ordinals, STAT read sites,
source blocks and interrupt/return metadata. No C# output or translated model
supplies the expected result.

All ten positive exports pass: native normal/final/exhausted services, source
divergent mapping, disabled unread fields,256 explicit STAT observations,
the maximum ordinal, the continuous cartridge/timer/later-driver program,
and two prior warmed inputs. Together they contain **110 artifacts,
2,620,274 bytes,159 operations,1,832 bus writes,48,417 original instructions,
three cartridge effects,16 DI/EI actions,eight timer operations and322 exact
STAT reads**. Timer EI uses `driverCallIndex:-1`; the continuous later driver
DI/EI remains after271. Prior warm actions remain after208,217,433.

Seven rejection cases pass: missing STAT input, active FF8B outside the bounded
mapping, a later incomplete poll, trailing unused observations, ordinal
overflow, cumulative bus limit and a byte-identical output/source alias.
The cumulative case first executes a valid original prefix of **2,441
operations,292,697 instructions,65,547 bus writes,11 cartridge effects and
2,420 explicit timer services**, then confirms rejection at the65,536-write
CLI bound. Six cases publish no partial tree; the alias case preserves the
existing destination exactly.

The root-run result is retained in
`TestOutput/gbc-audio-timer-cli-01/actual-cli-validation.json`:35,548 bytes,
SHA256 `6a5719cd0de36e3180382069464fe4ea97d597152a5e07de1cee45a5a2cc44d9`.
Independent report review rechecked totals, all sixteen action ordinals,
failure-preservation flags and every recorded input/executable hash. Existing
capture/golden/export trees and previous compiled artifacts remain unchanged.

Remaining evidence gaps are limited and explicit: disabled-mode native coverage,
an independently observed actual entry mapping, and a direct native EI/RETI
completion observation. These do not prevent a caller-supplied untimed contract;
they do prevent claims about a native interrupt scheduler or timed playback.

```powershell
python -B tools/research/gbc/prove_thps3_audio_timer.py --output TestOutput/gbc-thps3-timer-bus-new
python -B tools/research/gbc/run_thps3_audio_timer_exports.py --dll TestOutput/gbc-map-timer-build/bin/NeversoftMultitool/debug_net10.0/NeversoftMultitool.dll --output TestOutput/gbc-audio-timer-cli-new
```
