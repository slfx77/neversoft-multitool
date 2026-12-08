# THPS1 script/artwork composition boundary

This earlier source review is now implemented by the tested
[`GbcThps1SpriteBridge`](THPS1-SPRITE-BRIDGE.md). The source contracts and
limitations below remain applicable; its historical implementation status
is superseded by that document.

This source/API review introduces no production bridge, emulator run, clock
or implicit artwork completion. The ROM SHA-256 is
a365aa4da19001f6894ce64ba1cf184e9144362353cdf3db3eae49ac8a8a347c.

Run python -B tools/research/gbc/thps1_sprite_composition.py. The report at
TestOutput/gbc-thps1-sprite-composition/composition.json replays the retained
1,279 source and 683 paired native calls from their original declared inputs.
All 1,962 calls and 117,672 original SM83 instructions retain exact full WRAM
and register outputs. The additional 175-byte art projection passes every
call. All 683 native after-IO samples also match FFFA and unchanged VBK/SVBK
selectors. Original-PC writes, before/after art/object bytes and input-report
hashes are retained. No C# outputs feed this proof.

## Exact layouts and aliases

The sequencer stores the independent 35-byte object first and 152 globals in
ascending absolute-address order. The art service stores its own 175-byte
layout. Their shared global intersection is exactly 84 bytes:

| Native address | Sequencer offset | Art offset | Role |
| --- | ---: | ---: | --- |
| C041 | 35 | 22 | First graphics queue busy state |
| C078 | 36 | 77 | Prepared graphics-work mask |
| C10C | 37 | 85 | Palette producer flags |
| C10D | 38 | 86 | Palette producer slot |
| C158..C197 | 39..102 | 87..150 | 64 active OBJ palette bytes |
| C433..C442 | 171..186 | 151..166 | Four complete artwork requests |

Sequencer-only globals are restoration palettes C198..C1D7, offsets
103..166, and camera velocities C1F3/C1F4/C1F9/C1FA, offsets 167..170.
Restoration palettes must survive composition even though the art service
does not contain them.

The sequencer has no object address. A caller must preserve this identity
before treating object bytes as native aliases:

| Object address | Artwork slot | Object byte | Art offset |
| --- | ---: | ---: | ---: |
| C93B | 0 | 4 | 167 |
| C981 | 1 | 4 | 168 |
| C9A4 | 2 | 4 | 169 |
| C9C7 | 3 | 4 | 170 |

Application table 00:2B2D selects these fixed owners independently of the
requesting object. Object byte 1D supplies a request/palette slot, not proof
that the object owns it. A request from another object using slot 0 updates
C433/C434; subsequent application writes C93F, not that requester's byte 4.
The 117 retained calls on CA53 are an existing sequencer-object example
outside the four art owners.

For the bounded object-raster bridge, use the renderer's explicit object
domain: 27 objects at C800 + index*23h and two at CBB1/CBD4. Requiring a
recognized object start prevents fabricated addresses from aliasing queue
or palette globals. Other externally located objects need a separate policy.

## Script writes and additional native effects

Opcode 2E calls 2896 with a source frame and object slot. If the requested
frame differs, the original writes the frame first at 28AC, then state 1
at 28AF. Mode and fourth record byte remain unchanged; a repeated request
changes neither byte. Z returns in both cases and dispatch continues.
No application or upload occurs. The sequencer exposes final state and
command visits, not a native memory-write trace. A bridge must not describe
its internal assignment order as such a trace or call RequestArt a second
time after merging the script's request bytes.

Opcode 42 waits on any nonzero global C433, regardless of object slot, then
writes only C435. Do not broadcast that mode to the other request records.

For 44/46, the original writes object[1D] to FFFA first, at 2EE7/2F20,
before checking C078 and C10C. This happens even on a busy return.
When ready it writes C10D. Opcode 44 replaces the active slot's second
color with FF/7F; 46 copies the corresponding restoration slot from
C198..C1D7. It then sets C10C=4. These are active WRAM palette changes;
hardware OBJ bytes change only after a later dispatcher/materialization call.

Every entered script call selects ROM bank 2 at 2C7F: RST 08 writes
C021=2 at 0008 and the mapper at 000B. Both outputs are absent from the
187-byte sequencer but present at art offsets 2 and 172. The projection
updates those and FFFA at offset 171 after any attempted palette command.
Otherwise FFFA is preserved. No used command changes VBK/SVBK.
The replay verifies 31 palette attempts, including 12 busy calls, and all
1,962 bank/HRAM projections.

Other art-private bytes remain unchanged, except object byte 4 when the
selected object is a fixed owner. Opcode 18 changes that byte independently
of artwork. A preserving merge should invalidate a current applied-frame
identity if this byte changes, while retaining queued/prepared/submitted
packet identities: the older upload has not been renamed.

## Preserving bridge proposal

RestoreNativeState deliberately clears external provenance and cannot serve
as the normal script-to-art merge. Current public APIs lack a preserving
merge operation. Proposed owned production files are a new
GbcThps1SpriteComposition.cs, focused tests and an independent projection
fixture. The only existing Core change needed is an internal transactional
script-effect merge in GbcThps1SpriteArtService.cs. The sequencer and source
catalogs need no layout changes.

The composite snapshot should retain:

- The art snapshot with accepted, queued, prepared and submitted provenance.
- Explicit object addresses, independent 35-byte objects and per-object
  command ordinals. Present fixed-owner frame aliases must agree with art.
- The 68 script-only globals, including every restoration palette.
- Separate materialized 16 KiB VRAM and 64 hardware OBJ palette bytes;
  active WRAM palettes must not alias the hardware palette image.

AdvanceScriptCall(objectAddress) builds a fresh 187-byte input, executes
one sequencer call and merges atomically. Verify all 84 shared before-values
and the relevant owner alias to reject stale script results. Preserve
queue payloads and pending/upload ledgers. C041/C078 are read-only for
the 21 used opcodes, as are opaque request bytes and modes of slots 1..3;
reject unexpected changes instead of overwriting them. Copy permitted
request/palette effects once, apply the source-derived bank/HRAM effects,
and update only the selected object's frame alias. Emit sound requests as
external events.

ServiceArt, PrepareTransfer and SubmitTransfer remain distinct forwarding
calls. After ServiceArt, synchronize every present fixed-owner full object
whose frame changed, not only the most recently stepped object. Missing
objects remain missing; do not invent their geometry. Explicit materialization
updates the separate VRAM or hardware palette snapshot. Raw restore clears
provenance, while trusted composite snapshot restoration preserves it.

The report provides all 1,962 original art projections. A portable bridge
fixture can pair them with independent 187-byte before/after contracts from
the frozen timeline golden. Further focused checks should cover stale merges,
non-owner requests, direct frame changes with old prepared work, slot-0-only
mode changes, busy palette scratch effects, active versus hardware palettes,
restoration palettes, rollback and immutable copies.

## Operation order and raster scope

The source main loop is:

    026D hardware OAM DMA
    0271 previously prepared graphics/palette hardware service
    ... external controllers and object script updates ...
    02EF artwork application
    02F5 external HUD producer
    02FB next shadow OAM assembly
    02FE queued-transfer preparation

An explicit operation list can follow those boundaries without assigning
elapsed time: submit/materialize previous work, explicitly selected script
calls, apply requests, external HUD boundary, optional object assembly,
then prepare for later submission. Back-to-back service/prepare/submit calls
are a requested native-call sequence, not proof of a single displayed frame.
Preparation has no C078 busy guard and can overwrite prepared work; do not
add a guard silently. A palette needs a separate dispatcher call after DMA.

An untimed object raster must use actual object group/base/frame, flags,
attribute and tile addends, then retained VRAM and hardware OBJ palettes.
Calling canonical RenderFrame for the newest requested frame would replace
these inputs with source art/palettes and lose pending or overlapping work.

The assembler selects group object[0]&0F and frame selector
(object[3]+object[4])&7F, from the original byte-doubled pointer offset.
For each piece:

    tile = (sourceTile + object[0D]) & FF
    attributes = (((sourceXor ^ (object[01]&F0)) | sourceOr) + object[02]) & FF
    VRAM offset = ((attributes&08) != 0 ? 8192 : 0) + (tile&FE)*16
    palette offset = (attributes&07)*8 + colorIndex*2

Use 32 actual VRAM bytes per 8x16 piece, transparent color zero and source
piece order for OAM priority. Source group/table bounds still apply.
The object slot alone does not prove tile ownership: tile addend and final
attribute bank can reference another upload or unknown restored bytes.

For the initial bounded exporter, require an explicitly post-camera object.
The optional source camera adjustment reads C1F6/C1FC, absent from both
contracts. Do not synthesize those deltas by integrating script velocities.
A source-native assembler can preserve byte wrapping, A0/A8 piece rejection
and an explicit 40-piece capacity. An isolated PNG still does not implement
global OAM ordering, per-scanline limits, background priority, HUD or frame
freshness. Preserve object anchor, template/source frame and per-piece VRAM
ranges/provenance as metadata, including unknown and partially overwritten art.
