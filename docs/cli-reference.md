# Command-line reference

Generated from the help of NeversoftMultitool _   _                                               __   _     
 | \ | |   ___  __   __   ___   _ __   ___    ___    / _| | |_   
 |  \| |  / _ \ \ \ / /  / _ \ | '__| / __|  / _ \  | |_  | __|  
 | |\  | |  __/  \ V /  |  __/ | |    \__ \ | (_) | |  _| | |_   
 |_| \_|  \___|   \_/    \___| |_|    |___/  \___/  |_|    \__|  
                                                                 
  __  __           _   _     _   _                     _ 
 |  \/  |  _   _  | | | |_  (_) | |_    ___     ___   | |
 | |\/| | | | | | | | | __| | | | __|  / _ \   / _ \  | |
 | |  | | | |_| | | | | |_  | | | |_  | (_) | | (_) | | |
 |_|  |_|  \__,_| |_|  \__| |_|  \__|  \___/   \___/  |_|
                                                         
Neversoft Game Data Extraction Utilities - CLI Mode

2.0.0-alpha.2. Every command takes `--help` for its options.

The Windows app opens its window when started without arguments; the command-line build (NeversoftMultitool-CLI) runs every command on Windows and Linux.

```
NeversoftMultitool [command] [options]
```

## Commands

| Command | Arguments | Description |
| --- | --- | --- |
| `psx` | `<input>` | Extract textures from PSX model files |
| `rle` | `<input>` | Convert Neversoft and standard bitmap files to PNG |
| `archive` | `<input>` | Extract supported archives, ROM asset tables, and disc images |
| [`cas`](#cas) | `<input>` | Inspect PS2/Xbox CAS polygon-removal metadata as JSON (does not alter geometry) |
| `wgt` | `<input>` | Inspect compiled PS2 WGT v1/v2 or Xbox WGT v1 mesh-scaling metadata as JSON (does not alter geometry) |
| `pvr` | `<input>` | Convert Dreamcast PVR texture files to PNG |
| `image` | `<input>` | Export standard images, particle textures, Tony Hawk GBC images, DS textures, or THPS4 J2ME sprites as PNG |
| `j2me-images` | `<input>` | Extract P8/PG packed indexed image banks as PNG and metadata |
| `zodiac-lvc` | `<input>` | Decompress Zodiac THPS4 LVC resources to binary files |
| `zodiac-model` | `<input>` | Export Zodiac THPS4 models and morph animation clips to GLB |
| `zodiac-scene` | `<input>` | Render Zodiac THPS4 baked scene art to PNG with source metadata |
| `zodiac-native` | `<input>` | Export verified Zodiac collision/rail data and occlusion masks from its PRC |
| `zodiac-actor-scene` | `<input> <archive>` | Export authored Zodiac rider placement, native mask decisions and 64px texture previews |
| `zodiac-animation` | `<input> <archive>` | Export native Zodiac animation update states and their distinct static pose GLBs |
| `zodiac-pedestrians` | `<input> <archive>` | Export Zodiac pedestrian sprites, source clips and authored placements |
| `zodiac-fonts` | `<input> <archive>` | Export Zodiac bitmap fonts and icons with source character maps and native advances |
| `gbc-bitmaps` | `<input>` | Export source-proven GBC bitmap backgrounds as PNG with native graphics and metadata |
| `gbc-sprites` | `<input>` | Export authored GBC sprite PNGs, original anchors and native source records |
| `gbc-programs` | `<input>` | List THPS1 GBC object programs or THPS2 GBC short frame programs |
| `gbc-generic-sprites` | `<input>` | Export source-bound THPS1/2 generic sprites, palette variants and original owners |
| `gbc-sprite-animation` | `<input>` | Export untimed THPS3 sprite updates and source PNGs on a fixed canvas |
| `gbc-sprite-oam` | `<input>` | Export one explicit THPS1/THPS2 OAM call and physical-memory sprite planes |
| `gbc-text` | `<input>` | Export THPS3 source fonts and optionally compose its original two-line text sprite |
| `gbc-levels` | `<input>` | Export GBC level backgrounds, native sources and available collision diagnostics |
| `gbc-map-copies` | `<input>` | Export THPS3 map-copy sources, resulting maps and isolated background previews |
| `gbc-audio-events` | `<input>` | Inspect THPS1/2/3 GBC audio selections, untimed register events and native driver state |
| `gbc-audio-program` | `<input>` | Export explicit restored THPS3 audio requests, queue drains, driver changes and timer services |
| `gbc-audio-streams` | `<input>` | Inspect THPS3 GBC audio selectors, packed wave resources and untimed timer writes |
| `gbc-collision` | `<input>` | Inspect THPS3 GBC collision queries or vertical searches with source metadata and span anchors |
| `gbc-terrain` | `<input>` | Export THPS1/THPS2 terrain words, coordinate records and exact cartridge sources |
| `thug-sprites` | `<input>` | Decode THUG/Level Pack J2ME Screen sprites and animation programs |
| `thug-scene` | `<input>` | Export THUG/Level Pack J2ME Screen authored level layers and object placements |
| `thps4-j2me-sprites` | `<input>` | Export THPS4 J2ME BOX/SEQ sprites and ordered animation frames |
| `thps4-j2me-scene` | `<input>` | Export THPS4 J2ME authored scenes and inspect normal rider poses |
| `thug-gamemidlet` | `<input>` | Export THUG GameMIDlet embedded images and directional skater animation |
| `thug-gamemidlet-scene` | `<input>` | Export THUG GameMIDlet authored placements, background segments and draw adjacency |
| `p8-scene` | `<input>` | Export Project 8 J2ME authored level layers, logical sprites and placement/path metadata |
| `pg-scene` | `<input>` | Export Proving Ground J2ME authored scenes and original placement/image data |
| `pg-body` | `<input>` | Export Proving Ground J2ME rider sprites, packed poses and authored clips |
| `pg-pose-render` | `<input>` | Assemble a selected Proving Ground clip phase from original body cells |
| `pg-animation` | `<input>` | Export a selected Proving Ground authored action timeline and timed sprites |
| `p8-sprites` | `<input>` | Export Project 8 J2ME body-part sprite cells and their native rotation anchors |
| `p8-poses` | `<input>` | Export Project 8 joint codes, clips and authored path timing/motion |
| `p8-pose-render` | `<input>` | Assemble a selected Project 8 clip phase from its original body cells |
| `p8-animation` | `<input>` | Export a selected Project 8 authored path-segment timeline and timed sprites |
| `rider-clip` | `<input>` | Export one original J2ME rider clip as timed PNG frames in a ZIP |
| `thaw-graph` | `<input>` | Export supported THAW J2ME graphs and retain explicit unresolved-member reports |
| `thaw-scene` | `<input>` | Export THAW authored containers and sprite frame crops with exact draw metadata |
| `thaw-animation` | `<input>` | Export THAW millisecond animation tables and isolated seven-track skater poses |
| `mascot-model` | `<input>` | Export Mascot Capsule MBAC models or explicit MTRA poses in source model coordinates |
| `dhj-scene` | `<input>` | Export all authored Downhill Jam track placements at source frame zero |
| `dhj-animation` | `<input>` | Export Downhill Jam source-tick animation history and selected poses |
| `ngctex` | `<input>` | Extract textures from GameCube TEX/IMG/STEX files to PNG |
| `n64tex` | `<input>` | Convert carved N64 texture records and their stored mip levels to PNG |
| `n64-audio-inspect` | `<input>` | Inspect a paired N64 Sound Tools PTR/WBK bank as JSON (no audio decode) |
| `n64-audio-fx-inspect` | `<input>` | Inspect N64 Sound Tools BFX initial events and initial-wave-to-PTR bindings as JSON |
| `n64-audio-runtime-inspect` | `<input>` | Inspect the ROM-global Sound Tools mixer/output profile as JSON (not a per-wave or cue rate) |
| `n64-sfx-inspect` | `<input>` | Inspect strict raw N64 SFX cue tables as JSON (exact compiled THPS2/THPS3/Spider-Man alias targets and state choices where proven; no playback) |
| `n64-audio-decode` | `<input>` | Decode a stored N64 Sound Tools wave, or render an audited-ROM BFX effect/fixed cue reference with source-derived controls |
| `ddm` | `<input>` | Convert DDM mesh files to glTF (.glb) or Blender (.blend) |
| `audio` | `<input>` | Convert Neversoft, THPS4 PC DEE/SMO, PSP PMF, late PS3/X360, THAW XMA/FSB3, handheld (including Wii DSP), MIDI, SMAF, WAV, and WMA audio files to WAV. Accepts THPS3 GBC waveforms from a .gbc or a ZIP with one cartridge. |
| `midi-render` | `<input>` | Render MIDI events and complete instrument releases to WAV using a selected SoundFont |
| `smaf-render` | `<input>` | Render SMAF voices and timed controls using the portable FM audition model |
| [`qbkey`](#qbkey) |  | QBKey hash utilities |
| `trg` | `<input>` | Parse TRG level trigger/script files to JSON |
| `sfd` | `<input>` | Convert video files to MP4 (SFD/BIK via ffmpeg, PSS with ADS audio extraction) |
| `vid` | `<input>` | Convert THAW GameCube VID1 video files to MP4 or decoded PNG frames |
| `str` | `<input>` | Convert PS1 STR (MDEC) video files to MP4 |
| [`mesh`](#mesh) | `<input>` | Inspect meshes or export supported files to glTF (.glb) or Blender (.blend) |
| `mesh-render` | `<input>` | Render a supported original model, level or named roster skater to PNG with no GLB intermediate. THAW PS2 WorldZones and THPS3 PS2 Foundry terrain support software capture on Windows and Linux. Other native captures are Windows only. |
| `generate-actor-thumbnails` | `<install>` | Export skater and character portraits as PNGs. A single model file gives its browser tile. Game Boy Color artwork, Project 8 PSP select icons and the Project 8 and Proving Ground J2ME riders work on every build. 3D portraits use the Windows Models gallery renderer. |
| `create-skater` | `<build>` | Assemble created skaters the way the game does: the chosen parts, their colours and replaced textures, the faces that clothes hide, and the body shape. THPS2 gives PlayStation model files (.psx with a .psh part header), which the mesh command converts. Underground, Underground 2 and American Wasteland give glTF models with the game's standing animation. |
| `build-park` | `<build>` | Build park-editor parks the way the retail editor builds a park to be played: the pieces turned and placed, the floor it generates around them, and the theme's surroundings. PlayStation parks (THPS2, THPS3, THPS4) become PlayStation model files (.psx) for the mesh command; PlayStation 2 parks (Underground, Underground 2, American Wasteland) become levels with sky and drawn rails (.glb). |
| `records` | `<source>` | Write the records the Data screen decodes from a game folder or archive: the Overview's decoded-record counts and the record tree, each record with its sections and fields (levels, skaters, tricks, cheats, gaps, game text, Create-A-Skater parts and pre-made skaters). |
| `savegame` | `<file>` | Read a PlayStation 2 save from THPS4, Underground, Underground 2, American Wasteland or Proving Ground, or one of the ready-made parks on those games' discs: the game and the kind of save, its fields, and what it holds of a park, a graphic, a skater and the game's goals. |
| `psx-mesh` | `<input>` | Convert PSX model files to glTF (.glb) or Blender (.blend) |
| `ngage-scene` | `<input>` | Export N-Gage authored scenes with explicit startup-bank state |
| `psx-mesh-dump` | `<input>` | Dump PSX mesh parse diagnostics to JSON |
| `psxanim` | `<input>` | Probe a PS1 character .psx file for animation data (research diagnostic) |
| `psx-anim-export` | `<input>` | Export a PS1 character .psx as an animated .glb (one or all embedded animations) |
| `psx-anim-trace` | `<input>` | Trace PSX animation bone transforms against exporter and optional GLB output |
| `psx-anim-survey` | `<input>` | Survey PSX files across a corpus, grouping by version + animation-table layout |
| `ps2tex` | `<input>` | Extract textures from PS2 TEX/IMG files to PNG |
| `rwdff` | `<input>` | Convert RenderWare DFF mesh files (.SKN) to glTF (.glb) or Blender (.blend) |
| `rwbsp` | `<input>` | Convert RenderWare BSP level files to glTF (.glb) or Blender (.blend) |
| `col` | `<input>` | Convert collision (.col) files to glTF (.glb) or Blender (.blend) |
| `ngccol` | `<input>` | Inspect GameCube collision (.col.ngc) structure as JSON (no vertex positions exist to convert) |
| `xbxtex` | `<input>` | Extract textures from Xbox/PC TEX/IMG files to PNG |
| `unpack` | `<input>` | Recursively extract all archives in-place (WAD/PRE/PRX/PRD/PRF/PKR/DDX/BON/PAK) |
| `chk-rename` | `<input>` | Rename Project 8 PS3's hash-named *.CHK files in-place to their proven names |
| [`qb`](#qb) | `<input>` | Decompile QB compiled script files to source text (.q) |
| `glb-render` | `<input>` | Render .glb files to .png images |
| `glb-gif` | `<input>` | Render animated .glb files to .gif images |
| `gsdump` | `<input>` | Audit raw PCSX2 GS dumps with a pure C# GIF/GS parser and renderer |
| `ska` | `<input>` | Parse SKA animation files and optionally export to glTF or Blender |
| `thps2x-anim` | `<input>` | Inspect THPS2X frontend UI .ANIM timelines as JSON (not skeletal animation) |
| `fnt` | `<input>` | Convert Neversoft bitmap fonts (.fnt, .fnt.ps2, .fnt.psp) to a PNG glyph atlas plus metrics JSON |
| `gba-audio` | `<input>` | Extract GAX Sound Engine samples from a GBA ROM to WAV |
| `gba-image` | `<input>` | Extract full-screen BIOS-LZ77 images from a GBA ROM to PNG |
| `gba-music` | `<input>` | Render GAX Sound Engine songs from a GBA ROM to WAV |
| `gba-level` | `<input>` | Reconstruct isometric level PNGs or export Downhill Jam polygon courses to GLB |
| `gba-dhj-level` | `<input>` | Export Downhill Jam GBA polygon courses and collision to GLB |
| `gba-dhj-model` | `<input>` | Export Downhill Jam GBA's pose-assembled 3D rider meshes to GLB |
| `gba-level-entities` | `<input>` | Inspect THPS2 GBA's per-level entity tables (structure only, not decoded) |
| `nds-texture` | `<input>` | Decode Nintendo DS (Vicarious Visions) textures to PNG |
| `nds-mesh` | `<input>` | Convert Nintendo DS (Vicarious Visions) models to glTF |
| `capabilities` |  | Report JSON for registered executable operations and declared requirements; not a complete codec catalog or current-machine availability. |

## cas

Inspect PS2/Xbox CAS polygon-removal metadata as JSON (does not alter geometry)

| Command | Arguments | Description |
| --- | --- | --- |
| `cas profiles` | `<roster>` | List skaters and inspect their original appearance selections in THPS3 PS2 or THUG2 Windows/Xbox |

## qbkey

QBKey hash utilities

| Command | Arguments | Description |
| --- | --- | --- |
| `qbkey cross-ref` | `<ddm-dir> <psx-dir>` | Cross-reference DDM plaintext names against PSX hashes |
| `qbkey import` | `<names-file>` | Import candidate names from C pipeline output and check against PSX hashes |

## mesh

Inspect meshes or export supported files to glTF (.glb) or Blender (.blend)

| Command | Arguments | Description |
| --- | --- | --- |
| `mesh info` | `<input>` | Inspect original model geometry, textures and export support |
| `mesh formats` |  | List registered model inspection formats and output writers |
| `mesh dump` | `<input>` | Write the source model document to standard output as JSON |
| `mesh skater` | `<roster> <id>` | List skaters from the game or export a skater with the original outfit |
| `mesh level` | `<install> <park>` | List or export parks from THPS3, THPS4, THUG or THUG2 for PlayStation 2, THPS4 or THUG2 for Windows, THUG2 for Xbox, Project 8 or Proving Ground for Xbox 360 and PS3, THUG2 Remix or Project 8 for PSP, American Sk8land, Downhill Jam or Proving Ground for DS, Downhill Jam for Wii or J2ME, THPS1 for N-Gage, or the US PlayStation releases of THPS1 through THPS4 |
| `mesh shadow-packet` | `<input>` | Inspect the original VIF batches in a PS2-layout shadow resource |

## qb

Decompile QB compiled script files to source text (.q)

| Command | Arguments | Description |
| --- | --- | --- |
| `qb prefixes` | `<input>` | Export the original node selections stored in a PFX lookup table |
| `qb ghost` | `<input>` | Inspect the saved metadata, appearance and replay of a Downhill Jam Wii ghost |
| `qb rails` | `<input>` | Inspect a Neversoft RNB rail-node table |
| `qb nav` | `<input>` | Export the stored triangle mesh and spatial ranges of a Neversoft NAV file |
