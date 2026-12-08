# THPS1 general-script and artwork state bridge

The separately validated [general script](THPS1-SPRITE-TIMELINE.md) and
[artwork service](THPS1-SPRITE-ARTWORK.md) share native state. Connecting them
requires preserving that shared state and the original call boundaries. An
art request, its fixed owner's frame offset, a queued packet, a prepared
packet and submitted VRAM bytes remain separate observations.

## Native state overlap

The script's 187 bytes contain a 35-byte object and 152 global bytes. The
artwork service's 175-byte layout overlaps **84 globals**:

| Native bytes | Count |
| --- | ---: |
| `C041`, `C078` | 2 |
| `C10C/C10D` | 2 |
| `C158..C197`, active OBJ palettes | 64 |
| `C433..C442`, four artwork request records | 16 |

The remaining 68 script globals are the 64 restoration palette bytes and
four camera velocity bytes. They remain shared script globals across objects;
they are not intrinsic state belonging to a particular skater.

Object byte 4 aliases an artwork-service frame byte only when its **actual
object address** equals `C93B`, `C981`, `C9A4` or `C9C7`. In that case the
alias is respectively `C93F/C985/C9A8/C9CB`. The script's byte `1D` chooses
a request or palette slot; it does not choose which physical object owns
that frame byte. For example, a script at `C9A4` requesting slot zero still
writes its own byte 4 when opcode `18` executes. A later artwork acceptance
for slot zero writes `C93F`, independently of that script's location.

The source OAM assembler visits 29 aligned 35-byte objects starting at
`C800`: 27 in its first loop and two at `CBB1`. This provides a concrete
object-address bound for a bridge. The four fixed owners are pool indices
9, 11, 12 and 13. The retained non-owner `CA53` is index 17. Allowing arbitrary
WRAM addresses would introduce aliases with queues or palette globals that
the separate compact APIs do not represent.

## Side effects outside the previous script contract

Every original `2C7C` call selects ROM bank 2 through the bank helper. The
artwork contract therefore receives both `C021=2` and actual ROM bank 2,
including calls that only wait or stop. Restored shadow and actual bank
values are separate inputs; they are not normalized until this call executes.

Both palette opcodes store object byte `1D` in `FFFA` **before** testing
their busy gates: opcode `44` at original PC `2EE7`, and `46` at `2F20`.
That scratch write happens even if either `C078` or `C10C` stalls the
command. Ready calls also change the already represented active palette,
palette slot and pending mask. A bridge must copy these source side effects
without pretending that hardware palette submission has already happened.
None of the 21 source-used handlers writes object byte `1D`; opcode `0E`
clears only byte zero. Thus its value is stable throughout each bounded call,
including calls visiting multiple commands, and the final object slot equals
the value stored by the last palette command.

The source request helper writes the frame before state 1, while the
existing script API promises final native state and command order rather
than per-byte request-write order. A bridge can preserve that same contract;
it must not manufacture an exact bus-write trace from the semantic update.

## Independent original-call audit

`thps1_sprite_bridge.py` reruns the 1,279 retained source cases and 683
paired native calls using the unmodified original instructions. It compares
each complete 175-byte artwork projection against a merge using the frozen
script after-contract plus the additional bank/scratch effects above. It
also checks the original full WRAM result and instruction-PC sequence.
For native cases it independently hash-checks the captured bus/IO files
and checks `FFFA`, `FF70` and `FF4F` against their actual native endpoints;
hardware clock registers are outside this comparison.

```powershell
python -B -X utf8 tools/research/gbc/thps1_sprite_bridge.py
```

The intended outputs are
`TestOutput/gbc-thps1-sprite-bridge/bridge-proof.json` and
`tests/NeversoftMultitool.Tests/GoldenFiles/GbcThps1SpriteBridge.json`.
Each compact case refers by name to the separately frozen timeline fixture,
retains a 175-byte input as deltas from one seed, original-result deltas,
before/after hashes, instruction count/hash and original writes outside the
old script contract. Expected artwork bytes come from original execution,
never from the merge being checked. Prior goldens and native captures remain
unchanged.

The completed audit passes **all 1,962 calls and 117,672 original
instructions**, with no excluded calls or unexplained artwork-control
differences. The only original writes outside the prior script contract but
inside artwork control are `C021` and `FFFA`: 1,969 bank-shadow writes through
PC `0008`, 13 flash scratch writes at `2EE7` and 18 restore scratch writes at
`2F20`. The 31 palette commands include 19 ready commands and 12 busy returns.
The final bank/shadow is 2 for every call. Seven ready flash commands call
the bank helper a second time and again select bank 2; those repeated writes
remain in the original write records.

The portable fixture is **2,119,000 bytes**, SHA-256
`b61a2c1d8bec4c699b8f2a113941b12d12be4117630155899b99336d974ef78f`.
This establishes the bridge merge independently of its C# implementation.

## Bounded API

A single-object bridge can own the script and artwork snapshots plus an
explicit source-owned object address. Restore validates the 84 global aliases
and the optional fixed-owner frame alias instead of accepting contradictory
copies. A snapshot retains the separate command and service-operation
ordinals. Restoring raw native bytes clears the artwork acceptance ledger,
as the existing artwork service already requires.
Script calls advance only the script command ordinal; artwork calls advance
only the artwork operation ordinal. Synchronizing the other view is not an
additional simulated call and does not advance that view's counter.

An explicit script call runs against the current shared values, then copies
its results to the artwork view, including bank and palette scratch effects.
An explicit artwork service call copies its resulting shared values and
applicable fixed-owner frame back to the script view. Request, preparation,
DMA submission and palette submission keep their existing separate calls.
Each operation works on cloned state and publishes both snapshots only after
the operation succeeds, including cancellation and budget checks.

Known queued, prepared and submitted packet provenance survives ordinary
script changes. A newer frame request cannot rename older queued or prepared
work. A direct script frame-offset write may invalidate that fixed owner's
current applied-frame identity; it cannot establish new acceptance identity.
Opcode `18` on a non-owner object must not invalidate any fixed owner's
identity simply because its request-slot byte happens to match.

The bridge does not provide a gameplay scheduler. A caller coordinating more
than one object must retain shared globals once and explicitly supply changes
between object calls. The bridge does not execute the intervening HUD,
controllers, movement, simple timer, audio service or OAM assembly, and it
assigns no frame or cycle duration to its explicit operations.

`GbcThps1SpriteBridge` now implements this single-object boundary without
changing the separate sequencer or artwork APIs. Its trusted snapshot restore
retains packet provenance; its raw native restore clears that provenance and
rejects contradictory aliases before replacing either view. Every direct
opcode `18` on a fixed owner conservatively clears that owner's current
applied identity, including writes of the same byte value. Queued, prepared
and submitted acceptance records remain independent.

Four focused test facts pass in the coordinating build. They cover
all 1,962 original script calls, 24 original artwork/palette lifecycle cases
at three physical object addresses, older queued/prepared identity during
newer requests, owner/non-owner direct frame changes, snapshot/native restore,
all 84 global aliases plus the owner frame alias, cancellation, budgets and
separate ordinal overflows. The September 9 build passed with zero warnings
and errors; the combined 18-fact THPS1 bridge/THPS2 artwork suite passed in
28.288 seconds. Logs are `TestOutput/gbc-integration/gbc-script-vram-build-02.log`
and `gbc-script-vram-tests.log`. The first build's test-only `Script` alias
collision with an existing namespace was corrected to `Sequencer`.
No new emulator run was needed.
