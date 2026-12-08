# THPS1 object-pool OAM calls and current-VRAM sprite planes

`thps1_oam_runtime.py` connects the previously proven object, artwork and
palette boundaries to the original OAM producer at `02:4000`. This is a
separate runtime contract from the canonical isolated sprites exported by
`GbcThps1SpriteCatalog`. It uses existing captures; no new emulator was run.

```powershell
python -B -X utf8 tools/research/gbc/thps1_oam_runtime.py
```

The script reads only the exact supported THPS1 ROM and retained artifacts.
It preserves the prior sprite census, artwork fixtures and native captures.
The full proof is `TestOutput/gbc-thps1-oam-runtime/oam-proof.json`.

## Native boundary and compact state

The native caller has already selected ROM bank 2 at `02FA`. This proof
starts at the original `CALL 4000` at `02FB` and stops at its expected return
`02FE`, or at the distinct capacity exit described below. The assembler
does not select a ROM or WRAM bank. Its known shadow destination is physical
WRAM bank 1 at `DE00..DE9F`; retained native `FF70=F8` selects that physical
bank. The ROM-bank precondition and physical WRAM destination are explicit.

The compact contract retains **1,186 bytes** in this order:

| Offset | Native region | Bytes |
| ---: | --- | ---: |
| 0 | `C800..CBF6`, all 29 complete 35-byte objects | 1,015 |
| 1,015 | `C025..C027`, master and two pool enables | 3 |
| 1,018 | `C02B`, hardware-mode discriminator | 1 |
| 1,019 | `C1F6`, camera Y delta byte | 1 |
| 1,020 | `C1FC`, camera X delta byte | 1 |
| 1,021 | `DE00..DE9F`, previous shadow OAM | 160 |
| 1,181 | `FFFA..FFFE`, assembler scratch | 5 |

The proved production candidate uses the CGB `C02B=11` branch. Whole objects
and the previous shadow are retained even though most bytes are only
preserved. Across this fixture, 103 distinct contract addresses are read by
the original instructions. The read census accounts for every RAM read
outside the direct caller's HRAM stack; no hidden queue, art-request,
palette-selection, controller or physics input is needed by this producer.

## Camera, visibility, source geometry and clipping

`C025=0` returns immediately and preserves shadow OAM and all scratch. Any
nonzero master value enables the producer. Nonzero `C026` selects the first
27 objects; nonzero `C027` selects the final two. Objects remain in source
pool order, and an exhausted capacity stops visiting later objects.

For each visited object, flag bit 7 enables camera adjustment before the
visibility test. Byte 1 bit 1 adds the signed camera Y byte to object byte 7;
bit 0 adds camera X to byte `0A`. Both additions wrap to a byte. This can
change invisible objects when bit 6 is clear. An already adjusted snapshot
must not have this call applied again unless another native call is intended.

Flag bit 6 enables piece assembly. The group is `object[0] & 0F`, independent
of the artwork request slot or mode. The frame table index is
`((object[3] + object[4]) * 2) & FF`, divided by two to address the existing
source-owned frame reference. All supported source references come from the
existing catalog; this proof does not repeat its complete static census.

The assembler writes attributes to `FFFE`, anchor Y to `FFFB`, anchor X to
`FFFC` and tile addend to `FFFD`. Whole-object flips subtract 16 or 8 from the
corresponding anchor before negating source piece offsets. Position and tile
addition wrap to a byte. Each candidate is omitted when its OAM Y is at least
`A0` or X is at least `A8`. Values zero are allowed by the producer, even when
the resulting hardware piece is outside the visible screen. Attribute bytes
remain `((pieceXor ^ (object[1] & F0)) | pieceOr) + object[2]`, with byte
wrapping and no palette-bit masking.

The producer reserves 40 OAM entries in `FFFA`. Every emitted piece consumes
one; clipped pieces consume none. On a normal incomplete fill, only unused
Y bytes become `F0`. Their old X, tile and attribute bytes remain intact.
The fixture retains all 160 bytes, including those stale unused fields.

## First-pool capacity has an abnormal original return

The first pool saves `HL=C027` on the stack at `4068`. On the normal path it
restores that saved word at `4088` before visiting the second pool. When the
first pool emits its fortieth piece, however, `4084` executes `RET Z`
**before that restoration**. The return consumes the saved word and lands
at **`C027`**, with SP still **two bytes below** the pre-call SP. It does not
return to `02FE`.

Three unchanged-ROM source cases prove this exact result: an exact 40-piece
first-pool fill, an overfull first-pool frame, and an overfull pool whose
later camera-enabled object must remain untouched. The bounded runner stops
at this foreign control address; it never executes WRAM as instructions or
normalizes this path into a successful caller return.

Exhaustion in the second pool returns normally because the saved `C027`
word has already been removed. Cases with two overfull second-pool objects
and with first-pool pieces followed by second-pool exhaustion verify that
distinction. A future API should expose the resulting shadow and object
state together with the explicit abnormal outcome, return address and SP
delta. It must not report a normal return merely because 40 entries were
successfully emitted.

## Original and native proof

The retained `thps1-sprite-assembly-01` and `thps1-sprite-art-02` captures
provide **22 direct native intervals**. Their post-intervention pose at
`02FB` and assembled endpoint at `02FE` match every physical WRAM byte,
A/B/C/D/E/F/H/L/SP/PC and all five final scratch bytes: **24,660 original
instructions**, no excluded interval.

Those earlier intervention inputs omit HRAM. The proof explicitly supplies
zero scratch and executes the original caller's own `CALL`; each visible
case overwrites `FFFA..FFFE` before reading it. Final scratch comes from
captured IO. This establishes the declared reconstruction and native
endpoint, without claiming that incoming HRAM or hardware clocks were
observed.

**577 additional source cases** exercise three distinct source templates,
all four flip combinations, five first/second-pool positions, six clipping
locations, camera/visibility/axis/wrapping edges, master/pool enables and
capacity exits. Of these, 116 cases cover wrapped attribute/tile addends
and doubled frame-selector wrapping across all eight source groups. Together
the **599 cases execute 629,315 instructions**:
596 normal returns and three abnormal first-pool capacity returns. The
largest call executes 2,418 instructions and writes 231 compact-state bytes
in its ordered write trace.

`GbcThps1OamRuntime.json` is **6,841,816 bytes**, SHA-256
`7d13af169b9c0dcf6df8270491d14b17603f594333d57c28a70f088b513f91b3`.
It retains a compact seed, per-case input/result differences and hashes,
original registers, packed original-PC/address/value writes, source frame
ownership and emitted piece ownership. Twenty-one complete frame references are
deduplicated. Expected bytes come from original instructions and are checked
against a separate semantic producer; the semantic result never feeds the
original runner.

## Rendering explicitly supplied OAM and materialized VRAM

A separate renderer can consume 160 OAM bytes, physical 16 KiB VRAM and
64 raw OBJ palette bytes to create a transparent **160×144 sprite plane**.
It uses 8×16 pieces, masks tile bit zero, applies the emitted hardware flip
bits and bank/palette selectors, and first selects ten Y-eligible OAM records
per scanline. X position and transparency do not free a selected slot. The
earliest selected nonzero color in OAM order wins. Palette words are current bytes; source appearance selection,
fade/repack or pending palette completion is not repeated.

This renderer never resolves artwork from an object's requested/applied
frame. A partial or overlapping transfer changes the physical bytes it reads.
Its OAM input is explicit: newly produced shadow OAM and already submitted
hardware OAM are separate inputs, with no freshness or frame-delay guess.

**22 retained display rasters match 13,224 nontransparent native framebuffer
pixels** using actual hardware OAM, VRAM and native palette state. They have
at most eight candidate objects per scanline. Their evidence therefore does
not independently establish the ten-object hardware selection boundary.
That rule and CGB OAM-index priority are separately pinned to the actual
BizHawk 2.6.3 Gambatte source: `sprite_mapper.cpp` at submodule commit
`41625838dfcd4904c4f143cce9b7a118b9f6edc3` selects Y candidates first;
`ppu.cpp` chooses the lowest OAM index among nonzero colors. The retained
manifest is `TestOutput/gbc-thps2-oam/gambatte-source/source-manifest.json`.
All 22 THPS1 display-state ZIPs independently report `Version 2.6.3` in
`BizVersion.txt`, and the pixel validator hash-checks the pinned mapper/PPU
sources before using this selection rule.
The shared `GbcSpritePlane.Render` helper and its independent source-rule
tests implement that rule for both titles. BG priority and LCD scheduling
remain outside the sprite-plane contract.

Eight additional source rasters use the previously proven two overlapping
256-byte upload orders, with their 64-byte overlap, through all four object
flip combinations. Their geometry selectors deliberately differ from the
uploaded frame identities. The original assembler produces their placed OAM
in **11,128 instructions**; the resulting physical-VRAM planes contain
**4,308 opaque pixels**. These are declared combinations, not natural
gameplay observations.

`GbcThps1OamPixels.json` is **610,199 bytes**, SHA-256
`8ff496ed64a8c422602e980fb39b5edd5866a55d8ed671e7d4f3a26bfd8dce4a`.
It stores current OAM, VRAM deltas and palette bytes, sparse expected RGBA
pixels and complete raster hashes, plus captured source identities. Native
expected colors are copied from the actual framebuffer at the checked sprite
positions. Pixel-zero transparency is the explicit export policy.

## Promotion

`GbcThps1OamAssembler` should expose one bounded, transactional call over
the complete 1,186-byte layout. Its result should retain immutable state,
ordered native writes, visited object/frame references, emitted OAM-to-source
piece bindings, remaining capacity, and either `returnedToCaller` (`02FE`,
SP delta 0) or `firstPoolCapacityReturnsThroughSavedC027` (`C027`, delta -2).
Source bounds, cancellation and explicit work budgets must fail before
publication. Neither result type implies hardware DMA or displayed pixels.

A pure `RenderOam` operation should take its OAM, VRAM and palette inputs
explicitly and return the declared sprite plane. It can be used with the
assembler's shadow bytes, the artwork service's ordered VRAM materializer,
or retained hardware bytes. The source template and upload identities remain
metadata; rendering reads physical tile bytes. An external coordinator must
merge the single-object bridge into the complete object pool and maintain
the independently shared camera deltas, pool flags and previous shadow.

`GbcThps1OamAssembler` now implements the 1,186-byte producer and delegates
`RenderOam` to the shared `GbcSpritePlane` helper. Four focused facts cover all
599 original calls and ordered writes, the two capacity-return forms, all
30 physical-VRAM rasters, exact and failed work budgets, rejected source
partitions, cancellation and immutable state. All four facts passed in the
coordinated 43-test OAM/frame-program suite (zero failures/skips, 23.077s).
Build `gbc-oam-build-02.log` passed with zero warnings/errors in 61.07s;
`gbc-oam-tests.log` and the CTRF report retain the test result.
