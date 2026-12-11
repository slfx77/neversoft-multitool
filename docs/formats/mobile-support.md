# Mobile extraction and decoder roadmap

The imported official mobile corpus now has verified asset exports through the archive, image, audio and dedicated scene/animation commands. This includes native N-Gage and Zodiac assets, the Java engines' scenes and sprites, authored animation, and applicable audio. The [parity table](mobile-parity.md) records exact coverage, source constraints and rendering policies.

Since 2026-09-21 the corpus holds one build per unmodified package: 135 native J2ME packages (plus the Underground 2 demo carved from a Kyocera KX5 firmware image), one N-Gage package and one Zodiac package. Relabelled copies, re-zips, a fan mod and two damaged JARs are not corpus media. Figures below that count packages (88 Project 8, 76 Proving Ground, eleven American Wasteland, 197 J2ME) were measured over the retired importer's collection; every dropped relabel has game files byte-identical to a kept build, so each format result applies unchanged. VERT and unofficial MeBoy wrappers are excluded; Disney is in project scope but deferred. Underground Level Pack remains distinct from the unavailable Underground 2 J2ME sample.

| Family | Available now | Limits and follow-up |
| --- | --- | --- |
| All native J2ME titles | JAR listing, CRC-checked reading, extraction, shared filesystem access, and PNG/BMP/static GIF Texture-tab previews / image CLI | Resource-specific behavior is listed below |
| Pro Skater 4 J2ME | `thps4-j2me-sprites` exports all 287 visible sprites and 80 sequences directly from the retail JAR; `thps4-j2me-scene` exports both baked backgrounds, normal-rider pose layers and ten constructor draw-slot bindings | Two source clips are empty. Gameplay chooses the sequence and controls its timing |
| Underground / Level Pack | Screen-engine sprites/animation and ten unique scenes/733 placements; GameMIDlet sprites plus all seven scene tables/587 placements/220 background segments per release; `--render` exports verified authored spawn views; OTA and MIDI SoundFont preview/WAV synthesis; `--embedded-audio` preserves class-embedded effects | Menu records; gameplay state is separate from the defined asset views |
| American Wasteland J2ME | `thaw-graph --resolve` closes all 42/41 graphs; `thaw-scene --milliseconds` exports all six levels with native timed prop selection; `thaw-animation` exports authored skater poses and selected time states; MIDI SoundFont synthesis | Companion-aware graph browsing directly inside the JAR and documented scene-state fidelity |
| Downhill Jam J2ME | `dhj-scene` exports all ten textured tracks, 1,118 placements and separate skies; `mascot-model` exports all 256 static models and explicit MTRA source-frame poses with authored normals; `dhj-animation` exports selected rider/prop source-tick histories; AMR/MP3 conversion and MIDI SoundFont synthesis | Native lighting/blending and modified-UTF8 language tables |
| Project 8 / Proving Ground J2ME | Resource bundles and 12,427 packed images with Texture-tab/CLI export; `p8-scene` exports all 440 levels in 88 P8 packages; `p8-sprites` exports 2,267 atlases and 11,853 body cells; `p8-poses` exports typed pose/clip/path resources; `p8-pose-render` composes selected native body poses; `p8-animation` exports authored path-segment timelines; `pg-scene` renders all 900 areas across 76 audited originals; `pg-body` exports typed rider assets; `pg-pose-render` composes selected poses and `pg-animation` exports authored action timelines across all 76 originals; all OTA, MIDI and SMAF streams synthesize to WAV | Gameplay branch/camera state is explicit; terrain edge and audio timbre policies are documented |
| Pro Skater N-Gage | DTRZ: 428 files; `ngage-scene` composes all 22 roots with explicit player/native-mode startup selection; all 3,922 rails, 2,334 PSX textures, 293 standard images, nine fonts/285 glyphs and seven Ogg DAT tracks | Documented native scene fidelity; see [scene audit](mobile-ngage-scene.md) and [asset audit](mobile-ngage-assets.md) |
| Pro Skater 4 Zodiac | THSL: 33 files; all 16 LVCs decoded; six models; `zodiac-animation` exports explicit native update states and selected pose GLBs for all 205 nonempty clips; 36 outfits and 190 board selections; 369 textures; twelve baked scenes; ten songs and 53 effect slots; `zodiac-native` exports nine collision grids, 2,139 projected rails, eight coverage masks and optional scene-linked overlays; `zodiac-actor-scene` exports authored rider placement with native mask choices; `zodiac-pedestrians` exports 583 physical sprites, 236 clips and 107 placement records; `zodiac-fonts` exports five fonts/357 glyphs in five palettes and eighteen icons | Documented native raster policies and explicit gameplay state |

## Confirmed extraction layouts

- JARs use their ZIP central directory. This is separate from the QTex ZIP reader, which deliberately tolerates broken central directories in console/PC texture-source bundles. JAR reads verify member length and CRC; extraction validates paths and all member contents before writing. A package listing alone is not a full integrity check.
- Project 8/Proving Ground have 611 resource bundles across 164 packages, containing 21,026 entries, including 7,569 PNGs, 832 MIDI files and 69 Nokia OTA tones. IDs and type bytes are preserved in names such as `resource_016_type_00.png`; extensions are added only when the payload supports them. OTA naming requires a complete bounded parse, not its type byte or prefix alone. Duplicate resources across variants remain separate. `table.raw` is a routing table, not another bundle; routing value zero can refer to a loose MIDI file.
- American Wasteland has two known bundle layouts, one with 41 members and 251,236 bytes and another with 42 members and 234,507 bytes. Open `game.0` inside the JAR to browse its members. The reader joins the numbered chunks from that directory in order and checks their sizes and CRCs. Standalone and recursive extraction also work.
- N-Gage DTRZ has fixed gzip-like member headers followed by raw DEFLATE with no gzip trailers. All 428 decoded payloads total 16,765,652 bytes. Their directory-order concatenation hashes to `0fe3399a2e0da7cfa82684a90f3ca3e9471fbb54212e610f5b0b7a3cd96689eb` in independent Python and is pinned by the C# corpus test. There is no stored payload CRC to invent or claim verified.
- Zodiac uses a 33-row table with 64-byte installation paths and absolute file ranges. The known virtual installation prefix is removed from exported names. Members remain unchanged; the directory's path-associated token is not a content CRC.

## Using the readers

The archive extractor tab accepts `.jar`, `.raw`, `.0`, `.dz`, and `.dat` inputs with validated matching layouts. The generic `.raw` extension additionally requires the `res.raw` / `resN.raw` naming convention. Generic mobile suffixes are not interpreted as console platform compound extensions.

```text
NeversoftMultitool archive original.jar -o output/mobile
NeversoftMultitool unpack output/mobile/original
NeversoftMultitool archive game.0 -o output/thaw
NeversoftMultitool thaw-graph game.0 -o output/thaw-graphs
NeversoftMultitool thaw-graph game.0 --resolve -o output/thaw-resolved
NeversoftMultitool thaw-scene game.0 -o output/thaw-scenes
NeversoftMultitool thaw-scene game.0 --milliseconds -1 -o output/thaw-timed-scenes
NeversoftMultitool thaw-animation game.0 -o output/thaw-animation
NeversoftMultitool archive game_data.dz -o output/ngage
NeversoftMultitool archive THSL.dat -o output/zodiac
NeversoftMultitool image original.jar -o output/mobile-images
NeversoftMultitool j2me-images original.jar -o output/packed-images
NeversoftMultitool thug-sprites path/to/anim.anm -o output/thug-sprites
NeversoftMultitool thug-scene path/to/levels.lvl -o output/thug-scenes
NeversoftMultitool thps4-j2me-sprites path/to/THPS4.jar -o output/thps4-sprites
NeversoftMultitool thps4-j2me-scene path/to/THPS4.jar -o output/thps4-scenes
NeversoftMultitool thug-gamemidlet path/to/GameMIDlet/Contents --embedded-audio -o output/gamemidlet
NeversoftMultitool thug-gamemidlet-scene path/to/GameMIDlet/Contents --render -o output/gamemidlet-scenes
NeversoftMultitool p8-scene path/to/Project8/original.jar -o output/p8-scenes
NeversoftMultitool p8-sprites path/to/Project8/original.jar -o output/p8-sprites
NeversoftMultitool p8-poses path/to/Project8/original.jar -o output/p8-poses
NeversoftMultitool p8-pose-render path/to/Project8/original.jar --clip 3 --phase 32767 --mirror --viewport -o output/p8-pose
NeversoftMultitool p8-animation path/to/Project8/original.jar --level 0 --strip 0 --segment 0 --milliseconds 0,1,800,1600 -o output/p8-animation
NeversoftMultitool pg-scene path/to/ProvingGround/original.jar -o output/pg-scenes
NeversoftMultitool pg-scene path/to/ProvingGround/original.jar --area 0 --camera-x -777 --camera-y -333 -o output/pg-view
NeversoftMultitool pg-body path/to/ProvingGround/original.jar -o output/pg-body
NeversoftMultitool pg-pose-render path/to/ProvingGround/original.jar --clip 7 --phase 32768 --mirror --viewport -o output/pg-pose
NeversoftMultitool pg-animation path/to/ProvingGround/original.jar --area 0 --node 0 --milliseconds 0,1 -o output/pg-animation
NeversoftMultitool mascot-model path/to/tony.mbac --texture path/to/skaters_and_decks.bmp -o output/dhj-tony
NeversoftMultitool mascot-model path/to/tony.mbac --action path/to/tony.mtra --action-index 0 --frame 487.5 --texture path/to/skaters_and_decks.bmp -o output/dhj-tony-pose
NeversoftMultitool dhj-scene path/to/DownhillJam/Contents -o output/dhj-scenes
NeversoftMultitool dhj-animation path/to/DownhillJam/Contents --model data/3d/misc/tony.mbac --caller rider --ticks 0,1,2,13,14 --first 31 --last 60 --texture data/3d/misc/skaters_and_decks.bmp -o output/dhj-animation
NeversoftMultitool ngage-scene path/to/N-Gage/extracted --players 1 --mode 0 -o output/ngage-scenes
NeversoftMultitool midi-render path/to/song.mid --library path/to/libfluidsynth-3.dll --soundfont path/to/bank.sf2 -o output/midi
NeversoftMultitool smaf-render path/to/song.mmf -o output/smaf
NeversoftMultitool audio path/to/midi --midi-library path/to/libfluidsynth-3.dll --midi-soundfont path/to/bank.sf2 -o output/midi-audio
NeversoftMultitool audio output/gamemidlet/audio -o output/gamemidlet-wav
NeversoftMultitool zodiac-lvc THSL.dat -o output/zodiac-lvc
NeversoftMultitool zodiac-model THSL.dat --texture-pages -o output/zodiac-models
NeversoftMultitool zodiac-scene THSL.dat --planes -o output/zodiac-scenes
NeversoftMultitool zodiac-native "Tony Hawk 4.prc" -o output/zodiac-native
NeversoftMultitool zodiac-native "Tony Hawk 4.prc" --scene-art THSL.dat -o output/zodiac-rails
NeversoftMultitool zodiac-actor-scene "Tony Hawk 4.prc" THSL.dat --level 0 --start-mask 1 -o output/zodiac-actor
NeversoftMultitool zodiac-animation "Tony Hawk 4.prc" THSL.dat --index 0 --clip 146 --updates 0,1,2,74 -o output/zodiac-animation
NeversoftMultitool zodiac-pedestrians "Tony Hawk 4.prc" THSL.dat -o output/zodiac-pedestrians
NeversoftMultitool zodiac-pedestrians "Tony Hawk 4.prc" THSL.dat --config 0 --clip 1 --updates 0,1,469,470,471 -o output/zodiac-pedestrian-clip
NeversoftMultitool zodiac-fonts "Tony Hawk 4.prc" THSL.dat -o output/zodiac-fonts
NeversoftMultitool audio path/to/extracted/THSL -o output/zodiac-audio
```

Each mobile package is its own build (see [mobile corpus scope](mobile-corpus-scope.md)); run `unpack` on a build's `Contents` directory to extract its newly supported inner bundles. The original package is in `../Media/<build>/`. Avoid pointing a mobile-only run at the entire console corpus.

Select P8 animation segments and valid relative times from the `p8-poses` metadata. `p8-animation` preserves the selected native path clock and authored player positions; its time list does not establish a frame rate. See [authored path animation](mobile-p8-animation.md).

The Texture tab and `image` command read standard PNG/BMP and static GIF images, including nested JAR resource bundles. The Audio tab previews and exports supported mobile streams through the same content probes as the audio CLI; Zodiac's effects bank expands into its 53 indexed slots. Settings includes SoundFont and FluidSynth-library paths for MIDI preview and export. MIDI exports retain complete event data, dependency hashes and actual instrument selections beside each WAV; the selected SoundFont supplies portable audition timbre. The Mesh and Levels archive pickers accept N-Gage `.dz` containers. Dedicated mobile scene commands do not yet imply a complete scene view in the desktop Levels tab.

## Evidence and validation

- [JAMDAT and early J2ME formats](mobile-jamdat.md): Java loader methods/offsets, manifests, bundle and sprite layouts, inconsistent source metadata.
- [Later J2ME formats](mobile-later-j2me.md): all resource tables, type/magic counts, routing and language tables, Mascot Capsule identification, and reproducible census.
- [N-Gage and Zodiac formats](mobile-ngage-zodiac.md): byte-level table/stream layouts, executable evidence, independent hashes, and reproducible native archive inspection.
- [Standard images](mobile-standard-images.md), [mobile audio](mobile-audio.md), [Zodiac models/LVC](mobile-zodiac-lvc.md), and [N-Gage asset compatibility](mobile-ngage-assets.md): decoder behavior, real exports, and remaining fidelity limits.
- [Project 8/Proving Ground packed images](mobile-infospace-images.md): indexed image encodings, complete corpus hashes and physical-record export.
- [Project 8 assembled poses](mobile-p8-pose-rendering.md): native integer joint evaluation, ordered body composition and verified handset views.
- [Proving Ground body rendering](mobile-pg-body.md) and [authored action timing](mobile-pg-animation.md): complete native pose, sprite and selected clock comparisons across all 76 originals.
- [Zodiac animation clock](mobile-zodiac-animation-clock.md): all native update modes, source tick selection and exact saved pose geometry.
- [Zodiac pedestrians](mobile-zodiac-pedestrians.md): indexed people/animals, authored clip updates and placement records.
- [Zodiac fonts and icons](mobile-zodiac-fonts.md): exact native compression, raw character maps, logical advances and palette ownership.
- [Project 8 video applicability](mobile-p8-video-audit.md): complete resource and source-consumer accounting for all 88 supplied packages.
- [Media inventory](mobile-media-inventory.md): Java API and resource evidence; absence of ordinary video references does not by itself classify every opaque resource.
- `JarArchiveTests`, `J2meResourceArchiveTests`, `JamdatArchiveTests`, `ZodiacArchiveTests`, and `DtrzArchiveTests` cover synthetic structure, extraction, corruption, and bounds. `MobileArchiveCorpusTests` checks the imported JARs and resource bundles through the shared filesystem against preserved contents and independent native hashes. The JAMDAT corpus test is explicit and must be enabled with `--explicit on`.

Current completed corpus checks and command verification are recorded in the
[implementation checkpoint](mobile-implementation-checkpoint.md), with detailed
references linked by format. Both CLI/test and Windows builds pass with warnings
and zero errors. [Earlier integration batches](mobile-integration-validation-history.md)
retain the historical validation record.
