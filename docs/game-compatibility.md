# Game compatibility

<!-- game-compatibility:begin -->

**The target is Supported for every applicable game build and media type, alongside the six framework milestones.** Ratings cover NMT’s normal product workflows. The inventory covers Tony Hawk titles, games Neversoft developed, and games that use a Neversoft-developed engine. Media is available for 199 builds across 59 game/platform combinations. Each catalogued handset package, demo, prototype and revision has its own row.

| Rating | Meaning |
|---|---|
| S · Supported | The build’s applicable media can be opened, viewed or played, and exported through the ordinary workflow. Representative real assets have been checked and no material gap is known within that cell’s stated scope. |
| P · Partial | At least one part works for the build. Coverage, fidelity, or verification of the end-user workflow is incomplete. For some movies the established part is discovery alone. |
| CLI | A dedicated command has verified output. The complete GUI workflow is open. |
| No | A known missing implementation prevents the workflow. |
| ? · Unverified | The available evidence is insufficient to rate this build and media type. |
| N/A | An audit of the original build establishes that it has no applicable media of this type. |

**Columns.** Archives covers browsing and extraction. Images includes textures, bitmaps and sprites. Audio includes sounds and music. Video means prerecorded movies. Meshes covers individual 3D assets. Actors covers the named characters, appearances and portraits present in a game. Animation covers playback and usable export of the source motions. Levels includes the native 2D or 3D view, sky and placed objects where present. Collision covers authored surfaces and their placement against the level. Scripts covers game scripts that NMT can browse and represent.

### Current work

1. **American Sk8land, DS — Actors.** The US cartridge yields portraits for all 12 playable skaters. Tony’s full-body render includes his board and character-select pose. The direct Blender export reproduced his 88 selection poses. All 1,452 body and board corner normals stayed within 0.26° of the DS directions on every frame, including after reopening the file. His rig remains editable. The separate GLB carries the body and board animation. Live Models-tab playback still needs checking. [DS levels and actor placement](development-status.md#nintendo-ds-levels-from-install-folders)
2. **Proving Ground, PS3 — Meshes and Levels.** Tony’s retail PS3 skin renders in the Windows viewer’s offscreen path. The Linux GLB export has 6,297 triangles and resolves all 13 base-color bindings from the local and global texture banks. Tony’s direct `.blend` export was reopened with all three original upper-body diffuse layers packed and their sampler bindings available on editable nodes. NMT's internal model retains all five packed vertex attribute pairs from Tony's torso in triangle-corner order. The original RSX vertex program packs five UV inputs into three interpolators. Runtime binding of four physical torso pairs and the layered composite remain open. [Torso shader findings](#proving-ground-ps3-torso-shader). The retail ordinary material pass rejects alpha at or below Tony’s hair references of 1/255 and 25/255. The native diffuse preview and editable Blender shader apply the strict cutoff. The blended draw’s depth write and its ordering still need Windows renderer qualification. [Hair coverage](#proving-ground-ps3-hair-coverage). BW Bridge renders with geometry and base textures. Its direct Blender export packs both normal inputs, the blend map and all six reflection cube faces. Live ripples and the authored blend and depth state remain open. Bedroom opens and renders from the retail park data, including the triangles with eight nonfinite source UV components. [Console format coverage](corpus-robustness.md#platform-and-engine-matrix)
3. **American Wasteland, PS2 — Levels.** The CPU preview applies the corrected draw order for the reported grass, mud, street markings and facade, and the authored depth for the concrete shadow. The candidate adds an ordered Direct3D 12 framebuffer for eligible scenes in the interactive Levels view. Offscreen WARP checks cover the reported window and asphalt views. The Windows app and portable CLI build with Full analyzers. The full-size window view failed on RTX 4080 with a Direct3D device hang. Interactive frame times and a comparison with the matching retail multiplayer frame remain pending. [WorldZone rendering](formats/thaw-worldzone-mdl.md) · [Santa Monica](development-status.md#american-wasteland-ps2-santa-monica-pier)
4. **Handheld and mobile — Actors, Animation and Levels.** Bring verified source exports into the relevant galleries and exercise browse, playback and export. The DS roster, PSP menu art and J2ME sprite rigs need different handling. [Mobile feature evidence](formats/mobile-parity.md) · [GBA capability matrix](formats/gba-tony-hawk-support.md#capability-matrix)
5. **Downhill Jam and Proving Ground, Wii — Archives.** The source-linked archive browser opened 634 standalone PAKs and matched every member range to the retail table. The raw sound banks use a separate layout. The published Windows CLI extracted 1,076 files across eight retail Wii and GameCube archives, with all payloads matching their original ranges. The Windows Explore check is pending. [Standalone Nintendo PAK archives](development-status.md#standalone-nintendo-pak-archives)

### Build ratings

The 52 catalogued Project 8 and 63 Proving Ground J2ME packages contain 2D scene, sprite and pose data. The bundled and loose resource audits found no separately authored 3D mesh assets in these packages. The 1,279 class files also contain no references to the scanned handset 3D APIs. [Project 8 resource audit](formats/mobile-p8-video-audit.md#complete-inventory) · [Proving Ground resource audit](formats/mobile-pg-animation.md#prerecorded-video-applicability)

Media is pending for the April 17, 2000 Dreamcast Pro Skater disc and the four Disney’s Extreme Skate Adventure platform releases. The PS2 Pro Skater 4 demo is counted under its own title. The August 8, 2002 date identifies the Kelly Slater host disc. Its `THPS4` directory contains the demo executable `SLUS_205.04` and the recognized movie `MOVIES/NSLOGO.PSS`. [Mobile scope](formats/mobile-corpus-scope.md)

<details>
<summary>Apocalypse (1 build)</summary>

| Platform | Build | Archives | Images | Audio | Video | Meshes | Actors | Animation | Levels | Collision | Scripts |
|---|---|---|---|---|---|---|---|---|---|---|---|
| PS1 | 1998-10-13, Final | P | P | P | P | P | ? | P | P | P | P |

</details>

<details>
<summary>Disney's Extreme Skate Adventure (4 builds)</summary>

| Platform | Build | Archives | Images | Audio | Video | Meshes | Actors | Animation | Levels | Collision | Scripts |
|---|---|---|---|---|---|---|---|---|---|---|---|
| GBA | Retail · media missing | ? | ? | ? | ? | ? | ? | ? | ? | ? | ? |
| GameCube | Retail · media missing | ? | ? | ? | ? | ? | ? | ? | ? | ? | ? |
| PS2 | Retail · media missing | ? | ? | ? | ? | ? | ? | ? | ? | ? | ? |
| Xbox | Retail · media missing | ? | ? | ? | ? | ? | ? | ? | ? | ? | ? |

</details>

<details>
<summary>Spider-Man (8 builds)</summary>

| Platform | Build | Archives | Images | Audio | Video | Meshes | Actors | Animation | Levels | Collision | Scripts |
|---|---|---|---|---|---|---|---|---|---|---|---|
| Dreamcast | 2001-1-16, Prototype | P | P | P | P | P | ? | P | P | P | P |
| N64 | 2000-11-21, Final | P | P | P | ? | P | ? | P | P | P | ? |
| Windows | 2001-8-20, Final | P | P | P | P | P | ? | P | P | P | P |
| PS1 | 1999-12-15, Prototype | ? | ? | ? | P | P | ? | ? | P | P | P |
| PS1 | 2000-2-4, Prototype | ? | ? | ? | P | P | ? | ? | P | P | P |
| PS1 | 2000-4-29, Prototype | ? | ? | ? | P | P | ? | ? | P | P | P |
| PS1 | 2000-6-12, Prototype | ? | ? | ? | P | P | ? | ? | P | P | P |
| PS1 | 2000-9-1, Final | P | P | P | P | P | ? | P | P | P | P |

</details>

<details>
<summary>Spider-Man 2 - Enter Electro (3 builds)</summary>

| Platform | Build | Archives | Images | Audio | Video | Meshes | Actors | Animation | Levels | Collision | Scripts |
|---|---|---|---|---|---|---|---|---|---|---|---|
| PS1 | 2001-8-13, Prototype | ? | ? | ? | P | P | ? | ? | P | P | P |
| PS1 | 2001-8-15, Final | P | P | P | P | P | ? | P | P | P | P |
| PS1 | 2001-9-28, Rev1 | ? | ? | ? | P | P | ? | ? | P | P | P |

</details>

<details>
<summary>Tony Hawk's American Sk8land (2 builds)</summary>

| Platform | Build | Archives | Images | Audio | Video | Meshes | Actors | Animation | Levels | Collision | Scripts |
|---|---|---|---|---|---|---|---|---|---|---|---|
| DS | 2005-10-1, Final | P | P | P | P | P | P | P | P | P | ? |
| GBA | 2005-10, Final | P | P | P | ? | P | P | P | P | P | ? |

</details>

<details>
<summary>Tony Hawk's American Wasteland (11 builds)</summary>

| Platform | Build | Archives | Images | Audio | Video | Meshes | Actors | Animation | Levels | Collision | Scripts |
|---|---|---|---|---|---|---|---|---|---|---|---|
| GameCube | 2005-8-22, Final | P | P | P | P | P | ? | P | P | P | ? |
| J2ME | 2005-10-28, Final; 1.2.67 | P | P | P | N/A | ? | CLI | CLI | CLI | ? | ? |
| J2ME | 2005-11-9, Final; 1.0.83-1330e9a8 | P | P | P | N/A | ? | CLI | CLI | CLI | ? | ? |
| J2ME | 2005-11-9, Final; 1.0.83-894f0151 | P | P | P | N/A | ? | CLI | CLI | CLI | ? | ? |
| J2ME | 2005-11-9, Final; 1.0.83-cd9d532f | P | P | P | N/A | ? | CLI | CLI | CLI | ? | ? |
| J2ME | 2005-12-10, Final; 1.0.83 | P | P | P | N/A | ? | CLI | CLI | CLI | ? | ? |
| J2ME | 2007-6-9, Final; 1.0.83 | P | P | P | N/A | ? | CLI | CLI | CLI | ? | ? |
| J2ME | 2007-9-17, Final; 1.2.67 | P | P | P | N/A | ? | CLI | CLI | CLI | ? | ? |
| Windows | 2006-3-1, Final | P | P | P | P | P | ? | P | P | P | ? |
| PS2 | 2005-8-22, Final | P | P | P | P | P | ? | P | P | P | ? |
| Xbox 360 | 2005-10-29, Final | P | P | P | P | P | P | P | P | P | ? |

</details>

<details>
<summary>Tony Hawk's Downhill Jam (11 builds)</summary>

| Platform | Build | Archives | Images | Audio | Video | Meshes | Actors | Animation | Levels | Collision | Scripts |
|---|---|---|---|---|---|---|---|---|---|---|---|
| DS | 2006-10-24, Final | P | P | P | P | P | ? | P | P | P | ? |
| GBA | 2006-10-24, Final | P | P | P | ? | P | P | P | P | P | ? |
| J2ME | 2007-10-14, Final; 1.0.2 | P | P | P | N/A | CLI | CLI | CLI | P | ? | ? |
| J2ME | 2007-6-13, Final; 1.0.2-2c407eb7 | P | P | P | N/A | CLI | CLI | CLI | P | ? | ? |
| J2ME | 2007-6-13, Final; 1.0.2-f61464d7 | P | P | P | N/A | CLI | CLI | CLI | P | ? | ? |
| J2ME | 2007-7-15, Final; 1.0.2 | P | P | P | N/A | CLI | CLI | CLI | P | ? | ? |
| J2ME | 2007-7-6, Final; 1.0.2 | P | P | P | N/A | CLI | CLI | CLI | P | ? | ? |
| J2ME | 2007-9-9, Final; 1.0.2 | P | P | P | N/A | CLI | CLI | CLI | P | ? | ? |
| J2ME | 2009-2-3, Final; 1.0.2 | P | P | P | N/A | CLI | CLI | CLI | P | ? | ? |
| J2ME | Final; 1.0.2 | P | P | P | N/A | CLI | CLI | CLI | P | ? | ? |
| Wii | 2006-11-19, Final | P | P | P | P | P | ? | ? | P | P | ? |

</details>

<details>
<summary>Tony Hawk's Pro Skater (6 builds)</summary>

| Platform | Build | Archives | Images | Audio | Video | Meshes | Actors | Animation | Levels | Collision | Scripts |
|---|---|---|---|---|---|---|---|---|---|---|---|
| Dreamcast | 2000-4-17, Final · media missing | ? | ? | ? | ? | ? | ? | ? | ? | ? | ? |
| GBC | 2000-3, Final | P | P | P | ? | ? | CLI | P | P | P | CLI |
| N-Gage | 2003-10-1, Final | P | P | P | N/A | CLI | CLI | CLI | CLI | CLI | ? |
| N64 | 2000-3, Final | P | P | P | ? | P | ? | P | P | P | ? |
| PS1 | 1999-1-4, Prototype | ? | ? | ? | P | P | ? | ? | P | P | P |
| PS1 | 1999-8-22, Final | P | P | P | P | P | P | P | P | P | P |

</details>

<details>
<summary>Tony Hawk's Pro Skater 2 (8 builds)</summary>

| Platform | Build | Archives | Images | Audio | Video | Meshes | Actors | Animation | Levels | Collision | Scripts |
|---|---|---|---|---|---|---|---|---|---|---|---|
| Dreamcast | 2000-10-11, Final | P | P | P | P | P | ? | P | P | P | P |
| GBA | 2001-6-11, Final | P | P | P | ? | P | P | P | P | P | ? |
| GBC | 2000-11, Final | P | P | P | ? | ? | CLI | P | P | P | ? |
| N64 | 2001-8-21, Final | P | P | P | ? | P | ? | P | P | P | ? |
| PS1 | 2000-3-29, Prototype | ? | ? | ? | P | P | ? | ? | P | P | P |
| PS1 | 2000-5-9, Demo | ? | ? | ? | P | P | ? | ? | P | P | P |
| PS1 | 2000-6-2, Prototype | ? | ? | ? | ? | P | ? | ? | P | P | ? |
| PS1 | 2000-9-19, Final | P | P | P | P | P | P | P | P | P | P |

</details>

<details>
<summary>Tony Hawk's Pro Skater 2X (1 build)</summary>

| Platform | Build | Archives | Images | Audio | Video | Meshes | Actors | Animation | Levels | Collision | Scripts |
|---|---|---|---|---|---|---|---|---|---|---|---|
| Xbox | 2001-11-3, Final | P | P | P | P | P | ? | P | P | P | ? |

</details>

<details>
<summary>Tony Hawk's Pro Skater 3 (5 builds)</summary>

| Platform | Build | Archives | Images | Audio | Video | Meshes | Actors | Animation | Levels | Collision | Scripts |
|---|---|---|---|---|---|---|---|---|---|---|---|
| GBA | 2002-1-12, Final | P | P | P | ? | P | P | P | P | P | ? |
| GBC | 2001-11, Final | P | P | P | ? | ? | CLI | P | P | P | ? |
| N64 | 2002-8-20, Final | P | P | P | ? | P | ? | P | P | P | ? |
| PS2 | 2001-10-25, Final | P | P | P | P | P | P | P | P | P | P |
| PS1 | 2001-10-3, Final | P | P | P | P | P | P | P | P | P | P |

</details>

<details>
<summary>Tony Hawk's Pro Skater 4 (7 builds)</summary>

| Platform | Build | Archives | Images | Audio | Video | Meshes | Actors | Animation | Levels | Collision | Scripts |
|---|---|---|---|---|---|---|---|---|---|---|---|
| GBA | 2002-10-23, Final | P | P | P | ? | P | P | P | P | P | ? |
| J2ME | 2006-4-1, Final; 1.0.0 | P | P | N/A | N/A | N/A | P | P | S | ? | ? |
| Windows | 2003-7-18, Final | P | P | P | P | P | P | P | P | P | P |
| PS2 | 2002-8-8, Demo (host disc date) | ? | ? | ? | P | ? | ? | ? | ? | ? | ? |
| PS2 | 2002-9-30, Final | P | P | P | P | P | P | P | P | S | P |
| PS1 | 2002-9-28, Final | P | P | P | P | P | P | P | P | P | P |
| Zodiac | 2005-4-5, Final | P | P | P | N/A | CLI | CLI | CLI | P | CLI | ? |

</details>

<details>
<summary>Tony Hawk's Project 8 (57 builds)</summary>

| Platform | Build | Archives | Images | Audio | Video | Meshes | Actors | Animation | Levels | Collision | Scripts |
|---|---|---|---|---|---|---|---|---|---|---|---|
| J2ME | 2006-10-19, Final; 01.01.01-085129bd | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2006-10-19, Final; 01.01.01-eee58304 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2006-10-19, Final; 1.1.1-04668905 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2006-10-19, Final; 1.1.1-12668a82 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2006-10-19, Final; 1.1.1-27d10435 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2006-10-19, Final; 1.1.1-52f3c203 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2006-10-19, Final; 1.1.1-8d076e5b | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2006-10-19, Final; 1.1.1-a9652baf | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2006-10-19, Final; 1.1.1-c8579f60 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2006-10-19, Final; 1.1.1-e4ffc1b3 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2006-11-10, Final; 1.1.5-0e6c0d88 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2006-11-10, Final; 1.1.5-c80d5b8c | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2006-11-13, Final; 1.1.6 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2006-11-13, Final; 1.1.7 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2006-11-14, Final; 1.1.7 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2006-11-15, Final; 1.1.6 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2006-11-15, Final; 1.1.7 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2006-11-17, Final; 1.1.7 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2006-11-2, Final; 1.1.4 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2006-11-2, Final; 1.1.5-75045703 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2006-11-2, Final; 1.1.5-8b82fd1a | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2006-11-2, Final; 1.1.5-f65b6d14 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2006-11-21, Final; 1.1.8 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2006-11-21, Final; 1.1.9 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2006-11-24, Final; 1.2.0 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2006-11-28, Final; 1.2.0 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2006-11-29, Final; 1.1.9 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2006-11-3, Final; 01.01.02 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2006-11-3, Final; 1.1.2 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2006-11-3, Final; 1.1.5 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2006-11-30, Final; 1.1.6 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2006-11-30, Final; 1.1.9 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2006-11-30, Final; 1.2.0 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2006-11-30, Final; 1.2.1 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2006-11-30, Final; 1.2.2 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2006-11-8, Final; 1.1.5-9b76068d | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2006-11-8, Final; 1.1.5-c6eb8a3a | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2006-12-1, Final; 1.2.2 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2006-12-4, Final; 1.1.6-08741d4d | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2006-12-4, Final; 1.1.6-258fa2e0 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2006-12-4, Final; 1.2.2 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2006-12-5, Final; 1.2.4 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2006-12-6, Final; 1.1.7 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2006-12-6, Final; 1.2.2 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2006-12-7, Final; 1.1.7 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2007-2-21, Final; 1.2.6 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2007-2-23, Final; 1.2.9 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2007-2-7, Final; 1.1.7 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2007-3-1, Final; 1.2.9 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2007-3-18, Final; 1.1.7 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2008-11-28, Final; 1.1.1 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2009-12-15, Final; 1.0 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| PS2 | 2006-9-22, Final | P | P | P | P | P | ? | P | P | P | ? |
| PS3 | 2006-10-6, Final | P | P | P | P | P | P | P | P | ? | ? |
| PSP | 2006-10-15, Final | P | P | P | P | P | CLI | P | P | P | ? |
| PSP | 2007-2-17, Rev1 | P | P | P | P | P | CLI | P | P | P | ? |
| Xbox 360 | 2006-11-7, Final | P | P | P | P | P | P | P | ? | ? | ? |

</details>

<details>
<summary>Tony Hawk's Proving Ground (68 builds)</summary>

| Platform | Build | Archives | Images | Audio | Video | Meshes | Actors | Animation | Levels | Collision | Scripts |
|---|---|---|---|---|---|---|---|---|---|---|---|
| DS | 2007-8-13, Final | P | P | P | P | P | ? | P | P | P | ? |
| J2ME | 2008-7-17, Final; 01.00.05 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2008-7-25, Final; 01.00.00 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2008-7-28, Final; 01.00.00 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2008-7-30, Final; 01.00.09-1768d8c6 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2008-7-30, Final; 01.00.09-4563f5ac | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2008-7-30, Final; 01.00.09-e208508b | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2008-7-30, Final; 01.00.09-f236c953 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2008-7-30, Final; 01.00.41 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2008-7-31, Final; 01.00.09-a08bf723 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2008-7-31, Final; 01.00.09-be22fd23 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2008-7-31, Final; 01.00.09-cbddc440 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2008-7-31, Final; 01.00.44 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2008-8-1, Final; 01.00.00 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2008-8-1, Final; 01.00.09-983ce532 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2008-8-1, Final; 01.00.09-b4ce2a6a | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2008-8-1, Final; 01.00.09-bb19ca3c | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2008-8-11, Final; 01.00.11-52bd9a17 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2008-8-11, Final; 01.00.11-808cfaf3 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2008-8-18, Final; 01.00.13 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2008-8-7, Final; 01.00.10 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2008-8-9, Final; 01.00.00 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2008-9-15, Final; 01.00.00 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2008-9-17, Final; 1.0 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2009-7-10, Final; 01.00.00-0d805183 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2009-7-10, Final; 01.00.00-2aea7e96 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2009-7-10, Final; 01.00.00-37627a79 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2009-7-10, Final; 01.00.00-5b2de420 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2009-7-10, Final; 01.00.00-71b8500e | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2009-7-10, Final; 01.00.00-74e0a898 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2009-7-10, Final; 01.00.00-7882f010 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2009-7-10, Final; 01.00.00-89b5e88f | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2009-7-10, Final; 01.00.00-aeab118a | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2009-7-10, Final; 01.00.00-b65b8330 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2009-7-10, Final; 01.00.00-bde808d5 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2009-7-10, Final; 01.00.01-20ecbf69 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2009-7-10, Final; 01.00.01-da886998 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2009-7-10, Final; 01.00.05 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2009-7-10, Final; 01.00.09-06fc12bb | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2009-7-10, Final; 01.00.09-10adc64b | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2009-7-10, Final; 01.00.09-15ad4b46 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2009-7-10, Final; 01.00.09-4d692454 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2009-7-10, Final; 01.00.09-5d860c0b | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2009-7-10, Final; 01.00.09-9918f84d | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2009-7-10, Final; 01.00.09-9e539a05 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2009-7-10, Final; 01.00.09-afb09d32 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2009-7-10, Final; 01.00.09-b71664a4 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2009-7-10, Final; 01.00.09-ccede1f4 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2009-7-10, Final; 01.00.09-cfd3cd49 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2009-7-10, Final; 01.00.09-ed8337e9 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2009-7-10, Final; 01.00.10-3d21d5de | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2009-7-10, Final; 01.00.10-7a90c4a5 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2009-7-10, Final; 01.00.10-c9ee04b5 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2009-7-10, Final; 01.00.10-d0b504e6 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2009-7-10, Final; 01.00.11-3b1ce2c7 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2009-7-10, Final; 01.00.11-43074a14 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2009-7-10, Final; 01.00.11-4454f88d | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2009-7-10, Final; 01.00.11-b9ebf58a | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2009-7-10, Final; 01.00.13 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2009-7-10, Final; 01.00.41 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2009-7-10, Final; 01.00.42 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2009-7-10, Final; 01.00.44 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2009-7-10, Final; 01.00.52 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| J2ME | 2009-8-4, Final; 01.00.11 | P | P | P | N/A | N/A | CLI | CLI | CLI | ? | ? |
| PS2 | 2007-9-2, Final | P | P | P | P | P | ? | P | P | P | ? |
| PS3 | 2007-8-31, Final | ? | P | P | P | P | ? | ? | P | ? | ? |
| Wii | 2007-10-16, Final | P | P | P | P | P | ? | ? | P | P | ? |
| Xbox 360 | 2007-8-30, Final | ? | P | P | P | ? | ? | ? | ? | ? | ? |

</details>

<details>
<summary>Tony Hawk's Underground (5 builds)</summary>

| Platform | Build | Archives | Images | Audio | Video | Meshes | Actors | Animation | Levels | Collision | Scripts |
|---|---|---|---|---|---|---|---|---|---|---|---|
| GBA | 2003-10-27, Final | P | P | P | ? | P | P | P | P | P | ? |
| J2ME | 2003-11-14, Final; 1.1.7 | P | P | P | N/A | ? | CLI | CLI | CLI | ? | ? |
| J2ME | 2003-12-3, Final; 1.53 | P | P | P | N/A | ? | CLI | CLI | CLI | ? | ? |
| J2ME | 2004-2-15, Final; 1.68.0 | P | P | P | N/A | ? | CLI | CLI | CLI | ? | ? |
| PS2 | 2003-10-2, Final | P | P | P | P | P | ? | P | P | P | P |

</details>

<details>
<summary>Tony Hawk's Underground 2 (5 builds)</summary>

| Platform | Build | Archives | Images | Audio | Video | Meshes | Actors | Animation | Levels | Collision | Scripts |
|---|---|---|---|---|---|---|---|---|---|---|---|
| GBA | 2004-10-4, Final | P | P | P | ? | P | P | P | P | P | ? |
| J2ME | 2005-6-13, Demo | P | ? | ? | ? | ? | ? | ? | ? | ? | ? |
| Windows | 2004-10-5, Final | P | P | P | P | P | P | P | P | P | P |
| PS2 | 2004-8-22, Final | P | P | P | P | P | ? | P | P | P | P |
| Xbox | 2004-8-25, Final | P | P | P | P | P | P | P | P | P | P |

</details>

<details>
<summary>Tony Hawk's Underground 2 Remix (1 build)</summary>

| Platform | Build | Archives | Images | Audio | Video | Meshes | Actors | Animation | Levels | Collision | Scripts |
|---|---|---|---|---|---|---|---|---|---|---|---|
| PSP | 2005-2-15, Final | P | P | P | P | P | P | P | P | P | ? |

</details>

<details>
<summary>Tony Hawk's Underground Level Pack (1 build)</summary>

| Platform | Build | Archives | Images | Audio | Video | Meshes | Actors | Animation | Levels | Collision | Scripts |
|---|---|---|---|---|---|---|---|---|---|---|---|
| J2ME | 2004-6-6, Final; 1.1.5 | P | P | P | N/A | ? | CLI | CLI | CLI | ? | ? |

</details>

### Reading the ratings

- **THPS4 J2ME levels.** On November 29, 2026, Windows development build `a5d8885d` opened the original 1.0.0 JAR in Explore. Maps found both authored levels, `alc` and `cal`. Each preview showed the rider at the reset position. Both 176 × 208 PNGs saved with **Export image as PNG** matched independent composites of the original background and rider sprite, pixel for pixel. The Linux CLI produced the same pixels for both levels. The Windows build truncates the archive paths in its Level column. [Game assets and reference composition](formats/mobile-thps4-j2me.md)
- **THPS4 J2ME sprites and animation.** The retail JAR contains 14 sprite sets and 80 sequences. NMT’s command-line exporter reproduces all 287 visible sprites and all 750 aligned sequence frames, including transparent frames where the handset requested an empty clip. The Images gallery’s source reader exposes the 287 visible sprites. Runtime sequence selection and playback timing remain open. [Original draw routine and exported frames](formats/mobile-thps4-j2me.md#integrity-and-verification)
- **American Wasteland J2ME rider.** Models now offers the original sprite rider from an installed folder, loose `game.0`, or original JAR. Choose one of 32 clips, an authored key or a signed time in milliseconds, and either original facing direction. The displayed pose can be saved as PNG. Automated checks exercised the Windows source scanner for both retail layouts and saved a pose from the 1.2.67 JAR. Live playback and the save dialog still need a desktop check. [Mobile feature evidence](formats/mobile-parity.md)
- **Mobile archives.** The ordinary `archive` command extracted all 7,737 files from all 136 catalogued JARs, including the Underground 2 demo. Every filename and its bytes matched the original ZIP member. The same command extracted all 428 files from the N-Gage DTRZ and all 33 from the Zodiac DAT. NMT also opened the nested `game.0` archive in all seven American Wasteland JARs. Every member matched the original joined data across both the 41- and 42-member layouts. Live GUI browsing and extraction still need verification. [Archive workflows and known gaps](formats/mobile-support.md)

- **Trigger scripts.** NMT’s script parser read a loose TRG from each of 19 PS1, Dreamcast and Windows builds in the original script corpus. Every node in those samples had a recognized type, from 29 nodes in Spider-Man’s demo triggers to 1,322 in THPS3’s Airport. Script browsing and export still need per-build checks. [Script parser](../src/NeversoftMultitool/Core/Formats/Script/ScriptAssetParser.cs) · [Retail trigger tests](../tests/NeversoftMultitool.Tests/Core/Formats/Trg/TrgFileTests.cs)
- **American Wasteland J2ME levels.** The audited 1.2.67 release exposes Play, Pause and Time (ms) for its three level scenes. Playback follows the original sprite-frame actions. Interacting with the map pauses playback. Reset restores the opening image. PNG export saves the displayed frame at native size. Version 1.0.83 uses its original static artwork. Live Windows controls remain to be checked.
- **Project 8 Xbox 360 levels.** The original script names and package keys identify 15 main scenes for Levels, `mesh level`, and Windows `mesh-render --level`. For example, `mesh level "<install>" Suburbia --format blend -o exports` selects the main scene and its own texture bank. Use `z_inschool` or `z_outschool` to distinguish the two scenes named School. Inside School, Hilltop, and Main Street use extended-range Xbox 360 half floats for their large UVs. The preview uses original geometry and vertex colors. Blender packs verified shader inputs, including Training’s texture on a draw with no authored UV0. Native shader effects and live desktop qualification remain open. [Xbox 360 half-float conversion](https://walbourn.github.io/known-issues-directxmath-3-03/#xmconverthalftofloat-and-xmconvertfloattohalf)
  Extended-range decoding also preserves values in the original auxiliary lanes. The existing portable export selects the first eligible auxiliary lane, so the restored values can change which lane is exported.
- **PSP levels.** A loose main or multiplayer `.psp_level` can be selected directly in Explore. The row uses the original park and companions. This includes both Project 8 Marseilles variants, which are outside the retail level menu.
- **Project 8 PS3 levels.** Slums and `Z_Skateshop` join Skate Park in the base-diffuse route. The PS3 material library and shader programs establish the original scene texture slots and UVs. Windows rendered both scenes offscreen, Linux exported both to GLB, and the Skate Shop GLB passed Khronos validation. [Slums](development-status.md#project-8-playstation-3-slums) · [Skate Shop](development-status.md#project-8-playstation-3-skate-shop)
- **Tony Hawk’s Pro Skater GBC scripts.** The retail cartridge’s 88 object-program selectors can be listed with `gbc-programs`. Selector 28’s 11 instructions were checked against the original bytes. The Scripts tab has a browse and text export route awaiting a visible GUI check. [THPS1 object programs](formats/gbc-support.md#thps1-object-programs)
- **PSP portrait framing.** Models requests a posed head-and-shoulders portrait for skaters with a qualified 3D source in Underground 2 Remix and Project 8. The Windows gallery worker produced the same posed Tony Hawk image as the explicit render path from each retail WAD. Rows with only menu artwork still show it. The CLI continues to export menu artwork by default. The live gallery still needs verification.
- **American Wasteland PS2 WorldZone PNG.** Single and batch PNG export in Levels use the same source draw order as the WorldZone command-line renderer. The exports carry the chosen day or night variant and visibility settings. The live 3D view still needs a comparison with the original game.
- **THPS4 Windows shop animations.** In Models, select Daisy and open Animations to choose one of her five original shop motions and export the selected action with her outfit and board. The CLI lists the same choices through `mesh skater "<install>" jenna --list-shop-animations`. Add `--shop-animation Idle_JennaBend --format blend` to export her bend. Actors with unverified synchronized prop behavior continue to use their existing shop preview. Live Windows controls remain to be checked.
- **Game Boy Color actors.** `generate-actor-thumbnails` exports all 10 named THPS1 portraits and all 13 named THPS2 select cards from a cartridge ROM, media ZIP or extracted build folder. The Windows CLI also exported THPS3’s 13 named cards in menu order, and independent pixel checks passed. The THPS3 cards still need a desktop check in Models. All three games support frame export by numeric artwork context. THPS2 also exposes three clothing choices. [Sprite frame export](formats/gbc-support.md#sprite-frame-export)
- **THPS1 Game Boy Color terrain.** The five retail levels expose a Collision diagnostic layer in Levels. Each pixel encodes the original terrain class word for one 8 × 8 tile. `gbc-levels "<cartridge.gbc>" --level 0 --collision-diagnostic -o exports` writes a single PNG. The live layer selector and collision response still need verification. [Terrain lookup](formats/gbc-support.md#initial-level-export)
- **THPS3 Game Boy Color level states.** Twenty individual map copies and one 53-step sequence reproduce the original cartridge’s changes to artwork and collision. The Windows Levels tab has a map picker for those states. The portable level source and PNG output match the original-derived fixtures. Live event scheduling and the new picker’s desktop check remain open. [Map updates and export](formats/gbc-support.md#initial-level-export)
- **Project 8 PSP actors.** Both retail revisions contain dedicated 128 × 64 artwork for 12 pros and five secret skaters. The portable thumbnail command exports all 17 original menu images. `mesh skater "<install or DATAP.WAD>"` lists all 17 stock 3D bodies with the retail selector's `Pro_Idle04a` action and their original model scale. For example, `mesh skater "<install or DATAP.WAD>" huston --format glb -o exports` exports Nyjah's 0.77 scale, rig and standing action. Windows `mesh-render --skater huston --time 0.5` samples that action, and `generate-actor-thumbnails --rendered-portraits` renders the head-and-shoulders portraits. The live Models gallery still needs verification. [Retail scale path](formats/psp-project8-skater-scale.md)
- **PS1, Dreamcast, N64, Windows and later consoles.** The engine-family audit records geometry, collision, texture and media coverage and its limits. A family result supplies context for an individual build. Unverified roster selections or previews remain open. The per-build movie inventory identifies actual files; recognition alone earns at most Partial. [Engine-family evidence](corpus-robustness.md#platform-and-engine-matrix) · [Movie inventory test](../tests/NeversoftMultitool.Tests/Core/Formats/Video/VideoCorpusRecognitionTests.cs)
- **Spider-Man and Enter Electro PS1 actors.** Models resolves authored character names from the retail biography table to the meshes shipped beside it in the loose CD directory or CD.WAD. The existing PSX model and numbered animation slots open from those original meshes. Dazzler’s named entry in Enter Electro uses the loose CD files because the archive contains two occurrences. The live gallery, authored portrait poses and costume model bindings still need verification.
- **PlayStation and Xbox actors.** The four US PS1 games have retail roster captures. THPS3 PS2 has 21 skaters; Project 8 on PS3 and Xbox 360 currently has 17 fixed outfits out of 32 profile records. An editable Tony model or a correct hair material covers only part of the asset and animation cells. [Skater portraits](development-status.md#generating-skater-portraits) · [Project 8 actors](development-status.md#project-8-skaters-and-the-american-wasteland-xbox-360-roster)
- **THPS4 PS2 collision.** The retail level script binds collision packages for all 13 authored main scenes and both editor shells. The viewer and actual Blender/GLB outputs were checked. The cell covers the authored collision geometry and overlay. Reconstructing a user-created park belongs in Levels. [Package ownership](formats/thps4-ps2-collision.md) · [Viewer and export checks](corpus-robustness.md#ordered-remaining-work)
- **Downhill Jam and Proving Ground Wii meshes.** The layout census cataloged 1,591 retail scene, model, and skin files. The stock Wild body and default board exported with all companion textures. Downhill Jam lists 50 authored courses and verifies static collision in all 164 reachable zones. Hong Kong exports 13 connected sections, the original sky, 157 startup sector meshes, and eight vehicles. The vehicle sweep assembled all 119 literal startup declarations. Event-driven placement, moving-object physics and collision, auxiliary material effects, retail rig playback, and packaged app checks remain open. [Wii mesh checks](development-status.md#downhill-jam-and-proving-ground-wii-meshes)
- **Downhill Jam Wii ghosts.** Source-level checks resolved the original body, board and rig in all 212 saves and decoded 10,326 of 10,371 cue entries. The ordinary ghost command reports the original starting zone for 210 saves and reports the two conflicting Rio saves as ambiguous. World-frame playback and packaged app checks remain open. [Replay inspection](development-status.md#downhill-jam-wii-ghosts)
- **Wii, N64 and PS1 audio.** All 4,706 indexed Proving Ground Wii sources converted to the expected one-pass PCM and the Windows app passed browse, playback and seek checks. Authored loop behavior is still open. THPS2 N64 has live playback and exported effects with unresolved cue rows. Apocalypse has live SEQ playback and export; native SPU fidelity remains partial. [Audio checks](corpus-robustness.md#ordered-remaining-work)
- **Raw Nintendo sound effects.** Source-linked checks decoded all 11,444 samples from retail American Wasteland GameCube, Downhill Jam Wii, and Proving Ground Wii banks. Folder and direct-bank scans passed a headless check of the Audio tab's source rows. Packaged and live Audio tab checks remain open. [Sound-bank checks](development-status.md#raw-nintendo-sfx-banks)
- **DS, PSP, GBA and GBC.** The three DS cartridges yield named parks and source-bound animation, with remaining material and pose limitations. PSP has scoped mesh, animation and movie paths. GBA records identify which rider and level features work per cartridge. GBC renders sourced sprites and levels; its mesh and movie applicability audit remains open. [DS assets](formats/ds-gob-gfc.md) · [PSP meshes](formats/psp-ge-mesh-textures.md) · [GBA](formats/gba-tony-hawk-support.md) · [GBC](formats/gbc-support.md)
- **J2ME, N-Gage and Zodiac.** The current catalogue holds 135 native J2ME packages plus the separately carved Underground 2 demo. The curated 52 Project 8 and 63 Proving Ground JAR identities match their build-specific scene and pose fixtures. Earlier comparisons counted additional copies and variants. The demo has no inherited Level Pack ratings. The audited J2ME families, N-Gage and Zodiac have no prerecorded movies. The THPS4 handset package also has no authored audio or 3D mesh and uses painted backgrounds and sprites. [Mobile scope and workflows](formats/mobile-support.md) · [Media applicability](formats/mobile-media-inventory.md) · [Package-level comparisons](formats/mobile-parity.md)

<!-- game-compatibility:end -->

### Title scope

- Vicarious Visions built *Spider-Man 2: Enter Electro* on Neversoft’s Big Guns engine and modified it for the sequel. [Vicarious Visions interview](https://www.gamespot.com/articles/spider-man-2-enter-electro-qanda/1100-2783804/)
- *Disney’s Extreme Skate Adventure* uses *Tony Hawk’s Pro Skater 4* technology. Activision lists the PlayStation 2, Xbox, GameCube and Game Boy Advance releases. Each platform needs its own asset checks. [Activision’s release announcement](https://investor.activisionblizzard.com/node/15541)
- Standalone *Shaun Palmer’s Pro Snowboarder* and *Kelly Slater’s Pro Surfer* remain outside NMT’s scope. The bundled *THPS4* demo remains under *Pro Skater 4*.

### Proving Ground PS3 hair coverage

The retail HairShader multiplies the sampled diffuse alpha by the authored diffuse
color alpha. Tony's `1CCEB8D8` and `85C7E962` both use a diffuse factor of 1,
with references of 1/255 and 25/255. The Default P0 fragment program reads alpha
at `0x1CCE48`, multiplies it at `0x1CCE58`, and writes it at `0x1CD0D8`.
The two textured programs leave the test to the raster state.

The BLUS30071 executable initializes the renderer's cached alpha function to
`0x204` at `0x6291F8` and emits it at `0x629868`. The ordinary material
binder uses `+0xCC` bit `0x40` for test disable and reads the raw reference
byte at `+0xE8` (`0x5F190C`). Its `0x00080308` packet at `0x5F1B10`
writes the cached comparison followed by that reference. `0x204` means
GREATER, so equality fails. The normal draw path reaches this binder
before submission. Special passes can override the raster state.
[RSX method offsets and comparison values](https://github.com/RPCS3/rpcs3/blob/master/rpcs3/Emu/RSX/gcm_enums.h)

Both hair materials carry flags `0x0F`, which give the ordinary pass
LEQUAL depth and enable depth writes (`0x5F1958–0x5F1BFC`). Blend mode
0 disables blending. Mode 3 uses source alpha and inverse source alpha
for both RGB and framebuffer alpha with the add equation.

The stock native preview and glTF MASK lower the strict comparison to the
next representable cutoff. Direct Blender evaluates a greater-than node
on the filtered alpha and keeps the surviving fractional alpha in the
blended material. The portable glTF BLEND retains the original reference,
comparison and depth state in material extras. Shared's stock blend path
still needs the source depth write and draw order. Matching retail captures
and packaged Windows checks remain open.

### Proving Ground PS3 torso shader

Tony's retail torso uses material `15AA8666` and shader `E577E1E5`. NMT
retains the five raw half-float pairs at offsets `04/08/0C/10/14` of its
24-byte vertex record. The mesh declaration identifies `04` as UV0.

In `MATERIALLIBRARY.BIN.PS3`, Default P0 vertex instructions
(`0x20D438–0x20D648`) pack logical UV0 and UV1 into TEXCOORD0,
UV2 and UV3 into TEXCOORD1, and UV4 into TEXCOORD2.xy. Fragment
instructions (`0x201158–0x201CC8`) tint the base sample with the
material color, blend in passes 1 and 2 using their own alpha, then
multiply the RGB by `(pass3.rgb + 0.5)²` before lighting. The base
samples logical UV1, pass 1 samples UV3, pass 2 samples UV4, and
pass 3 samples scaled UV0. Output alpha uses tinted base alpha and
vertex alpha. [RSX vertex instruction fields](https://github.com/RPCS3/rpcs3/blob/5e3a745c470ca58f9f83e79adaaea6a322d2dc77/rpcs3/Emu/RSX/Program/RSXVertexProgram.h#L64-L196) · [RSX fragment instruction fields](https://github.com/RPCS3/rpcs3/blob/5e3a745c470ca58f9f83e79adaaea6a322d2dc77/rpcs3/Emu/RSX/Program/RSXFragmentProgram.h)

The direct Blender file stores the five pairs as editable two-integer
face-corner attributes named `pg-ps3-skin-attribute-04` through
`pg-ps3-skin-attribute-14` at the respective physical offsets. Each integer
is one unchanged 16-bit half-float word. The attributes preserve seams and
can be inspected in Blender's Spreadsheet. They remain separate from the
connected diffuse material and its active UV map. A Blender 5.3 save and
reopen matched both words in every pair across all 2,592 retail torso
corners.

The MATL property record at `0x57754` maps `m_psPass3Tiling` to
pixel vector 12. The torso material stores `15` there. The compiled
fragment default is `35`. The direct Blender export exposes the scaled
UV0 and pass 3 RGB modifier in an editable material frame. A retail draw
still needs to establish the active variant, the other vertex-array
bindings, and sampler and lighting state.
