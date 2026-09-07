# THPS1/2 production state sequencer

The reviewed design is now implemented by the three `GbcThps12AudioSequencer`
partial files under `Core/Formats/Gbc`. `GbcThps12AudioCatalog` supplies verified
source identities and descriptors. The sequencer directly translates the driver
state/command handlers; it does not execute SM83 instructions. It reproduces
driver state and ordered APU register writes. APU emulation, timestamp assignment
and PCM synthesis are not implemented.

## State and inputs

One state machine holds a hash-gated catalog and all 288 native bytes
`DEE0..DFFF` or `CEE0..CFFF`. It separately retains the currently mapped bank,
selected-bank shadow, selected music byte, next drain check and write ordinal.
The source selector changes the bank shadow; `EnqueueVBlank` restores the mapped
bank after enqueueing work. Captured snapshots expose immutable byte collections.

```csharp
GbcThps12AudioSequencer CreateCold(GbcThps12AudioCatalog catalog, int initialBank = 1);
GbcThps12AudioSequencer Restore(GbcThps12AudioCatalog catalog, Snapshot snapshot);
GbcThps12AudioSequencer Restore(GbcThps12AudioCatalog catalog, int mappedBank,
    ReadOnlySpan<byte> nativeState, int? selectedBank = null, byte selectedMusic = 0);

DrainResult InvokeNativeInitialize(ExecutionBounds? bounds = null, CancellationToken cancellationToken = default);
void SelectMusic(int slot);
EffectRequestResult RequestEffect(int slot);
void EnqueueVBlank();
DrainResult StepPendingPhase(ExecutionBounds? bounds = null, CancellationToken cancellationToken = default);
DrainResult DrainPendingWork(ExecutionBounds? bounds = null, CancellationToken cancellationToken = default);
Snapshot CaptureState();
```

`CreateCold` starts from explicit zeroed machine state and invokes the native
audio initializer and retains its emitted writes in `InitialRegisterWrites`.
`InvokeNativeInitialize` reproduces the existing initializer
against current bytes, including THPS1's short clear caused by the retained zero
flag. `Restore` accepts an immutable snapshot tied to the exact ROM hash; this
supports differential tests against BizHawk.

`SelectMusic` implements the fixed-bank selector, including THPS2 slot zero's
preserved bank. `RequestEffect` applies the fixed-bank priority/repeat gate before
writing the pending selector. Neither operation immediately replaces all four
channels: the driver's pending-selection consumer executes in the first work
pass, preserving descriptor stop/keep semantics and retained instrument state.

The games can also change global fade/control bytes. Their current values can be
restored in a snapshot; source-specific control inputs and interrupt event replay
remain future work. Snapshot seeding does not prove that the original request
gate accepted an input naturally.

## Preserve the native drain order

`EnqueueVBlank` adds one to the first pending byte and three to the second pending
byte, with byte wraparound. It has no frame-rate or wall-clock argument.

`StepPendingPhase` retains a cursor matching the native `404C` loop. At its first
check it consumes one first-counter pass if available and moves to the second
check. At the second check, zero means return; otherwise it consumes one rate
pass and moves back to the first check. If the first counter was already zero,
the step may proceed directly to the second check. This preserves backlog
interleaving and even the unusual case where first-counter work remains while
the second counter is zero.

The first pass performs pending effect selection, rate-zero effect sequence
advances, per-channel modulation/envelope/control updates and hardware output,
then pending music selection/fade and corresponding music work. The rate pass
updates the four effect rate pairs and the shared music rate pair, calling the
sequence interpreter only on the source accumulator boundary. Active effects
own their hardware channel while the underlying music state continues to update.
Effect termination restores the music flags required to rewrite its registers.

Only the pulse and wave channels receive modulation calls. Both effect and music
noise channels skip modulation and begin with envelope processing; preserve their
retained modulation fields exactly.

`DrainPendingWork` repeats this primitive until the native return condition.
Bounds cover total commands per public operation, immediate modulation jumps, total
phases, and output-event count. An invalid source pointer, unsupported native
dispatch or bound produces an exception identifying the ROM hash, mapped bank
and last command address where available. A failed public operation restores its
entry checkpoint, including state bytes, bank/phase fields and write ordinal.

## Output and comparison

Each phase emits an immutable ordered list of register writes, retaining
repeated writes and trigger writes:

```csharp
record RegisterWrite(
    ulong Ordinal, WorkPhase Phase, int Bank, ushort Register, byte Value,
    int? Channel, bool IsMusic, ushort HandlerAddress, ushort? CommandAddress);
```

The source context identifies the channel/group and native handler. A command
address is included only when available; hardware-update calls do not invent a
last-command attribution from another channel. The source catalog retains raw
bank data and table ranges. Snapshots preserve all driver bytes, banks and drain
cursor. An APU can consume the event stream in a later layer.

These initial events have **order, not sample timestamps**. Do not invent a
60/180 Hz render clock, distribute register writes uniformly through a frame,
or replace native waits with milliseconds. The source enqueues work during
VBlank and drains it in the idle loop; interrupts can enqueue more work or change
requests during a drain. Initial state comparisons should select observed drains
without intervening external writes, or explicitly replay those writes. Exact
cycle placement and interrupt interleaving need their own validated contract
before adding timestamps and an APU renderer.

## Reviewed validation and remaining scope

The research instruction probe already executes the original native handlers
against seeded state and checks rates, pitch, software/hardware envelopes,
modulation and music restoration. It also completes native drains with several
backlog sizes. Its small SM83 runner is a bounded research reference with no
clock, mapper, interrupts or APU; it does not replace BizHawk.

Independent review checked all 322 source starts and 116,139 control states
against the original sequence instructions, including every successor edge and
stop/repeat outcome. It also reviewed the rate/modulation/envelope/restoration
translations and identified the corrected noise modulation omission.

The production translation passes two separate end-to-end fixture sets:

- Native BizHawk replay: all 1,066 retained drain pairs, every one of their 288
  final state bytes, and 2,929 ordered register writes. THPS2's effect restoration
  is included in drain 210; THPS1's restoration is observed outside the compared
  pairs. Interrupted or initially unobserved work is not reconstructed.
- Broader source-instruction replay: all 91 logical music/effect slot scenarios,
  including stop slots, cold initialization, and 120 enqueue/drain steps per
  scenario (10,920 total). These expected states/writes come from the separately
  validated instruction runner, not additional BizHawk observations. The seeded
  request inputs explicitly bypass the fixed-bank request gates.

Focused API tests additionally cover native reinitialization, selector/mapping
state, retained loop/return fields, pending-phase order, byte counter wrap,
rollback/cancellation and snapshot isolation. Native source-request gate timing,
interrupt replay, exact register-write cycle placement and PCM remain separate
validation work.
