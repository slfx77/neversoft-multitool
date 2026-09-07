# Neversoft Multitool

.NET 10.0 tool for extracting, inspecting, converting, and previewing Neversoft-era game assets across PS1, N64, Dreamcast, GBA, Xbox, GameCube, PS2, Windows, DS, Wii, PSP, Xbox 360, and PS3 releases (1998–2007). The WinUI 3 GUI and cross-platform CLI share the same content-gated format decoders.

Mobile coverage includes official J2ME entries through Proving Ground, N-Gage THPS and Zodiac THPS4. SampleGenerator catalogs handset variants and preserves their original packages. Dedicated commands export Java sprites and scenes, THAW timed animation, Project 8 authored path animation, all 76 supplied Proving Ground scene variants and timed rider sprites, Downhill Jam textured tracks and source-tick animation, N-Gage startup scenes, and Zodiac outfits, rail overlays, authored rider scenes, native animation, pedestrians, fonts and icons. The Audio tab supports mobile streams, configurable MIDI SoundFont audition and portable SMAF synthesis. See the [mobile command guide](docs/formats/mobile-support.md) and [verified asset coverage and limits](docs/formats/mobile-parity.md).

For the current per-platform end-goal audit—including late handheld, Wii, Xbox 360, and PS3
coverage—see [Non-GBA corpus robustness](docs/corpus-robustness.md).

## Supported Formats

### Textures

| Format        | Description                                                                     | Games                                   |
| ------------- | ------------------------------------------------------------------------------- | --------------------------------------- |
| PSX (PS1)     | 4-bit / 8-bit paletted textures → PNG                                           | All PS1 titles                          |
| PSX (Xbox/DC) | 16-bit PowerVR textures (twiddled, VQ, rectangle) → PNG/DDS                     | THPS2X, Spider-Man DC, THPS2 DC         |
| PVR           | Standalone Dreamcast GBIX+PVRT textures (ARGB1555, RGB565, ARGB4444) → PNG/DDS  | THPS2 DC, Spider-Man DC                 |
| RLE / BMR / ZLB | Neversoft RLE bitmaps — RGBA5551 (PS1), BMP-wrapped 24-bit RGB (DC), gzip ZLB | All titles                              |
| BMP / TGA / TIFF / PNG / JPEG / GIF | Standard bitmaps as shipped on disc (alpha preserved; TIFF mip chains exported) → PNG | THPS1/2, THPS3+, Spider-Man             |
| PS2 TEX / IMG | Version-tagged GS textures (PSMCT32/16, PSMT8/4, CLUT swizzle) → PNG            | THPS4, THUG, THUG2, THAW                |
| RW TXD        | RenderWare 3.x Texture Dictionaries (PS2-native rasters) → PNG                  | THPS3 PS2                               |
| Xbox/PC TEX / IMG | DXT1/DXT5, paletted, and raw BGRA textures → PNG; strict delimiter-free `*tex.dat` dictionaries and `*img.dat` surfaces | THUG2 Xbox/PC, THPS4 PC |
| N64 TEX / IMG | Carved texture records, palettes, and stored mip levels → PNG                    | THPS1–3, Spider-Man N64                 |
| GBC bitmap records | 52 THPS1, 37 THPS2 (including the scanline-palette title) and 12 THPS3 image layers (three with scanline palettes) → PNG through Textures or `gbc-bitmaps`; CLI retains native maps, uploads, palettes and selection metadata; [remaining GBC support](docs/formats/gbc-support.md) | THPS1, THPS2, THPS3 GBC |
| GBC sprite frames | `gbc-sprites` exports 386 THPS1, 5,275 THPS2 and 3,389 THPS3 authored frames with source records, palettes and coordinate anchors; source context/frame selection supported; timeline playback remains in progress | THPS1, THPS2, THPS3 GBC |
| GBC initial levels | All 21 initial backgrounds through the 2D Levels tab or `gbc-levels`; nine THPS3 native collision diagnostic images; CLI retains source maps, dictionaries, uploads and placement metadata; live objects and full collision remain in progress | THPS1, THPS2, THPS3 GBC |
| GBC collision queries | `gbc-collision` exports native map queries, active-plane classification and reconstructed anchors with source/input state; full movement physics remains in progress | THPS3 GBC |
| GBC audio state | `gbc-audio-events` exports source selections, native driver states and ordered untimed sound-register events; THPS3 uses bank3F, with bank3D sequences, PCM and cycle timing still in progress | THPS1, THPS2, THPS3 GBC |
| GBC packed wave resources | `gbc-audio-streams` exports both driver catalogs, eight packed wave resources, 4-bit memory values and untimed native timer traces; sequence playback and PCM remain in progress | THPS3 GBC |
| DS texture banks | Indexed/direct-colour texture and palette companions → PNG                  | American Sk8land, DHJ, Proving Ground   |
| NGC/Wii TEX, STEX, IMG | GX C8/CMPR/RGBA8 dictionaries and padded IMG records → PNG            | THAW GameCube, DHJ/PG Wii               |
| PSP IMG       | PSP image records, including padded-linear crops → PNG                            | THUG2 Remix, Project 8                  |
| X360/PS3 TEX / IMG | `FACECAA7`, Xenon tiled DXT/DXN, and proof-bound PS3 VRAM companions (all non-empty corpus dictionaries) → PNG | THAW, Project 8, Proving Ground |

### Archives

| Format    | Description                                                        | Games                             |
| --------- | ----------------------------------------------------------------- | --------------------------------- |
| WAD + HED | Paired archive/index format                                       | Apocalypse, THPS series           |
| PKR3      | Compressed archive format                                         | Spider-Man PC                     |
| PRE       | Simple flat archive format (plain + compressed PRE3/PRX)          | THPS1 PS1, THPS2 PS1/DC, THPS3+   |
| DDX       | Xbox texture archives containing DDS files                        | THPS2X                            |
| BON       | Dreamcast v1 (PVR → PNG) and Xbox v3/v4 (raw DDS)                 | THPS2 DC, THPS2X                  |
| PAK       | Neversoft PAK archives (+ companion .pab data)                    | THUG2, THAW, Guitar Hero (PS2)    |
| Disc images | ISO9660 / Xbox XDVDFS / GameCube GCM filesystems from .iso, .bin+.cue, .img+.ccd, and Dreamcast .gdi dumps; PS1 STR/XA streams extract losslessly (2336-byte sectors) and CD audio tracks extract as WAV | All platforms |

The **Game Unpacker** recursively extracts every archive under a directory in one pass — including nested archives (a disc image containing WADs, a WAD containing PREs, a PAK inside a WAD) — reproducing the game's on-disc directory tree.

### Audio

| Format | Description                                                     | Games                        |
| ------ | -------------------------------------------------------------- | ---------------------------- |
| XA     | PS1 ADPCM audio (sectored and raw) → WAV                       | All PS1 titles               |
| VAB    | PS1 sound bank (multi-sample) → WAV                            | All PS1 titles               |
| SEQ + VAB | PSY-Q sequenced music → stereo WAV; documented synthesis approximations | Apocalypse |
| VAG    | PS2 SPU-ADPCM (headered + headerless; music streams decode as stereo 48 kHz) → WAV | THPS3+ PS2                    |
| PSS    | Headerless SPU-ADPCM → WAV                                     | Spider-Man PC, THPS3+ PS2     |
| ADX    | CRI Middleware audio → WAV                                     | THPS2 DC, Spider-Man DC       |
| KAT    | Dreamcast audio soundbank (ADPCM + PCM) → WAV                  | THPS2 DC, Spider-Man DC       |
| SFX    | Dreamcast cue banks (resolves companion KAT/VAB samples) → WAV | THPS2 DC, Spider-Man DC       |
| PCM    | Xbox IMA ADPCM sound effects → WAV                             | THUG2 Xbox / Windows          |
| SND    | THUG2 PC continuous 4-bit IMA sound effects → WAV              | THUG2 Windows                 |
| DEE / audio-only SMO | Strict Bink-DCT soundtrack carriers → PCM16 WAV | THPS4 Windows                 |
| SWAV / STRM / HWAS | Nintendo DS PCM/ADPCM streams → WAV                | American Sk8land, DHJ, PG     |
| AT3    | PSP ATRAC3/ATRAC3+ → WAV; proven ATRAC3+ authored sample window and loop metadata | THUG2 Remix, Project 8 |
| PMF audio | Strict PSMF private-stream ATRAC3+ demux → WAV (ffmpeg)       | THUG2 Remix, Project 8        |
| DSP / audio-only VID1 | Nintendo DSP-ADPCM streams → WAV               | THAW GameCube, DHJ/PG Wii     |
| FSB3 / XMA DAT+WAD | Named MP3/XMA1 bank streams → raw audio or WAV     | THAW/P8/PG Xbox 360 and PS3   |
| WAV.PS3 / WAV.XEN | Content-gated raw MP3, one-stream FSB3, and RIFF/XMA1 carriers → WAV | Project 8, Proving Ground |
| WAV / WMA | Content-gated pass-through or PCM16 conversion              | Later Windows builds          |
| N64 PTR/WBK | Nintendo Sound Tools metadata → inspection JSON; selected stored wave → mono PCM16 WAV at an explicit caller rate | THPS1–3, Spider-Man N64 |
| N64 BFX | Audited-ROM effect → source-derived stereo PCM16 WAV: signed static pitch/rate, 60 Hz callbacks with fixed tempo 409, envelope/intrinsic/squared gain, `N_MICRO` additive-linear 8-sample ramps, equal-power pan, finite hard stops, and materialized or retained loops | THPS1–3, Spider-Man N64 finals |
| N64 runtime profile | Audited final-ROM Sound Tools global mixer/output profile → schema-v1 inspection JSON and source-derived effect playback basis (not an authored per-wave or cue rate) | THPS1–3, Spider-Man N64 finals |
| N64 SFX cues | Strict raw 16-byte cue records; executable-pinned THPS2/3/Spider-Man alias→BFX maps with exact BFX/PTR provenance; fixed targets can be rendered as explicitly isolated BFX references while no-play/live-state records fail closed | THPS1–3, Spider-Man N64 |

For GUI-routed formats, the **Audio Converter** offers in-app playback with a seekable timeline
for the whole file or individual bank samples. Audited N64 `.z64` ROMs now expand into effect
and fixed-cue references, with finite preview and batch WAV export. Unavailable cues remain
visible with explicit reasons; `catalog.json` preserves exact identities and statuses, and
effect/cue outputs occupy separate directories. Detached N64 bank inspection and caller-rate
raw-wave controls remain CLI-only; this is not N64 music or full runtime playback.
Recursive batches keep unique output names unchanged and add a stable path-derived suffix only when output names would otherwise collide.
PSY-Q SEQ songs are discovered by folder scans and preview from loose files or archives
with their VAB bank. Unrelated Dreamcast `.SEQ` timelines receive an explicit unsupported
diagnostic before bank lookup. Eleven Apocalypse songs and synthetic loop-boundary cases
are render-tested. SEQ rendering is cancellable and streams safely staged WAV output;
the full 17½-minute `city.seq` retains its authored length with bounded mixing buffers.
Malformed events reject explicitly. This is not native SPU-exact synthesis; the two
duplicate SEQs in THPS2 DC/THPS2X lack local banks. See the
[hardening evidence](TestOutput/seq-audio-hardening-20260905/README.md).
PSP ATRAC3+ conversion removes the source-proven leading delay and final-block padding,
preserves authored forward-loop metadata, and reports duration from the same validated
`fact` window. All 12,122 headers/windows and nine real conversions pass; this is not an
all-file decode claim. The shared compressed-audio bridge validates complete PCM16 WAV
framing before replacing an existing output. See the [ATRAC3+ contract](docs/formats/psp-at3-audio.md).
FSB3/THAW XMA banks, AT3, late PS3/X360 carriers, DEE/SMO and PMF now propagate
cancellation through their scoped conversion/preview routes and staged publication.
Completed bank samples remain saved; cancellation preserves the current sample's previous output.
The shared decoder drains bounded diagnostics and bounds shutdown after EOF/exit without
limiting normal conversion duration. This is not cancellation coverage for every audio family
or exhaustive playback proof; see the [verification and boundaries](TestOutput/compressed-audio-cancellation-20260905/README.md).
Wii DSP now has exact independent one-pass PCM verification for **11,284 streams**:
6,578 DHJ loose files and 4,706 distinct PG WAD ranges. Four zero-coefficient streams
use the reference decoder's explicit raw-DSP route without modifying audio bytes.
Physical DSP probing/conversion now streams with bounded buffers, cooperative cancellation
and transactional source protection; all 11,284 source/PCM fingerprints remain unchanged.
PG's language-indexed WAD now discovers all 4,706 native entry paths automatically,
merging identical references across five HEDs while retaining index provenance. All
automatically discovered streams retain the independently verified PCM fingerprint.
Full native-path CLI extraction, collision-free WAV naming, and live desktop
discovery/preview/playback/seek/same-archive reset now have passing checks.
Looping, buffered archive entry reads and live GUI cancellation timing remain partial.
See the [PCM verification](TestOutput/wii-dsp-decoding-20260906/README.md),
[streaming verification](TestOutput/wii-dsp-streaming-20260906/README.md), and
[archive-discovery verification](TestOutput/pg-wii-wad-discovery-20260906/README.md) records.
The N64 `--effect` result is a deterministic stored-rate render, not an RSP-bit-exact native mix:
static pitch stays in WAV-rate metadata, the unknown absolute mixer-microframe phase is normalized to
effect start, and the sole repeating effect uses a compact `logicalEffectCycleApproximation` loop.
Its carried 24.8 deadline makes native restart gaps alternate between 111 and 112 callbacks, which a
single RIFF loop cannot encode. The separate `--cue-bank ... --cue-index ...` selection applies the
exact cue alias and renders its initial BFX target. Two exact Spider-Man records additionally apply
their context-independent zero volume; all nonzero cue volumes, route-class voice management,
positional falloff, caller volume, handle controls, and later dynamic changes are not applied.
Executable-proven no-play and live-state targets produce no WAV.
Raw `--index` output is unchanged: one mono stored wave at a caller-supplied rate, with no pitch,
loop, or BFX controls applied.

### 3D Models & Animation

| Format          | Description                                                                | Games                        |
| --------------- | ------------------------------------------------------------------------- | ---------------------------- |
| PSX mesh        | PS1/Dreamcast/Spider-Man Windows geometry → glTF with vertex colours; registered Spider-Man environments compose TRG-authored skies/backdrops, and exact level surfaces offer opt-in collision flags + loader-invisible faces | THPS1–4, Spider-Man, Apoc.   |
| DDM             | Xbox level geometry → glTF with materials, textures, lights, PSX placement, TRG-authored sky/background composition, and opt-in PSX collision overlay | THPS2X |
| RW DFF          | RenderWare 3.x skinned meshes (.SKN) → glTF with skeleton                  | THPS3 PS2                    |
| RW BSP          | RenderWare 3.x world/level geometry → glTF; exact `levels.qb` main/sky/background composition and opt-in per-triangle collision view | THPS3 PS2 |
| COL             | Collision v8/v9/v10 (`.col.ps2/.xbx/.wpc/.xen`, bare, strict THPS4 PC `*col.dat`, and proof-bound THAW `.col.ngc`) → glTF | THPS4 through Proving Ground |
| Xbox/PC/NGC MDL / SKIN | Native scene meshes → glTF; strict THPS4 PC delimiter-free skin/model/scene DAT; opt-in weights with explicit CLI or per-entry GUI skeleton selection | THPS4, THUG2, THAW |
| PS2 MDL / SKIN  | Native PS2 scene meshes (incl. `.iskin.ps2`) → glTF                       | THPS4, THUG, THUG2          |
| PS2 GEOM        | Pre-compiled CGeomNode render trees (`.geom.ps2`) → glTF; strict authored THPS4 sky/main/editor-shell + exact collision-PRE overlays, THUG sky/main + exact raw/extracted scene-PRE textures and default-off collision-PRE overlay from loose files or direct `SKATE5.WAD` members, and 2004-08-22 final THUG2 sky/main + exact-owner collision composition from extracted files or direct `DATAP.WAD` members | THPS4, THUG, THUG2          |
| THAW skin/zone  | Pre-compiled VIF/DMA skins + worldzone level PAKs → glTF                  | THAW PS2                    |
| DS model sets   | Geometry, textures, skeletons, clips, exact authored level skies, standalone collision worlds, and default-off exact-owner LWC overlays → glTF | American Sk8land, DHJ, PG   |
| PSP GE mesh     | PSP display-list meshes (`.skin/.mdl/.geom.psp`) + embedded T4/T8 authored-UV base textures → glTF (native material fidelity remains partial); native skins decode declared widths 1–8 and export lossless four-lane weights with a caller-selected plain `.ske`, while GUI archive scans and direct `mesh` input auto-bind the 561 exact owners in physical Remix `.cut.psp` files plus three authored P8 pairs per revision in physical `.pak.psp` files | THUG2 Remix, Project 8      |
| PSP level       | Strict `.psp_level` static worlds + embedded textures → glTF; same-build runtime-manifest sky/main composition and default-off exact-owner collision overlays | THUG2 Remix, Project 8 |
| X360/PS3 scene  | Big-endian THAW/P8/PG scene geometry and P8 PS3 VRAM companions → glTF; exact THAW skins add v3 base textures for 2,350 same-directory owners plus raw material-role metadata; later descriptor streams retain UV0 and `AARRGGBB` `/255` vertex colours, while strict THAW/P8/PG X360 and paired P8 PS3 skins decode native position/weight batches and accept caller-selected exact rigs; an explicit same-platform source-rig/full-map route attaches P8 v0x28 clips | THAW, Project 8, PG¹ |
| CAS removal metadata | Strict PS2/Xbox v2 polygon-removal sidecars → inspection JSON (not applied to geometry) | THPS4, THUG, THUG2 |
| WGT scaling metadata | Strict compiled PS2 v1/v2 and Xbox v1 cutscene-head weight maps → inspection JSON (not applied to geometry) | THUG, THUG2 |
| N64 model       | Carved shell + render bank → glTF; evidence-gated global/relative 0x2A/0x2C animation plus a strict, default-off world collision/trigger overlay | THPS1–3, Spider-Man N64 |
| SKE / SKA       | Derived skeleton/animation families → glTF/Blender; strict THPS4 PC `*ska.dat`, THAW cameras, exact source-rig mapping, bare-CUT inspection, P8 PSP keys, authored Remix CUT attachment with native-aware CPU/browser poses and portable body/head channels, corrected THUG2 PS2 scalar/partial streams, native THAW X360 animation, and explicit P8 v0x28 animation on later-native X360/P8 PS3 skins (portable PSP affine fidelity, P8 PSP attachment, and PG v0x48 attachment remain open) | THPS4–Proving Ground |
| Next-gen SKA    | Strict P8/PG X360/PS3 wrapper, section, size, and bounded key-stream parsing; exact P8 and PG default-pose oracles prove the shared conjugated local-quaternion convention; exact same-platform source/target rigs plus a complete QbKey/parent map enable P8 v0x28 native-mesh export | Project 8, Proving Ground |
| PSX animation   | PS1 character skeletal animation → animated glTF (.glb / .gif)            | THPS1/2, Spider-Man, Apoc.   |

¹ Project 8 PS3's validated native-skin subset covers 615 scene/VRAM pairs, 1,719 meshes,
482,480 vertices, 33,855 position/weight batches, and 653,929 raw triangles (653,648 exported after
geometrically degenerate triangles are removed), with a maximum positive-weight joint index of 88. Its 161 exact
`.ske.ps3` files have 142 unique payloads—the same unique SHA-256 set as Project 8 X360—and bind only
after explicit selection plus a complete-source range preflight; no rig is inferred. Proving Ground
PS3 topology remains deliberately disabled because its currently decoded indices produce shattered
geometry.

Mesh conversion writes glTF (.glb), and — where a Blender helper is configured — Blender (.blend) scenes. Skinned meshes export with joints, weights, and inverse-bind matrices on the families whose rig binding is derived. THAW X360, strict descriptor-bearing Project 8/Proving Ground X360, and paired Project 8 PS3 skins have separate exact rig domains in both CLI and GUI: `.ske.xen` for X360 and `.ske.ps3` for PS3. The later P8/PG X360 and P8 PS3 paths require a directly selected rig file or archive entry, never an inferred same-stem rig, and their complete-source preflight makes any positive joint outside that rig fall the whole document back to byte-identical rigid output. The later descriptor paths also retain independently declared UV0 and `AARRGGBB` colours normalized by 255; the two authored half-float sentinel pairs (`FFFF/FFFF` and `00FF/FFFF`) zero only the affected UV instead of discarding neighbouring coordinates. Exact THAW X360 skins now parse their fixed v3 material tables and bind only a same-directory `.tex.xen`/`.tex.stex.xen` owner; source-slot-zero texture/addressing/sidedness render. Every role-zero and auxiliary slot remains in the document and complete Blender manifest; GLB material extras retain the mesh-referenced subset because table-only materials have no GLB material node. Unproved blend/color/cutoff/name/order semantics stay inert. THAW native animation uses its retained exact mesh rig. Later-native targets additionally accept only wrapped P8 v0x28 clips with a second exact same-platform source rig and a complete QbKey/parent map; PG v0x48 attachment, automatic ownership, and broader visual-motion validation remain open. Descriptor-less later level attributes, extra UV sets, and P8/PG authored material/texture routing are also unresolved, so this is not full later level/material support. PSX Blender scenes preserve authored frame-zero colour and play validated portable colour-pulse channels through a shared Geometry Nodes graph. The **Meshes & Characters** tab renders models and plays back animations in-app with a play/pause/seek transport, exports animated GLB, Blender scenes, or GIF renders, and can render any previewed model to PNG stills or animated GIF with the built-in headless rasterizer.

PSP native-character skins now parse and validate every declared 1–8-weight layout. The exact corpus
audit accepts 5,198 skins and 6,038,438 weighted vertices; the maximum number of active positive
influences is three, so the existing four-lane `JOINTS_0`/`WEIGHTS_0` export is lossless and no
`JOINTS_1`/`WEIGHTS_1` extension is needed. Portable weights use `/248`, the normalization proved by
the serialized corpus rather than a claim about the native runtime. A caller may select one
plain `.ske`; no directory or stem inference is performed. Physical Remix `.cut.psp` GUI archive
scans and direct `mesh` inputs now apply 561 unique CIF/SKE same-CUT bindings automatically. Every target is the exact dropped-checksum
cutscene SKE layout and every positive source lane is preflighted against its authored rig; the other
154 skins receive no inferred rig. Physical Project 8 `.pak.psp` inputs now bind three authored pairs in each of Final and Rev1:
two forklift drivers from the local cutscene manifest and the school banner from the same-build global profile. Raw PAK asset IDs select each exact local rig, with strict little-endian SKE validation and full source-joint preflight. Remix's 5,283 physical CUT animation clips now
decode through an executable-proven compact/scalar Q path, including separate 15-bit timestamps.
Exact version/flags, allocation sums, key counts, and terminal padding are checked. The adjacent
THUG2 PS2 scalar/compact families also use their executable-proven reader, including partial
animation masks; THUG's genuinely literal byte encoding stays separate.

Remix CUT animation discovery now uses exact CIF2 object/segment ownership and the CUT's own
camera windows. `mesh <file.cut.psp> --psp-cut-animations` exports all owned clips, or
`--psp-cut-animation <index>` selects a segment. Named OBA tracks supply body-world movement;
heads follow their exact parent's animated neck. The PSP-specific skeleton loader preserves
authored non-unit neutral quaternions and the executable's transpose-based bind arithmetic.
Portable clips use tolerance-checked NLERP-to-SLERP curves and explicitly replace neutral scale.
Portable channels remain an approximation. Authenticated CUT exports additionally retain raw
source-key pose data; the in-app browser and CPU renderer use full local matrices to preserve
exact/held non-unit-quaternion scale/shear. This uses an explicit independent-segment float32
clock, not full game cinematic timing or cache emulation. Blender retains the data but labels
its ordinary actions as the normalized approximation. Full cinematic transitions/visibility and P8
PSP character attachment remain open. Native PSP GE skins/models now decode their embedded
T4/T8 images and bind authored-UV base textures per draw, including animated CUT exports.
Texture state survives draw-group boundaries; palette loads and all native mip reads are
validated, and every authored mip image is retained. GLB keeps its ordinary base-image fallback
plus an exact source-ladder mapping for the native-aware in-app browser, which samples the
authored images using WebGL LOD rather than generating replacement mips. Blender packs the
lower images as inspectable data; its shaders remain portable base-image projections.
Known enabled GE culling now projects exact front-face winding (636 draws);
four draws without a front-face setting remain double-sided. Blender has a dedicated PSP alpha
projection preserving vertex/image alpha, normalized masks and supported test-before-blend
coverage, plus independent mixed-axis wrapping at the base level. The native-aware viewer
also applies supported GEQUAL tests before blending and preserves hard PSP mask thresholds
when authored mips are unavailable. This is not native
byte-rounded coverage or Blender sampling of the authored lower levels. The viewer also
projects the five measured additive/subtractive/fixed-weight RGB blend
patterns while preserving portable depth state and explicitly leaving native ordering/stencil open.
Full appearance remains partial: runtime lighting/RGB doubling, environment mapping,
native LOD/quantized filtering and native byte-rounded blend/alpha arithmetic remain unapplied.
The separate `.psp_level` texture path is unchanged. See
[the native PSP texture contract](docs/formats/psp-ge-mesh-textures.md).

Collision also renders independently. The **Levels** tab and `mesh --collision-overlay` offer a
default-off translucent overlay when a scene owns proven inline collision topology (a proof-bound
PSX-lineage environment role or complete THPS3 runtime BSP flags), or when a same-owner, exact-stem
PS2 GEOM, Xbox/Windows SCN, delimiter-free THPS4 PC scene/COL, proof-bound THAW GameCube scene/COL,
or authored THPS2X DDM/PSX pair passes its collision parser and platform gate. Strict world-scale
N64 bundles use their inline render-bank classification word, exact active per-corner matrix binding,
and complete shell/bank ownership; only the independently proved two-bit runtime function class is
interpreted, while the full raw word is retained without invented subtype names. GameCube `.col.ngc`
stores no positions, so its
standalone and overlay routes require an exact loose stem or a unique same-directory typed PAK peer,
matching object checksums/order, an exact static-or-skin position count, valid face ranges and bounds,
and real non-degenerate triangles. The THPS2X route is restricted to the 24 complete main-level families identified by
both exact `_o.ddm` and `_t.trg` markers, and includes the PSX payload's hidden collision-only faces;
the other 80 structural DDM/PSX pairs are not promoted as levels. THPS4 PC main levels also compose
the exact sky and optional editor shell authored by `Levels.qb`. PSX-lineage collision identity uses
parsed TRG `SpoolEnv` registrations plus a narrow legacy-console VAB compatibility marker; it never
inherits a remote archive directory's object bank. Collision uses serialized vertex coordinates,
omits the runtime's unconditional non-collision face class, and preserves the collision halfword
separately from the GPU/render flags.
THPS4 PS2's thirteen canonical loose mains instead own collision through exact manifest-selected
PRE v2 packages, with two additional editor-shell packages. All fifteen complete v8 payloads pass
object-checksum, bounds, and coordinate-anchor validation and emit 485,334 optional collision
triangles. Both editor components succeed or decline together; editor mains are dictionary-space
assets, not instantiated custom parks. See [the ownership and scope reference](docs/formats/thps4-ps2-collision.md).
THUG PS2 composition is likewise manifest-owned: its exact shipping `SKATE5/Scripts/game/Levels.qb`
selects 38 normal/network mains, 32 with an unsuffixed authored sky and six explicitly without one;
ambiguous editor themes and residue stay standalone. The same exact ownership works from the final
loose tree or direct root-`SKATE5.WAD` GEOM members. The selected
`Pre/<level>scn[_NET].pre::Levels/...` package supplies all 38 main dictionaries and 30 of the 32
sky dictionaries; the matching `Pre/<level>col[_NET].pre::Levels/...` package supplies only that
main's structurally strict little-endian v9 collision. Both TestLevel variants retain `Green_Sky`
geometry intentionally untextured because its sole leaf
carries a zero texture checksum and the package has no dictionary. The 38 documents emit 14,762
textures and bind 94,826 materials (228 sky + 94,598 level). Missing or malformed optional dictionaries
or PREs leave geometry intact, while ambiguous, cross-owner, case-fold-duplicate, or conflicting
payloads bind nothing. The other 83 direct GEOMs are terminal collision non-owners. The 38 accepted
overlays emit 803,879 triangles, for 2,285,583 combined render/collision triangles. The root WAD has
9,591 unique normalized paths; all 131 ownership-relevant direct payloads (148,108,989 bytes), 68
nested TEX payloads (82,496,288 bytes), and 38 nested COL payloads (21,665,226 bytes) match their
loose/extracted twins byte-for-byte. THUG2 PS2 is narrower still: only the 2004-08-22 final build's
canonical extracted `DATAP/levels` tree and byte-identical direct members of its root `DATAP.WAD` are proven.
The exact shipping `levels.qb` and `gamemenu_levelselect.qb`
intersection selects 15 shipping levels / 30 normal and `_net` mains, each with its unsuffixed sky;
the default-off overlay then accepts only that owner's same-stem, structurally strict little-endian
v10 COL. The other 60 canonical GEOMs are terminal non-owners. All 272 relevant WAD payloads
(90 GEOM + 90 TEX + 90 COL + two manifests) are byte-identical to the extracted tree, and direct
archive viewing composes sky, textures, and optional collision without extraction. For THUG2, PRE
mirrors do not establish scene ownership.
Spider-Man v2.1 environments also retain `SetSkyColor` backdrops and `BackgroundCreate` geometry.
An alternate AUTOEXEC bank is consulted only when the ordinary same-stem bank emitted no sky, and
only through a unique same-owner named `.psx`; it appends explicit `BackgroundCreate` TRG joins only,
with no geometric fallback or colocated flag expansion. This recovers L1A2a's three authored sky
meshes without pulling in the donor bank's props or pickups.
DS levels bind only through the cart-recovered, case-sensitive `<stem>_Visual` set name and its CRC,
then require one canonical same-container `<stem>_Collision.lwc` name/CRC owner. All 23 named levels
qualify and emit 138,086 non-degenerate overlay triangles; ambiguous, remote, malformed, or
name-mismatched peers leave the ordinary level unchanged. The same option is exposed by
`nds-mesh --levels --collision-overlay`.
Project 8 PSP collision uses an equally narrow package contract: only the 40 main variants per build
owned by the same build's `levels.qb.psp` qualify, and each must have one unique same-directory,
same-stem `.pak.psp`. Every raw `.col`-typed entry must be a structurally exact little-endian v10
file; exactly one may contain renderable geometry, while any others must be authored-empty. Declared
partitions, every face index, and collision/render bounds are checked before the document changes.
THPS3 similarly re-emits the BSP surface grouped by the complete runtime collision plugin. Both GLB
extras and Blender manifests retain those classification boundaries after their shared translucent
material is merged. This intentionally does not guess PS3, unowned Project 8 PSP residue,
cross-owner hashes/offsets,
or unmatched X360 pairings.

PSP `.psp_level` selection applies the same evidence standard: same-build `levels.qb` structures and
the shipping PSP `load_level` branch prove 42 Remix and 40-per-build Project 8 main variants, with
camera-locked skies on 40 and 36 respectively. Ambiguous Remix editor themes and Project 8
mission/global/zone overlays remain standalone rather than being joined by basename. The 80 owned
Project 8 variants (40 per revision, evenly split between normal and `_net`) additionally select
1,501,166 non-degenerate collision triangles from their exact packages; the other 508 PSP level
containers across those builds remain deliberate non-owners.

### Scripts & Levels

| Format | Description                                                                  | Games                     |
| ------ | --------------------------------------------------------------------------- | ------------------------- |
| TRG    | Level trigger/script files → JSON (spawns, camera paths, rails, bytecode)   | Apocalypse, Spider-Man, THPS |
| QB     | Compiled Neversoft game scripts (`.qb`) → decompiled `.q` source           | THPS3–THUG2               |
| ANIM   | Frontend UI timeline forests (`.ANIM`) → inspection JSON (not skeletal)    | THPS2X                    |

### Video

| Format | Description                                            | Games                        |
| ------ | ----------------------------------------------------- | ---------------------------- |
| SFD / PSS | CRI Sofdec and PS2 program streams → MP4 (ffmpeg) | Dreamcast and PS2 titles     |
| STR    | PS1 MDEC video streams → MP4 (pure C# decoder)        | Apocalypse, Spider-Man, THPS1/2 |
| VID1   | GameCube/Wii movie and audio-only containers → MP4/WAV | THAW GameCube, DHJ/PG Wii   |
| BIK / BIK.XEN | Bink 1/2 movies → MP4 (ffmpeg)                | Windows and Xbox 360 builds  |
| TGR / SMO | Content-gated THPS4 PC Bink movie/soundtrack carriers → MP4 | THPS4 Windows       |
| PMF    | Strict PSP PSMF video + ATRAC3+ audio → MP4; video-only streams remain explicit | THUG2 Remix, Project 8 PSP |

All video formats play back in-app in the **Video Converter** tab — STR and VID1 stream directly through their native decoders (with seek support); SFD/PSS/BIK/PMF/TGR/SMO convert on first preview and cache on disk so later previews start instantly. A single content-gated non-GBA corpus manifest pins 3,969 accepted inputs plus every deliberate suffix-lookalike rejection and foreign-disc exclusion.

Standard ffmpeg-backed conversion uses the same all-audio-track mapping for loose files and
archive/stdin inputs; PSS and PMF retain their specialized audio extraction/mux paths. Metadata
probing feeds stdin and drains both outputs concurrently under a 10-second I/O/exit deadline,
with cancellation and bounded process-tree cleanup. The corpus manifest verifies recognition,
not successful playback or conversion of every movie.
Conversion likewise feeds stdin and drains progress concurrently, so diagnostic backpressure
cannot block the input writer. Quiet encodes remain cancellable without an arbitrary total
encode deadline; after stderr EOF or process exit, completion has a bounded grace period.

### Tested Games

- Apocalypse (PS1)
- Spider-Man (PS1 / N64 / Dreamcast / Windows) and Spider-Man 2: Enter Electro (PS1)
- Tony Hawk's Pro Skater 1–4 (PS1 / N64 / Dreamcast / PS2 / Windows, as applicable)
- Tony Hawk's Pro Skater 2X (Xbox) and Tony Hawk's Underground (PS2)
- Tony Hawk's Underground 2 / Remix (PS2 / Xbox / Windows / PSP)
- Tony Hawk's American Wasteland (PS2 / GameCube / Windows / Xbox 360)
- Tony Hawk's American Sk8land (DS) and Tony Hawk's Downhill Jam (DS / Wii)
- Tony Hawk's Project 8 (PS2 / PSP / Xbox 360 / PS3)
- Tony Hawk's Proving Ground (PS2 / DS / Wii / Xbox 360 / PS3)

The robustness audit includes finals, prototypes, demos, and revisions where present. A listed game is a corpus target, not a claim that every end-goal layer is complete; see the linked matrix for the remaining per-platform gaps.

## Requirements

- [.NET 10.0 SDK](https://dotnet.microsoft.com/download)
- Windows 10 version 1809+ (for GUI mode)
- CLI mode works on Windows, Linux, and macOS
- [ffmpeg](https://ffmpeg.org/) on `PATH` for compressed video plus WMA, ATRAC3, Bink-DCT, MP3, and XMA audio conversion

## Build

```bash
# Build (GUI + CLI)
dotnet build src/NeversoftMultitool/NeversoftMultitool.csproj

# Build and run tests
dotnet build tests/NeversoftMultitool.Tests/NeversoftMultitool.Tests.csproj
tests/NeversoftMultitool.Tests/bin/Debug/net10.0/NeversoftMultitool.Tests.exe
```

## Usage

### GUI Mode (Windows)

Run the executable with no arguments to launch the WinUI 3 interface:

```bash
dotnet run --project src/NeversoftMultitool -f net10.0-windows10.0.19041.0
```

The GUI is organized into tabs with batch-processing support:

- **Textures** — PSX/PVR, N64, PS2/RW, Xbox/PC, DS, GameCube/Wii, PSP, Xbox 360, and PS3 texture families → PNG, with zoomable preview (fit / 100% + pan, optional pixel-perfect integer scaling); folder and archive scans run in the background with progress, and archives are browsed *through* their nested archives
- **Bitmap Converter** — Neversoft RLE/BMR/ZLB, N64 fullscreen images, and standard BMP/TGA/TIFF/PNG/JPEG/GIF → PNG with zoomable preview; source PNGs are never rewritten in place
- **Archive Extractor** — WAD, PKR, PRE, DDX, BON, PAK, and disc images (ISO / BIN+CUE / IMG+CCD / GDI)
- **Game Unpacker** — recursive extraction of every archive in a game directory (disc images included)
- **Audio Converter** — all GUI-routed audio families, including PSP PMF ATRAC3+, THPS4 PC DEE/SMO, late `.wav.ps3`/`.wav.xen`, multi-stream FSB3/XMA banks, content-gated extensionless Wii DSP, and audited N64 ROM effect/fixed-cue references, with in-app playback; VAB banks auto-detect their tone-table sample rate. N64 detached-bank inspection and caller-rate raw-wave controls remain CLI-only; ROM references do not emulate music or runtime cue/handle state
- **Video Converter** — SFD, PSS, BIK/BIK.XEN, PMF, TGR, SMO, STR, and VID1 with playback preview, per-file conversion checkboxes, collision-safe output names, and recursive folder scans; VID1 seeks resume from decode anchors instead of re-decoding from frame 0
- **Levels** — world-scale preview and export, with separate default-off controls for showing and exporting a collision companion only where the conservative exact-owner/structural resolver supports it
- **Meshes & Characters** — every mesh format above → glTF/Blender in one tab: batch conversion/rendering over checked files, a three.js 3D preview with camera presets (perspective / true orthographic / isometric / trimetric, named views, 90° snap) plus **Orbit / Fly / Walk** control modes (WASD + Q/E, Shift/Ctrl speed, mouse-look; levels start in Fly and F toggles Walk, other models toggle Fly/Orbit), and an Animations pane for skinned characters (bone-count-filtered discovery, exact source-rig selection from extracted files or direct/nested archive entries, animated preview, GLB/Blender/GIF export). Eligible Xbox/PC/GameCube, native THAW/P8/PG X360, and paired P8 PS3 skinned scenes expose a per-entry manual skeleton choice from an extracted file or a direct/nested archive entry; the parsed rig and exact platform/generation provenance are captured independently for preview, batch export, PNG, and GIF, while default or incompatible selections remain rigid. For a strict THAW X360 `.skin.xen`, installing its exact `.ske.xen` also makes that same row animatable and snapshots the rig through discovery, preview, and export so a replacement cannot publish stale work. An explicitly rigged later-native row becomes animatable only after selecting a second exact same-platform source rig with a complete QbKey/parent map, and accepts P8 v0x28 clips only; PG v0x48 remains disabled. Archives over 2 GB open fine, and meshes inside nested archives (SKATE3.WAD's level PREs) scan directly
- **Script Decompiler** — TRG triggers → JSON and QB scripts → `.q` source, in a three-pane file / node / detail layout
- **Hash Reviewer** — QBKey hash → name resolution review

### CLI Mode

```bash
# On Windows (from GUI build), use --no-gui or a subcommand to enter CLI mode
# On any platform (from CLI build):
dotnet run --project src/NeversoftMultitool -f net10.0 -- <command> [options]
```

Most conversion commands take an input file or directory plus `-o/--output`; inspection commands may instead write one JSON file, and verbosity is command-specific. Run any command with `--help` for its exact options.

| Command    | Purpose                                                      |
| ---------- | ----------------------------------------------------------- |
| `psx`      | Extract textures from PS1 PSX model files                   |
| `pvr`      | Convert Dreamcast PVR textures → PNG                        |
| `ps2tex`   | Convert PS2 TEX/IMG, PSP IMG, and RW TXD textures → PNG      |
| `xbxtex`   | Convert Xbox/PC/X360/PS3 TEX/IMG textures → PNG              |
| `ngctex`   | Convert GameCube/Wii TEX/STEX/IMG textures → PNG             |
| `n64tex`   | Convert carved N64 TEX/IMG records and stored mip levels → PNG |
| `rle`      | Convert RLE/BMR/ZLB and standard bitmaps → PNG              |
| `archive`  | Extract a WAD/PKR/PRE/PRX/DDX/BON/PAK archive or disc image (ISO/CUE/GDI/IMG) |
| `cas`      | Inspect typed PS2/Xbox CAS polygon-removal metadata → schema-v1 JSON (no geometry changes) |
| `wgt`      | Inspect compiled PS2 WGT v1/v2 or Xbox WGT v1 mesh-scaling metadata → schema-v1 JSON (no geometry changes) |
| `unpack`   | Recursively extract every archive under a directory         |
| `audio`    | Convert supported bank, console, handheld, and standard audio → raw/WAV |
| `n64-audio-inspect` | Inspect a paired N64 Sound Tools PTR/WBK bank → JSON |
| `n64-audio-fx-inspect` | Inspect a Sound Tools BFX bank, its conservative initial event, and local-wave→PTR bindings → JSON |
| `n64-audio-runtime-inspect` | Inspect an audited ROM-global Sound Tools mixer/output profile → JSON |
| `n64-sfx-inspect` | Inspect raw N64 cue banks and, for pinned THPS2/3/Spider-Man ROMs, resolve static compiled alias→BFX mappings while preserving live-state alternatives and proven falloff/volume semantics → schema-v4 aggregate JSON |
| `n64-audio-decode` | Decode one raw stored wave at a caller rate → mono PCM16 WAV; render an audited-ROM effect or fixed cue alias target with proven initial-BFX control/loop semantics → stereo PCM16 WAV |
| `sfd`      | Convert SFD/PSS/BIK/PMF/TGR/SMO video → MP4                 |
| `str`      | Convert PS1 MDEC (STR) video → MP4                          |
| `vid`      | Convert THAW GameCube VID1 video → MP4                      |
| `mesh`     | Auto-detect and convert any supported mesh → glTF/Blender; `--ske` enables proven explicit skin rigs including PSP `.skin.psp` + a caller-selected plain `.ske`, exact THAW/P8/PG `.skin.xen` + `.ske.xen`, and paired P8 `.skin.ps3` + exact `.ske.ps3`; a direct physical Remix `.cut.psp` or supported Project 8 `.pak.psp` exports only its exact authored skin/rig pairs; `.col.ngc` uses a proof-bound render pool, and `--collision-overlay` opts into exact-owner or strict inline collision composition including N64 worlds, manifest-owned THUG PS2 loose/`SKATE5.WAD` raw-PRE levels, THUG2 PS2 extracted/`DATAP.WAD` levels, all 60 exact THUG2 Xbox/Windows final-build owners, and manifest-owned PSP package collision |
| `nds-mesh` | Convert DS model sets and levels → glTF; `--levels --collision-overlay` adds only exact cart-named same-container LWC owners |
| `ddm`      | Convert DDM level meshes → glTF (PSX placement + authored sky) |
| `psx-mesh` | Convert PS1 PSX model files → glTF/Blender                  |
| `psx-mesh-dump` | Dump PS1 mesh parse diagnostics → JSON              |
| `rwdff`    | Convert RenderWare DFF (.SKN) meshes → glTF/Blender         |
| `rwbsp`    | Convert RenderWare BSP levels → glTF/Blender                |
| `col`      | Convert little- or big-endian collision v8/v9/v10 → glTF/Blender |
| `ngccol`   | Inspect GameCube `.col.ngc` topology/BSP/intensity metadata → JSON (positions are external) |
| `ska`      | Parse compiled SKA, including recursive `.ska.psp`; export derived rig families → glTF/Blender (`--format`; exact cross-rig binding via `--animation-ske`, with strict THAW/P8/PG `.ske.xen` and later `.ske.ps3` accepted explicitly); `--skin` emits native THAW X360 animation and, with exact same-platform target/source rigs plus a complete map, P8 v0x28 animation on later-native X360 or P8 PS3 skins; inspect bare-CUT SKA → JSON; colliding batch names retain source-relative paths |
| `psxanim`  | Probe a PS1 character `.psx` for animation data             |
| `psx-anim-export` | Export a PS1 character `.psx` as an animated `.glb`  |
| `psx-anim-trace` | Trace PS1 animation bone transforms against an exporter or GLB |
| `psx-anim-survey` | Survey PS1 files by version and animation-table layout |
| `trg`      | Parse TRG trigger/script files → JSON                      |
| `qb`       | Decompile compiled QB scripts → `.q` source                |
| `qbkey`    | QBKey hash utilities (cross-reference, import)             |
| `glb-render` / `glb-gif` | Render `.glb` files to PNG / animated GIF     |
| `gsdump`   | Audit raw PCSX2 GS dumps and compare against screenshot PNGs |
| `thps2x-anim` | Inspect THPS2X frontend UI `.ANIM` timelines → JSON     |

#### Examples

```bash
# Extract every archive in a game directory (nested archives included)
NeversoftMultitool unpack "path/to/game" -v

# Extract a disc image (PS1 bin+cue, Dreamcast gdi, PS2/Xbox/GC iso, ...)
NeversoftMultitool archive "Tony Hawk's Pro Skater (USA).cue" -o out

# Convert a THAW PS2 character to glTF (textures + skeleton auto-discovered)
NeversoftMultitool mesh skater_muska.skin.ps2 -o out

# Convert a directory of audio files to WAV
NeversoftMultitool audio "path/to/sounds" -o out

# Inspect the unique Sound Tools bank in an N64 ROM (the bank alone has no playback rate/cue ownership)
NeversoftMultitool n64-audio-inspect game.z64 -o bank.json

# Inspect the separate ROM-global mixer/output profile for an evidence-matched audited ROM
# (22050 requested → divisor 2208 / DACRATE 2207 → 22047 returned; not a wave rate)
NeversoftMultitool n64-audio-runtime-inspect game.z64 -o runtime.json

# Resolution is fail-closed: boot SHA, country byte, pinned NTSC clock, and the
# exact raw-ROM osAiSetFrequency routine must all match the audited build.

# Inspect an explicitly paired standalone bank
NeversoftMultitool n64-audio-inspect bank.ptr.n64 --wave 000.wbk.n64 -o bank.json

# Inspect the unique Sound Tools BFX/PTR singletons and conservative initial-event metadata
NeversoftMultitool n64-audio-fx-inspect game.z64 -o effects.json

# A uniquely validated carved BFX is named .bfx.n64; standalone input still needs its PTR index space
NeversoftMultitool n64-audio-fx-inspect effects.bfx.n64 --pointer bank.ptr.n64 -o effects.json

# Inspect every strict raw cue bank in a ROM; pinned THPS2/3/Spider-Man builds also report exact compiled aliases
NeversoftMultitool n64-sfx-inspect game.z64 -o cues.json

# Inspect one extracted raw cue table with the same aggregate schema
NeversoftMultitool n64-sfx-inspect cue.sfx.n64 -o cues.json

# Render effect 4 from an audited final ROM using its exact initial wave, static pitch/rate,
# envelope, intrinsic/squared gain, linear mixer ramp, equal-power pan, and effect-aware loop (`smpl` when present)
NeversoftMultitool n64-audio-decode game.z64 --effect 4 -o effect4.wav

# Render one fixed cue alias as an isolated initial-BFX reference. Get the exact carved bank
# source and record index from n64-sfx-inspect; no-play/live-state records fail without output.
NeversoftMultitool n64-audio-decode game.z64 --cue-bank sfx/008.sfx.n64 --cue-index 39 -o cue.wav

# Or decode stored wave 221 once; 32000 Hz is caller-supplied WAV playback metadata
NeversoftMultitool n64-audio-decode game.z64 --index 221 --sample-rate 32000 -o wave221.wav

# Standalone PTR input still requires its explicit WBK payload
NeversoftMultitool n64-audio-decode bank.ptr.n64 --wave 000.wbk.n64 --index 221 --sample-rate 32000 -o wave221.wav

# Inspect GameCube collision metadata; no vertex positions are stored in this file
NeversoftMultitool ngccol models -o collision-json -v

# Render a THAW GameCube COL only when its exact scene owner proves the external position pool
NeversoftMultitool mesh anl_pigeon.col.ngc -o collision-glb

# Add that same proven surface to the scene (off by default)
NeversoftMultitool mesh anl_pigeon.skin.ngc -o scene-glb --collision-overlay

# Inspect PS2/Xbox polygon-removal sidecars without applying them to geometry
NeversoftMultitool cas models -o cas-json -v

# Inspect compiled PS2 WGT v1/v2 or Xbox WGT v1 without applying it to geometry
NeversoftMultitool wgt models -o wgt-json -v

# Decompile a compiled script
NeversoftMultitool qb level.qb -o out
```

## Architecture

The project uses multi-targeting to produce both a cross-platform CLI and a Windows GUI from a single codebase:

- **`net10.0`** — Cross-platform CLI using System.CommandLine + Spectre.Console
- **`net10.0-windows10.0.19041.0`** — WinUI 3 GUI with Mica backdrop

Shared format logic lives in `Core/` and is used by both targets. GUI code in `App/` is excluded from cross-platform builds via conditional compilation (`#if WINDOWS_GUI`).

```
src/NeversoftMultitool/
  Core/                    # Shared format logic
    BinaryIO/              # BinaryReader extensions, ImageWriter
    Formats/
      Texture/             # PSX, PVR, PS2 TEX, RW TXD, Xbox TEX, NGC decoding
      Rle/                 # RLE/BMR bitmap conversion
      Archives/            # WAD, PKR, PRE, DDX, BON, PAK extraction
      ArchiveFs/           # Read-only filesystem over any archive (nested opens)
      DiscImage/           # ISO9660/XDVDFS/GCM disc images (iso, cue, ccd, gdi)
      Audio/               # XA, VAB, VAG, ADX, KAT, SFX, PCM, SND, PSS decoding
      Mesh/                # PSX/DDM/RW/PS2/Xbox meshes → glTF
      Collision/           # COL collision meshes → glTF
      Animation/           # SKA + PSX skeletal animation
      Trg/                 # TRG level trigger/script parsing
      Qb/                  # QB compiled-script decompilation
      Video/               # SFD, STR video conversion
      Vid1/                # THAW GameCube VID1 decoder
      GsDump/              # Software GS replay (PCSX2 .gs validation)
  CLI/                     # Command-line interface
  App/                     # WinUI 3 GUI (Windows only)
    Tabs/                  # One tab per format family
```

## Code Guardrails

- C# files should stay under a soft 500-line limit. Existing exceptions are tracked in repo-policy tests and should be reduced over time instead of adding new ones.
- `partial class` usage should stay limited to UI XAML code-behind and cases where source generation requires it, such as `[GeneratedRegex]`.

## Acknowledgements

This project contains code derived from or informed by:

- [io_thps_scene](https://github.com/denetii/io_thps_scene) — Blender plugin for Tony Hawk's Pro Skater formats, used as reference for PSX/PS2 model, collision, and texture parsing.
- [psx_extractor](https://github.com/krystalgamer/spidey-tools/tree/master/psx_extractor) — Spider-Man PC PSX extractor, used as reference for 16-bit texture decoding.
- [Rawtex](https://zenhax.com/viewtopic.php?t=7099) — Multipurpose raw texture converter, used as reference for PowerVR palette type handling.
- [RLE-GIMP-Plugin](https://github.com/Daniel-McCarthy/RLE-GIMP-Plugin) — GIMP plugin for Neversoft RLE/BMR files, used as reference for the PS1 RLE format.
- [jPSXdec](https://github.com/m35/jpsxdec) — PlayStation 1 media decoder/converter in Java, used as reference for XA ADPCM and MDEC video decoding.
- [KAT2WAV](https://github.com/DCxDemo/KAT2WAV) — Dreamcast KAT soundbank extractor, used as reference for KAT format understanding.
- [Hed-Extract](https://github.com/Daniel-McCarthy/Hed-Extract) — PSP Tony Hawk's Project 8 HED/WAD extractor/packer, used as format reference for HED archive extraction.
- [thps2-tools](https://github.com/JayFoxRox/thps2-tools) — THPS2 WAD/HED extraction script, used as reference for WAD archive format.
- [NxTools](https://gitgud.io/Fretworks/NxTools) — Blender plugin for Neversoft game assets, used as format reference for Xbox/THAW scene and texture parsing.
- [Queen-Bee](https://github.com/Nanook/Queen-Bee) — Guitar Hero/Tony Hawk PAK/QB editor, used as reference for PAK archive entry format.
- [librw](https://github.com/aap/librw) — RenderWare engine re-implementation, used as reference for RW TXD/DFF/BSP formats.
- [PCSX2](https://github.com/PCSX2/pcsx2) — PlayStation 2 emulator, used as reference for GS pixel-format, swizzle, and blend semantics.

### Previous Versions

This tool was originally two separate Python/PyQt5 tools:

- [Neversoft Bitmap Converter](https://github.com/slfx77/neversoft_bitmap_converter)
- [PSX Texture Extractor](https://github.com/slfx77/psx_texture_extractor)
