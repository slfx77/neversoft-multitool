# GBC mesh and video applicability: bounded source audit

**Status: open for all three supplied cartridges.** The examined visual asset
families have explicit raster or OAM consumers. None establishes a mesh or an
encoded movie resource. This supports the existing 2D routes for those families;
it does not establish cartridge-wide absence of meshes, movies or additional
visual consumers. Platform capability, screenshots and missing file signatures
are not absence evidence.

This 2026-09-09 audit reads local original ROMs and retained research only. It
executes no original instructions and launches no emulator or build. Reproduce:

```powershell
python -B tools/research/gbc/audit_gbc_mesh_video_applicability.py
```

The retained [audit.json](../../../TestOutput/gbc-mesh-video-applicability/audit.json)
pins the input reports and exact source bytes below. It is 12,792 bytes, SHA256
`5b6eaf1f301b1749185525493a36bde3e0ef28ad22323182cce4a04d7dae39f9`.
All three original ZIPs retain their hashes and modification times.

| Cartridge | Bytes | SHA256 |
|---|---:|---|
| THPS1 | 1,048,576 | `a365aa4da19001f6894ce64ba1cf184e9144362353cdf3db3eae49ac8a8a347c` |
| THPS2 | 2,097,152 | `9b3505986288ff7f7648472e3caa555c044ec1f6b0e8f656f64811fd65b489a3` |
| THPS3 | 1,048,576 | `1320a14ccfcd0e36a578620ea943da13655f85ed2a99f31eb96bd43b7bde57ec` |

Addresses below are hexadecimal bank:CPU addresses; range ends are inclusive
unless explicitly marked otherwise. Numeric selectors are decimal.

## What the existing source ownership proves

| Family | Exact consumer evidence | Supported classification |
|---|---|---|
| THPS1 maps | Static roots `7:4352..4521`, loader `0BA0`, expansion `0C4D..0C90`; separate scrolling roots `7:4522..4569`, consumer `0CAF` | Grids select eight-byte metatiles containing four attribute/tile pairs. Five level contexts bind chunks, tile uploads and palettes. These consumers supply raster cells. |
| THPS1 sprites | `2:4000`, group roots `2:41FB`; 493 group/index pairs, 156 distinct count-led frames | Five-byte pieces supply Y/X offsets, tile and attributes to OAM. The completed bridge/OAM work preserves this format; it introduces no vertex topology or skeleton. |
| THPS2 maps and sprites | Static roots `8:68D5..6A3C`; scrolling roots `8:6A3D..6A84`; OAM assembler `8:4000..41C6`, 18 roots `8:41C7..41EA` | Seven bound scrolling maps and the owned skater art are tile resources. All 1,187 frame pointers retain count-led five-byte OAM piece templates. Artwork and template ownership remain separate. |
| THPS3 maps | Nine 15-byte records `0500..0586`, loader `0D08`; nine 40-byte level records `3610..3777`, renderer `3355` | Compressed tile pools and index/attribute maps; visual dictionaries contain four tile/attribute pairs. Collision dictionaries/masks are separate query data, not inferred polygon meshes. |
| THPS3 sprites/animation | Seven roots `378D..37A1`, resolver `1D66`, assembler `1898`; clip consumer `37BE` | 3,392 ROM frames plus one mutable text frame supply 8x16 OAM pieces. The 717 owned clips contain counted frame words and flags; they are sprite sequences, with no movie bitstream or playback clock established. |

Source details: [THPS12 graphics](THPS12-GRAPHICS.md),
[THPS1 levels](THPS1-LEVELS.md), [THPS1 sprites](THPS1-SPRITES.md),
[THPS1 OAM](THPS1-OAM-RUNTIME.md), [THPS2 levels](THPS2-LEVELS.md),
[THPS2 sprites](THPS2-SPRITES.md), [THPS3 levels](THPS3-LEVELS.md),
[THPS3 sprites](THPS3-SPRITES.md) and [THPS3 clips](THPS3-SPRITE-CLIPS.md).

The high-color pictures require a separate classification check. THPS2
`356A -> 19:4000` loads two fixed 360-byte maps at `19:407F/41E7`. The updater
`3579` restarts SP at `19:434F` and consumes 132 chunks of 32 palette bytes
through `19:53CE` per raster update. Those chunks are scanline palette changes
for one picture, not 132 image frames. Its blinking prompt has a separate
nine-piece OAM template at `3637`.
[THPS2 high-color evidence](THPS2-HIGHCOLOR.md)

THPS3 `1E90` selects three records at `2110..213F`. Each has four compressed
tile/map streams and one 4,608-byte palette stream; `1F08` resets SP to the
same WRAM palette source at `C9E5`, and `1F24..1F5B` streams its chunks across
scanlines. The title prompt is a separate map-row overlay at `2046/2093`.
These are three independently selected pictures with palette schedules.
[THPS3 high-color evidence](THPS3-HIGHCOLOR.md)

## Concrete boundaries still preventing a global conclusion

1. **THPS1 additional map ownership.** Static map 2's descriptor is `7:4362`
   (`0000403f00403e02`): map `3F:4000`, dictionary `3E:4000`, no proven complete
   graphics/palette selection. Scrolling IDs 6, 7, 8 at `7:4552/455A/4562` are
   outside the five-level catalog. All specify a 2x2 grid at `7:48E5`, with
   dictionaries `2C:4000/4B88/5958`. The subsequent
   [additional-scrolling proof](THPS1-EXTRA-SCROLLING.md) closes their selector,
   chunk-table, upload and palette ownership: all three match the original
   loader, and map 6 also matches retained natural frames. The bounded catalog
   and common bitmap/texture routes now pass their focused tests and actual
   bitmap export. This supersedes that gap in the pinned audit above.
   ID 0 is a null descriptor and is
   not counted as another missing image. The alternate sprite path `2:416F`
   also remains outside the proven CGB assembler contract. Display-script
   native callbacks (`1CEE/1D0B`) and remaining callers must be classified
   before asserting complete presentation coverage.
   The subsequent [static-map audit](THPS1-MAP2-OWNER-AUDIT.md) accounts for
   31 explicit script-start sites and 50 roots, without finding map2's owner.
   It retains the unclassified indirect/mutable-producer boundary.
2. **THPS2 remaining source bindings.** Static maps 1,3,4,5,6,9,14,20 remain
   raw-only; their descriptors are `8:68DD/68ED/68F5/68FD/6905/691D/6945/6975`.
   Generic sprite kinds 0/1 at `8:4681/4943` have structural templates but no
   complete art-owner census; kind0/frame12 points to runtime `C402`. Kind8's
   final template is retained without a corresponding 57th art record.
   Explicit physical VRAM rendering does not supply these missing ROM-owner
   relationships. Remaining display-script callbacks through `18CB/18E8` and
   the WRAM transfer path `08CC..08FB` need caller/source ownership, rather than
   treating mutable bytes as a new asset family.
   The [static-owner follow-up](THPS2-STATIC-OWNER-AUDIT.md) accounts for
   32 script-start sites/35 roots. Maps3/4's animation controller is bypassed
   by its main state handler, and hypothetical frame addresses alias known
   sprite/height data. This closes that lead without declaring a video asset
   or proving complete indirect-call absence.
3. **THPS3 presentation and dispatch closure.** Ordinary bitmap6 (`055A`) and
   high-color selector2 (`2130`) have decoded source assets but unresolved
   natural selectors. The non-CGB fallback descriptor `0587` and consumer
   `06AD -> 0DBA` are separately identified and excluded from the CGB bitmap
   catalog; their existence cannot be used as another ordinary CGB image.
   Dynamic map copy `34DA..354B`, general task dispatch `155F`, and inline
   `RST00` dispatches need a complete caller/selector census. Player-controller
   traversal stops include `2:53D1/53E4/602C/6047` and `2:6BDE`; the decoded
   callback tables already supply relevant clip roots, but do not partition
   all controller code or all task producers. A bounded clip inventory is not
   a complete inventory of scene/presentation programs.
   The subsequent [level-task binding proof](THPS3-MAP-TASKS.md) now binds
   all24 direct CALL/JP34DA sites to the source-selected level tasks, including
   a literal spawned task. It identifies20 literal copy descriptors and the
   level2 mutable producer; copier execution is a separate ongoing proof.

The old THPS3 [initial census](THPS3-STATIC.md) reports 4,657 instructions and
13 walker stops. **Thirteen is not the current count of unknown consumers.**
Literal mapper setup resolves the banked targets. Audio calls `21B0/21B5`
are now owned bank3D initialization; `2628 -> 2:76FA` is the proved balance
initializer and `2632 -> 2:7419` the proved runtime text initializer. Group5's
three frames and group6's fonts/text must not be reopened as unknown artwork.
[Runtime sprite evidence](THPS3-RUNTIME-SPRITES.md)

An exhaustive dispatch follow-up must reconcile the other recorded calls:
`2569/2573/258B/25EB -> 1:4C94/4CC4/4CDB/4D09`,
`25C0 -> 3:4000`, `2663 -> 1:4000`, and `2EC1 -> 2:73D5`, plus task roots
such as `2:709D` and `1:4151` supplied at `2635/2647`. These are concrete
control-flow entry points, not seven asserted unknown assets. Existing family
research may cover descendants without proving their entire presentation
closure. The initial walk also decodes the inline words after `25F1: RST00`
at `25F2..25FF` as ordinary instructions; its instruction count must not be
treated as a complete code partition. The exact raw bytes are in the audit.

## Completion boundary

Preserve mesh/video applicability as **unestablished**, with the examined
families explicitly classified above. Closing it requires a bank-aware
presentation/task/dispatch census, including the listed source bindings and
mutable graphics producers, with every reachable graphics family assigned to
its actual consumer. A movie claim would need an owned temporal frame/payload
source and its decoder/scheduler; a mesh claim would need an owned geometry
source and its consumer. Neither can be inferred from palette loops, sprite
frame lists, collision words or 2D route metadata. The retained all-`FF` tail
of THPS3 bank5 (`7015..7FFF`) is a fact about that range only, not the rest of
the cartridge.
