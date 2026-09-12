# THPS2 GBC short frame programs

Original fixed-bank routine `2AA6` advances a second frame sequencer independently
of the general object scripts at `27B6`. The eight short programs are now owned by
`GbcThps2FrameProgramCatalog`; `GbcThps2FrameProgramSequencer` executes explicit
calls, and `GbcThps2SpriteArtService.AdvanceFrameProgramCall` merges the fixed
skater's result into the existing artwork state. All five focused facts pass in the coordinated 43-test OAM/frame-program
suite (zero failures/skips, 23.077s). The corrected build passed with zero
warnings/errors in 61.07s; logs are `gbc-oam-build-02.log` and
`gbc-oam-tests.log` under `TestOutput/gbc-integration`.

## Source and state

The supported cartridge is the existing SHA-256-gated THPS2 GBC image. Bank 4
`4000..400F` holds eight little-endian roots: `4010`, `4015`, `401E`, `4023`,
`4026`, `402B`, `4030`, and `4035`. Their 40 bytes contain 16 ordinary
duration/value pairs and eight one-byte `FE` loop terminators. The original reads
two bytes even at a terminator; the final ignored byte is `21` at `4038`, which
belongs to following code. Record source spans retain that actual lookahead.

The public native contract is the same 43-byte projection used by the general
sequencer: the complete 39-byte object followed by `C3FE`, `C3FF`, `C400`, and
`C629`. Within the object, offsets 27 through 33 are selector, phase, countdown,
little-endian program root, byte cursor, and requested-frame base. Calls require
phase 1 or 2. Phase 1 selects the registered root, sets phase 2/countdown 1, and
resets the cursor. Decrementing zero wraps to 255. A nonzero resulting countdown
returns without reading a record, including when the inactive pointer bytes are
stale.

`FE` resets the countdown to 1 and cursor to zero, then immediately fetches the
first record. Ordinary duration bytes set the countdown. Value `FF` toggles
object flag bit 6; values `F0..FE` request the low nibble plus object offset 33
with byte wrapping; other values write object offset 4. The request helper
checks an equal requested frame before checking pending flag bit 0. A busy
request still consumes the record and its duration. Decoder phase 2 alone does
not block a request. No source-owned duration-`FF` stop record exists in these
eight programs, so the API does not claim that unregistered execution path.

Every original call selects ROM bank 4 through `RST 08`. The artwork bridge
therefore merges the object/request projection and sets both bank shadow `C021`
and actual ROM bank to 4. Output, history, pending and prepared upload ownership
remain intact. General-script and frame-program command counters are separate;
trusted snapshots preserve both and raw native restoration clears both.
Cancellation, invalid source pointers, command/source-byte bounds and ordinal
overflow reject a call without committing partial state.

Original wrapper `2718` calls the callback dispatch at `2BB4`, general scripts,
the second frame sequencer, and velocity integration separately. The former
opcode names `selectPhysicsScript` and `selectPhysicsFromFrame` were misleading.
Current metadata names opcode `22` as `selectFrameProgram` and opcode `48` as
`selectFrameProgramFromFrame` (hexadecimal opcodes). This change describes their
proven frame-program selection behavior; it adds no physics implementation.

## Independent evidence

`thps2_frame_programs.py` executes original instructions and checks a separate
state model. All **3,072 source cases and 480 native calls match**, requiring
**166,418 original instructions**. Source cases cover all eight programs and 24
record offsets, both active phases, countdown 0/1/2/255, all low pending-bit
combinations, equal/different requested frames, wrapping frame bases, and
independent actual/shadow ROM bank inputs.

Native capture `TestOutput/gbc-bizhawk/thps2-frame-programs-01` records 240 calls
each for the ordinary objects at `CABE` and `CAE5` over frames 3180..3420. It uses
the unmodified game and an ordinary input schedule. Each before/after pair
checks all 4 KiB fixed WRAM, GPRs, PC/SP, scratch and mapper state. The incoming
actual bank is uniquely identified from the captured 32-byte mapped prefix;
the outgoing prefix matches bank 4. These are general object observations, not
native fixed-skater observations. The fixed-skater artwork bridge is checked
separately against every source case and its complete artwork projection.

The private hidden BizHawk run completed in 34.145 seconds. ROM and original
configuration bytes, sizes and modification times remained unchanged. Probe,
runner, paired trace and run identity are retained. The repeatable proof is:

```powershell
python -B tools/research/gbc/thps2_frame_programs.py --golden tests/NeversoftMultitool.Tests/GoldenFiles/GbcThps2FramePrograms.json
```

The portable golden is **1,181,056 bytes**, SHA-256
`0d2b08fc739a62720c165e113facd1d59b61d9ab18b29540826cd4d8527b1b73`.
Five focused facts cover the source catalog, all original/native calls, complete
artwork composition, pending uploads and independent histories, and rollback.

## Reference metadata correction

Only the two command names above and transitive current-fixture hash fields were
changed in existing sprite/sequence goldens. Cartridge source bytes, execution
cases and expected pixels are unchanged. Before copies and the complete
seven-file before/after SHA-256 list are retained in
`TestOutput/gbc-integration/frame-program-metadata-correction/report.json`.
Historical production-run reports and reference binaries retain their original
metadata identities. New tests use the corrected active fixture chain.

## Remaining integration

These operations are explicitly untimed. They do not run callbacks, velocity or
collision, schedule artwork completion or OAM DMA, or render a complete game
frame. Source selection helper `2B22` is retained with the dispatcher bytes;
there is no separate public selector-helper call yet. CLI composition and a
complete per-object update path remain subsequent work.
