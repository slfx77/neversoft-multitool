# THPS1 artwork request, application and transfer stages

`thps1_sprite_artwork.py` reads the exact supplied THPS1 GBC ROM, gated by
SHA-256 `a365aa4da19001f6894ce64ba1cf184e9144362353cdf3db3eae49ac8a8a347c`.
It reuses retained native captures and original SM83 instructions. No emulator
was launched and no Core, CLI, UI or build files were changed for this slice.

```powershell
python -B tools/research/gbc/thps1_sprite_artwork.py
```

The durable output is
`TestOutput/gbc-thps1-sprite-artwork/artwork-service.json`. It contains exact
source table extents/hashes, original code ranges, native before/after WRAM,
original registers/instruction PCs and reconstructible source-case inputs.
The [general script proof](THPS1-SPRITE-TIMELINE.md) and its 187-byte compact
contract remain separate from the services below.

## Request acceptance changes the object before VRAM

The four records at `C433 + slot*4` hold state, requested frame, mode and a
fourth byte untouched by this service. Request helper `2896..28B1` writes a
different requested frame before setting state to 1; identical requests leave
both fields unchanged. The helper returns Z in either case.

`28B2..2998` scans slots **0, 1, 2, 3**. It accepts only a state whose bit 0
is set, and only when **all four bytes `C041/C057/C078/C02F` are zero**.
`C078` is a shared graphics-work mask, not exclusively a palette flag.
Even request states such as 2 or 254 are skipped; accepted states 3 or 255
are cleared entirely to 0. The other three record bytes remain unchanged.

For an accepted record the routine:

1. Clears its state byte and copies the requested frame to scratch `C007`.
2. Builds the seven-byte raw transfer descriptor at `C033..C039`.
3. Calls `0878` with selector B=0. The `C041==0` entry gate guarantees that
   its first queue record is available; the descriptor is copied to `C047`.
4. Writes the requested frame to the fixed slot owner's object byte 4.

The queue operation sets `C041`, so every later slot fails the busy gate in
the same pass. **At most one request applies per call**, with ascending slot
priority. A continuously renewed lower slot can defer later slots; the routine
contains no fairness rotation. `C10C` palette-pending state is not one of its
gates, and no palette, geometry, object flags or tile addend is changed.

The applied-frame field records queue acceptance. It does not itself prove
that VRAM, shadow OAM or displayed hardware OAM already contains that frame.

## Source ownership and exact tables

| Source | Exact extent | Role |
| --- | --- | --- |
| `00:2999` | 8 bytes | Four mode base addresses |
| `00:29A1` | 8 bytes | Four VRAM destination offsets |
| `00:29A9` | 8 bytes | Four offset-table pointers |
| `00:29B1` | 108 bytes | 54 mode-0/1 frame offsets; ends at next table |
| `00:2A1D` | 256 bytes | 128 mode-2/3 frame offsets; ends at following source data |
| `00:2B2D` | 16 bytes | Four stride-four object pointer records |

Slot owner first words are `C93B`, `C981`, `C9A4`, `C9C7`. The companion
words `C95E`, `C9EA`, `CA0D`, `CA30` are retained as source bytes, without
assigning them a role in this consumer. It always writes the first-word
owner's byte 4, independently of which object originally called the request
helper. Source pointer and descriptor ownership are explicit in the report.

Destinations are bank-0 VRAM `8000/80C0/8180/8240`. Large uploads occupy 256
bytes despite that 192-byte spacing, so adjacent large-mode slots overlap.
The service does not prevent that overlap or prove such combinations occur
naturally. A future VRAM materializer must preserve ordered writes.

| Mode | Bank selection | Base | Retained frames | Bytes |
| --- | --- | --- | ---: | ---: |
| 0 | `10` | `4800` | 54 | 192 |
| 1 | `10` | `6200` | 54 | 192 |
| 2 | `1D` for frame `<40`, else `1E` | `4000` | 128 | 256 |
| 3 | `1F` for frame `<40`, else `20` | `4000` | 128 | 256 |

Numbers in the address/bank columns and frame threshold are hexadecimal.
The offset index is byte-truncated `frame*2`; the raw frame selects the bank
before the offset is used. Counts are the exact previously proven structural
source bounds, not arbitrary byte aliases or natural animation reachability.
The existing sprite catalog retains 364 mode/frame sources; the service has
**1,456 slot/mode/frame bindings** because all four slot destinations are
source-defined. Geometry remains a separate object/group/frame-table choice:
the service does not convert a mode into an object group or infer a palette.

The raw descriptor is:

```text
u8 sourceBank, u16 byteCount, u16 vramAddress, u16 sourceCpuAddress
```

This is distinct from the other six-byte graphics descriptor format. It is
submitted through the native seven-byte raw queue and remains byte-exact.

## Queue and hardware stages

`0878..0899` uses reservation routine `08BC..08DD`. Primary queue records
are `C041..C043` and `C044..C046`, each holding state, selector and raw payload
index. Two seven-byte payloads live at `C047..C04D` and `C04E..C054`.
`C055/C056` retains a remaining-byte count for longer generic transfers.
The artwork gate allows the first record, which becomes `01 00 00`; a
pre-existing second record is preserved. No second-record capacity assumption
is needed for artwork acceptance.

`0705` first handles deferred `C02F` work, then primary/secondary transfer
queues, then other work. For the accepted raw art record, `0738` temporarily
sets queue state 2, selects bank 7, resolves payload index 0 and prepares:

```text
C07A: source bank
C07B: byte count low byte; 0 represents 256 for this transfer path
C07C/C07D: destination
C07E/C07F: source
```

It sets `C078` bit 2. These 192/256-byte art uploads fit one native chunk.
`08F5..090B` then empties the first record or hands the second record's
selector/index to the first and clears second state. This preparation is
still not a hardware copy. The source cases include a nonempty second record
to check the exact handoff without pretending to execute its unrelated work.

In the CGB path (`C02B=11`), `032D→03E1→0491` consumes bit 2. `04A5..0528`
selects the source ROM bank and writes GDMA registers `FF51..FF55` for the
prepared source/destination. Art writes use VRAM bank 0, 12 or 16 blocks of
16 bytes, then clear the graphics-work bit. Source-instruction checks record
these exact register commands. They do not model DMA cycles or mutate a
synthetic VRAM image; retained later VRAM provides the completion evidence.

The ordinary source call order is explicit:

```text
026D hardware OAM DMA → 0271 pending graphics/palette hardware work
... object controllers/general script updates ...
02EF art application → 02F5 HUD producer → 02FB next shadow OAM
02FE prepare queued transfer
```

The HUD producer `04:4214..42F0` is not a palette routine. It checks
`C041|C057` and returns after artwork has queued; when idle it can update
`D8xx` HUD bytes and submit a different transfer. The native comparison
executes this full intervening source routine rather than excluding its writes.

## Palette priority stays separate

The source hardware dispatcher checks graphics work before palette work.
For a script flash/restore request (`C10C` bit 2), `05AB` uses `C10D` to
select eight active bytes from `C158 + slot*8`. `05C6` writes OBJ index
`80 + slot*8` to `FF6A`, followed by eight unchanged bytes to `FF6B`, then
the consumer clears only palette bit 2. The consumer does no color repack;
the active bytes already reflect any earlier palette producer/fade path.
Full BG/OBJ palette producers use separate bits 0/1 and are not folded into
the artwork request.

All eight slot cases prove that an art request can queue while the palette
is pending. A first hardware-service call emits the art DMA command and
leaves the palette pending. A separate next call emits its eight palette
bytes and clears that bit. No frame or cycle duration is assigned to these
explicit calls. The earlier source-derived appearance and fade policies remain
documented in [THPS1-SPRITES.md](THPS1-SPRITES.md).

## Native and independent instruction evidence

The retained `thps1-sprite-art-02` trace provides 50 post-intervention
`28B2` to pre-intervention `02FB` intervals. **All match full 8 KiB WRAM,
A/B/C/D/E/F/H/L/SP and the final bank: 5,916 original instructions, zero
excluded intervals.** The other 24 KiB physical WRAM remains unchanged.
Ten intervals accept frames; forty cover idle/other graphics-producer behavior.
They cover modes 2/3 and frames 0/63/64/88/127. These are controlled source
inputs whose earlier complete intervention audit is retained; natural
controller scheduling is not inferred from them.

Those older intervention files omit HRAM. The incoming return word `02F2`
is reconstructed from the independently verified `CALL 28B2` at `02EF`.
All registers come from the actual native row. The executed path writes its
scratch before reading it. Full WRAM/GPR equality provides the check; there
is no claim that unrecorded HRAM bytes or hardware clocks were observed.

Twenty later assembled/display snapshots match the complete 256-byte source
uploads: **5,120 actual VRAM bytes**. Fourteen retained ordinary/level-selector
snapshots are also freshly checked: **56 source-owned uploads and 10,752
VRAM bytes** at the exact four slot destinations. They supplement the earlier
OAM/palette/pixel proof without inventing timing between snapshots.

**1,552 independent source cases execute 564,891 original instructions**:

| Cases | Count |
| --- | ---: |
| Every retained slot/mode/frame, through application, preparation and DMA command | 1,456 |
| Pending-state bit edges | 24 |
| Four busy gates across slots | 48 |
| All nonempty pending masks/priority | 15 |
| Second-record handoff | 1 |
| Graphics/palette priority and exact palette port writes | 8 |

Expected application/preparation bytes come from independent models checked
against the full 8 KiB original-instruction state. Case inputs retain explicit
changes relative to one native seed; model state never feeds the original
runner. Within each staged case, the previous original result feeds the next
explicit original call. Opaque record bytes are seeded to distinct nonzero
values and remain unchanged. Synthetic HRAM return setup is excluded from
the original write log. Bounds reject requested frames outside source ownership
only after a request is eligible for acceptance.

## Bounded promotion shape

This evidence supports an explicit artwork-service call that consumes four
request records, four busy inputs and retained queue/application state, and
returns zero or one source-owned upload plus the fixed owner-frame update.
Queue preparation and hardware/materialization should remain separate calls
or explicit events. The source record should retain slot, mode, requested and
previous/applied frames, owner pointer, raw descriptor, source bytes and
destination. Global mode `C435` must not silently become every slot's mode.

A caller can then materialize ordered uploads into a retained VRAM state and
assemble the actual object's group/base-frame/attributes/tile addend with the
current palette bytes. Rendering a canonical mode/frame alone does not prove
that physical object context. No universal gameplay scheduler, background
composition, animation duration or implicit palette completion is proposed.

## Portable original-only fixture and proposed API

The independent generator is `make_thps1_artwork_reference.py`:

```powershell
python -B tools/research/gbc/make_thps1_artwork_reference.py
```

It produces
`tests/NeversoftMultitool.Tests/GoldenFiles/GbcThps1SpriteArtwork.json`,
8,472,650 bytes, SHA-256
`5fd13ad2ba232b41b8010c98365a15760fcefccad36a4bb6ee2dc4e139d2c0d3`.
The earlier report supplies declared inputs and native artifacts only. This
generator reruns original instructions and extracts original queue packets,
owner writes, prepared bytes and submitted IO commands. It does not use the
semantic model's accepted events or expected states.

The fixture retains all 1,456 bindings and 1,552 source cases, 50 native
intervals, 360 distinct physical raw sources, native VRAM base/deltas and all
56 ordinary raw-range observations. Source states use one 175-byte seed plus
input/result differences. Ordered writes are packed as original-PC u16,
address u16, value u8, little endian. Full instruction-PC sequences remain in
the research report; the portable file retains counts and hashes. Every state
and VRAM delta is reconstructed and hash-checked by the generator before the
file is published. No repeated full WRAM buses are included.

The proposed compact native layout is explicit and title-specific:

| Offset | Native bytes | Length |
| ---: | --- | ---: |
| 0 | `C000`, graphics bank scratch | 1 |
| 1 | `C007`, frame scratch | 1 |
| 2 | `C021`, ROM bank shadow | 1 |
| 3 | `C02B`, hardware mode | 1 |
| 4 | `C02F..C07F`, complete queue/work region | 81 |
| 85 | `C10C/C10D`, palette producer | 2 |
| 87 | `C158..C197`, active OBJ palette bytes | 64 |
| 151 | `C433..C442`, four request records | 16 |
| 167 | `C93F/C985/C9A8/C9CB`, four fixed applied-frame bytes | 4 |
| 171 | `FFFA`, scratch | 1 |
| 172 | actual ROM bank, separate from `C021` | 1 |
| 173 | current WRAM-bank selector | 1 |
| 174 | current VRAM-bank selector | 1 |

This is **175 bytes**. The THPS2 proposal additionally requires its full
object, decoder and WRAM output/history buffers; THPS1 has no corresponding
decoder state for these raw uploads. Full object geometry and palette source
selection remain with the existing catalog/sequencer. Only the four frame
bytes are read/written by the application service itself. Retaining the full
queue region preserves unrelated queued work even when this bounded art API
does not execute it.

Older native intervals directly observe only the first 171 WRAM bytes. The
fixture marks offsets 171..174 unobserved in those captures and retains the
original-runner reconstruction separately. Native application checkpoints
at `02F2` are original-instruction intermediate states constrained by the
exact native endpoint at `02FB`; the intervening HUD changes are explicit.
The source cases have fully declared compact input state.

Suggested calls align with THPS2 while keeping their native behavior distinct:

- `RequestArt(slot, frame)` mirrors helper `2896`; it changes no artwork mode.
  General-script mode command `42` and external native-state restoration stay
  explicit operations.
- `ServiceArt()` executes one bounded `28B2` pass and returns at most one
  queued raw transfer plus the fixed-owner frame update.
- `PrepareTransfer()` processes a source-owned first raw queue record using
  payload index 0 or 1, retaining queue handoff and the prepared six bytes.
- `SubmitTransfer()` emits the original DMA command from prepared bytes.
  The optional next palette call emits the current eight palette bytes; it is
  not silently combined with the DMA stage.
- A separate pure materializer applies submitted ROM bytes, in order, to a
  cloned 16 KiB VRAM buffer. It does not claim hardware cycles or display timing.

Snapshots and calls should be immutable/transactional and untimed. This slice
does not establish generic indexed graphics transfers, longer raw transfers,
the DMG hardware route or every competing graphics branch. Unsupported queued
work needs an explicit boundary rather than interpretation as skater art.
The ordinary proved CGB art lifecycle uses `C02B=11` and bank-0 VRAM, while
the snapshot retains the actual selectors instead of normalizing restored
bytes. The WRAM-bank selector is preserved, with no bank switch in this route.

### Identity survives only the evidence that supports it

The 1,456 bindings produce **1,440 distinct raw descriptors**. For each slot
in modes 0 and 1, frames **35, 52 and 53** share the exact descriptor: eight
three-way alias groups. Their current canonical geometry also agrees, but
their source selectors remain distinct. `descriptorCandidates` retains every
binding; a queue packet cannot identify one of those frames uniquely.

Known acceptance identity therefore belongs in a separate provenance record.
`CaptureState()`/`Restore(snapshot)` may retain that record. A raw
`RestoreNativeState(bytes)` must clear it, then expose only exact descriptor
candidate sets or unknown identity. It must not label a queued or prepared
packet with the newest request, the current applied-frame byte, or the first
matching alias. Prepared identity comes from `C07A..C07F`; submitted identity
comes from the actual DMA command.

Three extra original-instruction restore cases cover both raw payload indices.
They replace the request/applied frame after queuing, then replace the raw
queue packet after preparation. Submission still uses the older prepared
source. An alternate branch calls `0705` again on those same restored bytes:
the original routine has **no `C078` busy guard here** and overwrites the
prepared bytes from the new queue. That subsequent submission uses the new
packet. Both alternatives are explicit fixtures; no identity is inferred from
the restored requests in either branch.

The materialization fixture applies two adjacent 256-byte uploads in both
orders, with a **64-byte overlap** and different final VRAM hashes. The later
upload leaves the older slot only partially intact. Uploaded provenance must
therefore track byte ranges, or invalidate a whole-slot identity after an
overlap; it cannot claim both complete frames remain present. Actual rendering
should use the resulting VRAM bytes and the object's current geometry/palette.

## Production validation

The GbcThps1SpriteArtService promotion passed all eight focused artwork-service
test facts in root's coordinated build 16462: zero failures or skips,
4.822 seconds. The build completed with zero errors and 24 existing warnings.
The tests consume the frozen original-only fixture: all 1,456 bindings,
1,552 source cases, 50 native intervals, restored-packet alternatives,
retained native VRAM ranges and both overlapping upload orders. Snapshot
immutability, cleared identities, source bounds, unsupported graphics work,
cancellation and transactional budgets are also checked. This validates the
explicit calls, without establishing a game scheduler or frame freshness.
