# THPS2 script and artwork state composition

`GbcThps2SpriteArtService.AdvanceScriptCall` executes one existing source-bound
script call against the current fixed skater object at `C911`. It retains
pending transfer ownership and artwork buffers. Service, preparation and
submission are still distinct explicit operations; no frame duration or
controller schedule is assigned.

## Verified merge

The sequencer's 43 bytes cover the 39-byte object and `C3FE`, `C3FF`, `C400`,
`C629`. Original `27B6` additionally executes `RST08` at `27B9`, selecting ROM
bank 3 and setting its `C021` shadow to 3 before any script command. Those are
control indices 113 and 108 in the artwork snapshot. Every other artwork
control byte remains unchanged by the source-owned script calls.

`thps2_script_art_bridge.py` checks this complete merge over all 2,451 existing
original-code cases, using 128 distinct actual/shadow bank canary pairs, and
all 644 retained native calls. The combined execution is 256,900 original
instructions. Native calls match all fixed WRAM, all artwork-contract HRAM
bytes and recorded WRAM/VRAM banks. Their starting actual ROM bank is supplied
from the recorded `C021` shadow; it is not a separate physical-bank measurement.
No transfer or peripheral-register event occurs inside these script calls.

The immutable `GbcThps2ScriptArtBridge.json` fixture retains full 116-byte
native inputs/outputs, source bank canaries and the hash of the existing
script fixture. Neither the translated sequencer nor production outputs
generate its expectations.

## Ownership and transaction boundaries

The composition starts the sequencer from the service's current shared bytes.
It commits the resulting shared state and both bank fields together only
after a successful bounded call. The script command ordinal survives trusted
snapshot restoration; an explicit native restoration resets that external
history along with derived artwork ownership.

A script requesting a new frame does not rename the previously prepared raw
packet or upload anything. The object frame changes when the art service
accepts queue work; VRAM changes only on a later explicit submission. Sound
requests remain sequencer results for an external consumer. Arbitrary object
addresses, audio queue execution, controllers, physics and display timing
are outside this fixed-skater composition.

Three focused facts cover all original/native merge cases, a new frame request
while the previous frame remains prepared, trusted and native restoration,
and transactional command/byte/cancellation/ordinal bounds. The coordinated
September 9 build passed with zero warnings and errors; all ten artwork-service
facts, including the three composition facts, passed in 25.106 seconds.
Logs: `TestOutput/gbc-integration/gbc-thps2-bridge-build.log` and
`gbc-thps2-bridge-tests.log`; binaries are retained under `gbc-bridge-build`.

## Submitted artwork and isolated rendering

`MaterializeVram` applies ordered completed transfers to an immutable copy of
both 8 KiB VRAM banks. Requesting, decoding, queueing and preparing art do not
change this snapshot. Each body transfer replaces exactly 512 bytes at `8000`
in its explicitly selected bank; bytes outside that window remain intact.
The last completed upload identity is retained separately for each bank.
Restoring unknown compressed work and later submitting it cannot retain an
older upload's logical ownership merely because its pixels happen to match.

`RenderFrameFromVram` takes a selected authored body template, complete VRAM,
and all 64 hardware OBJ palette bytes. The verified body templates read bank
zero, tiles 0..31; a transfer to bank one therefore does not change their
isolated rendering. The method preserves template piece order, palette and
per-piece flags while allowing geometry and submitted art to represent
different frame requests. Live actor flags, OAM assembly, background priority,
palette scheduling and a playback clock remain separate work.

The new bounded checks cover all 5,275 existing source raster expectations,
33 independently rendered mixed-art/template/palette cases, a queued frame
change while older art remains in VRAM, two-bank writes, ownership replacement,
and rejected/cancelled operations. The 48,693-byte mixed fixture
`GbcThps2SpriteVram.json` has SHA-256
`79f8cf81315b695e2f44e6000b4511eb7319d16537c0fe5df05a0240fb4725c6`.
It was generated using the separate research renderer and pins that renderer
and the existing source fixture by hash. An independent review re-ran all
33 cases / 33,792 pixels from the ROM inputs and matched every result.
The build passed with zero warnings/errors; all 18 focused facts (four THPS1
bridge and fourteen THPS2 artwork/script/VRAM) passed in 28.288 seconds.
Logs: `gbc-script-vram-build-02.log` and `gbc-script-vram-tests.log` under
`TestOutput/gbc-integration`. The first build's test-only namespace alias
collision was corrected before this successful build.

```powershell
python -B tools/research/gbc/thps2_script_art_bridge.py --golden tests/NeversoftMultitool.Tests/GoldenFiles/GbcThps2ScriptArtBridge.json
```
