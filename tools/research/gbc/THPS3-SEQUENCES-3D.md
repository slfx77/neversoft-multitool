# THPS3 bank 3D audio: bounded sequence operations and native evidence

Bank 3D is a separate driver from the implemented bank 3F sequencer. The
original cartridge is SHA256
`1320a14ccfcd0e36a578620ea943da13655f85ed2a99f31eb96bd43b7bde57ec`.
The initial retained-source investigation can be reproduced with:

```powershell
python -B tools/research/gbc/thps3_sequences_3d.py --updates 120
```

Reports and compressed complete per-call traces are under
`TestOutput/gbc-thps3-sequences-3d`. The original instruction runner remains
separate from any prospective arithmetic/state translation.

## Current promotion status (2026-09-09)

`GbcThps3Bank3DAudioSequencer` now implements separate bank-3D timer
initialization, primary selections 0..31, secondary selections 0..7 and 31,
and explicit updates. All operations require caller-supplied current NR51 and
IE bytes. Results retain all 111 native bytes, the global write ordinal,
ordered hardware writes, resulting NR51/IE, source-owned stream request/gate
evidence, and DI/EI instruction actions ordered against the write ordinal.
The exact zero underlying pointer additionally emits a separate
`CartridgeControlWrite` for original `4541: DEC [0000]`, preserving immutable
ROM and the common `C461` tail. Both write collections share the ordinal and
cumulative limit. The [wrapper investigation](THPS3-AUDIO-WRAPPER.md) records
the eight native address/order pairs, instruction-derived value qualification,
portable startup cases and passing Core/CLI actual checks.
There is no cold factory or implicit timer invocation. A malformed restored
pointer, unknown stream selector, exhausted bound/ordinal or cancellation
rolls the whole call back.

The shared stream bridge borrows an immutable full 111-byte sequence snapshot
and its eight stream bytes. Returning an explicitly serviced
`GbcThps3WaveStream` snapshot checks both borrowed byte sets and the current
global ordinal before replacing exactly `C467..C46E`. Thus a primary call that
changes state without emitting registers still makes an old borrowed boundary
stale. A timer initialization that changes only the ordinal also makes it
stale. Other 103 bytes are preserved on a successful merge. Hardware values
remain explicit caller inputs at the next sequence operation.

The independently expressed Python arithmetic model is
`thps3_sequence_3d_model.py`. Its state/control arithmetic uses no SM83
executor. It matches all **4,093** retained source calls across 34 traces,
**493** additional warm/priority/hardware cases (**22,383** new original
instructions), and **246** raw native public sequence pairs. Those comparisons
cover **39,771** ordered writes and 1,525 observed immutable data addresses;
the address census is not full graph closure. The retained source census was
read without reexecuting it. Reports are
`TestOutput/gbc-thps3-sequences-3d/model-validation.json` and
`model-native-validation.json`.

The native capture `thps3-sequence-3d-02` uses the original gameplay input
schedule, with **no selector, register or memory intervention**. It records
frames 3000..3240 and stops after **240** updates: **1,276** paired scopes,
**27,368** register writes and **45,786** ordered observations. Original ROM
and vendor configuration bytes, hashes and timestamps are unchanged. It ran
in a copied, hidden BizHawk runtime and exited normally in 71.205 seconds.
Callbacks are installed only at frame 3000. The first run, `-01`, retained no
pairs before reaching its 180-second limit because observers were enabled
during startup; that failed run is preserved rather than counted as evidence.

`compare_thps3_sequences_3d_native.py` reexecutes the original source for
**1,262** uninterrupted scopes: **240 updates**, **six primary calls**
(observed selectors 1, 2 and 13), **six shared setups**, and **1,010 timers**.
All 111 bytes, AF/BC/DE/HL, native stack/return pairing, ordered hardware writes
and observed read inputs agree: **27,054** compared writes and **231,903**
original instructions. STAT inputs come from the native CPU's post-read A;
no fixed STAT value or elapsed-time schedule is substituted. NR51/IE reads
are likewise observed immediately after their original instructions.

**Fourteen timer parents contain a native VBlank interrupt and remain explicit
exclusions.** Their nested updates are separately paired and checked; no
parent expectation is repaired using captured output bytes. All nested
observations and the STAT-dependent timer epilogue are retained. Every native
update in this window has full 111-byte parity, resolving the specific
eight-byte stream gap in the older `412E` midpoint evidence below.

The portable golden `GbcThps3Bank3DAudioSequences.json` contains original-source
digests, independently generated original-instruction edges, 246 raw native
sequence cases, 1,010 uninterrupted native timer cases, and the 14 exclusions.
It is **4,572,505 bytes**, SHA256
`c0002d64affc86888dc5e8a02bd4d5426d15f9d72c42710c630bf1448bd2a0ed`.
The arithmetic model does not generate expected values. Eight C# facts cover
these cases, caller hardware boundaries, snapshot isolation, stale stream
returns and transactional failures. The coordinated build passed with zero
warnings/errors in 2m29.05s. All **26** focused facts passed without failures or
skips in **5.256s**: the eight new bank3D facts and the existing bank3F sequence
and audio-catalog/wave tests. Logs are `gbc-audio3d-build.log` and the matching
focused-test log under `TestOutput/gbc-integration`.

Reproduction (each native run must use a fresh directory):

```powershell
python -B tools/research/gbc/run_thps3_sequence_3d_probe.py --output TestOutput/gbc-bizhawk/thps3-sequence-3d-new
python -B tools/research/gbc/compare_thps3_sequences_3d_native.py TestOutput/gbc-bizhawk/thps3-sequence-3d-new
python -B tools/research/gbc/validate_thps3_sequence_3d_model.py --native TestOutput/gbc-bizhawk/thps3-sequence-3d-02
python -B tools/research/gbc/build_thps3_sequence_3d_golden.py
```

The retained source and native run roots carry `.keep` files. The additional
source graph closure and game wrapper evidence are recorded below. Interrupt
scheduling, APU rendering and PCM remain separate work. The
historical proposal below is retained to explain the original evidence gap;
its statement that no emulator had yet been launched is superseded here.

## Complete bounded source pointer graphs

`thps3_sequence_3d_graphs.py` independently follows each selected channel's
descriptor order list and native `47BF` sentinel through tuples of pattern,
order and transposition, stopping at repetition or a source terminal. All
**51 primary channel graphs / 312 states** close, along with the single
secondary graph's **two states**. Original boundary execution checks consume
**161,174 instructions**. Primary roots comprise 17 pulse1, 14 pulse2, nine
wave and 11 noise channels. Wave `FF` remains the only two-byte hold; every
other wave note consumes its third-byte stream selector. Pulse/noise `FD`,
`FE` and `FF` preserve their separate two-byte meanings.

`thps3_parameter_3d_graphs.py` consumes the retained control report without
reexecuting it. Its **36 typed pulse/noise instruments** contain **98 parameter
graphs / 334 states**; all close with **zero open or out-of-bank boundaries**.
Original checks consume **119,628 instructions**. The wave channel has no
bank3F-style instrument or wave-memory control graph; all eight stream
selectors remain separately typed. Bounds are 16,384 nodes per root and the
registered immutable bank extent.

`validate_thps3_sequence_3d_graphs.py` compares original-code output with the
separate arithmetic model at every one of these **648 control/parameter
boundaries**: all 111 bytes, resulting NR51/IE and **8,432 ordered writes**
match **269,444 original instructions**. Explicit neutral/retained pointer
seeds are stated in the report. This closes source pointer/expiry grammar;
it does not establish a native cold default, song duration, timing, a complete
audio-state loop or rendered PCM. These additional 648 original expected
cases are retained research evidence and are not yet part of the portable
C# golden or the 26-fact result above.

Reports are `control-flow.json`, `parameter-flow.json` and
`graph-model-validation.json` under `TestOutput/gbc-thps3-sequences-3d`.

```powershell
python -B tools/research/gbc/thps3_sequence_3d_graphs.py
python -B tools/research/gbc/thps3_parameter_3d_graphs.py
python -B tools/research/gbc/validate_thps3_sequence_3d_graphs.py
```

## Fixed-bank wrapper boundary

The fixed-bank queue wrapper should remain a separate state machine over
**154 native bytes**: driver `C400..C46E` plus the retained43 bytes
`C974..C99E`. Its additional inputs include current NR51, IE, IF and mapper
context. Fixed `21EA` checks selector equality before enable gates and updates
the retained selector only for entries with flag0 clear. `21C6` appends C/B
records, rejects exactly count16, and changes the queue-ready flag during
publication. Invalid restored count/pointer combinations must be rejected,
not normalized into a fabricated valid queue.

`2259` selects the driver, drains the retained queue in order, resets its count
and pointer while retaining payload bytes and `C97B`, then conditionally
updates the selected driver. The five source dispatch targets represent
primary, secondary, stop, pause and resume commands; their mode-specific
behavior must remain literal. `22B2` executes old-driver primary0/update,
conditionally clears timer bits in IE/IF when leaving3D, changes the mode and
bank, initializes the3D timer if entering it, then executes new-driver
primary0. It carries the111 bytes through that order.

The separate [fixed-bank wrapper investigation](THPS3-AUDIO-WRAPPER.md)
now pairs those entries/returns and proves the original gameplay handoff
from bank3F to bank3D. Its independent wrapper arithmetic matches 2,522
original branch cases and 737 uninterrupted native wrapper scopes. The
full queue can change a retained logical selector before append rejection;
this ordering is preserved. `GbcThps3AudioProgram` now composes the separate
driver APIs; its build passed with zero warnings/errors and all nine focused
wrapper facts passed. The later startup capture and separate cartridge-control
output promote the exact zero-pointer path. For native Drain50/Switch51 the
caller supplies the observed IF read `E0`, while the distinct native entry
hardware value `E1` remains retained evidence; no hardware transition is
inferred. Full154 and mixed bus output match under that explicit read boundary.
Interrupted parents remain excluded, and the write value remains derived from
the observed original instruction/read rather than a raw callback payload.

## Entries and differences from bank 3F

| Entry | Bank 3D behavior | Material difference from bank 3F |
|---|---|---|
| `4000 -> 45EE`, return `46B3` | Select one of 32 primary descriptors at `485A`, stride 14 | Preserves unselected channels and descriptor tails; no wave-control or wave-RAM initialization words are consumed |
| `4006 -> 400C`, return `45ED` | Pulse1, pulse2, streamed-wave event channel, noise, then underlying music during secondary effects | No bank-3F wave pitch/envelope tail or shared wave-memory script; the wave channel calls `4724` to request a packed stream |
| `4003 -> 46B4` | Source-selected stream request or secondary pattern request | Slots 0..7 have owned stream records; slot 31 has one owned pattern descriptor at `4850`. No other secondary slot is promoted |
| `4009 -> 4753`, return `476B` | Clear stream count/active/priority and write TIMA/TMA=`E0`, TAC=`04` | Bank 3F's `4009` is ordinary update code, not this initializer |
| `476C`, return `47A2` | Stream setup shared by wave events and secondary requests | Reads current NR51 at `4774` and IE at `4789`; writes `IE | 04`, then executes DI/EI around the pointer/count install |

The secondary branch literally tests bit 7 of `(E - 31) & FF` at `46B4..46BB`.
For the registered selectors this dispatches as above. It is not a general
unsigned `E < 31` bound and does not establish ownership of slots 8..30 or
any larger selector. Likewise, an ordinary wave-channel event's third byte is
the stream selector passed to `4724`; its preceding note-plus-transposition
byte is stored at `C445`, without bank-3F pitch rendering. `FF` is the wave
hold event; bank 3D does not use bank 3F's special wave `FE` envelope action.

Source table operands are pattern pointers `4A1A`, shared pulse instruments
`4A6A`, noise instruments `4AE0`, and pulse periods `47C0`. These are source
anchors; the original 120-update census alone is not full graph closure. The
additional independent closure above establishes the pointer graphs.
The already cataloged 32 primary descriptors, one secondary descriptor and
eight stream records keep their existing exact extents and identities.

## State and cold-input boundary

Preserve all 111 bytes at `C400..C46E`, even though the layouts differ:

| Region | Bank 3D role |
|---|---|
| `C400..C42D` | Two 23-byte pulse channels, matching the broad bank-3F layout but using bank-3D tables and instruction branches |
| `C42E..C434`, `C445` | Wave event divider/duration, pattern/order pointers, transposition and retained note |
| `C435..C444` | No access in the observed bank-3D sweep; retain the bytes carried from other modes |
| `C446..C455` | Noise channel |
| `C456..C461` | Secondary pattern state and underlying-channel target; preserve gaps and retained high bytes |
| `C462..C465`, `C466` | Primary channel dividers and secondary priority |
| `C467..C46E` | Existing eight-byte streamed-wave state, including the retained unused `C46D` byte |

The direct entry contract needs current NR51 and IE in addition to those bytes.
The observed primary/update/secondary source sweep made no other external
mutable reads. The timer and game wrapper are separate boundaries: the timer
also reads mode `C977`, changes ROM mapping and waits on STAT; the wrapper
owns `C974..C99E`, selector equality/enables, the queue, mode and pause state,
and touches IE/IF when changing drivers.

Do **not** reuse a zero-filled bank-3F cold initialization contract. Original
bank-3D primary selection does not initialize `C45F/C460` or `C461`. Starting
with all 111 bytes zero, invoking `4009`, primary0 and an update reaches
`4541: DEC [HL]` with HL=`0000`, attempting a cartridge-control write. The
bounded runner rejects it. Fixed wrapper initialization `2196` invokes timer
initialization and primary0 without establishing a standalone zero-state
sequencer contract. Mode switching `22B2` deliberately carries existing
channel/effect bytes between drivers. The subsequent wrapper startup capture
confirms native `C45F/C460=0000` and reaches that original cartridge-control
boundary; its LD-only probe did not observe the DEC bus write. Those scopes
remain explicit exclusions, rather than justification for a fabricated cold
default.

The source census explicitly supplies zero state **except `C45F=FF`**, plus
NR51=`BB` and IE=`01`, before original timer initialization and primary0. This
is an explicit neutral research input, not a recovered game startup default.

## Existing evidence and its limits

The 32 primary and slot-31 secondary scenarios each receive 120 explicit
updates. Including one source update from a retained stream-endpoint input,
they execute **1,168,915 original instructions**, retain **36,321 ordered
register writes**, visit 1,135 instruction starts and read 1,519 distinct
immutable data addresses. Hardware readers are exactly `4774 -> FF25` and
`4789 -> FFFF` in this sweep. No timer or interrupt is inserted between updates.
The immutable reads include fixed-ROM `0000..0001` through retained parameter
context; these bytes must not be rejected simply for lying outside bank 3D or
reclassified as authored instrument assets.
Consequently stream counts remain pending and priority gates see precisely
that explicit state; this is not a rendered song or a timing/loop-length proof.

The existing `thps3-wave-stream-02` native capture separately proves the shared
`476C` setup and 253 explicit timer states: 8 setup bytes, 5,825 ordered APU
writes and 4,048 copied source bytes matched 30,398 original instructions.
It contains no full 111-byte sequencer entry/return pairs. Its complete native
savestate provides a further input for source execution only. The memory-suffix
extraction is checked against the retained boot WRAM domain before use.

The collision solver capture contains 11 bank-3D observations at **`412E`**;
the other five observations are bank-2 collision code at the same CPU address.
For each consecutive bank-3D pair, execute the original current-update suffix
through `45ED`, then exactly one next-update prefix through `412E`:

- All **103 sequencer bytes `C400..C466` match in all ten pairs**; 2,976 original
  instructions execute. The retained queue/mode prefix is unchanged.
- Full 111-byte parity is **0/10**, retained explicitly in the report. Only
  `C467`, `C46B` and sometimes `C46C` differ. Native remaining counts decrease
  by four or five blocks and pointers advance by 64 or 80 bytes between samples.
- These differences are compatible with the separately proven timer path.
  No timer calls are synthesized, no captured bytes are overwritten to force
  parity, and no instruction-event times are inferred. The source writes from
  these partial calls have no paired native write trace.

## Proposed bounded API and next native probe

Use a separate bank-3D profile/class, with immutable `Restore`/`CaptureState`
over 111 bytes and explicit per-call `HardwareInputs(Nr51, InterruptEnable)`.
Initial work should expose `SelectPrimary(0..31)`,
`RequestSecondary(0..7 or 31)` and `AdvanceUpdate`; timer initialization should
remain a distinct operation. Results retain the new full state, resulting
NR51/IE, ordered register writes, stream-request/gate evidence and explicit
DI/EI action metadata without an interrupt clock. Stream setup can reuse the
existing eight-byte helper inside the same transactional working state, but
its current APU-only result must not be mistaken for the complete IE effect.
Use explicit restored state; do not offer a purported native cold default yet.

The initial production proposal called for a separately expressed full-state
model, event and parameter graph traversal, warm/priority/stream-overlap cases,
then native entry/return parity. The model, bounded cases and native parity are
now established above, including the subsequent full pointer graph traversal. Source reads stay in
the hash-registered immutable fixed ROM and bank-3D image;
unknown secondary-target pointers or mutable payload reads should reject the
operation transactionally. Game selectors/queue/mode, timer scheduling, APU
rendering and PCM remain outside this proposal.

A minimal next private capture can reuse the known gameplay inputs from
`thps3-collision-solver-return-01`, start recording around frame 3000 and stop
after 240 bank-3D updates or frame 3600. No selection intervention is needed
for the first pass: the retained frame-3145 run already has live pulse state
and an active stream. Register bank/fingerprint-gated entries `4000`, `4003`,
`4006`, `4009` and their exact returns `46B3`, `4723`/`47A2`, `45ED`, `476B`.
Use stack pointer plus saved return PC to distinguish nested shared setup
returns. Retain all 111 bytes, AF/BC/DE/HL, SP, mode/queue bytes, NR51, IE, IF,
instruction bytes and A sampled before each source register write.

Also observe `476C/47A2` stream setup and `095E/0A0C` timer entry/RETI, tagging
their enclosing sequence operation and exact native entry state. Capture
post-read A at `4776` and `478B` to prove the CPU-visible NR51/IE values. Timer
overlaps must be retained as nested events or exclusions; a whole sequence
pair with an interrupt must not be compared as if it were uninterrupted.
Keep observed emulator counters as diagnostics and retain the STAT-dependent
epilogue without assigning a fixed update duration. No new emulator has been
launched for this investigation.
