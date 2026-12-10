# Neversoft file-format references

A growing collection of format specifications for the Neversoft-engine assets
this project parses. Each doc aims to be a freestanding reference: what the
bytes mean, how the runtime engine consumes them, and what in our parser is
verified vs. still speculative.

The bar for adding a format here is higher than for the `CLAUDE.md` index
entry — docs in this directory should cite **binary evidence** (either the
original engine decompilation or a data-set cross-reference), so that a reader
who is not already familiar with the format can trust them.

## Format docs

| Format | Games | Role | Status |
|---|---|---|---|
| [Game Boy Color support](gbc-support.md) | THPS1, THPS2, THPS3 GBC | Cartridge corpus, native graphics and asset research | 101 bitmap layers, 9,050 sprite frames and 21 initial backgrounds wired; THPS3 collision queries and packed wave traces, all three titles' untimed audio events verified; broader asset support in progress |
| [Mobile support and decoder roadmap](mobile-support.md) | Tony Hawk mobile title families through Proving Ground | JAR, J2ME resources, JAMDAT, N-Gage DTRZ, Zodiac DAT | Imported official assets exported and independently verified; source and rendering limits documented |
| [Mobile asset parity tracker](mobile-parity.md) | All in-scope mobile families | Scenes, placement, meshes/sprites, animation, audio, video | Verified supplied-corpus coverage and explicit fidelity policies |
| [Native mobile video audit](mobile-native-video.md) | N-Gage THPS, Zodiac THPS4 | Carrier inventories, static images, authored replays | No prerecorded video in supplied carriers; replay loader paths identified |
| [Nokia OTA tones](mobile-nokia-ota.md) | Underground, Level Pack, Project 8, Proving Ground (J2ME) | Basic-song commands, embedded effects, PCM synthesis | Sixteen distinct tones at 79 locations; exact rational timing and portable waveform preview |
| [Mobile MIDI files](mobile-midi.md) | Underground through Proving Ground (J2ME) | Musical events, timelines and SoundFont synthesis | All 51 streams / 954 locations verified; 52,626,584 reference PCM frames with explicit instrument substitutions |
| [SMAF scores](mobile-smaf.md) | Proving Ground (J2ME) | Full voices, event scheduling and portable FM synthesis | All five scores / 5,063,058 PCM frames independently verified; Audio tab and CLI integrated |
| [Project 8 Java scenes](mobile-p8-scenes.md) | Project 8 (J2ME) | Backdrops, layers, logical images, paths and placements | All 88 packages / 440 authored levels verified, including individual-image lists and cached slope tiles |
| [Remaining Project 8 layouts](mobile-p8-remaining-layouts.md) | Project 8 (J2ME) | Reduced tables, individual images and procedural slope caches | Source schemas and independent cache pixel references |
| [Project 8 body cells](mobile-p8-body-cells.md) | Project 8 (J2ME) | Body-part atlases, crops and native rotation anchors | All 88 packages / 14,120 PNG exports independently verified |
| [Project 8 assembled poses](mobile-p8-pose-rendering.md) | Project 8 (J2ME) | Joint evaluation and ordered sprite composition | 140,096 independent pose selections across all 88 originals |
| [Project 8 path animation](mobile-p8-animation.md) | Project 8 (J2ME) | Explicit native path milliseconds, repetitions and authored positions | All 824,807 reference states and 540 actual timed PNGs across 88 originals verified |
| [Proving Ground scenes](mobile-pg-scenes.md) | Proving Ground (J2ME) | Handset projection, authored layers, placements and terrain caches | All 76 originals / 900 areas; 3,600 independent native views pass with documented triangle-edge coverage |
| [Proving Ground body data](mobile-pg-body.md) | Proving Ground (J2ME) | Sprite atlases/cells, packed poses, clips and component orders | Complete body/ordered-pose comparisons pass across all 76 originals; 228 actual selected poses match |
| [Proving Ground authored actions](mobile-pg-animation.md) | Proving Ground (J2ME) | Native action/clip clocks, motion and timed sprites | All 76 originals verified; 459 actual timed PNGs and complete source metadata match |
| [Mascot Capsule models/actions](mobile-mascot-capsule.md) | Downhill Jam (J2ME) | MBAC vertices/polygons/bones and MTRA action keys | All 256 static models and 56 explicit pose exports verified |
| [Downhill Jam animation](mobile-dhj-animation.md) | Downhill Jam (J2ME) | Native rider/prop tick histories and selected MTRA poses | All 104 actual poses verified; complete resource census finds no prerecorded video |
| [Downhill Jam scenes](mobile-dhj-scenes.md) | Downhill Jam (J2ME) | Authored world placements and camera-centered skies | All ten textured tracks / 1,118 placements independently verified |
| [Mobile media API inventory](mobile-media-inventory.md) | All 197 J2ME packages; N-Gage splashes | Video applicability and audio API evidence | All 3,165 class constant pools audited; sole video API match is a bundled SDK interface |
| [Mobile standard images](mobile-standard-images.md) | J2ME and N-Gage | PNG/BMP previews and PNG export | All 9,291 J2ME images and 289 N-Gage BMPs decoded |
| [Mobile music and effects](mobile-audio.md) | Zodiac, N-Gage, Downhill Jam | KVAG, Ogg Vorbis, AMR, bounded MP3 recovery | Native and FFmpeg outputs match independent PCM references; Zodiac effects use native playback windows |
| [P8/PG packed images](mobile-infospace-images.md) | Project 8, Proving Ground (J2ME) | Packed indexed image records | All 12,427 corpus images decoded; Texture tab and CLI exports validated |
| [Zodiac LVC and GBA reuse](mobile-zodiac-lvc.md) | THPS4 Zodiac | Compression, model banks, textures | All 16 LVC streams decoded; six model payloads match GBA exactly |
| [Zodiac outfits](mobile-zodiac-outfits.md) | THPS4 Zodiac | Face masks, alternate body parts and native texture selection | All 36 outfits / 190 boards and 232 actual exports independently verified |
| [Zodiac scene projection](mobile-zodiac-projection.md) | THPS4 Zodiac | Native origins, integer rail projection and scene-linked SVGs | All 6,417 rail points and eight actual overlays verified; actor placement remains separate |
| [Zodiac actor scenes](mobile-zodiac-actor-scene.md) | THPS4 Zodiac | Authored starts, heading, native pose corners, painter order and occlusion masks | All 75 authored gameplay starts; 79 actual states and 460 PNGs independently verified |
| [Zodiac update clock](mobile-zodiac-animation-clock.md) | THPS4 Zodiac | Signed native animation state and tick remaps | All 205 clips and five clock modes verified; 1,204 actual GLBs and complete clock states match independent references |
| [Zodiac pedestrians](mobile-zodiac-pedestrians.md) | THPS4 Zodiac | People/animal sprites, signed clip clocks and authored placements | All 583 frames, 236 clips and 107 placements verified; 1,645 actual PNGs and 2,374 clock states match |
| [Zodiac fonts and icons](mobile-zodiac-fonts.md) | THPS4 Zodiac | Native compressed glyphs, palettes, character maps and direct-color icons | All 357 glyphs and eighteen icons; 26 actual atlases and complete source metadata independently verified |
| [N-Gage asset compatibility](mobile-ngage-assets.md) | THPS N-Gage | PSX meshes/textures, animation, TRG placement, VAB | Existing-reader reuse measured; unresolved placements documented |
| [N-Gage scene selection](mobile-ngage-scene.md) | THPS N-Gage | Native startup banks, object creation and bounded rails | All 3,922 rails verified; native selection and inactive missing-object evidence |
| [N-Gage raster rules](mobile-ngage-raster.md) | THPS N-Gage | The port's software PS1-GPU: shading, keys, quads, blends | Read from the 2003-10-1 final without running it; opaque level faces drawn by the N-Gage level route |
| [Early J2ME / JAMDAT resources](mobile-jamdat.md) | THPS4, Underground, Level Pack, THAW (J2ME) | Split bundles, sprites, and metadata | THAW exports all 42/41 graphs, six timed level views, 4,173 sprite frames and 1,128 skater poses |
| [THPS4 J2ME sprites](mobile-thps4-j2me.md) | THPS4 (J2ME) | BOX draw bounds, PNG cells, SEQ animation | Seven valid sets decoded; seven inconsistent BOX lengths reported |
| [Later J2ME resources](mobile-later-j2me.md) | Downhill Jam, Project 8, Proving Ground (J2ME) | Resource bundles, language tables, Mascot Capsule files | P8/PG bundle extraction verified across 164 packages; scene/model details tracked separately |
| [N-Gage and Zodiac containers](mobile-ngage-zodiac.md) | THPS (N-Gage), THPS4 (Zodiac) | DTRZ, THSL.dat, and platform payloads | Named archive extraction verified; native asset compatibility under investigation |
| [Native PSP GE model textures](psp-ge-mesh-textures.md) | THUG2 Remix, Project 8 (PSP) | Embedded model/skin images and per-draw materials | Corpus-covered pixel decoding and authored-UV base binding; native material appearance partial |
| [PSP static-level mip images](psp-level-textures.md) | THUG2 Remix, Project 8 (PSP) | Embedded level/sky texture chains | Fixed-tile correction and exact authored images; native LOD/filtering remains separate |
| [PSP ATRAC3+ WAVE audio window](psp-at3-audio.md) | THUG2 Remix, Project 8 (PSP) | Authored PCM interval, duration, and forward-loop coordinates | All 12,122 headers/windows verified; nine real conversions plus exact synthetic sample/loop regressions |
| [THPS4 PS2 packaged collision](thps4-ps2-collision.md) | THPS4 (PS2) | Manifest-owned PRE v2 / COL v8 overlays | Thirteen main owners plus two shells; full topology/alignment gates and explicit editor dictionary scope |
| [GBA Tony Hawk support matrix](gba-tony-hawk-support.md) | THPS2 through Downhill Jam (GBA) | Level art, collision meshes, riders and audio | Mixed: exact decoded coverage and remaining per-title gaps documented |
| [GBA GAX audio](gba-gax-audio.md) | THPS2 through Downhill Jam (GBA) | Sparse PCM sample extraction and sequenced-song rendering | Complete structural coverage across the seven-cart corpus; later generations not yet emulator-byte-compared |
| [THAW worldzone MDL](thaw-worldzone-mdl.md) | THAW (PS2) | Level geometry (streets, buildings) | Incomplete: runtime-side decomp mostly verified, on-disk preamble fields partly speculative |
| [THUG2 PC SND](thug2-pc-snd.md) | THUG2 (Windows) | Continuous 4-bit IMA-family sound effects | Complete: executable-derived and corpus-validated |

## Adding a new format doc

When you start a new format spec, copy the section scaffold from
`thaw-worldzone-mdl.md`:

1. **Summary** — one-paragraph description, games it appears in, source in
   this repo, representative file path for testing.
2. **File identity** — magic/signature/hash, how we distinguish it from
   neighbouring formats.
3. **File layout** — top-down map from file offset 0 to end.
4. **Records** — one table per repeating structure, with offsets, types,
   names, and evidence.
5. **Runtime representation** (if materially different from disk) — what the
   engine does with the bytes at load time.
6. **Open questions** — an honest list of what's still speculation or TODO.
7. **Evidence trail** — links to the decomp artefacts, test data, and code
   that implement or validate the spec.

When you add a new format here, also add a one-line entry to the table above.
