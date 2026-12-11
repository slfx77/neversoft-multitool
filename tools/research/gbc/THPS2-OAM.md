# THPS2 object assembly and physical sprite composition

`GbcThps2OamAssembler` promotes the original bank-8 renderer as explicit,
bounded calls. `GbcSpritePlane` separately composes the supplied hardware OAM,
both physical VRAM banks and hardware OBJ palette bytes. A new object frame,
new shadow OAM, a completed artwork upload and the next hardware OAM DMA are
distinct states. Neither API assigns frame durations or runs a controller.

Cartridge SHA256:
`9b3505986288ff7f7648472e3caa555c044ec1f6b0e8f656f64811fd65b489a3`.

## Original object and cursor contract

Bank `8:4000..41C6` consumes 20 objects at `C800` and another four at `CB0C`.
Each object is 39 bytes. The primary and secondary enable bytes are `C026`
and `C027`; zero `C025` returns without changing any memory or the caller's
incoming cursor. An enabled call initializes remaining capacity `FFFA` to 40.

Each enabled group starts writing at `DE00`. The second group resets this
cursor but retains the remaining capacity. It can overwrite the first group's
entries and leave an untouched tail. For example, 16 accepted primary pieces
followed by 16 secondary pieces leave eight available entries: secondary
pieces occupy entries 0..15, clearing hides entries 16..23, and entries 24..39
stay unchanged. A full primary group returns immediately and never visits
the secondary group.

Unused entries receive only Y=`F0`; X, tile and attributes remain stale.
Clearing begins at the actual piece cursor and writes the remaining number
of Y positions. If both groups are disabled while `C025` is enabled, original
code uses the incoming `DE` value for these writes. It does not independently
enforce an OAM-buffer boundary. The portable API rejects writes outside
aligned records in `DE00..DE9F`; it does not invent a reset or pretend that
this protection is a native guard.

Object status bit 7 calls `4070` before testing drawing bit 6. With object
`+1` bit 1 set, signed `C191` is added to the 16-bit Y at `+8`; bit 0 adds
signed `C197` to the 16-bit X at `+13`. Arithmetic wraps at 16 bits, and even
hidden objects receive these updates. This consumes already-computed camera
deltas. The separate camera integrator and background stripe updater are
outside this assembler.

Primary slot 7 (`C911`) sets scratch `C007=0D`; every other primary slot sets
it to zero. The secondary group clears it once. Drawing helper `40A6` applies
signed `C467/C468` Y/X shake whenever its supplied `C007` is nonzero. Thus an
explicit helper call must retain that scratch byte rather than infer shake
from its object address.

The frame kind is `object[0]&31`; the pointer index is
`(object[3]+object[4])&127`. The original byte addition and doubling discard
the high index bit. All 18 source pointer tables and their actual bounds are
reused from the existing catalog. Adjacent bytes are not admitted as extra
frame records. Kind 0/index 12 points to the caller-owned runtime template
at `C402`; this does not acquire ROM artwork ownership.

The count byte precedes five-byte Y/X/tile/XOR-flags/OR-flags pieces. Global
flags are the upper nibble of object `+1`. Global vertical/horizontal flips
first subtract 16/8 from the base coordinate, then negate the respective
piece byte before sign extension. The resulting 16-bit Y must be below 160,
and X below 168. A valid Y updates `FFFB` even if X is subsequently clipped.
Accepted pieces emit:

- Y, then X;
- `tile + object[17]`, with byte wrap;
- `((pieceXor ^ globalFlags) | pieceOr) + object[2]`, with byte wrap.

Object `+16` is a different field and is not the tile addend. `FFFD/FFFE`
retain tile/palette addends; `C014..C017` retain the transformed base. Each
accepted piece decrements `FFFA`. Direct helper calls require 1..40 remaining
entries in the portable API: original code underflows zero to 255 after its
first accepted piece. The seven boundary checks retain this distinction.

## API state and bounds

`Restore` accepts all 8 KiB of fixed plus currently mapped WRAM, five bytes
`FFFA..FFFE`, and the explicit mapped WRAM bank (1..7). Immutable snapshots
return copies of WRAM, HRAM, the 160-byte OAM shadow and a 1,113-byte compact
contract. The compact contract consists of 936 object bytes, 160 shadow bytes
and 17 global/scratch bytes; `NativeAddresses` specifies its sorted layout.

`AdvanceCall` runs the batch; `DrawObject` runs only `40A6` for one of the 24
known object slots, with explicit capacity and cursor state. A post-renderer
snapshot should use the latter because its coordinates already received
camera adjustment. Results retain ordered original-PC/address/value writes,
object and piece visits, emitted-piece source ownership and the piece cursor.
They do not expose synthesized CPU registers. The research fixture separately
retains the original interpreter's final registers as diagnostic evidence.

Calls clone state and commit only after success. Cancellation, invalid
selectors, cursor overruns, exhausted budgets or ordinal overflow leave the
service unchanged. Piece visits are bounded by 6,120 and writes by 8,192.
Runtime templates read the caller's mapped bytes; they cannot consume the
excluded CPU-call-stack region `C7E0..C7FF`. A large declared template may
return on exhausted OAM capacity before reading its unused tail. No authored
allocation extent is inferred from that early return.

OAM ownership records the source template and piece for each last-written
entry. A second-group overwrite replaces that entry's owner; Y clearing
removes it; untouched entries retain their prior ownership. Native restore
clears inferred ownership while preserving all supplied bytes. Artwork and
palette ownership are not inferred from an OAM template.

## Original-code and retained-native proof

`thps2_oam.py` uses the existing table fixture without rerunning its static
asset census. Original ROM instructions and an independent semantic model
agree for **5,392 calls / 8,470,898 instructions / 741,458 ordered writes /
82,973 piece visits**. Cases include all 1,186 ROM pointer records in four
orientations, camera signs/wrap, hidden objects, clipping, capacity, both
groups, shake, frame-index wrap and runtime templates (including count zero
and an early return from a count-255 template).

Every call matches the full compact contract, ordered writes and visits,
plus all non-stack mapped WRAM bytes. Synthetic call-stack writes are excluded
explicitly. The fixture's expected data comes from original instructions;
the independent model does not generate the expectations. The retained
`source-comparison.json` proof is 19,983,623 bytes, SHA256
`77b0cfa4747381d27b8309e9c4ad5999ebfa68cf872f5d7f79c4d3d60ed97646`.
The current portable `GbcThps2Oam.json` fixture has the same size and SHA256
`7ddb7d4e638e45062208b8f58425ded71c58c0299acce02806fffccec4a662b1`.

`thps2_oam_composition.py` reuses natural frames 3300/3600/3900/4200. Six
post-camera helper calls match original instructions over 5,103 instructions
and reproduce every current-shadow byte. At frame 3900, hardware OAM still
has two prior Y bytes (offsets 64 and 68). The report preserves both versions;
the current object snapshot is not promoted as a synchronized hardware frame.

Composition from actual hardware OAM, both captured VRAM banks and native
OBJ palette bytes matches **1,573 actual opaque gameplay pixels**, including
**236 from the generic object's bank-1 artwork**. Existing skater coverage is
1,337 of these pixels, not an additional disjoint total. Captured background
map attributes contain no priority bits and winning OBJ attributes have no
background-priority bit in the compared rows. Only rows 0..127 are compared;
frame-end LCDC has already disabled objects for the HUD. Transparent-plane
pixels and HUD timing are not native framebuffer claims.

The retained native-plus-synthetic `native-composition.json` proof is
355,394 bytes, SHA256
`9cafdf08b90df25d807fdfd25445d3b5ce26f52033a178205e938ed27a688724`.
The current portable `GbcSpritePlane.json` fixture has the same size and
SHA256 `63c9f6ce5d76bb40f66716be62c2c6b0a629830d0774811c51aca23dc3cde9e2`.
Both active fixtures update only their referenced sprite-fixture hash after
the frame-program dispatch labels were corrected. Their source cases,
native comparisons and expected pixels are unchanged. The before copies
and seven-file metadata lineage are retained in
`TestOutput/gbc-integration/frame-program-metadata-correction/report.json`;
the original proof reports and their hashes above remain unchanged.
Four assembler facts and three shared compositor facts cover these fixtures,
ownership, immutability, cancellation and bounds. All seven facts passed in
the coordinated 43-test OAM/frame-program suite (zero failures/skips, 23.077s).
Build `gbc-oam-build-02.log` passed with zero warnings/errors in 61.07s;
`gbc-oam-tests.log` and the CTRF report retain the result.

## Explicit OAM CLI export

`gbc-sprite-oam` accepts a verified THPS1 or THPS2 cartridge and exact native
input files. It requires `--wram` (8,192 mapped `C000..DFFF` bytes), `--hram`
(five `FFFA..FFFE` bytes), `--vram` (16,384 physical bytes), `--palette`
(64 raw OBJ palette bytes), and explicit `--wram-bank 1`. The default executes
one complete assembler call. THPS2 also accepts `--object 0xC938` to call only
the original draw helper with already camera-adjusted coordinates, and
`--cursor` supplies its incoming DE value (default `0xDE00`). The supplied
scratch must retain the helper's real remaining capacity.

The export retains complete before/after mapped WRAM and scratch, compact
contract hashes, ordered writes, source frame pointers/templates, emissions
and final slot ownership. THPS1's abnormal first-pool `C027` return and `-2`
SP delta remain explicit. `assembledShadow.png` renders the newly assembled
shadow; optional `--hardware-oam` supplies a separate 160-byte snapshot for
`suppliedHardware.png`. These names distinguish the two memory states without
claiming that hardware submission occurred. Runtime-template source files
are labeled initial mapped-WRAM snapshots; ordered writes retain any later
mutation. All input files and bounded adjacent inventories are protected,
and the complete output plan is bounded to 4 MiB before publication.

Five focused CLI facts use the retained independent original/native goldens.
`validate_gbc_sprite_oam_cli.py` prepares five small actual CLI exports and
checks their complete state, ordered writes, source files and decoded PNGs.
It requires a pinned `--expected-cli-sha256` and a new `--output` directory.
The coordinated build passed with zero warnings or errors. The five CLI facts
and two registry facts passed in the final 25-fact suite (6.739 seconds, no
failures or skips). The actual five-export verifier also passed: **77 files,
425,190 bytes, eight PNGs and 184,320 pixels**, retaining the THPS1 abnormal
return and frame-3900 shadow/hardware distinction. All complete state, ordered
writes, source files and decoded rasters match the independent references.
The compiled CLI, original cartridges, four source goldens and explicit native
input files remained unchanged. The retained report is
`TestOutput/gbc-integration/oam-cli-production-01/verification.json`; the verified
CLI SHA256 is `b54caba315f319646e200f325fcc2d4996cb10601cb8ff9b8f4aa776b52946ac`.
No emulator or source-census rerun was needed for the CLI verification.

## Shared physical sprite-plane rule and provenance

`GbcSpritePlane.Render` takes exactly 160 OAM bytes, 16,384 VRAM bytes and
64 OBJ palette bytes, producing a transparent 160-by-144 plane. It uses 8x16
sprites, even tile indices, physical VRAM-bank selection, per-pixel flips,
eight palettes and transparent color zero. OBJ/background priority is
deliberately left for a separate background compositor.

The first ten Y-eligible OAM records consume the scanline quota, including
offscreen-X and transparent records. The pinned Gambatte implementation
selects before inspecting X or tile colors; CGB pixel priority then uses the
lowest opaque OAM index. Sources are
[SpriteMapper::mapSprites](https://github.com/pokemon-speedrunning/gambatte-core/blob/41625838dfcd4904c4f143cce9b7a118b9f6edc3/libgambatte/src/video/sprite_mapper.cpp#L167),
[the ten-entry constant](https://github.com/pokemon-speedrunning/gambatte-core/blob/41625838dfcd4904c4f143cce9b7a118b9f6edc3/libgambatte/src/video/lcddef.h#L28)
and [CGB priority](https://github.com/pokemon-speedrunning/gambatte-core/blob/41625838dfcd4904c4f143cce9b7a118b9f6edc3/libgambatte/src/video/ppu.cpp#L885).

BizHawk release commit `167bfeb4c0821ac066a006233149e2e3c5b0dbe0` pins this
Gambatte commit through its submodule. All four retained native State ZIPs
contain `BizVersion.txt` with version 2.6.3. The old private runtime was
cleaned, and its run manifest does not preserve an executable hash; this is
not a claim of a reproduced binary build. Source files, GPL license,
submodule/tree evidence, native state-version proof and file hashes are
retained in `TestOutput/gbc-thps2-oam/gambatte-source`.

The **135 synthetic composition cases are source-derived** and are separate
from the actual native-pixel evidence. Their scanline selections additionally
match a separate translation of the pinned mapper over 20,016 scanlines
(135 synthetic and four native cases). Native captures have at most ten
Y-eligible records per line; over-quota edges have source evidence, not a
new native observation. No emulator probe or C++ core build was performed.

Reports and their hash chain are in `TestOutput/gbc-thps2-oam`, indexed by
`portable-manifest.json`. Reproduction tools are `thps2_oam.py`,
`thps2_oam_bounds.py`, `thps2_oam_composition.py` and
`thps2_oam_source_audit.py`. Source/native/synthetic provenance remains
separate in each report.
