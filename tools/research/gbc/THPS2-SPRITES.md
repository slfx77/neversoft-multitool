# THPS2 GBC sprites and animation scripts

The verified cartridge contains **5,275 source-bound skater frames in 52
character/art-mode contexts**. All frames render as transparent 32 × 32 images
from source piece templates, raw or compressed tile data, and source OBJ
palettes. This is a bounded skater asset census. Generic objects, game
controllers, physics and complete animation scheduling remain separate work.

Cartridge SHA256:
`9b3505986288ff7f7648472e3caa555c044ec1f6b0e8f656f64811fd65b489a3`.
Addresses below are hexadecimal bank:CPU addresses unless an explicit physical
ROM offset is given. Character, frame and script indices remain numeric.

`thps2_sprites.py` produces `TestOutput/gbc-thps2-sprites/sprites.json`, 52 frame
contact sheets and four source skater overlays. Its complete source census
also verifies the retained native captures described below. No Core code,
shared launcher or original cartridge/configuration files were modified.

## Source piece assembly

The generic renderer is `008:4000..41C6`. `C025` enables it. `C026` selects 20
objects starting at `C800`; `C027` selects another four starting at `CB0C`.
Each object is 39 bytes. The renderer reserves 40 hardware OAM entries using
`FFFA`. The second group resets its output pointer to `DE00` without resetting
the remaining capacity; the retained natural captures only enable the first
group. This behavior must not be flattened into an assumed concatenation.

Object status bit 7 invokes camera adjustment; bit 6 enables drawing. Camera
adjustment adds signed `C191` to the 16-bit Y coordinate at object `+8` when
object `+1` bit 1 is set, and signed `C197` to X at `+13` when bit 0 is set.
Coordinates in retained post-renderer WRAM have already received this update.

The 18 root pointers at `008:41C7..41EA` select frame-pointer tables. The kind is
`object[0] & 31`. The source frame index is `(object[3] + object[4]) & 127`:
the native 8-bit addition and doubling discard the upper index bit. A frame
contains one count byte followed by five bytes per piece:

| Byte | Meaning |
|---:|---|
| 0 | Signed Y offset |
| 1 | Signed X offset |
| 2 | 8 × 16 sprite tile index |
| 3 | Flags XORed with the object's upper flag nibble |
| 4 | Flags ORed after the XOR |

The output attribute is
`(((piece[3] ^ (object[1] & 0xF0)) | piece[4]) + object[2]) & 255`.
The tile index adds **object `+17`**, modulo 256. Bytecode opcode `32` writes
object `+16`, which is a different field; the research model calls it
`setObject10` and does not treat it as the tile addend.

Global Y/X flips first subtract 16/8 from the corresponding object coordinate,
then negate each piece offset as an 8-bit value before sign extension. Object
7, the skater at `C911`, additionally receives signed `C467/C468` screen-shake
offsets. Native assembly clips OAM Y outside `0..159` and X outside `0..167`,
then truncates to the remaining OAM capacity. Unused entries receive Y=`F0`;
their other three bytes remain stale. Screen pixel coordinates subtract the
hardware offsets Y=16 and X=8.

| Kind | Pointer table | Records | Ownership |
|---:|---|---:|---|
| 0 | `008:4681..46BE` | 31 | 30 ROM piece references; index 12 points to runtime `C402` |
| 1 | `008:4943..49FA` | 92 | ROM templates; complete graphics ownership unresolved |
| 2 | `008:6085..617C` | 124 | Skater mode 0 |
| 3 | `008:617D..626C` | 120 | Skater mode 1 |
| 4 | `008:626D..6342` | 107 | Skater mode 2 |
| 5–17 | `008:6343..68D4` | 54, 52, 52, 57, 52, 52, 52, 52, 54, 60, 56, 68, 52 | Character-specific mode 3 |

The census preserves all **1,187 pointer records** and **132 unique ROM piece
frames**. The last table ends at the separately proven static-map table
`008:68D5`. Body templates have 16 pieces: two overlapping 32 × 32 layers,
using tiles `0,2,...30`, palettes 0/1 and occasional per-piece horizontal
flipping. Opaque lower OAM indices win; color index 0 is transparent. The
contact sheets apply this priority without a game background or live actor
flags, and retain the original OAM-coordinate anchor separately.

Kind 8 has **57** template pointers, while character 3 mode 3 has **56** art
records. Its final template pointer is retained as unbound metadata. It does
not justify reading a 57th art record from the following table.

## Art ownership and compression

Fixed `2502..2610` consumes the art request. `C273` is the character, `C400` is
the art mode, `C3FF` is the frame and `C3FE` holds request/decompression state.
`007:4000..4067` contains 52 little-endian pointers, selected by
`character * 4 + mode`. Character selection wraps at 13 at `006:470A..4724`.
The 34 distinct pointed-to tables are contiguous through `007:71EB`; the
following `007:71EC` table is the independently established DMA descriptor
table. Every art record is four bytes:

`tileCount:u8, bank:u8, address:u16le`.

All nonzero counts are 32 and directly upload 512 ROM bytes to VRAM bank 0,
address `8000`. A zero count points to a compressed frame header. The census
contains **1,476 raw records** (1,324 distinct source addresses) and **1,693
compressed records**, with no invalid bank spans or truncated outputs.

Mode 0 has 124 frames, mode 1 has 120, and mode 2 has 107. The 13 mode-3 art
counts are `54,52,52,56,52,52,52,52,54,60,56,68,52`. There are 3,169 records
across unique art tables and 5,275 records after preserving all character/mode
contexts and their palette/template bindings. Their default-clothing rasters
contain 5,099 distinct RGBA hashes. Contact-sheet order is source frame index,
not animation order.

After submitting an upload, `25F0..260D` assigns object kind `mode+2` for modes
0–2, or `character+5` for mode 3, and commits the requested frame to `C915`.
This binds each body template to its exact art table without guessing from
similar-looking images.

At `2572`, a compressed header contains a relative token offset (`u16le`)
and a stored token length (`u16le`). The token offset is relative to the
header's beginning. Consecutive headers can point past other headers and
other frames' token streams. The gap is not a private payload belonging to
the current frame. The census retains each four-byte header and exact token
source independently, including their offsets, lengths and hashes.

Mode 1 of the native decoder (`32B2`, `3325..3407`) writes 512 bytes to WRAM
bank 2 at `D000`. Token flags run least-significant bit first: a set bit is a
literal; a clear bit is a two-byte back-reference whose 12-bit position is
masked to an 11-bit, 2,048-byte history ring. Length is the low nibble plus
three. The ring cursor begins at `07EE`. Back-references copy forward and
therefore support overlap. Every one of the 1,693 source streams produces
exactly 512 bytes and consumes exactly its declared stored token length.

**The per-frame history clear is only 512 bytes.** `32E9..32F7` clears
`D800..D9FF`, whereas the separate generic mode-0 decoder clears 2,048 bytes
in WRAM bank 3. Cartridge boot (`01E0..01F7`) initially clears all of WRAM
banks 2–7. The source census tracks history bytes outside the per-frame clear:
every pre-write read is in ring positions `07DC..07ED`, an 18-byte seed that
this 512-byte output schedule never writes. No source stream reads the stale
previous-frame tail `07EE..07FF` before overwriting it. Retained natural and
controlled captures have all 18 seed bytes zero. Static authored decoding
uses that boot-zero seed; it does not claim that all runtime history is
reinitialized each frame or model unrelated writes to bank 2.

Decoding is asynchronous. `C629` holds its phase. Each invocation checks an
88-output-byte work threshold between complete tokens, so a back-reference
may cross that threshold. A subsequent art-consumer call queues the 512-byte
WRAM upload and commits the object's kind/frame. A frame request is not an
instantaneous rendered-frame change.

## Palette ownership

Fixed `1CEA..1D34` builds the 64-byte OBJ palette at `C136`: 16 bytes from
`004:516C + character*16`, followed by 48 shared bytes at `004:523C`.
It replaces palette bytes 14/15 with the word at
`004:526C + character*8 + clothing*2`.

The clothing menu at `006:5DDC..5E23` wraps forward at 3 and backward from
`FF` to 2. It therefore selects **0, 1 or 2**, with unlock bits controlling
availability of 1/2. The fourth word in each eight-byte source row is retained
as unbound metadata; all 13 contain `7EBF`. It is not a fourth selectable
clothing variant. The report preserves all three source tables, 39 composed
palette variants, the menu selector code and the 13 unbound words. Native
palette comparisons below cover character 0, clothing 0; the other variants
are source-derived.

## Retained native sprite comparisons

`TestOutput/gbc-bizhawk/thps2-level-natural-03` contains natural gameplay
captures at frames 3300, 3600, 3900 and 4200. For every capture the model
reconstructs all 64 bytes of the primary skater's 16-piece OAM sequence,
matches all 512 bytes of its current art upload and matches all 64 native
OBJ palette bytes from the text savestate. It then compares the source-only
opaque skater pixels against the actual framebuffer above the HUD:

| Capture | Body frame | Visible opaque pixels compared |
|---:|---:|---:|
| 3300 | 8 | 378 |
| 3600 | 55 | 291 |
| 3900 | 95 | 343 |
| 4200 | 96 | 325 |

All **1,337 pixels** match exactly, including ordinary orientation, global
horizontal/vertical flips and the frame-4200 screen-shake offset. At frame
3900 the secondary moving object differs in two Y bytes between current
WRAM-derived assembly and the retained OAM DMA snapshot. Those differences
remain in the report; this is not a claim that all objects in an arbitrary
frame-end snapshot are synchronized.

`thps2-sprites-compressed-01` is a separate controlled native art test. At
fixed `2502` after frame 3200 it records and writes `C26D=1` (actor-update
gate), `C3FE=1`, `C3FF=0`, `C400=1`. It does not modify art bytes, ROM,
coordinates, PC or SP. At frames 3220 and 3240, native VRAM and WRAM bank 2
both match all 512 bytes independently decoded from descriptor physical
`1C258` (`00480050`) and compressed header `048:5000` (`3000EB00`). The pending
state is clear, object kind is 3 and frame is 0. The 18 history seed bytes
are zero. This proves the native compressed asset path under the recorded
intervention, not natural scheduling of that particular pose.

## Animation script graph and call semantics

`000:27B6` consumes the object timeline; command dispatch is at `27DC`.
`003:4C3E..4E2D` has **248 script-root slots**, including nine null entries
and 217 distinct non-null targets. The reachable source union has **2,191
command entries** within `003:4E2E..5E93`. The dispatcher at `000:2A5C` has
37 even opcode slots, of which `3E` is null. Twelve command kinds occur in
the reachable source scripts:

| Command | Source entries |
|---|---:|
| Request skater art | 1,083 |
| Wait | 598 |
| Set skater art mode | 214 |
| Stop | 211 |
| Select physics from frame | 43 |
| Timed Y velocity | 12 |
| Select physics script | 10 |
| XOR flags | 6 |
| Request sound | 6 |
| Jump | 5 |
| Toggle visible | 2 |
| Delete object | 1 |

Object offsets `+18..26` hold phase, script PC, wait counter, loop counter,
loop PC and one return PC. Phase 1 resolves the selector and clears the wait
counter; phase 2 resumes the script. The source has call/return and counted
loop handlers, but none occur in this cartridge's reachable script union.
The return storage is one address, not an arbitrary-depth call stack. Their
existence is retained as dispatch metadata, without native coverage claims.

Wait always yields for the current call, including the call that decrements
its counter to zero. The following opcode runs on the next call. An operand
of zero uses the native 8-bit wraparound and would wait 256 calls. Immediate
commands continue within a call; only the source's yield paths store the
current/resume PC. Stop clears the phase without committing the local PC.

Opcode `42` waits while **any** `C3FE` bit is nonzero, then changes the art
mode. Opcode `2E` uses request routine `24CE`: requesting the already-selected
frame succeeds before checking busy flags; a different frame waits when
`C3FE & 3` is nonzero, otherwise it sets the request and resets `C629`.
Changing the mode and requesting the same numerical frame can therefore take
the native fast path without reloading art. A future sequencer must preserve
this behavior rather than infer an implicit reload.

The independent semantic model covers the full 39-byte object plus four art
contract bytes (`C3FE`, `C3FF`, `C400`, `C629`). Sound requests are recorded as
external effects; sound queues and physics execution are outside this model.
Art completion and controller changes between calls are explicit boundaries.

## Native timeline validation and its limits

Private probes pair actual native execution at `27B6` with return at `275A`,
filtered to skater object `C911`. Each row records CPU registers, all 4,096
fixed WRAM bytes and 256 IO/HRAM bytes before and after. An SM83 instruction
harness executes the original ROM routine from each recorded initial state;
it matches all fixed WRAM bytes. A separate state-model transcription matches
the 43-byte object/art contract and the exact visited script PCs/opcodes.
The state model does not call the instruction harness.

| Retained probe | Intervention | Native calls | Instructions | Fixed WRAM bytes compared |
|---|---|---:|---:|---:|
| `thps2-sprites-timeline-01` | One selector 48 at frame 3200 | 112 | 7,017 | 458,752 |
| `thps2-sprites-timeline-loop-01` | One selector 1 at frame 3200 | 112 | 6,073 | 458,752 |
| `thps2-sprites-timeline-loop-02` | Selector 1 plus recorded VM-control restoration | 420 | 18,497 | 1,720,320 |

All **644 calls**, **2,637,824 fixed WRAM bytes** and **27,692 semantic
contract bytes** match. The first probe includes 23 accepted art requests,
30 busy waits and 79 countdown waits. Normal controller scheduling replaces
the script in the second probe before its jump executes. The third probe
therefore explicitly restores only the nine VM control bytes `C923..C92B`
from the previous original native return at each subsequent `2718` entry.
Its **399 restorations are retained individually**, including previous and
restored values. This controlled timing run observes eight original native
jumps, 16 visibility toggles and 419 waits. It does not establish that an
unmodified controller would keep that script active.

Another **2,212 bounded source-instruction cases** begin at each of the 2,191
reachable command entries plus 21 wait/art boundary states. Original ROM
instructions and the independent model match 95,116 contract bytes across
188,822 instructions, covering all 12 used command kinds. These use synthetic
initial WRAM, not actual native captures. They include same-frame and busy
art cases; no claim of continuous gameplay replay follows from them.

Each private `run.json` retains the exact intervention, Lua hash, original
input hashes, completion status and native trace provenance. Each run uses a
separate hidden process with a bounded lifetime; no original ROM or emulator
configuration changed. The timeline report also preserves changes between
consecutive calls so controller/art-service effects cannot disappear into a
false continuous-model comparison.

## Reproduction and promotion boundary

With the canonical imported ROM and retained captures present:

```powershell
python -B tools/research/gbc/thps2_sprites.py
```

New isolated captures can use `--native-art-probe` or
`--native-timeline-probe --timeline-selector 48`, with a fresh `--output`
directory under `TestOutput`. The loop run additionally uses
`--timeline-selector 1 --preserve-timeline-state`. The latter intentionally
overrides the controller's VM control bytes; its manifest records that scope.

`GbcThps2SpriteCatalog` promotes the exact 52 skater contexts, 34 art tables,
5,275 frame bindings, three selectable clothing palettes, all source template
references and the raw script graph. It snapshots and hash-gates the exact
cartridge, exposes immutable metadata and returns source/decoded byte copies.
`ReadSource` accepts only a region registered by that catalog. Rendering
returns a transparent authored frame with explicit palette selection.
`PixelOriginOffsetX/Y` locates the canvas relative to the untransformed native
object coordinate; the inverse `ObjectAnchorX/Y` locates that coordinate in
the canvas. An anchor can lie outside the 32 × 32 canvas. Neither is an
inferred game world position.

Raw art descriptors, compressed headers and token streams remain separately
exportable. Null runtime templates and the unbound extra kind-8 template
remain metadata. General object graphics ownership, actor
physics/controllers, all 37 dispatcher behaviors, continuous game scheduling
and timed playback integration remain open. The bounded timeline model is
research evidence and does not yet justify a complete gameplay sequencer.

`GbcThps2SpriteCatalogTests` covers all 5,275 default-clothing raster hashes,
104 alternate-clothing rasters, all 3,169 decoded art records and their exact
stored sources, all templates and script graph metadata, 39 palette variants,
the retained native opaque-pixel/graphics/palette evidence, and catalog
identity/snapshot/source-membership boundaries. `GbcThps2Sprites.json` is
generated exclusively from this Python implementation, ROM bytes and native
captures; production catalog or export output is never an expected-data
input. Native opaque pixel samples are reordered into authored canvas order
using the recorded object/global-flip state before hashing. Background pixels
cannot independently establish sprite transparency, which remains a source
property. The independent reference can be regenerated with:

```powershell
python -B tools/research/gbc/thps2_sprites.py --golden tests/NeversoftMultitool.Tests/GoldenFiles/GbcThps2Sprites.json
```

## CLI source export

`gbc-sprites input [--context ID] [--frame sourceFrameID] [--clothing 0..2]
-o directory` exports THPS2 source assets. `--frame` requires `--context`.
THPS2's frame ID is the original index in that context, including the mode-3
56-frame bound for character 3. The default is all 5,275 frames with clothing
0. A raster filter preserves every source owner and all raw, decoded-art and
palette outputs. It does not claim to limit or replay game animation scripts.
The shared command also dispatches THPS1 through a separate title helper and
JSON serialization context; that title has its own selector/palette rules.

The THPS2 manifest is `gbc-sprites-manifest.json`. Its title catalog preserves
all source contexts and frame bindings, art tables, template tables/templates,
palettes, unbound records and script metadata. Frame bindings reference art
descriptor offsets and template addresses rather than repeating those assets
inside every owner. `rawSources` maps exact `(ROM offset, byte length)` pairs
to `raw/rom_OFFSET_LENGTH.bin`, deduplicating aliases while retaining distinct
overlapping records. `decodedArt` maps each physical art descriptor to
`art/art_OFFSET.2bpp.bin`; repeated character/mode references do not create
another decoded file. All 39 composed palettes are retained under
`palettes/character_NN/clothing_I.rgb555.bin`. Selected PNGs are under
`frames/character_NN_mode_M/clothing_I/frame_FFF.png`.

The independent source inventory contains **11,875 raw regions**, **3,169
decoded art records** and **39 composed palettes**. A complete default export
therefore has **20,359 files**, including 5,275 PNGs and one manifest. A single
selected PNG still produces 15,085 files. These counts preserve source-level
records and their overlapping owner spans, rather than assuming adjacent
records form a single exclusive allocation. The batch is preflighted and
materialized before publication, with a 128 MiB total bound. Existing source
and adjacent original files remain protected by the common transactional
output helper.

`validate_thps2_sprite_export.py` derives expected membership, ownership,
source bytes, decoded art and pixels anew from the ROM/Python census. It does
not use production manifest offsets as reference inputs. After a fresh CLI
export, the default full corpus can be checked with:

```powershell
python -B tools/research/gbc/validate_thps2_sprite_export.py --export TestOutput/gbc-integration/thps2-sprite-export
```

For a filtered export, pass the same `--context`, `--frame` and `--clothing`
selection to the verifier. The output report stays outside the export under
`TestOutput/gbc-integration`. Running without `--export` produces only an
independent source inventory and does not claim that a CLI export passed.

The actual compiled CLI exports `thps2-sprite-export-01` and
`thps2-sprite-selected-01` both passed that verifier. The default checked all
20,359 files and 5,401,600 PNG pixels; context 0/frame 0/clothing 2 checked
15,085 files and 1,024 pixels. Both verified every raw source, decoded art
record, composed palette and metadata owner, and preserved the original
cartridge hash. The default's artifacts plus manifest total 26,179,154 bytes.
Matching `-validation.json` and `-run.json` records under
`TestOutput/gbc-integration` retain verification scope, command arguments,
compiled assembly identity and source preservation.
