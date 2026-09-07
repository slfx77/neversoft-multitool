# THPS1 GBC sprite and animation source evidence

This research applies to the supplied 1 MiB cartridge with SHA-256
`a365aa4da19001f6894ce64ba1cf184e9144362353cdf3db3eae49ac8a8a347c`.
Addresses below are hexadecimal bank:CPU addresses; the JSON also records each
physical ROM offset, exact byte extent and SHA-256. The bounded production
reader is `GbcThps1SpriteCatalog`; scene composition and timeline scheduling
remain research contracts.

Run `python tools/research/gbc/thps1_sprites.py`. The durable report is
`TestOutput/gbc-thps1-sprites/sprites.json`; raw frames, raw dynamic artwork,
native sprite-only images and source excerpts are retained beside it. This
script reads the existing captures and original ROM without changing either.

## Native sprite assembly

`002:4000` builds the next OAM submission at WRAM-bank-1 `DE00`. `C025` enables
the service, `C026` enables 27 objects at `C800`, and `C027` enables two additional
objects at `CBB1`. Each object occupies `23` bytes. The separate allocator can
search overlapping subsets of that pool; its allocation capacity must not be
confused with the renderer's two loop bounds.

Object flag bit 7 enables camera adjustment at `002:40B9`. Object byte 1 bit 1
adds the signed camera y delta `C1F6` to byte 7; bit 0 adds camera x delta
`C1FC` to byte `0A`. Those changes are already present in the retained snapshots,
so the snapshot verifier does not apply them a second time. Object flag bit 6
enables the CGB assembly path at `002:40DB`.

| Object offset | Proven CGB use |
|---|---|
| `00` | bits 7/6 above; low nibble selects the frame group |
| `01` | high nibble XOR flags; bit 6 flips vertically, bit 5 horizontally |
| `02` | byte addition to each completed attribute byte |
| `03`, `04` | frame base and frame offset; byte-doubled sum selects a pointer |
| `07`, `0A` | y and x anchor bytes before hardware OAM biases |
| `0D` | byte addition to each piece's tile number |
| `0E` | general script state; 1 initializes a source selector, 2 is active |
| `0F`, `10` | active script CPU pointer, bank 2 |
| `11` | general-script wait counter |
| `17`, `18` | separate timer selector/state |
| `19`, `1A`, `1B`, `1C` | separate timer counter, pointer and byte cursor |

The selector calculation is `((byte03 + byte04) * 2) & FF`, including native
eight-bit truncation. Group pointers are at `002:41FB`. The source partition
contains eight group pointers, with groups 4..7 sharing a table. The reader
rejects unsupported groups; it does not infer valid extra groups simply because
the instruction masks four bits.

| Group | Frame pointer table | Structural selectors | Distinct pointed records |
|---|---|---:|---:|
| 0 | `002:420B..426E` | 50 | 50 |
| 1 | `002:451C..459F` | 66 | 66 |
| 2 | `002:4B19..4B5A` | 33 | 33 |
| 3 | `002:4FAF..50AE` | 128 | 1 |
| 4..7, shared | `002:5183..51EE` | 54 per group | 6 |

These are structural table partitions, not counts of reachable animations.
The first three tables end where their bounded frame data begins. The shared
table ends at `002:51EF`, which the independently identified object initializer
consumes as a different pointer table. The complete census has 493 group/index
pairs, 156 unique frame records and 650 piece records. Group aliases and repeated
pointers remain explicit.

Each frame is `u8 pieceCount`, followed by `pieceCount` five-byte records:

```text
s8 yOffset, s8 xOffset, u8 tileOffset, u8 flagsXor, u8 attributesOr
```

The assembler subtracts 16 from the y anchor before a vertical flip, or 8 from
the x anchor before a horizontal flip, then negates the corresponding offsets.
All position arithmetic wraps to eight bits. It drops a piece if the resulting
OAM y is at least `A0` or x is at least `A8`. Attributes are exactly
`(((flagsXor ^ (object01 & F0)) | attributesOr) + object02) & FF`; the addition
must not be replaced with palette-bit masking. Tile number is
`(tileOffset + object0D) & FF`. The observed gameplay path uses 8x16 hardware
pieces, so artwork addresses use `tileNumber & FE` and 32 bytes per piece.

The output capacity is 40 pieces. Remaining OAM y bytes become `F0`; their
other bytes retain prior values. A zero source count would underflow the native
byte loop, so it is rejected rather than interpreted as an empty frame. The
separate routine at `002:416F` does not apply the same CGB attributes and is
outside this reader's contract.

`000:3179` loads 11-byte object templates through `002:51EF`. Fifty pointers
select consecutive records `002:5253..5478`; the next independently consumed
table begins at `002:5479`. The report retains each template, its pointer and
initial group/frame/tile/palette/script fields. It does not assign gameplay
names from those byte values.

## Artwork and palette ownership

The initial level setup loads fixed sprite transfers 4, 5, 15 and 16. Their
descriptors are in the previously verified `007:401C` six-byte transfer table.
They cover bank-0 VRAM `8300..85FF` and bank-1 VRAM `8000..879F`. Those sources
are independent of the scrolling-background tile uploads.

Skater artwork is also uploaded dynamically. Four request records at
`C433 + slot*4` retain pending state, requested frame and artwork mode.
`000:28B2` processes the records when its graphics queue permits. It constructs
a seven-byte RAM upload descriptor, submits it through `000:0878`, and assigns
the object's applied frame byte. The queued transfer is later materialized by
`000:0738` and the DMA service near `000:04A5`.

Destination offsets at `000:29A1` are `0000,00C0,0180,0240`, relative to VRAM
`8000`. The associated object pointers come from `000:2B2D` at stride four.
Base addresses at `000:2999` and pointer-table addresses at `000:29A9` determine
the selected raw source:

| Artwork mode | Source bank | Base CPU address | Byte-offset table | Upload bytes |
|---|---|---|---|---:|
| 0 | `10` | `4800` | `000:29B1`, 54 retained offsets | 192 |
| 1 | `10` | `6200` | same table | 192 |
| 2 | `1D` below selector `40`, otherwise `1E` | `4000` | `000:2A1D` | 256 |
| 3 | `1F` below selector `40`, otherwise `20` | `4000` | same table | 256 |

The source reader retains 364 mode/frame source ranges: 54 each for modes 0/1,
128 each for modes 2/3. Every paired frame's complete pieces fit its upload:
group 4 for modes 0/1, group 3 for modes 2/3. Groups 4..7 share their geometry
table. Offsets need not advance by the full upload size: some frames intentionally
share trailing tiles. Modes 2/3 use two identical 64-entry offset sequences,
with the raw frame selecting the appropriate ROM bank before the offset is used.
Native boundary validation is described below; these counts do not assert that
every selector occurs naturally.

Gameplay OBJ palette index 2 refers to runtime RAM `C198`. Its contents are
source-derived: `000:2181` chooses four eight-byte appearance palettes from
`004:58B1` using `C4D5 + slot*8`, and `000:2173` supplies the remaining 32 bytes
from `004:5901`. The full-brightness software repack preserves the previously
identified behavior `effectiveWord = rawWord | ((rawWord >> 8) & 2)`. The report
keeps those source selections and raw/effective hashes separate. Native palette
effects and fades are not assumed to use the initial full-brightness palette.

## Native comparisons

The natural `thps1-gameplay-02` run and all five controlled level contexts
provide 14 retained post-load snapshots. The source reader passes:

- 86 emitted pieces, byte-exact against the current shadow OAM.
- 56 complete dynamic uploads, totaling 10,752 native VRAM bytes.
- 86 visible hardware pieces with full 32-byte source ownership.
- All 448 native OBJ palette colors.
- All 4,930 nontransparent sprite pixels in the retained framebuffer regions.

Ten snapshots have the same active prefix in shadow and hardware OAM. Four
retain older hardware positions while the next shadow submission has already
been built. The main-loop ordering proves why: `000:026D` performs OAM DMA,
while `000:02FB` builds the next shadow. The verifier compares current object
assembly to shadow OAM and uses retained hardware OAM for the displayed pixels.
It does not shift the framebuffer to hide that timing distinction.

The sprite-only PNGs have transparent color-zero pixels and exclude HUD rows
128..143. Exact agreement on these observed pixels does not establish every
background-priority case, ten-sprites-per-scanline limit, blend, clipping branch
or arbitrary scene compositor. These original racing captures exercise visible
groups 0, 4 and 6. The additional natural and controlled cases below exercise
groups 1/2/3 and both flip axes.

## Additional natural contexts and bounded interventions

`validate_thps1_sprites.py` independently checks the exact ROM, source-derived
case definitions, copied probe hash, complete before/after WRAM, unchanged CPU
registers, current shadow OAM, delayed hardware OAM, raw VRAM uploads, native
upload descriptors and visible framebuffer pixels. Its durable report is
`TestOutput/gbc-thps1-sprites/extended-native/verification.json`.

Ordinary menu snapshots from `thps1-gameplay-02` establish three group-1 contexts:

| Frame | Source map script | Sprite transfer | OBJ palette selector | Native palette path |
|---:|---:|---:|---:|---|
| 600 | 5 | 70 | 52 | full-brightness repack |
| 900 | 33 | 25 | 39 | raw 64-byte copy |
| 2400 | 34 | 72 | 49 | raw 64-byte copy |

The script transfer and palette commands, exact source descriptors and full
upload ranges are retained. The source has two distinct palette paths:
`004:471A..4790` performs the fade/repack, while flag bit 7 selects a verbatim
64-byte copy at `004:4791..47A9`. The existing repack quirk must not be applied
to the direct-copy contexts. All selected frame pieces fit their script-selected
upload, and all selected OBJ palette colors match the corresponding source path.

The normal default menu route, omitting Right at frame 1200, enters `C444=3`.
This is an additional gameplay mode, separate from the five initial scrolling
background selectors already promoted. The unchanged
`thps1-sprite-default-mode-02` run retains group-3 mode-3 frame 88 from frame
2130 through 2370, then mode-2 frame 68 at 2400 and frame 36 by 2460.
An exact `005:700F` capture at frame 2125 retains initialization before upload.

`005:6FA1` sets artwork mode 3, requests frame `58` and instantiates template
26 at `C93B`. Its eight pieces use a 32x32 shape with offsets y=-16/0 and
x=-16/-8/0/8. Every group-3 frame pointer names this same shape. The source
copies an appearance palette from `005:781C + appearance*8` to `C198`, 16 bytes
from `005:786C` to `C1A0`, and 32 bytes from `005:787C` to `C1B8`. It leaves
`C1B0..C1B7` inherited. The natural verifier proves palette 0, which is the only
palette used by this group-3 object; it does not invent the missing inherited
palette. The source later selects artwork mode 2 at `005:77EE`.

Natural group-3 snapshots 2190, 2250, 2370 and 2460 match their complete 256-byte
upload, appearance palette, current object/shadow/hardware pieces and source-owned
opaque framebuffer pixels. Frame 2130 is still fading and is deliberately not
counted as a full-brightness palette context. The raw capture remains available.
Together with the three menu snapshots, these seven contexts verify 87 selected
source-owned pieces and 3,140 opaque pixels.

Two separate private sprite probes cover the remaining bounded contracts:

- `thps1-sprite-assembly-01`: templates 32 (group 1), 19 (group 2) and 26
  (group 3), each with flags `00`, `20`, `40`, `60`. These 12 controlled poses
  exercise both flip axes, eight-piece and 28-piece frames, negative offsets,
  and group-2 per-piece bank/palette attributes `08`/`09`.
- `thps1-sprite-art-02`: modes 2 and 3, each requesting frames 0, 63, 64, 88
  and 127. These ten cases cover both sides of the ROM-bank transition and
  the final in-bank source page. Every native seven-byte upload descriptor and
  all 2,560 transferred bytes match the exact ROM source. Upload readiness took
  one observed frame in these cases; this is not a general latency guarantee.

The two suites verify 256 displayed OAM pieces and all 13,224 opaque pixels.
The 148 interventions retain 192 actual changed WRAM bytes, complete before/after
WRAM dumps and unchanged PC/SP/general registers. They write source-derived
template poses and explicit flip flags before the original assembler at `02FB`,
and mode/frame request fields before the original queue service at `28B2`.
Other object visibility and pending requests are suppressed and recorded to keep
each case isolated. No ROM, PC, SP, VRAM or palette is written. For artwork cases
the probe never writes the applied-frame byte: the native queue service must
assign it and its native DMA must fill VRAM before the case can pass. The probe
holds the pose for four more frame boundaries before comparing displayed OAM.

Each case is bounded to 24 frames, with at most 48 intervention applications.
The first art attempt, `thps1-sprite-art-01`, correctly failed that bound because
the natural animation producer replaced a pending test request. It is retained
as a failed experiment and excluded from the passing totals. The revised probe
records suppression of those competing request bytes before every queue call.
The launcher terminated only its owned timed-out process; original hashes match.

Group-2 controlled cases prove source geometry and native attributes with runtime
VRAM/palette inputs. They do not establish an authored group-2 art/palette scene
binding. Likewise, controlled flips and selected artwork pages do not assert
natural animation reachability. These remain separate from the natural contexts.

Reproduce the controlled suites and validator with fresh output directories:

```powershell
python tools/research/gbc/run_bizhawk_probe.py "path/to/game.gbc" --output TestOutput/gbc-bizhawk/thps1-sprite-assembly-new --frames 3300 --thps1-sprite-oracle assembly --timeout 90
python tools/research/gbc/run_bizhawk_probe.py "path/to/game.gbc" --output TestOutput/gbc-bizhawk/thps1-sprite-art-new --frames 3300 --thps1-sprite-oracle art --timeout 90
python tools/research/gbc/validate_thps1_sprites.py --assembly TestOutput/gbc-bizhawk/thps1-sprite-assembly-new --art TestOutput/gbc-bizhawk/thps1-sprite-art-new
```

The validator also reads the named retained natural runs. To recreate the new
default-route snapshots, use the generic probe with 2520 frames, capture interval
30, Start at 600 and A at 1500/1800/2100/2400 (two frames each), with no Right
press. The optional exact execute watch is `700F`, frames 2100..2400, one hit,
capture-on-watch and peek `C021` to preserve the actual bank.

## General script and animation timing

`000:2B95` updates the object scripts. `000:2C7C` resolves selector pointers at
`002:5479`, then `000:2CA2` dispatches even opcode bytes through `000:2F5B`.
The relevant source-proven commands are:

| Opcode | Handler | Behavior |
|---|---|---|
| `00` | `000:2CBF` | stop the general script |
| `02 count` | `000:2CC8` | initialize/decrement byte wait; zero count wraps to 256 calls |
| `0E` | `000:2D1F` | clear object flags and stop |
| `18 frame` | `000:2D89` | assign frame offset directly |
| `1A`, `1C` | `000:2D94`, `2D9D` | increment/decrement frame offset |
| `2C base` | `000:2DF4` | assign frame base |
| `2E frame` | `000:2DFF` | request a dynamic art/frame change via the object's slot |
| `34 sound` | `000:2E32` | request a sound; it is not a frame field |

This is an object interpreter with movement, calls, loops, palette and sound
commands. Only the bounded source clips and observed commands are interpreted
here. They must not be flattened into a universal fixed-FPS animation list.

An additional read-only native run, `thps1-sprite-script-01`, records 717 exact
`2CA2` dispatches across five object addresses in frames 2700..3599. It uses
the existing generic probe and private emulator/ROM copies, with ordinary menu
inputs and no memory/register/PC/SP interventions. Original hashes match.
The durable checks retain all 717 opcode/source associations, plus 154 detailed
calls for object `C9A4`: 134 consecutive wait transitions and 15 art requests.
Two interrupted wait contexts are reported separately rather than counted as
validated transitions.

Source script 28 at `002:5710` requests frames `00,23,24,23,00` with waits
`4,4,38,4,4` (decimal). Its two complete observed executions run from frame
3086 to 3140 and 3329 to 3383, exactly 54 object-update waits each. Five bounded
source clips retain their exact command ranges and root pointers.

Artwork requests and applied frames remain distinct. Of the 15 observed
requests, two already had the desired frame, nine applied one frame later,
two took two frames, one took three frames, and one was interrupted before
application was observed. These are observations of this trace, not a global
upper latency bound. In particular, pending frame `24` at frame 3337 does not
become the object's applied frame until frame 3340.

A separate simple timer at `000:2FA3` consumes duration/frame pairs through
`002:5BD6`. The retained source record at `002:5BD8` is
`04 00 04 FF FE FF`: duration 4/frame 0, duration 4/toggle visibility, then loop.
Duration `FE` loops and `FF` stops; frame `FF` toggles object flag bit 6. This
timer path is source-decoded only and was not the native dispatcher observed
above.

Reproduce the natural trace with a fresh output directory:

```powershell
python tools/research/gbc/run_bizhawk_probe.py "path/to/game.gbc" --output TestOutput/gbc-bizhawk/thps1-sprite-script-01-new --frames 3600 --capture-every 300 --press 600:Start:2 --press 1200:Right:2 --press 1500:A:2 --press 1800:A:2 --press 2100:A:2 --press 2400:A:2 --watch execute:0x2CA2 --trace-start 2700 --trace-end 3600 --max-hits 16384 --peek 0xC9A4 --peek 0xC9A8 --peek 0xC9B2 --peek 0xC9B3 --peek 0xC9B4 --peek 0xC9B5 --peek 0xC43B --peek 0xC43C --peek 0xC43D --peek 0xC028 --peek 0xC021 --timeout 120
python tools/research/gbc/thps1_sprites.py --trace TestOutput/gbc-bizhawk/thps1-sprite-script-01-new
```

## Bounded production catalog

`GbcThps1SpriteCatalog.Load(span, token)` snapshots and hash-gates the exact
cartridge. Its immutable collections expose eight source groups, 156 unique
piece templates, 50 object templates, four dynamic artwork tables, three static
menu artwork bindings and five bounded script clips. `ReadSource` returns a
copy only when the complete bank/address/offset/extent/hash record belongs to
this catalog. Other copy getters expose frame/art/template/script and raw or
effective palette bytes without exposing internal arrays.

The seven renderable contexts contain 386 frames:

| Context index | Source binding | Frames | Appearance selectors |
|---:|---|---:|---|
| 0, 1 | canonical slot-0 mode-0/1 art with group-4 geometry | 54 each | 0..9 |
| 2, 3 | canonical slot-0 mode-2/3 art with group-3 geometry | 128 each | 0..9 |
| 4 | naturally observed map-5 menu frame/palette-add pairs | 16 | 0 only |
| 5 | naturally observed map-33 menu frame/palette-add pairs | 2 | 0 only |
| 6 | naturally observed map-34 menu frame/palette-add pairs | 4 | 0 only |

CharacterIndex remains null: the appearance palette is not assigned a guessed
character name. ArtMode is null for the three static menu contexts. Menu
appearance selector 0 means the one bound palette, so other values are rejected.
Group 2 remains available through source frame/template metadata and is not
paired with an invented artwork/palette scene. Every renderable frame has an
unambiguous context-local index plus group/source-selector/palette-add identifier.

`RenderFrame(context, frame, clothing=0, token=default)` returns a transparent
isolated frame. `RenderFrameTransformed` additionally accepts explicit horizontal
and vertical flip flags. `GetFrameLayout` returns the matching unwrapped bounds.
MinimumOamOffset X/Y retain source offsets; PixelOriginOffset subtracts the
hardware x=8/y=16 biases, and ObjectAnchor is its inverse. The anchor may lie
outside the tight canvas: group-3's 32x32 frame has origin (-24,-32) and object
anchor (24,32). Rendering does not silently recenter it or apply native byte
wrapping/viewport clipping to the isolated source canvas.

`make_thps1_sprites_golden.py` generates
`tests/NeversoftMultitool.Tests/GoldenFiles/GbcThps1Sprites.json` without reading
C# output. It independently covers every bound frame and appearance palette,
selected source-bank/geometry boundaries and all menu-context flips: 3,776
rasters totaling 3,234,816 pixels. The focused production tests compare those
hashes, exact anchors, all 493 source selectors, source artwork/template ranges,
palette copy policies, bounded script operands and invalid/mutable input handling.
The research native verifier remains separate from that production test oracle.

The shared `gbc-sprites` CLI uses `GbcSpritesThps1Export` to export all 386
default-appearance PNGs. `--context` restricts images to one of the seven
contexts; `--frame` requires a context and uses the original source frame
selector. For example, context 4/source frame 47 is local catalog frame 0.
The manifest records both values. `--clothing 9` is valid for a dynamic artwork
context; static menu contexts accept only 0. A nonzero clothing selection across
all contexts is rejected rather than silently dropping the menu contexts.

Every export, including a selected image, retains all inspection metadata,
1,263 exact raw ROM regions and 43 effective palette files. Raw artwork is
already represented by those source regions and catalog art owners, so the
common compressed/decoded-art list remains empty. Palette export owners use
context IDs and null character IDs. Metadata includes source templates, all
493 structural selectors, group aliases, art records, bound menu contexts,
raw/effective palette policies, anchors and the five bounded script clips.
The default output contains 1,693 files including its manifest.

The built CLI has now been run and independently verified at
`TestOutput/gbc-integration/thps1-sprite-export`: all 1,693 files, 386 PNGs and
323,712 pixels agree, including 1,263 raw source regions, 43 effective palettes,
6,609 metadata source references and 1,692 artifact hashes. Total output is
5,130,267 bytes. The source cartridge hash remains unchanged.
Two additional selected exports also pass: context 3/source frame 64/appearance
9 (1,024 pixels) and context 4/source frame 47/appearance 0 (128 pixels, local
catalog frame 0). Each selected export retains 1,308 files and the same complete
raw/palette/inspection inventory. Reports are
`TestOutput/gbc-thps1-sprites/production-export-verification.json`,
`production-export-mode3-verification.json` and
`production-export-menu-verification.json`.

The common publisher preflights the complete destination set, materializes the
bounded batch before publication, protects the ROM and adjacent original files,
and uses transactional file replacement with a 128 MiB batch limit. Focused CLI
tests cover complete default images, selected appearance/source IDs, invalid
selection, unknown cartridge, cancellation and final/adjacent path conflicts.

`validate_thps1_sprite_export.py` independently derives the expected source-region
inventory, files, metadata owner associations and pixels from the ROM/Python/native
evidence. It verifies every actual raw byte, palette, PNG pixel, anchor, source
relationship and artifact hash; the application manifest is not used as its own
expected source inventory. Example after the coordinated application build:

```powershell
dotnet NeversoftMultitool.dll gbc-sprites "path/to/game.gbc" -o TestOutput/gbc-integration/thps1-sprite-export
python tools/research/gbc/validate_thps1_sprite_export.py --rom "path/to/game.gbc"
```

Native scene composition, queued artwork timing and arbitrary object interpreters
remain separate contracts. These additional native cases and source rasters do
not establish a complete gameplay animation interpreter or authored group-2 scene
binding.
