# THPS1 template-4 gameplay indicator artwork

One complete object family remains outside the existing 386 source-bound
sprite frames: **group 0, frames 7–10**, selected by initializer 4 and script 13.
This audit does not repeat the static sprite census or the map-2 audit.
It reads the exact supported ROM and retained captures without launching an
emulator or modifying prior fixtures.

## Source ownership

`05:4018` dispatches `C312`; state 1 enters `402F`. The literal creator at
`05:406D..4074` supplies A=4 and BC=`3058` to `00:314A`, whose ten-slot search
starts at `CA53`. On successful allocation, `00:3179` follows pointer
`02:51F7` to the 11-byte initializer at `02:527F`:

```text
80 00 07 07 00 00 4C 01 0D 00 00
```

The initializer sets group 0, base frame 7, frame offset 0, tile addend `4C`,
palette addend 7, and general-script selector 13. Its initial draw-enable bit
is clear. Fixed code `00:1E91..1E95` supplies the controller state 1; this source
relationship does not assign a universal scene clock or guarantee allocation.

Script pointer `02:5493` selects `02:5676..568F`. The complete retained script
census identifies 14 commands, with no jumps or calls: wait 150 object updates,
sound 7, toggle visibility, wait 60, sound 7, set offset 1, wait 60, sound 7,
set offset 2, wait 60, sound 8, set offset 3, wait 30, clear the object. Thus the
source-selected visible frames are 7, 8, 9 and 10. Sound requests and waits
remain source commands; the asset catalog does not perform their services.

All five level scripts selected by `00:211B` through `2234` invoke `21BE`,
`21D7`, `2135` and final setup `22CA`. Their common transfers are 4, 5, 15 and
16; per-level transfers and the final UI transfer 6 follow. A fresh ownership
check of those ordered descriptor lists confirms that **transfer 5 remains the
last owner of every byte `VRAM0:84C0..85FF`** in all five contexts.

Transfer 5's six-byte descriptor at `07:403A` is `14 11 20 45 C0 84`:
320 bytes from **`11:4520..465F`** to **`VRAM0:84C0..85FF`**. The four frames'
ten pieces use this entire range exactly once across their source tile spans.
Every resulting attribute byte is 7, so no other VRAM bank or palette slot is
needed. Their piece records are `02:42BC` (11 bytes), `42C7` (11), `42D2` (11)
and `42DD` (21), selected by the four words at `02:4219..4220`.

`00:2135..21AD` establishes the gameplay palette input. Every level's selector
pair at `2211` chooses OBJ palette 2; its pointer at `04:47B9` is runtime
`C198`. The fixed copy at `00:2173` supplies palettes 4–7 from `04:5901`.
Palette 7 specifically comes from **`04:5919..5920`**, copied to `C1D0..C1D7`:
`00 00 FF 7F BF 01 21 04`. The existing full-brightness repack is retained;
these eight particular bytes happen to remain identical after repacking.
The four character-selected palettes are irrelevant to this family. Current
fade/flash effects and palette upload timing are separate live-state inputs.

## Retained native and independent source proof

`thps1_generic_art_audit.py` retains its passing audit at
`TestOutput/gbc-thps1-generic-art-audit-02/audit.json`, SHA256
`d85ccbdfd06a68b14fc6510ba03146091d574c50562fcfd64a2d475e1ce9e21c`.
Its earlier `-01` remains unchanged; `-02` extends the completion-gate source
range through its comparison and pins the audit's imported helpers.

Six previously captured frame-2700 contexts contain frame 8 at `CA53`: one
ordinary `thps1-gameplay-02` snapshot and five controlled level-selector
contexts. Their original capture hashes, whole 320-byte source upload,
restoration palette, hardware palette, current shadow OAM and hardware OAM
all match. The selected two pieces account for **984 actual opaque pixels**
in total, and their six complete uploads contain **1,920 native VRAM bytes**.
No original call boundary was captured for this family. Frames 7, 9 and 10
have **source-derived evidence only** in this bounded proof.

`make_thps1_generic_sprite_reference.py` executes one original `00:3179`
initializer call and four original `02:40DB` object-assembler calls, totaling
**754 instructions**. Full 8 KiB WRAM comparisons preserve constructor canaries,
every object byte, emitted OAM, stale unused OAM fields and scratch/capacity.
The return word is an explicitly synthetic bounded-call setup; it is not a
claimed captured caller. No scheduler or source-script wait loop is run.

The independent Python compositor supplies four complete normalized rasters:
three 16×16 and one 32×16, **1,280 RGBA pixels / 818 opaque pixels**. These
normalizations place the OAM object at `(8-left, 16-top)`. The signed source
origin `(-left, -top)` is distinct from that native object anchor. All pieces
fit the full preview, with at most four candidates per scanline.

Retained `TestOutput/gbc-thps1-generic-sprite-proof-02/proof.json` and new
portable `GbcThps1GenericSprites.json` are identical **113,726-byte** files,
SHA256 `153c420740b2cfc8b21f7dd174edfe0e98060ea003c909952ea92a971117d079`.
They retain 53 unique source ranges, the exact source frame-selection script,
all setup bindings, original calls, source raster hashes and qualified native
observations. Existing sprite/texture goldens were not changed for this proof.
The initial `-01` proof remains unchanged. Revision `-02` separates original
OAM, including its deliberately seeded stale unused fields, from canonical
asset OAM with unused `(F0,0,0,0)` entries. Every original call, emitted byte,
source record, native observation and raster hash remains identical.

## Bounded catalog contract

The separate `GbcThps1GenericSpriteCatalog` exposes the four frames by
native frame ID, retaining `Group=0` alongside `FrameIndex=7..10`. It retains
initializer, program, transfer and palette owners and defensive source bytes.
`ReadTileUpload` returns the 320-byte source upload. `ReadPalette` returns an
explicit 64-byte projection with source-owned palette 7 and zeros in the seven
unreferenced slots; those zeros are not claimed as a complete game palette.
`ReadNormalizedOam` and `RenderFrame` use complete source bounds and preserve
the original OAM object anchor. Other groups/frame IDs are rejected.

This supplies four Texture entries after the existing 441 THPS1 images.
The 386-frame skater/menu catalog and its existing indices remain unchanged.
Generic native identity is `(group, frameIndex)`; group 0 frame 8 must not be
confused with group 1 frame 8 or a skater artwork mode's frame 8.

Four focused Core facts cover the 53 source owners, all original helper bytes,
canonical OAM, ordered setup transfers, the complete script, four raster hashes,
qualified retained observations, defensive copies and rejected/cancelled inputs.
The coordinated checks passed all 40 focused cases cumulatively, including the
four new Core facts, with no skips. The six-entry cross-title facade append
is documented separately in `GENERIC-SPRITES-TEXTURE-EXPANSION.md`.
