# THPS3 bank 3D audio: bounded implementation proposal

Bank 3D is a separate driver from the implemented bank 3F sequencer. The
original cartridge is SHA256
`1320a14ccfcd0e36a578620ea943da13655f85ed2a99f31eb96bd43b7bde57ec`.
This work changes no production code or golden expectations and starts no
emulator. Reproduce its source traces and retained-state audit with:

```powershell
python -B tools/research/gbc/thps3_sequences_3d.py --updates 120
```

Reports and compressed complete per-call traces are under
`TestOutput/gbc-thps3-sequences-3d`. The original instruction runner remains
separate from any prospective arithmetic/state translation.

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
anchors; the current 120-update census is not full order/parameter graph closure.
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
channel/effect bytes between drivers. Broader startup RAM ownership is still
unresolved here.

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

The production step still needs a separately expressed full-state model, event
and parameter graph traversal, warm/priority/stream-overlap cases, then native
entry/return parity. Source reads must stay in registered immutable data;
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
