# Formats in v1.3.4

The tables below summarize the functionality documented for v1.3.4. Coverage varies by game, platform, and asset; a listed format or game does not mean every asset or GUI workflow has been verified. These historical descriptions are not a new GUI verification report.

## Textures

| Format        | Description                                                                     | Games                                   |
| ------------- | ------------------------------------------------------------------------------- | --------------------------------------- |
| PSX (PS1)     | 4-bit / 8-bit paletted textures → PNG                                           | Apocalypse, THPS1/2, Spider-Man                          |
| PSX (Xbox/DC) | 16-bit PowerVR textures (twiddled, VQ, rectangle) → PNG/DDS                     | THPS2X, Spider-Man DC, THPS2 DC         |
| PVR           | Standalone Dreamcast GBIX+PVRT textures (ARGB1555, RGB565, ARGB4444) → PNG/DDS  | THPS2 DC, Spider-Man DC                 |
| RLE / BMR / ZLB | Neversoft RLE bitmaps — RGBA5551 (PS1), BMP-wrapped 24-bit RGB (DC), gzip ZLB | PS1 / Dreamcast titles                              |
| BMP / TGA     | Standard bitmaps as shipped on disc (incl. 32-bit TGA alpha) → PNG              | THPS1/2, THPS3+, Spider-Man             |
| PS2 TEX / IMG | Version-tagged GS textures (PSMCT32/16, PSMT8/4, CLUT swizzle) → PNG            | THPS4, THUG, THUG2, THAW                |
| RW TXD        | RenderWare 3.x Texture Dictionaries (PS2-native rasters) → PNG                  | THPS3 PS2                               |
| Xbox TEX / IMG| DXT1/DXT5, paletted, and raw BGRA textures → PNG                                | THUG2 Xbox/PC                           |
| NGC TEX       | GameCube texture dictionaries → PNG                                             | THAW GameCube                           |

## Archives

| Format    | Description                                                        | Games                             |
| --------- | ----------------------------------------------------------------- | --------------------------------- |
| WAD + HED | Paired archive/index format                                       | Apocalypse, THPS series           |
| PKR3      | Compressed archive format                                         | Spider-Man PC                     |
| PRE       | Simple flat archive format (plain + compressed PRE3/PRX)          | THPS1 PS1, THPS2 PS1/DC, THPS3+   |
| DDX       | Xbox texture archives containing DDS files                        | THPS2X                            |
| BON       | Dreamcast v1 (PVR → PNG) and Xbox v3/v4 (raw DDS)                 | THPS2 DC, THPS2X                  |
| PAK       | Neversoft PAK archives (+ companion .pab data)                    | THUG2, THAW, Guitar Hero (PS2)    |
| Disc images | ISO9660 / Xbox XDVDFS / GameCube GCM filesystems from .iso, .bin+.cue, .img+.ccd, and Dreamcast .gdi dumps; PS1 STR/XA streams extract losslessly (2336-byte sectors) and CD audio tracks extract as WAV | PS1, PS2, Xbox, GameCube, Dreamcast |

The **Game Unpacker** recursively extracts supported archives under a directory in one pass — including nested archives (a disc image containing WADs, a WAD containing PREs, a PAK inside a WAD) — reproducing the game's on-disc directory tree.

## Audio

| Format | Description                                                     | Games                        |
| ------ | -------------------------------------------------------------- | ---------------------------- |
| XA     | PS1 ADPCM audio (sectored and raw) → WAV                       | Apocalypse, THPS1/2, Spider-Man               |
| VAB    | PS1 sound bank (multi-sample) → WAV                            | Apocalypse, THPS1/2, Spider-Man               |
| VAG    | PS2 SPU-ADPCM (headered + headerless; music streams decode as stereo 48 kHz) → WAV | THPS3+ PS2                    |
| PSS    | Headerless SPU-ADPCM → WAV                                     | Spider-Man PC, THPS3+ PS2     |
| ADX    | CRI Middleware audio → WAV                                     | THPS2 DC, Spider-Man DC       |
| KAT    | Dreamcast audio soundbank (ADPCM + PCM) → WAV                  | THPS2 DC, Spider-Man DC       |
| SFX    | Dreamcast cue banks (resolves companion KAT/VAB samples) → WAV | THPS2 DC, Spider-Man DC       |

The **Audio Converter** offers in-app playback with a seekable timeline for the whole file or individual bank samples.

## 3D Models & Animation

| Format          | Description                                                                | Games                        |
| --------------- | ------------------------------------------------------------------------- | ---------------------------- |
| PSX mesh        | PS1 level geometry (`_g.psx`) → glTF (.glb) with vertex colors            | THPS1/2, Spider-Man, Apoc.   |
| DDM             | Xbox level geometry → glTF with materials, textures, lights, PSX placement | THPS2X                      |
| RW DFF          | RenderWare 3.x skinned meshes (.SKN) → glTF with skeleton                  | THPS3 PS2                    |
| RW BSP          | RenderWare 3.x world/level geometry → glTF                                 | THPS3 PS2                    |
| COL             | Collision meshes (.col.xbx/.wpc/.ps2) → glTF                              | THUG, THUG2, THAW           |
| Xbox MDL / SKIN | Native Xbox/PC scene meshes → glTF                                         | THUG2, THAW                 |
| PS2 MDL / SKIN  | Native PS2 scene meshes (incl. `.iskin.ps2`) → glTF                       | THPS4, THUG, THUG2          |
| PS2 GEOM        | Pre-compiled CGeomNode render trees (`.geom.ps2`) → glTF                  | THPS4, THUG, THUG2          |
| THAW skin/zone  | Pre-compiled VIF/DMA skins + worldzone level PAKs → glTF                  | THAW PS2                    |
| SKE / SKA       | Cross-platform skeletons + bone animations → glTF animation tracks        | THPS4, THUG, THUG2          |
| PSX animation   | PS1 character skeletal animation → animated glTF (.glb / .gif)            | THPS1/2, Spider-Man, Apoc.   |

Mesh conversion writes glTF (.glb), and — where a Blender helper is configured — Blender (.blend) scenes. Skinned meshes export with joints, weights, and inverse-bind matrices. The **Meshes & Characters** tab renders models and plays back animations in-app with a play/pause/seek transport, exports animated GLB, Blender scenes, or GIF renders, and can render any previewed model to PNG stills or animated GIF with the built-in headless rasterizer.

## Scripts & Levels

| Format | Description                                                                  | Games                     |
| ------ | --------------------------------------------------------------------------- | ------------------------- |
| TRG    | Level trigger/script files → JSON (spawns, camera paths, rails, bytecode)   | Apocalypse, Spider-Man, THPS |
| QB     | Compiled Neversoft game scripts (`.qb`) → decompiled `.q` source           | THPS3–THUG2               |

## Video

| Format | Description                                            | Games                        |
| ------ | ----------------------------------------------------- | ---------------------------- |
| SFD    | CRI Sofdec (MPEG-1 + ADX) → MP4 (requires ffmpeg)     | Dreamcast titles             |
| STR    | PS1 MDEC video streams → MP4 (pure C# decoder)        | Apocalypse, Spider-Man, THPS1/2 |
| VID1   | THAW GameCube movie container (MPEG-4) → MP4          | THAW GameCube                |

The documented video formats have in-app playback in the **Video Converter** tab — STR and VID1 stream directly through their native decoders (with seek support); SFD/PSS/BIK convert on first preview and cache on disk so later previews start instantly.

## Games Listed for v1.3.4

These game/platform combinations were listed in the release documentation. This is not a claim of complete game support or exhaustive GUI testing. See the format-specific scope above.

- Apocalypse (PS1, 1998)
- Tony Hawk's Pro Skater (PS1, 1999)
- Spider-Man (PS1 / Dreamcast / PC, 2000–2001)
- Tony Hawk's Pro Skater 2 (PS1 / Dreamcast, 2000)
- Spider-Man 2: Enter Electro (PS1, 2001)
- Tony Hawk's Pro Skater 2X (Xbox, 2001)
- Tony Hawk's Pro Skater 3 (PS2, 2001)
- Tony Hawk's Pro Skater 4 (PS2, 2002)
- Tony Hawk's Underground (PS2, 2003)
- Tony Hawk's Underground 2 (PS2 / Xbox / Windows, 2004)
- Tony Hawk's American Wasteland (PS2 / GameCube / PC, 2005–2006)

Later PS2 titles (Project 8, 2006; Proving Ground, 2007) reuse the same engine
formats — textures and simpler meshes convert, but their character meshes use a
strip layout that isn't reconstructed correctly yet, and their collision format
is a newer unsupported version. They are not validated targets.
