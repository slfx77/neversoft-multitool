# Tony Hawk Game Boy Color support

The target is complete asset support for the supplied THPS1, THPS2 and THPS3
cartridges: bitmaps, tilemaps, sprites and animation, levels and backgrounds,
placed objects, collision, audio and music, and source-based mesh/video
applicability. Importing cartridges or reproducing startup screens does not
establish completion of that target.

## Corpus

The five supplied ZIP paths were three distinct packages and three distinct ROMs: the duplicate
THPS2 and THPS3 downloads are identical at both ZIP and cartridge level. Each build now holds
its cartridge ROM, with the ZIP as the build's media; no date is inferred from download
timestamps.

| Build | Manufacturer | ROM bytes | ROM SHA-256 |
| --- | --- | ---: | --- |
| THPS1 | BTFE | 1,048,576 | `a365aa4da19001f6894ce64ba1cf184e9144362353cdf3db3eae49ac8a8a347c` |
| THPS2 | BTGE | 2,097,152 | `9b3505986288ff7f7648472e3caa555c044ec1f6b0e8f656f64811fd65b489a3` |
| THPS3 | B3TE | 1,048,576 | `1320a14ccfcd0e36a578620ea943da13655f85ed2a99f31eb96bd43b7bde57ec` |

How those trees were produced, and their layout, is recorded in
[GBC cartridge imports](gbc-corpus-import.md); corpus generation now belongs to CorpusTool.
`tools/research/gbc/validate_gbc_import.py` independently verifies, with the standard library
alone, that each staged ROM is exactly its ZIP's single `.gbc` member, that the ZIP still passes
its own CRCs, and that the cartridge header's logo, declared size and both checksums agree with
the ROM. It reads the corpus and writes nothing into it.

## Implementation and remaining work

| Requirement | Current evidence | Still required |
| --- | --- | --- |
| Cartridge import | Actual five-path import verified; 32 importer self-checks pass | Additional regional/revision profiles when supplied |
| Tile and palette primitives | Native 2-plane tiles, RGB555, both VRAM banks, signed tile numbering, per-cell flips/palette, 8x8/8x16 sprite cells; six focused tests pass | Integrate every game's source asset owners |
| THPS1 bitmaps/tilemaps | 58 static descriptors (53 ROM rectangles, five null); 52 static backgrounds plus three scrolling maps in `gbc-bitmaps` and Textures; all 2,027,008 background pixels match independent goldens | Resolve static map 2's ownership and complete runtime comparisons |
| THPS2 bitmaps/tilemaps | 45 static descriptors (44 ROM rectangles, one null); 36 ordinary layers plus the scanline-palette title screen in `gbc-bitmaps` and Textures; all 835,840 exported pixels match independent source decoding | Eight unresolved maps and broader runtime comparison |
| THPS3 bitmaps | Nine ordinary plus three high-color pictures exported by `gbc-bitmaps`; all 276,480 pixels and source streams independently verified and matched to native rendering | Remaining graphics routes; natural selector reachability for ordinary record6 and high-color record2 |
| Sprites and animation | THPS1 386, THPS2 5,275 and THPS3 3,392 frames in `gbc-sprites`; source-bound THPS1 effects and THPS2 menu/HUD/widgets supply 206 generic palette contexts and 76 additional app previews; THPS3's 717 clips have explicit step exports | Remaining generic artwork owners, complete actor/animation scheduling, placement and live composition |
| Levels/backgrounds/objects | `gbc-levels` and the Levels tab show all 21 source-owned initial backgrounds (five THPS1, seven THPS2, nine THPS3), with separate THPS3 diagnostics; CLI retains 36 conditional placements; `gbc-map-copies` exports21 isolated THPS3 copy contexts | Complete objects/scripts, trigger/scheduler/redraw integration and live composition |
| Collision | THPS3 maps, bounded visual/collision map copies, query/classifier/column helper, vertical search and span-position math with verified exports; THPS1 tile-class lookup, THPS2 grids, height profiles, counted segments and indexed path have verified Core queries and `gbc-terrain` asset exports | Semantic response, movement/object physics and scheduled map updates |
| Audio/music | THPS1/2 sequencer matches1,066 native drains and10,920 source steps; THPS3 bank3F/bank3D drivers, eight packed waves, game queue/mode operations, startup cartridge effects and full timer services preserve explicit state, hardware reads and ordered writes | Interrupted-parent scheduling, interrupt/cycle timing and PCM parity |
| Mesh and video applicability | Audited owned families are raster/OAM; high-color streams update palettes for fixed pictures | Whole-cartridge absence remains unproved; see the [source audit](../../tools/research/gbc/GBC-MESH-VIDEO-APPLICABILITY.md) for exact remaining consumers |
| App and CLI integration | `gbc-bitmaps`, `gbc-sprites`, `gbc-generic-sprites`, `gbc-sprite-animation`, `gbc-sprite-oam`, `gbc-text`, `gbc-levels`, `gbc-map-copies`, `gbc-collision`, `gbc-terrain`, `gbc-audio-events`, `gbc-audio-program`, `gbc-audio-streams` and common image listing, preview and PNG export | Remaining texture/archive/level/audio routing and exports |

In the current source, `gbc-levels`, `gbc-bitmaps`, `gbc-sprites`,
`gbc-sprite-animation`, `gbc-map-copies`, and `gbc-programs` accept a loose
cartridge or a ZIP containing exactly one `.gbc` member, including a member in
a subdirectory. Each command applies its existing title and format checks to
the cartridge. The ordinary `image` command exports verified GBC artwork from
ZIP members under their source paths. In Levels, use **Select Archive** to open
the ZIP and browse the original cartridge's maps. Textures can list its artwork,
and Scripts can list THPS1 object programs and THPS2 short frame programs.
These ZIP routes still need desktop verification.

The Texture tab source lets you select the THPS3 cartridge and manually
step through clips `0x4160`, `0x408C`, and `0x7004`. Each preview contains
120 explicit sprite updates with the original raw counter increment of 256.
The preview and CLI share the fixed source-origin canvas. Save exports the
selected step as a PNG. The focused Windows and Ubuntu tests checked the
three clip selectors and the pixels in a saved step. Desktop verification
is pending.

## THPS1 and THPS2 script/artwork state

THPS1's `GbcThps1SpriteBridge` connects one explicitly addressed source object
to its artwork service. It validates shared-state aliases, preserves pending
packet ownership, and reproduces ROM-bank and palette scratch effects even
when a script stalls. All 1,962 original script-call expectations pass, along
with artwork/palette synchronization, restore and transaction checks.

THPS2's artwork service can advance its fixed skater script while retaining
decoder buffers and queued/prepared transfer ownership. Its new VRAM
materializer applies only submitted transfers, and `RenderFrameFromVram`
renders an explicit authored body template with those bytes and supplied OBJ
palettes. A queued geometry change can therefore retain the older submitted
artwork. All 5,275 existing rasters and 33 mixed-art/template cases match their
independent references. The combined bridge/artwork suite passes all 18 facts.

THPS2's eight short frame programs also have a separate source catalog and
sequencer, verified against 3,072 original-code cases and 480 captured calls.
Their artwork-service bridge preserves prepared uploads and keeps general-script
and frame-program histories separate. The earlier two "physics script" command
labels now correctly identify frame-program selection.

THPS1 and THPS2 now assemble placed objects into shadow OAM from explicit native
state, with ordered writes and piece-source ownership. A shared sprite-plane
renderer uses supplied OAM, both physical VRAM banks and OBJ palettes, including
flips, priority and the ten-sprite scanline limit. All 43 focused OAM/frame-program
and THPS2 regression facts pass. The `gbc-sprite-oam` command exposes one
explicit assembly call and renders its resulting shadow OAM. Optional hardware
OAM is retained and rendered separately. Supply mapped WRAM, scratch HRAM,
physical VRAM, OBJ palettes and the selected WRAM bank explicitly:

```powershell
NeversoftMultitool gbc-sprite-oam game.gbc --wram wram8192.bin --hram scratch5.bin --vram vram16384.bin --palette obj64.bin --wram-bank 1 -o TestOutput/oam
```

Five actual exports independently match all state bytes, ordered writes,
source files and eight PNGs (184,320 pixels). They preserve THPS1's unusual
C027 return with SP minus two, and the captured THPS2 shadow/hardware
difference. All five CLI facts passed in a clean 25-fact integration run.
Report: `TestOutput/gbc-integration/oam-cli-production-01/verification.json`.

These are explicit operations. Full actor scheduling, display
synchronization, background priority and timed playback remain open. Details:
[THPS1 bridge](../../tools/research/gbc/THPS1-SPRITE-BRIDGE.md) and
[THPS2 state and VRAM](../../tools/research/gbc/THPS2-SCRIPT-ART-BRIDGE.md),
[THPS2 frame programs](../../tools/research/gbc/THPS2-FRAME-PROGRAMS.md),
[THPS1 OAM](../../tools/research/gbc/THPS1-OAM-RUNTIME.md), and
[THPS2 OAM](../../tools/research/gbc/THPS2-OAM.md).

## THPS3 sprite clips and text

Use `gbc-sprites` with `--character 0..14` and `--menu-level 0..8` to
select the retail player palette for sprite group 0 or 1. Both options
require an explicit `--context`. Add `--frame` to select a single PNG.
The PNG path and manifest record the character and menu level.

```powershell
NeversoftMultitool gbc-sprites path/to/game.gbc --context 1 --frame 0 --character 7 --menu-level 3 -o TestOutput/gbc-player-palette
```

```powershell
NeversoftMultitool gbc-sprite-animation path/to/game.gbc --clip 0x4160 --context 0 --rate 256 --steps 120 -o TestOutput/gbc-animation
NeversoftMultitool gbc-text path/to/game.gbc -o TestOutput/gbc-fonts
NeversoftMultitool gbc-text path/to/game.gbc --first 'GET READY' --second '3' --style 2 -o TestOutput/gbc-text
```

The animation command preserves the original clip initializer and frame-counter
behavior over explicit calls. The rate is an unsigned 8.8 value. Clip words do
not select an artwork group, so the caller supplies a context from 0 through 4.
Outputs retain ordered native states, loop/clamp decisions, source clip bytes,
palette and deduplicated PNG frames on a shared canvas. No game controller or
playback clock is inferred. Three actual 120-call exports covering a loop, a
clamp and the special group-4 clip matched 34,007 original instructions and all
26 PNGs / 27,776 pixels. Run records and independent reports are under
`TestOutput/gbc-integration/thps3-sprite-animation-*-01`.

The text command exports both 64-glyph font sheets in all four original styles,
with 139 exact ROM source regions and four constructed native palettes. Optional
text uses the original two-line composer, including vowel replacement and final
truncation for lines wider than 64 pixels. Each line accepts up to 31 characters
in ASCII 0x20..0x5F; at least one line must be nonempty. Composed text retains its
effective strings, shortening events, artwork and active/full runtime templates.
It is distinct from the finite source sprite-frame catalog.

Independent expectations execute original routines 75D5 and 76A6. Tests compare
512 styled glyph rasters and 4,240 composed rasters over 265 inputs, including
flips and object anchors. Actual font-only, countdown and long-text exports all
passed `validate_thps3_text_export.py`: 464 files, 26 PNGs and 100,096 pixels;
51,041 original instructions were checked. Reports are
`thps3-fonts-01-source-validation.json`,
`thps3-text-countdown-01-source-validation.json` and
`thps3-text-shortening-01-source-validation.json` under
`TestOutput/gbc-integration`. Original cartridge bytes remained unchanged.

## THPS1 object programs

Open the retail Tony Hawk's Pro Skater cartridge in **Scripts** and select a
program by its original selector. The listing shows the original addresses,
instruction bytes and decoded operations. **Export** writes the complete
cartridge listing as a text file.

```powershell
NeversoftMultitool gbc-programs path/to/game.gbc
NeversoftMultitool gbc-programs path/to/game.gbc --program 28
```

The catalog covers 88 selectors and 872 distinct commands. The selected
program shows its structural control sequence. Gameplay timing, actor
selection and physics still need their original runtime contexts.

## THPS2 short frame programs

In **Scripts**, open the retail Tony Hawk's Pro Skater 2 cartridge or select
its entry in a ZIP. Select a program to inspect its original records.
**Export** writes all eight programs in cartridge order to a text file.

`gbc-programs` also lists the eight short frame programs in the retail
Tony Hawk's Pro Skater 2 cartridge. Pass the loose ROM or a ZIP containing
one cartridge. Use `--program 0` through `--program 7` for a single selector.

```powershell
NeversoftMultitool gbc-programs path/to/thps2.gbc
NeversoftMultitool gbc-programs path/to/thps2.zip --program 7
```

The listing shows each record's bank and address, raw bytes, duration and
value. It labels `FE` as a one-byte loop terminator and displays the ignored
lookahead separately. The original selector 7 starts at bank 4 address
`4035`. The browser and CLI both read the cartridge records without
executing them. The live Windows Scripts view still needs qualification.

## Runtime evidence

The vendored BizHawk 2.6.3 / Gambatte installation runs in private copied
directories, with isolated configuration, copied ROMs and bounded Lua probes.
The three `TestOutput/gbc-bizhawk/thps*-boot-01` runs each completed 1,200 frames,
captured ten screenshots and native states, and produced nonzero stereo PCM.
All original ROM/config hashes remained unchanged.

All 30 native palette states were independently decoded: 1,920 RGB555 colors
exactly match the native vivid RGB conversion. THPS3's execute hook at fixed-bank
`0D08` observes screen selectors 0, 1 and 2 at frames 30, 220 and 413. This proves
those startup paths execute; it does not prove coverage of gameplay assets.
Six further isolated runs select records 3..8 by replacing A at the first native
`0D08` call. Their interventions are explicitly recorded. All nine exported
bitmaps match native PNGs, uploaded tiles, tilemaps, attributes and palettes:
207,360 pixels, zero differences. This establishes native rendering of those
records; it does not establish natural gameplay reachability of record 6.
`TestOutput/gbc-integration/thps3-all-bitmap-verification.json` contains the
complete comparison, including the natural/controlled distinction.
The generalized command was rechecked in `thps3-common-bitmap-verification.json`.

THPS3 level loader `2E68` is checked separately from its bitmap loader. The
natural Foundry selection and eight recorded one-shot selector overrides all
match six full map buffers, uploaded tiles, engine palettes, descriptor state
and bank mirrors: **276,144 bytes, zero differences**. After drawing, all nine
camera windows also match the initial source expansion: **3,496 tile/attribute
pairs**. Reports are under `TestOutput/gbc-thps3/levels`. These checks establish
background loading and expansion; the substituted selections retain natural
menu spawn/object state and do not establish complete gameplay parity.
See [BizHawk workflow](../../tools/research/gbc/BIZHAWK.md) for APIs, limits and
the difference between raw palette RAM and converted PPU colors.

## Bitmap export

Use `NeversoftMultitool image path/to/game.gbc -o images` to export the Images
tab's catalog from a supported THPS1, THPS2 or THPS3 cartridge. The output under
`images/<cartridge filename>-images/<title>/` includes decoded backgrounds,
isolated sprite frames at their default appearance and font atlases where
available. Use `gbc-bitmaps` to retain the original bitmap records and raw data.

```powershell
NeversoftMultitool gbc-bitmaps path/to/game.gbc --output TestOutput/gbc-bitmaps
```

The supported THPS1 cartridge exports 55 PNGs and all 58 static map descriptors,
including map 2, whose image owner remains unresolved. The CLI preserves 53 raw
maps, expanded tile/attribute arrays, metatile dictionary prefixes, 133 transfer
files, palettes and all 103 static selector contexts. Dictionary
prefixes end at the highest referenced record; they do not claim the extent of
unused trailing data. Alternative contexts are coalesced only after proving
identical palettes and referenced tile contents. Exact source evidence and all
1,240,576 static pixels pass `validate_thps1_bitmaps.py`.

Three additional 512×512 scrolling backgrounds, selected by native map IDs
6, 7 and 8, add 786,432 pixels. Their export preserves both tile planes,
raw/effective palettes, physical VRAM, 82 source owners and 42 selector-evidence
bindings. The actual CLI export matches all **608 files**; report:
`TestOutput/gbc-thps1-bitmaps-actual-scrolling-01/verification.json`.
Original-instruction execution checks every tile and attribute. Eighteen
retained natural map-6 frames provide 348,160 additional pixel comparisons;
maps 7 and 8 have no retained native frames. See
[THPS1 extra scrolling maps](../../tools/research/gbc/THPS1-EXTRA-SCROLLING.md).
The [static map-2 audit](../../tools/research/gbc/THPS1-MAP2-OWNER-AUDIT.md)
accounts for all explicit script-start and static-loader call sites examined;
none supplies its graphics/palette owner. Unclassified indirect producers
remain a boundary, so this is not a cartridge-wide unused-data conclusion.

The supported THPS3 cartridge exports 12 PNGs and a JSON manifest with ROM,
descriptor, stream and palette offsets/hashes, plus exact source descriptors,
palettes, compressed streams and decoded streams (139 files total). All outputs
are planned and materialized before publication; source aliases and destination
conflicts reject the batch. The retained 182-test GBC baseline covers graphics, both native
codecs, THPS1/2 audio descriptors, the THPS3 bitmap catalog, texture probing and
CLI/Texture export protections, THPS1's 52 backgrounds and all nine THPS3 initial
level backgrounds, raw collision diagnostics, streams and placement records,
plus THPS2's 36 ordinary layers and upload sources, the THPS1/2 sequencer,
independent native/source replay, the audio-event CLI and API safeguards,
the THPS2 high-color title, THPS3 collision queries and anchors, all 21 initial
level backgrounds and their 2D sources, THPS3 wave catalog/timer exports, and
all three THPS3 high-color backgrounds, and THPS1/2 sprite catalogs and CLI exports.
That baseline passed without skips (8m21s, including source-safe sprite exports).
Later focused runs passed 61 sprite/Texture/audio cases, 13 THPS2/THPS3 timeline
cases, and 17 new THPS3 font/text and animation-export cases. These sets overlap
the baseline and are not presented as a new full-suite total. The latest build
passed with 24 existing warnings and zero errors; the 17-case run took 40.815s.
Logs are under `TestOutput/gbc-integration`.

THPS2 exports 37 PNGs with all 45 static map descriptors, 44 raw maps and
dictionary prefixes, raw and effective attributes, palettes, 116 ordered
uploads, and both stored/fully decoded compressed resources 0 and 3. The
461-file output preserves native final-token decompression overshoot separately
from the bytes actually uploaded. Maps 33..40 retain their raw attributes and
the native override to 04. Maps 1,3,4,5,6,9,14,20 remain raw-only. The independent
`validate_thps2_bitmaps.py` regenerates its reference from ROM and verifies every
artifact and all **835,840 pixels**; report:
`TestOutput/gbc-integration/thps2-bitmap-verification.json`.

The [remaining-map audit](../../tools/research/gbc/THPS2-STATIC-OWNER-AUDIT.md)
accounts for 32 explicit script-start sites and 35 roots. Maps 3/4 have a
separate animation controller, but the main state handler returns before its
starter. Its hypothetical frame addresses overlap independently owned sprite
and terrain data; it supplies no valid new animation assets. All eight maps
retain their raw source data without an inferred artwork/palette binding.

The extra title image uses 132 native half-palette updates across its 144
scanlines. Its export retains the tilemap, attributes, row offsets, full palette
stream, all three tile uploads and the separate PRESS START sprite sources.
Five native captures match the background (115,200 compared pixels); the capture
with the prompt also matches all nine source-selected sprite cells. The exported
PNG is the background alone. See
[THPS2 high-color evidence](../../tools/research/gbc/THPS2-HIGHCOLOR.md).

The compiled Windows Texture operations were also invoked directly: 52 THPS1
children / 1,240,576 preview pixels and 12 THPS3 children / 276,480 preview
pixels, plus 37 THPS2 children / 835,840 preview pixels. Direct-file discovery
and all 101 exported PNGs pass the independent
bitmap references. Evidence is in the `ui-route-verification.json` and
`png-verification.json` reports inside
`TestOutput/gbc-integration/windows-thps1-textures`, `windows-thps2-textures`
and `windows-thps3-textures-highcolor`. THPS2 and THPS3 also pass archive count and preview checks
using a synthetic JAR fixture, including rejection of altered and wrong-size
cartridges. This fixture exercises the existing archive route; it does not add
general download-ZIP browsing to the Texture tab. The latest Windows app build
passes with eight existing warnings and no errors.
This exercises the real Windows operations
without creating a visible app window; it is not a visual UI automation test.

The three additional THPS3 high-color backgrounds use native scanline palette
halves: 129 updates for the title and 144 for each completion picture. All three
loads and nine native framebuffers match independent source decoding; the
blinked title prompt is separately reproduced as a background-map overlay.
The CLI preserves its stored/decoded tiles and both prompt palettes, while PNGs
contain the background alone. See
[THPS3 high-color evidence](../../tools/research/gbc/THPS3-HIGHCOLOR.md) and
`TestOutput/gbc-integration/thps3-highcolor-bitmap-verification.json`.

## Sprite frame export

### THPS3 skater selection artwork

The retail selector reads 13 named records from `01:7637`. Each record
binds the original name to two tile streams and two four-color palettes.
The card is 40 × 96 pixels and combines the original background tiles
with the original 8 × 16 sprites. The fourteenth entry supplies unnamed
artwork to the main menu and is outside the skater selector.

The [card reader](../../src/NeversoftMultitool/Core/Formats/Gbc/GbcThps3SkaterCards.cs)
feeds the Models gallery and `generate-actor-thumbnails`. An independent
decoder matched all 49,920 RGBA pixels across the 13 cards. The Windows CLI
exported all 13 cards. The Linux round and Models desktop check are pending.

### Numbered sprite frames

```powershell
NeversoftMultitool gbc-sprites path/to/game.gbc --output TestOutput/gbc-sprites
NeversoftMultitool gbc-sprites path/to/game.gbc --context 0 --frame 0 --clothing 2 --output TestOutput/gbc-sprite-selection
```

THPS1 exposes seven contexts and 386 frames: four source artwork modes and three
native menu bindings. THPS2 exposes 52 character/art contexts and 5,275 frames,
with three clothing choices. THPS3 exposes six groups and 3,392 frames using
their default source palettes. Its `--clothing` option accepts only0; all135
numeric player palette variants remain preserved as source records.
`--frame` requires `--context` and uses the source
frame ID; THPS1 menu IDs can differ from the local row index. Appearance bounds
are context-specific. PNGs retain transparent pixels and original object anchors
in the manifest. Scripts and unbound object records remain inspection metadata;
the command does not infer animation timing or a complete gameplay scene.

Frame selection limits PNGs while retaining the full source inventory. All
outputs are preflighted and materialized within a 128 MiB bound before publication.
THPS1's actual default export has 1,693 files: 386 PNGs, 1,263 exact ROM regions,
43 effective palettes and a manifest. All 323,712 pixels and source records match
the independent verifier. Two selected exports also match alternate appearance
and nonsequential menu frame IDs. Reports are under
`TestOutput/gbc-thps1-sprites/production-export*-verification.json`.

THPS2's full export independently matches all 20,359 files: 5,275 PNGs with
5,401,600 pixels, 11,875 raw regions, 3,169 decoded art records, 39 palettes and
the manifest (26,179,154 bytes total). The selected context0/frame0/clothing2
export also matches all 15,085 files and its 1,024-pixel image. Reports:
`TestOutput/gbc-integration/thps2-sprite-export-01-validation.json` and
`thps2-sprite-selected-01-validation.json`. See the source/native evidence for
[THPS1](../../tools/research/gbc/THPS1-SPRITES.md),
[THPS2](../../tools/research/gbc/THPS2-SPRITES.md), and
[THPS3](../../tools/research/gbc/THPS3-SPRITES.md).

THPS3's retained five-group baseline independently matches17,305 files and58,753,729
bytes:3,389 PNGs /2,609,584 pixels,10,386 raw source regions,3,389 decoded art
records and140 packed palettes. Group5 and the runtime group6 record remain
inspection-only in this tested catalog. Report:
`TestOutput/gbc-thps3-sprites/production-runs/default-verification.json`.

The current six-group default export independently matches 17,318 files and
59,320,195 bytes: 3,392 PNGs / 2,610,608 pixels, 10,391 raw source regions,
3,392 decoded frame slices, the complete shared balance upload and 141 packed
palettes. All 17,317 artifact hashes match; cartridge and CLI identities stayed
unchanged. Report:
`TestOutput/gbc-thps3-sprites/production-runs/balance-default-01-verification.json`.
The selected context-5/frame-1 export also matches all 13,927 files,
55,496,145 bytes and its one 384-pixel PNG, while retaining the complete
source inventory. Its report is `balance-frame1-01-verification.json` beside
the default report. Both original input hashes stayed unchanged.

The compiled image catalog appends group 5's three balance frames and
eight font atlases to the THPS3 Texture list. The source-derived reference has
3,412 THPS3 entries and 9,241 entries across all three titles: 104 backgrounds,
9,129 sprite previews and eight font atlases. Existing bitmap and sprite indices
remain stable. Balance metadata retains the single native `0E2A` compressed
upload, complete 160-byte output and three decoded slices; the original frame
art pointers remain zero. Font rows identify their sheet/style and have no
object anchor. Dynamic text is excluded from the image list.

`gbc-generic-sprites` exports four THPS1 group-0 effect frames and 202 THPS2
contexts. The latter retain five fixed-palette menu icons and five HUD templates
across 13 characters and three clothing choices, then append two kind-1 widgets
at contexts 200 and 201. Every export preserves the title's original source
ranges, palette ownership, tile uploads, normalized OAM and source group/kind.
The THPS1 default contains 70 files and the THPS2 default 934 files.

Twelve actual exports and six rejection checks passed: 216 contexts, 2,088 files
and 52,904 independently decoded pixels. All 800 artifact files and prior
metadata fields from the earlier 200 THPS2 contexts remain byte-for-byte
identical. The 40 focused checks pass cumulatively; three initially stopped
on a stale policy-text assertion and passed after that assertion was corrected.
See [multi-title generic exports](../../tools/research/gbc/GENERIC-SPRITES-MULTITITLE-EXPORT.md)
and `TestOutput/gbc-generic-multititle-cli-01/verification.json`.

The app appends70 default-appearance previews at THPS2 indices5312..5381,
preserving all earlier entries. Thirteen empty HUD previews retain zero source
geometry and null anchors, with an explicitly artificial transparent1×1 image.
All19 focused checks passed, including all three titles' image metadata and
pixels. The compiled Windows direct-file, folder and archive routes each
verified5382 images,5332 sprite anchors and13 empty previews: **16,146 PNGs /
18,766,887 pixels** in total, with original inputs unchanged. See
[Texture route evidence](../../tools/research/gbc/THPS2-GENERIC-TEXTURE-ROUTES.md)
and `TestOutput/gbc-integration/windows-image-runs/thps2-generic-01.json`.
Controller visibility, native game positions and framebuffer timing remain
separate from these source-owned asset previews.

Six more previews occupy THPS1 indices 441..444 and THPS2 indices
5382..5383. All prior image fields remain exact; the current totals
are 445 THPS1 images and 5,384 THPS2 images. The THPS1 Windows direct-file,
folder and archive routes pass all 1,335 PNGs / 7,056,000 pixels; THPS2's
corresponding routes pass 16,152 PNGs / 18,768,039 pixels. All original inputs
remain unchanged. Source previews do
not establish live visibility or scheduling; only THPS1 effect frame 8 has
retained gameplay observations. See [expanded Texture routes](../../tools/research/gbc/GENERIC-SPRITES-TEXTURE-EXPANSION.md).

THPS1's three additional scrolling maps append at Texture indices 438..440,
preserving all 438 earlier entries. The updated Windows direct-file, folder
and archive routes each list, preview and export all 441 images. Independent
checks match **1,323 PNGs / 7,052,160 pixels** and every sprite anchor, with all
inputs unchanged. Reports are in
`TestOutput/gbc-integration/windows-thps1-scrolling-02`; the exact run is
`windows-image-runs/thps1-scrolling-02.json`. The Windows build and the focused
22-case Core/CLI test run passed without warnings, failures or skips.

The actual compiled Windows direct-cartridge, folder and archive routes each
list, preview and export all 3,412 THPS3 images. Independent decoding matches
all 10,236 PNGs and 8,759,568 pixels. Each route checks every sprite anchor,
23 facade fields and 14 child-row fields per image, including font metadata.
Cache, cancellation, changed-source and archive-rejection checks pass, and all
input hashes remain unchanged. Reports are `ui-route-verification.json` and
`png-verification.json` in
`TestOutput/gbc-integration/windows-thps3-images-02`; the exact run is retained
in `windows-image-runs/thps3-images-02.json`. These checks invoke compiled
operations without visible GUI automation. The completed 9,151-image baseline
is preserved under
`TestOutput/gbc-integration/reference-baseline-9151`.

## Initial level export

```powershell
NeversoftMultitool gbc-levels path/to/game.gbc --output TestOutput/gbc-levels
```

Use `--level N` to write just the selected initial background as
`level_NN.png`. Level indices are zero-based. For THPS3, `--map-copy C`
chooses a context belonging to that level. `--collision-diagnostic` selects
the terrain diagnostic where available.

```powershell
NeversoftMultitool gbc-levels game.gbc --level 2 --map-copy 20 --output exports
NeversoftMultitool gbc-levels game.gbc --level 2 --map-copy 20 --collision-diagnostic --output exports
```

These two THPS3 exports write `level_02_copy_20.png` and
`level_02_copy_20_collision-diagnostic.png` from the same isolated map state
available in Levels.

THPS2 levels 1, 3, and 5 offer a 512 × 32 **Collision diagnostic** in Levels.
Each pixel encodes one original terrain word for an 8 × 8 cell in native
lookup coordinates, ordered from X=0 and Y=0. Recover the low byte as
`(R - 38) * 87` and the high byte as `(G - 42) * 189`, both modulo 256.
The diagnostic uses its own coordinate frame and the colors identify raw
values. For levels 0, 2, 4, and 6, the same layer shows a height profile. Each
column is one native X in the owned prefix, with a single opaque pixel at the
row given by its original unsigned height word. The PNG starts at row zero and
ends at the largest stored value. The profile uses its own coordinates, with
the original words, segment records, and path available through `gbc-terrain`.

```powershell
NeversoftMultitool gbc-levels thps2.gbc --level 1 --collision-diagnostic --output exports
NeversoftMultitool gbc-levels thps2.gbc --level 0 --collision-diagnostic --output exports
```

The supported THPS1 and THPS2 cartridges export five and seven scrolling
backgrounds respectively. Their manifests retain each title's exact source
catalog, including chunk grids, far pointers, dictionary prefixes, ordered tile
uploads and selector evidence. THPS1 retains raw and effective palettes
separately: its native full-brightness palette processing alters specific bits.
THPS2 level startup directly copies its source palette. Numeric level names are
used where a source binding to a location name has not been established.

THPS2's actual 306-file export passes independent comparison of all seven
rasters (**13,369,344 pixels**), 204 chunks, 35 ordered uploads, ten selector
tables and every artifact. See
`TestOutput/gbc-integration/thps2-level-export-validation.json` and
[THPS2 level evidence](../../tools/research/gbc/THPS2-LEVELS.md).

THPS1's actual 316-file export likewise matches all five rasters
(**20,185,088 pixels**), 160 chunks, 45 ordered uploads, 60 selector-evidence
records and 510 source ranges. Its last level is 512 by 10,240 pixels. See
`TestOutput/gbc-thps1-levels/production-export-verification.json` and
[THPS1 level evidence](../../tools/research/gbc/THPS1-LEVELS.md).

The supported THPS3 cartridge exports nine `background.png` images and nine
separately labeled `collision-diagnostic.png` images. The 228-file output also
retains all 72 compressed/decoded stream pairs, exact native descriptors,
palettes, required dictionary prefixes, setup/conditional-placement records,
logical maps, native collision masks and a manifest with source offsets/hashes.
All destinations are checked and the complete 32 MiB-bounded batch is prepared
before publication. This subset excludes live objects, animation, object scripts,
dynamic map writes and collision simulation.

`validate_thps3_level_export.py` independently rebuilds its reference from the
cartridge and checks every artifact, all 72 stream pairs and **34,729,984 pixels**
across the 18 exported images. The passing report is
`TestOutput/gbc-integration/thps3-level-export-verification.json`. Native loader
and post-draw evidence are recorded separately in
`TestOutput/gbc-thps3/levels/native-verification.json`.

`gbc-map-copies` separately exports20 authored single-copy contexts and the
complete53-step level2 sequence. Its default380-file output includes42 previews,
initial/resulting visual and collision maps, complete WRAM projections, ordered
map reads/writes and bank selections, returned registers, and190 original source
ranges with task/trigger/artwork ownership. Optional `--context 0..20` selects
one context. Initial state is an explicit map projection with unrelated bytes
zeroed; trigger satisfaction, scheduling, redraw/camera service and live
composition remain outside this export.

All copy and rendering checks passed in the52-case map/timer integration run.
Actual default and selected0/20 exports match127 unchanged original copy calls,
1,010,900 instructions and46 PNGs (**86,335,488 pixels**). The26 protected
cartridge, binary/dependency and verification inputs remained unchanged. See
[map-copy export evidence](../../tools/research/gbc/THPS3-MAP-COPY-EXPORT.md) and
`TestOutput/gbc-map-copies-cli-01/verification.json`.

The earlier Windows Levels route check passed direct-cartridge, folder and
synthetic-archive discovery for all three games. It verified artwork for all 21
2D rows and the THPS3 collision diagnostic. PNG export used native resolution
and protected the cartridge or enclosing archive and adjacent inputs.

Across the three discovery routes, all **90 actual PNGs / 204,853,248 pixels**
match independent source references. Reports are `ui-level-route-verification.json`
and `png-level-verification.json` under
`TestOutput/gbc-integration/windows-thps{1,2,3}-levels`. The
[reproducible Windows harness](../../tools/research/gbc/windows-level-route-oracle/README.md)
invokes real app operations without opening a visible window; this is not visual
UI automation. The Windows build passes with eight existing warnings and no errors.

### THPS3 tile states

The THPS3 cartridge contains 18 tile states for Rio, Foundry, Canada, Airport
and Suburbia. Each replaces the tiles the game selects for VRAM bank 0 at
`9000`, using the initial map and its palette. Canada’s second state, for
example, changes 222 pixels without changing its collision map. The
[tile-state reader](../../src/NeversoftMultitool/Core/Formats/Gbc/GbcThps3TileStates.cs)
identifies the exact source bytes for each state.

Select a **Tile state** in the Levels map-state picker, or export one full
background PNG with the same zero-based indices used by the source catalog.

```text
NeversoftMultitool gbc-levels game.gbc --level 2 --tile-state 1 --output exports
```

This writes `level_02_tiles_01.png`. These are individual visual states of the
initial map. The original task timing and tile changes during play remain open.

## Collision queries

THPS1's terrain Core retains all five 512-word classification tables and
reproduces the original current-ring and authored-world lookup paths. All
7,519 original-code cases pass; retained level snapshots supply inputs but
do not constitute observed terrain-helper calls. THPS2's three group-0 grids
retain all 49,152 words and the native reversed-row/low-byte wrapping rule.
All 49,536 source queries and 720 captured calls match, with the latter from
an explicitly logged stage-selector intervention. The nine new terrain facts
passed in the clean 25-fact integration run. See
[THPS1 terrain](../../tools/research/gbc/THPS1-COLLISION.md) and
[THPS2 grids](../../tools/research/gbc/THPS2-TERRAIN-GRID.md).

`gbc-terrain` exports all five THPS1 class/map owners and all seven THPS2
grid/profile owners, or one global level with `--level`. Source files retain
the original selector chains, raw word order and separate boundary evidence.
THPS2's height profiles contain 13,008 words; following counted records bound
them, independently of camera limits. The height Core preserves native
bit-15 aliases only when the computed read remains inside the owned prefix.
Its four facts cover every word and 52 original edge/wrapper cases.

```powershell
NeversoftMultitool gbc-terrain path/to/thps1.gbc -o TestOutput/thps1-terrain
NeversoftMultitool gbc-terrain path/to/thps2.gbc --level 2 -o TestOutput/thps2-terrain-stage2
```

The default catalogs contain 64,720 unique word values across both games.
THPS2 additionally retains 100 segment-list bindings, 92 unique counted lists,
258 pair/triple records and the separately bounded 543-record path. Explicit
Core queries preserve first-match order, wrapped arithmetic and eight shared
list aliases. All 5,435 original-instruction cases pass; no native segment
helper boundary has been observed. Selecting a grid stage excludes segment
metadata, and the path is included only for global stage 4 or a full export.

Six actual full/selected exports independently match **2,561 files /
3,579,418 bytes**, including 87,496 grid/profile values, 150 segment bindings,
377 counted records and 1,086 path records across overlapping selected exports.
Original ROM, CLI and reference hashes/mtime remained unchanged. All eight
terrain CLI cases and four segment Core facts passed in the latest integration
run. The actual report is
`TestOutput/gbc-integration/terrain-cli-segments-01/verification.json`. See
[terrain export](../../tools/research/gbc/THPS12-TERRAIN-EXPORT.md) and
[height-profile ownership](../../tools/research/gbc/THPS2-HEIGHT-PROFILES.md),
plus [counted records and path](../../tools/research/gbc/THPS2-SEGMENTS.md).

```powershell
NeversoftMultitool gbc-collision path/to/thps3.gbc --level 1 --x 128 --y 128 --output TestOutput/collision.json
NeversoftMultitool gbc-collision path/to/thps3.gbc --vertical --level 1 --x 1912 --y 728 --height-reduction 32 --max-steps 512 --output TestOutput/vertical-collision.json
```

The command records the native map query, active-plane classification and an
applicable reconstructed anchor, with the exact source cell and explicit input
state. Coordinates are the map coordinates accepted by the query routine; caller
adjustments from actor coordinates are separate. Optional height reduction,
active plane and sticky classifier flags are preserved in the output.

The portable column helper separately reproduces native mask returns. Classes
that bypass that helper in the game are not treated as ordinary occupied masks.
Thirty exported cases match retained native query/classifier/anchor captures,
including plane mismatch, special markers and both ends of all six anchor
families. See [collision evidence](../../tools/research/gbc/THPS3-COLLISION.md)
and `TestOutput/gbc-thps3/collision/production-export-verification.json`.
With `--vertical`, coordinates are world coordinates for original routine 6619.
The search clears its native sticky flags, subtracts 64 from x/y, aligns y to
eight pixels, and retains each lookup and mask result. Its early larger-class
return keeps local coordinates; normal resolution restores the world Y offset.
The lookup/mask limit defaults to 512 and can be set from 1 to 4,096. Exceeding
it publishes no result. `--flag-*` arguments apply only to direct queries.

All eleven collision-command tests passed. Twenty-four actual vertical exports
matched 32,364 original instructions, 162 lookups, six masks and applicable
anchors: 464,327 JSON bytes, with source ROM and CLI hashes/mtime unchanged.
The independent report is
`TestOutput/gbc-integration/thps3-vertical-collision-01-validation.json`;
the repeatable runner is `validate_thps3_vertical_export.py`. Downstream
movement, dynamic maps and object physics remain open.

Add `--span-position` to a vertical search to inspect original routine 58F2 at
the supplied world point. A larger-class result supplies its reconstructed
anchor; other results report `noLargerClassAnchor`. The calculation preserves
the source's 16-bit arithmetic, sign/axis handling, complete 128x128 ROM table
and span multiplication. It does not advance actor movement. Ten actual
exports match 4,785 original instructions and retain the source/executable
identity in `thps3-span-position-01-validation.json`. See
[span-position evidence](../../tools/research/gbc/THPS3-SPAN-POSITION.md).

## Audio state evidence

```powershell
NeversoftMultitool gbc-audio-events path/to/game.gbc --music 1 --effect 2 --steps 120 --output TestOutput/gbc-audio-events
```

For THPS1/2, the command exports initial, requested and final 288-byte driver states,
selection/source provenance and ordered register events for a bounded sequence
of explicit VBlank enqueue/drain steps. It applies the native effect request
gate. Events are untimed; this command does not produce PCM or simulate an APU.
All five outputs are prepared within 65,536-event and 32 MiB limits before
publication, with source and destination checks.

Actual exports for music 1, effect 2 and 120 steps match independent execution
of the original initialization and request routines, including the native
effect gate: THPS1 **275 writes / 120,725 instructions**, THPS2 **448 writes /
130,635 instructions**. All initial, requested and final state bytes, per-step
state hashes and ordered register events match. These checks use actual native
requests rather than the seeded accepted requests in the broader fixtures.
See `validate_audio_events_export.py` and
`TestOutput/gbc-integration/thps1-audio-events-native-validation.json` plus the
corresponding THPS2 report.

THPS1/2's bounded source instruction runner matches BizHawk completed-drain
captures: THPS1 **545 drains / 1,531 ordered APU writes**, THPS2 **521 drains /
1,398 writes**, all 288 driver-state bytes per drain, zero differences. Each
run injects a logged source-equivalent music request and a pending effect request
that explicitly bypasses priority/repeat gating. Effect overlap and native music
restoration are observed in both games. Write values are CPU A sampled immediately
before exact, verified LDH instructions, with actual ROM bank fingerprints.
The portable `GbcThps12AudioSequencer` now also matches every retained pair and
ordered write. It preserves all 288 native bytes, explicit cold versus native
reinitialization, deferred music-bank selection, pending phase order and bounded
command execution with rollback. Events have order and source context, without
sample timestamps. Reports:
`TestOutput/gbc-bizhawk/thps1-audio-state-01/source-instruction-comparison.json`
and the corresponding `thps2-audio-state-01` report.

The first THPS1 restoration event is observed at frame 249 outside the retained
before/after pairs; the THPS2 restoration is inside compared drain 210. A second
THPS1 capture records restoration in a call that crosses a frame boundary,
entering with zero pending counters before an interrupt enqueues work. It is
explicitly excluded from ordinary drain replay. These cases leave interrupt
interleaving and cycle timing open.

Separate instruction-derived fixtures exercise all 91 logical music/effect
selections for 120 explicit enqueue/drain steps each: **10,920 steps**, with
exact driver-state and ordered-write hashes. This broader source oracle is
distinct from BizHawk capture. Reproduce the fixtures using
`build_audio_drain_golden.py` and `build_audio_sequence_golden.py`; the portable
implementation passes both, plus initialization, selector, phase, bounds,
cancellation and snapshot-isolation checks. PCM synthesis remains unimplemented.

THPS3 uses its separate bank3F sequencer and complete111-byte native state.
`--steps` invokes original4006 once per update; the legacy `--vblanks` spelling
is an alias and supplies no timing claim. Primary slots are0..6 and effects0..31;
primary0 initializes the driver rather than stopping it. The original secondary
priority gate determines acceptance. The export preserves initial/requested/final
states, every per-update state and ordered register write, all seven primary
descriptors and32 effects, with immutable ROM-read ranges explicitly separated
from exclusive asset extents.

The actual music1/effect2/120-update export independently matches all five files
and483,348 bytes:123 original calls,1,636 register writes and50,140 instructions.
Report: `TestOutput/gbc-integration/thps3-audio-events-01-source-validation.json`.
Bank3D now has a separate Core sequencer for primary0..31, secondary0..7/31,
timer initialization and explicit updates, with all111 native bytes and current
NR51/IE supplied by the caller. Results preserve ordered hardware writes,
DI/EI actions and stream priority decisions. A checked bridge merges explicitly
serviced eight-byte wave state while preserving the other103 bytes and
rejecting stale borrowed snapshots. It supplies no cold default or implicit
clock; the command above continues to use bank3F.

The bank3D implementation matches4,093 retained original-code calls,493 source
edge cases and246 complete native sequence pairs. Its stream bridge matches
1,010 uninterrupted native timer pairs;14 interrupted timer parents remain
explicit exclusions with nested observations preserved. All26 focused bank3D,
bank3F and audio catalog/wave facts passed without skips in5.256s after a clean
build. See [bank3D evidence](../../tools/research/gbc/THPS3-SEQUENCES-3D.md).
Additional bank3D research closes 51 primary channel graphs, the secondary
graph and 98 parameter graphs. All648 source graph boundaries match the
independent full-state model; these cases have not yet joined the portable
C# golden. The separate [wrapper evidence](../../tools/research/gbc/THPS3-AUDIO-WRAPPER.md)
checks2,522 source cases and737 native wrapper scopes, including the bank3F
to bank3D handoff. The Restore-based `GbcThps3AudioProgram` now implements
logical selectors, queue operations and both driver profiles; all nine focused
facts passed after a build with zero warnings/errors. The additional startup
path now emits the cartridge-control write at bank3D:4541 separately from
register writes, sharing their ordinals and cumulative bounds. Its `DEC [0000]`
reads immutable ROM byte E1 and emits E0 without modifying ROM. The native
callback observes the write address; E0 is derived from the original instruction
and read byte because that callback supplies no value.

Startup scopes preserve captured entry hardware separately from hardware read
inputs. Two scopes enter with IF=E1 but observe E0 at the actual read; callers
supply E0 explicitly for source-state/write parity. This does not model the
intervening interrupt. All five startup facts and seven audio CLI cases pass
after a clean build. Interrupt timing and APU/PCM output remain open.

The separate `gbc-audio-program` command exposes that restored-state wrapper.
Its operation JSON supplies NR51, interrupt-enable and interrupt-flags bytes
for every explicit request, queue drain or driver change. It exports eleven
artifacts with full state, source tables, nested driver calls, ordered writes
and untimed interrupt actions; it does not supply a cold state or playback clock.

```powershell
NeversoftMultitool gbc-audio-program path/to/thps3.gbc --state state154.bin --mapped-bank 0x3D --operations operations.json -o TestOutput/audio-program
```

Four earlier startup exports independently match 150 explicit operations,
1,687 bus writes and 47,149 original instructions, including all ten DI/EI
actions. They cover startup reverse switching, a continuous startup/stream
program and both prior warmed-driver inputs. The new exports retain three
cartridge-control effects in their separate collections. Invalid pointer0001,
ordinal overflow, late dispatch, cumulative write-limit and source-alias cases
publish no partial output. Report:
`TestOutput/gbc-audio-startup-cli-01/actual-cli-validation.json`.
The earlier pre-startup report remains under `gbc-audio-program-cli-01`.
The [wrapper documentation](../../tools/research/gbc/THPS3-AUDIO-WRAPPER.md)
contains the operation schema and source/native evidence distinctions.

The wrapper now also supports an explicit `timer` operation. Callers provide
the literal FF8B bank shadow and every STAT read, separately from the restored
program's actual bank mapping. The operation preserves all27/28 bus writes,
including mapper effects, and consumes both polling loops exactly. Disabled
and exhausted paths preserve fields the original routine does not read.
Interrupt enable actions and the boundary before RETI remain untimed.

The full timer API matches1,413 uninterrupted captured scopes,13,178 writes
and21,216 STAT reads, with additional source cases for distinct bank mappings
and rejected inputs. The retained native bank field observes FF8B; treating it
as actual entry mapping is declared explicitly. Actual CLI validation passes
ten exports and seven rejections:159 operations,1832 bus writes,48,417 original
instructions,16 DI/EI actions and322 exact STAT reads. All52 focused map/timer
integration checks pass. See [timer evidence](../../tools/research/gbc/THPS3-AUDIO-TIMER.md)
and `TestOutput/gbc-audio-timer-cli-01/actual-cli-validation.json`. A playback
clock, interrupt scheduling and APU/PCM generation remain open.

## THPS3 packed wave resources

```powershell
NeversoftMultitool gbc-audio-streams path/to/thps3.gbc --output TestOutput/thps3-audio-streams
```

The command exports both audio-driver catalogs, 43 game selectors and eight
packed wave resources, with exact source ranges, memory-order 4-bit values and
untimed setup/timer traces. Optional `--stream 0..7` selects one resource.
Each trace records its explicit initial state, priority request gate, NR51 value,
interrupted ROM bank and streaming-mode input. These artifacts do not establish
sample timing or produce PCM.

Add `--audition-wav` to also save `wave-memory-audition.wav` for each selected
resource. The mono WAV contains every stored 4-bit value, high nibble first,
at the nominal 8,192 samples per second. It maps each value `n` to
`n × 4369 − 32768` and keeps the final block, even when its values are zero or
all ones. The audition duration follows the stored sample count. Actual game
playback depends on retriggering, interrupt timing, routing, and DAC behavior.
The focused command check compared all 46,784 exported PCM samples with the
original ROM descriptors and bytes.

`audio "<THPS3 cartridge>.gbc" --entry 6 -o "<directory>"` saves the selected
wave by itself. Omit `--entry` to export all eight. The command also accepts a
ZIP containing exactly one GBC cartridge. In the Audio tab, expand the
cartridge to preview the eight waves individually. Convert the cartridge to
export a folder of WAVs. The desktop browsing and playback checks are pending.

All **47 actual files / 8,809,542 bytes** pass independent validation against
the ROM and original request/timer instructions: **1,462 blocks / 33,674 ordered
APU writes / 176,165 instructions**, including all source, state and executing
bank/address metadata. A separate BizHawk capture matches one complete
253-block stream and 5,825 writes. See
[THPS3 audio evidence](../../tools/research/gbc/THPS3-AUDIO.md) and
`TestOutput/gbc-integration/thps3-audio-streams-sequence-policy-native-validation.json`.
Bank3D sequence and queue/mode operations are available in Core as described
above. Startup cartridge control, interrupt timing, APU behavior and runtime PCM remain open. The
bank3F event export is described above.

Hardware references: [tile data](https://github.com/gbdev/pandocs/blob/master/src/Tile_Data.md),
[tilemaps](https://github.com/gbdev/pandocs/blob/master/src/Tile_Maps.md),
[OAM](https://github.com/gbdev/pandocs/blob/master/src/OAM.md), and
[palettes](https://github.com/gbdev/pandocs/blob/master/src/Palettes.md).
Per-game source analysis and exact disassembly locations are retained under
`tools/research/gbc`; generated evidence is under `TestOutput/gbc-*`.
