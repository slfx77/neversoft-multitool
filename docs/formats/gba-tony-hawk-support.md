# GBA Tony Hawk support matrix

This page records what Neversoft Multitool can extract from the seven Tony
Hawk GBA cartridges in the local corpus. For THPS2 through American Sk8land,
the visible level is pre-baked isometric tile art; the skateable 3D world is a
separate parametric collision surface. A textured GLB combines those two
assets, but it is not evidence that the visible art was originally polygonal.
Downhill Jam is the exception: its separate Visual Impact engine stores the
visible perspective course as indexed, textured triangles.

**Decoded / tested** below means that the native structures close across the
applicable local retail-ROM corpus and regression tests pin corpus counts plus
representative decoded output. **Approximate** identifies presentation whose
source transform has not been found. **Unresolved** means that no parser or
export route is claimed.

## Capability matrix

| Game | Visible tile/course art | Collision / 3D level mesh | Rider models | GAX samples and music |
|---|---|---|---|---|
| Tony Hawk's Pro Skater 2 | **Decoded / tested:** nine full-colour 8bpp isometric surfaces, palettes and tile-detail views. | **Decoded / tested:** cartridge height functions produce the shape-aware collision surface and textured GLB. The stored art origin gives exact art/collision registration. **Placed rails are drawn** (default-on `gba-rails` group): the grindable materials' rail handler reads a rail-set table of axis-aligned placements with cubic height profiles, and those lines are emitted as thin bars at the engine's own positions and heights. Grindable edges that other surface types imply (ledges, quarterpipe copings, School II's staircase handrails) come from per-material handlers and are **not yet drawn**. | **Decoded / tested:** shared 266-face skater, 15 character palettes, 4,772 full-pose morph frames and 221 clip slots; static and selected/all non-empty animation exports are available. | **Decoded / tested:** sparse signed-PCM8 banks and 11 sequenced songs. This generation also has byte-exact reference-render and emulator-correlation evidence. |
| Tony Hawk's Pro Skater 3 | **Decoded / tested:** nine full-colour 8bpp tile surfaces and palettes. | **Decoded with offline-state caveat:** all nine grids and their cartridge height functions parse. Cells driven by live scene/player state are explicitly labelled and use the deterministic empty-scene contribution offline. **The art origin is stored** (a table after the level records) so textured-mesh UV registration is exact and undrawn quads are culled, as for THPS2. **Rails are drawn**: every rail record the level's cells list — lines, quarter-ellipse arcs, ground-following lines — as bars behind a default-on group, with the runtime-gated ones behind a default-off one. | **Decoded / tested geometry and animation:** the one 139-vertex / 243-face rider (rider part plus a rigid deck) and all 239 clips (7 authored-empty) export as morph-target GLBs from the carved `models/00_rider.chr.gba` through the common mesh converter and the Meshes & Characters Animations pane. Faces carry authored 64×64-page texture coordinates and **the page is now rebuilt from the ROM** — the game composites it into IWRAM at load, from per-part art plus a per-part palette base, and both storage forms decode (LZ77 at one byte per texel, raw at two texels per byte high nibble first). Verified against a live capture of the assembled page: all eight of a character's parts reconstruct byte for byte. The 16 named skaters use the body part list, face mask and default deck linked to their original roster slot. The generic rider uses the first body list and deck. The deck's per-frame translation is proven against a live capture, the other frame-header bytes are not applied. | **Decoded / tested:** sparse signed-PCM8 banks and 14 sequenced songs; structurally validated, not yet byte-compared with emulator audio. |
| Tony Hawk's Pro Skater 4 | **Decoded / tested:** eight full-colour mixed 4bpp/8bpp tile surfaces and palettes. The one-bit asset is exported separately as an occlusion mask. | **Decoded / tested geometry:** all eight parametric collision grids execute from the ROM. **The art origin is stored** (a per-slot record the loader reads; six slots carry THPS3's ported levels' origins exactly) so UV registration is exact and undrawn quads are culled. **Rails are drawn** from the cartridge's own rail records (see THPS3). | **Decoded / tested geometry and animation:** the six-model `S3D` version-6 complex carves as `models/NN_{rider,model}.chr.gba`, and the playable rider's 202 clips export as morph-target GLBs. **The page is rebuilt from the ROM**: the cartridge composites whole-page BIOS-RLE parts (nine outfit slots of option records, parts 0-5 tiling OBJ palette entries 160-255 exactly through a prefix-summed base seeded at 160, texel k landing on base + k - 1) and the rider exports wearing the first outfit and deck — a stated choice, since the character's selection is runtime state. Verified by the rider's own texture coordinates: ≥97% land on painted texels. | **Decoded / tested:** sparse unsigned-PCM8 banks and 10 sequenced songs; structurally validated, not yet byte-compared with emulator audio. |
| Tony Hawk's Underground | **Decoded / tested:** ten full-colour mixed 4bpp/8bpp tile surfaces and palettes, plus separately named occlusion masks. | **Decoded / tested geometry:** all ten parametric collision grids execute from the ROM; textured-mesh UV registration is **approximate and centred**. **Rails are drawn.** | **Decoded / tested geometry and animation:** nine `S3D` version-11 models carve, and the four-part rider (body, head, deck and a shopping-cart prop; 300 faces, 5,816 frames) exports statically and per clip across all 202 clips. **The page is rebuilt from the ROM** with THPS4's mechanism and the cart's own precomputed base table, for the first pro's outfit and deck — a stated choice. Per-part visibility is runtime state, so the parked cart is exported with the skater; the five clips that ride it move it into place. | **Decoded / tested:** sparse unsigned-PCM8 banks and seven sequenced songs; structurally validated, not yet byte-compared with emulator audio. |
| Tony Hawk's Underground 2 | **Decoded / tested:** seven full-colour mixed 4bpp/8bpp tile surfaces and palettes, plus separately named occlusion masks. | **Decoded / tested geometry:** all seven parametric collision grids execute from the ROM; textured-mesh UV registration is **approximate and centred**. **Rails are drawn**, including the hydrant point rails. | **Decoded / tested geometry and animation:** four `S3D` version-11 models carve, and the seven-part rider (365 faces, 4,968 frames) exports statically and across all 193 clips. The page is rebuilt from the ROM as for THUG; the same runtime-visibility caveat applies. | **Decoded / tested:** sparse unsigned-PCM8 banks and six sequenced songs; structurally validated, not yet byte-compared with emulator audio. |
| Tony Hawk's American Sk8land | **Decoded / tested:** twelve full-colour mixed 4bpp/8bpp tile surfaces and palettes, plus separately named occlusion masks. | **Decoded / tested geometry:** all twelve parametric collision grids execute from the ROM; textured-mesh UV registration is **approximate and centred**. **Rails are drawn.** | **Decoded / tested geometry and animation:** four `S3D` version-11 models carve; the cart ships THUG's rider record byte for byte, so it exports identically across all 202 clips, and its page is rebuilt from the cart's own tables (sizes 16,8,16,16,16,24). | **Decoded / tested:** sparse unsigned-PCM8 banks and nine sequenced songs; structurally validated, not yet byte-compared with emulator audio. |
| Tony Hawk's Downhill Jam | All 11 courses carry indexed polygon geometry, flat palette fills and texture pages, including the 64×64 page zero. The ordinary mesh exporter writes every drawable triangle. The 16-byte object records supply positions and type IDs. Five type IDs with ROM-identified sprites export as flat props at their stored positions. Other types retain position markers. | Collision polylines and stored road edges are decoded. The dedicated collision GLB draws them as narrow ribbons and adds a road strip where the two edge arrays have matching lengths. Course 06 has unequal edge counts and course 10 has one edge. | 24 indexed riders share 94 pose clips. Each rider uses the texture and palette paired with its model. Custom bodies retain the cartridge's palette keys. Three pro models also reference a flat color outside their skin palette. | **Decoded / tested:** sparse unsigned-PCM8 banks and 11 sequenced songs; structurally validated, not yet byte-compared with emulator audio. |

The THPS4-through-Sk8land collision corpus covers 37 levels, 68,179 grid
cells and 2,555 referenced height-object slots. No referenced height function
is skipped. THPS3 covers 15,756 cells; its runtime-dependent cells retain their
authored base height while the unavailable live-object contribution is sampled
as an empty scene.

## Practical routes

List the characters from a supported retail Game Boy Advance cartridge or its
install folder with `mesh skater`. The lists contain 15 THPS2 skaters, 16 THPS3
skaters, 18 THPS4 skaters, 17 Underground skaters, 10 Underground 2 skaters,
8 American Sk8land skaters, and 24 indexed Downhill Jam riders. Downhill Jam
labels its resources by rider index, with separate pro and custom entries.
Use the ID printed in the first column. If an install folder contains more
than one supported GBA roster, select the cartridge file directly.

```text
NeversoftMultitool mesh skater game.gba
NeversoftMultitool mesh skater game.gba 11_elissa_steamer --format glb -o skaters
NeversoftMultitool mesh skater game.gba 11_elissa_steamer --format blend -o skaters
NeversoftMultitool mesh-render game.gba --skater 11_elissa_steamer -o previews
```

The examples select Elissa from THPS3. The named route uses that cartridge's
default exported pose and the selected character's original outfit. The PNG
command is available on Windows.

List and export a named rider's original clip directly from the cartridge:

```text
NeversoftMultitool mesh skater game.gba 11_elissa_steamer --list-gba-animations
NeversoftMultitool mesh skater game.gba 11_elissa_steamer --gba-animation 226 --format glb -o skaters
NeversoftMultitool mesh skater game.gba 11_elissa_steamer --gba-animation 226 --format blend -o skaters
```

The listing gives the slot, clip name and number of source samples. Empty slots
are omitted. The example writes `11_elissa_steamer__anim_226` with the extension
for the chosen writer. Both writers take the selected outfit and clip from the
original cartridge.

Render the authored 2D level surfaces directly from a THPS2-through-Sk8land
ROM:

```text
NeversoftMultitool gba-level game.gba --output level-images
```

- THPS2 writes the full-colour surface as `level_NN_colour.png`, collision as
  `level_NN_iso.png`, the exactly registered overlay as
  `level_NN_overlay.png`, plus tile-detail and palette views.
- THPS3 writes `level_NN.png`, `level_NN_collision.png` and
  `level_NN_palette.png`.
- THPS4 through Sk8land write visible `level_NN.png`, decoded
  `level_NN_collision.png`, source palette, and the explicitly named
  `level_NN_occlusion.png`.
- Downhill Jam is detected by the same command and instead writes complete
  `course_NN.glb` visual meshes plus `course_NN_collision.glb` source-path
  viewer proxies. Use the dedicated command below with `--index N` for one
  course or `--no-collision` to omit the proxy GLBs.

For the authored Downhill Jam course mesh, open the cartridge or its install
folder in **Levels**. The game stores 11 courses. The browser identifies them
by resource-table order, from **Course 00** through **Course 10**. Each gallery
thumbnail looks down the opening stretch. Selecting it opens the whole course. Use the
ordinary mesh commands to inspect a course and export it to GLB or Blender:

```text
NeversoftMultitool archive downhill-jam.gba --output carved
NeversoftMultitool mesh info carved/levels/00_course.lvl.gba
NeversoftMultitool mesh carved/levels/00_course.lvl.gba --format both --output exports
```

Keep `rom.gbarom` beside the course headers. The exporter reads the selected
course's original geometry and palette pages from that cartridge. On Windows,
`mesh-render downhill-jam.gba --level "Course 00" --azimuth -45 --elevation 35 --size 256 -o previews`
writes a PNG directly from the cartridge.

The dedicated Downhill Jam command also writes diagnostic placement markers
and a separate collision visualization:

```text
NeversoftMultitool gba-dhj-level downhill-jam.gba --output dhj-courses
```

The collision GLBs preserve every referenced sequential polyline and each
available road edge. Their narrow ribbons exist only because common GLB viewers
ignore line primitives. A paired edge strip is emitted only when both authored
arrays have exactly equal counts; course 06 is 661/635 and course 10 ends its
missing right edge with `0xCDCD`.

Carve a supported Vicarious Visions ROM, then export its collision levels to
GLB through the common mesh converter:

```text
NeversoftMultitool archive game.gba --output carved
NeversoftMultitool mesh carved/levels --output level-glb
```

The carve keeps `rom.gbarom` beside the `.lvl.gba` records because their art,
collision objects and executable height functions still point into the ROM.
For example, `mesh info carved/levels/0_hangar.lvl.gba` reports the prepared
THPS2 Hangar geometry. It reads the original artwork to determine which
collision triangles are visible. `mesh dump` accepts the same record.
Add `--native` to include the original record bytes.

THPS2 additionally creates `.chr.gba` roster records in `carved/models`:

```text
NeversoftMultitool mesh carved/models/00_tony_hawk.chr.gba --output rider-glb
NeversoftMultitool mesh carved/models/00_tony_hawk.chr.gba --output animated-rider --gba-animation 0
```

Use `--gba-animations` to export every non-empty THPS2 clip. THPS3 carves 16 named skaters and the generic
`models/00_rider.chr.gba`. They take the same `mesh` flags. Their clips are
anonymous (`anim_N`, the cart embeds no trick table), and each clip file is a
morph-target GLB of the rider with the deck at that frame's translation.

THPS4 through Sk8land carve the same way, one record per model —
`models/00_rider.chr.gba` for the playable rider and `models/NN_model.chr.gba`
for the single-part models beside it — and take the same flags. THPS4's records
are the six-entry `S3D` version-6 directory; THUG, THUG2 and Sk8land have no
directory at all, so the record IS the model's `S3D` version-11 header and the
converter matches it back against the companion ROM. A rider record can carry a
prop: THUG's and Sk8land's part 3 is a shopping cart the last five clips ride,
and THUG2 ships one too. Nothing in those files says when to draw a part, so
every part is exported and the parked cart overlaps the skater in the clips that
leave it parked — the same position taken for PS1 per-part visibility.

Downhill Jam has ten pro bodies and fourteen custom bodies. The Models browser labels
them by their original index. Opening a rider displays the first pose of clip 79.
Use the animation panel to select another clip. The 13 rigid parts are assembled
at each recorded pose. Animated exports store those poses as morph targets with a
30-record-per-second timeline. The game's exact playback cadence remains unresolved.

For example, export custom rider 19 from an extracted cartridge with
`mesh carved/models/19_rider.chr.gba --gba-animation 79 --format both --output riders`.
Pro riders 04, 05 and 09 use an additional flat palette slot, 62, whose original
color is unknown. Its material is named `flat_62_unbound`. The standalone command
also accepts the cartridge directly and can select a single recorded pose.

```text
NeversoftMultitool gba-dhj-model downhill-jam.gba --output dhj-riders
NeversoftMultitool gba-dhj-model downhill-jam.gba --output one-pose --index 19 --clip 79 --frame 0
```

Front-end art — logos, title cards, menu backdrops, portraits — comes out of
either engine through one command, because the two carts pack it differently and
nothing else about it differs:

```text
NeversoftMultitool gba-image game.gba --output screens
```

THPS2 stores its 13 screens as BIOS-LZ77 streams found by sweeping the ROM, and
ships the line's only skateboard decks, portraits and venue photos. Downhill Jam
numbers its art inside the cartridge's resource table instead, and yields 68
full-screen images: both studio logos, the legal screen, the title card,
character portraits, level-select and finish cards, the world map and the
cross-promotional ads. Each is a 512-byte palette followed by 240x160 indices,
with palette index 0 exported transparent.

THPS3 through American Sk8land pack a menu backdrop the way they pack a level,
in the same tiled art record, so the level compositor draws it unchanged; what
separates the two is the GBA's own 160-pixel screen height, a backdrop being
wider than the display only when it scrolls. THPS3 yields a skate-shop interior,
THPS4 the Vicarious Visions logo, THUG a city skyline and two menu plates,
THUG2 a menu plate and Sk8land a Los Angeles street. Every cartridge in the line
yields front-end art: 13 / 1 / 1 / 3 / 1 / 1 / 68. Downhill Jam additionally
yields its destructible street props — a trash can, a traffic cone, a
barricade, a fire hydrant and a mailbox, each with the four frames of its own
destruction — bound to their object types by the engine's own dispatcher. The
desktop **Texture** tab lists and extracts whichever of these a `.gba` holds.

Audio is reachable from the CLI and from the desktop Audio tab for all seven
games. Open the `.gba` cartridge directly in Audio or browse its install
folder. The tab lists a GAX ROM as one expandable row whose children are its
songs then its stored samples, under exactly the stems the commands write:

```text
NeversoftMultitool gba-audio game.gba --output samples
NeversoftMultitool gba-music game.gba --output songs
```

In the desktop app, the **Archive Extractor** recognizes THPS2 through
Sk8land and emits the same carved records. Open the extracted directory in the
mesh browser: `.lvl.gba` entries appear in **Levels**, where the 2D view opens
on authored art and the layer picker exposes available collision/overlay views;
the 3D view and export use the collision mesh. `.chr.gba` entries from THPS2
through Sk8land appear under **Meshes & Characters** and can use the animation
panel. Any `.gba` carrying the GAX
engine appears in the **Audio** tab as a bank of songs and samples. Downhill
Jam courses open in 3D using their polygon surfaces.

## Occlusion chain correction from the Zodiac port

Static tracing of Zodiac THPS4 confirms that each signed map entry starts a
12-byte object chain, terminated by nonzero object byte `+5`. Byte `+4` is the
grid row stride; unsigned bytes `+0..3` bound the drawn rectangle. The final
chain can extend past the greatest map index: THPS4 Zoo needs object 2273 after
start 2272, and Underground level-table entry 1 needs object 1226 after start
1225. Raw reads stop at a bounded pool extent and reject unterminated chains.
Element index zero remains blank regardless of its backing bytes.

`inspect_gba_occlusion.py --render-hashes` independently checks all 37 levels
and 54,645 object records across the four related cartridges. Every stored
stride agrees with the rectangle width in this corpus. `GbaOcclusionChains.json`
pins independently rendered RGBA for each level; synthetic tests distinguish
explicit strides, aliased starts, early termination, negative empty entries,
and a missing terminal before the next pool. The masks remain coverage assets;
they do not reproduce depth-dependent runtime occlusion.

## Evidence and implementation

- Visible art: [`GbaLevelImages.cs`](../../src/NeversoftMultitool/Core/Formats/Gba/GbaLevelImages.cs),
  [`GbaThps3LevelArt.cs`](../../src/NeversoftMultitool/Core/Formats/Gba/GbaThps3LevelArt.cs)
  and [`GbaLaterLevelArt.cs`](../../src/NeversoftMultitool/Core/Formats/Gba/GbaLaterLevelArt.cs).
- Collision and GLB construction:
  [`GbaCollisionSurface.cs`](../../src/NeversoftMultitool/Core/Formats/Gba/GbaCollisionSurface.cs),
  [`GbaThps3CollisionSurface.cs`](../../src/NeversoftMultitool/Core/Formats/Gba/GbaThps3CollisionSurface.cs),
  [`GbaLaterCollisionSurface.cs`](../../src/NeversoftMultitool/Core/Formats/Gba/GbaLaterCollisionSurface.cs)
  and [`GbaLevelGeometryWriter.cs`](../../src/NeversoftMultitool/Core/Formats/Mesh/Conversion/GbaLevelGeometryWriter.cs).
- Downhill Jam course parsing and GLB construction:
  [`GbaDhjCourse.cs`](../../src/NeversoftMultitool/Core/Formats/Gba/GbaDhjCourse.cs)
  and [`GbaDhjCourseGeometryWriter.cs`](../../src/NeversoftMultitool/Core/Formats/Mesh/Conversion/GbaDhjCourseGeometryWriter.cs).
- Rails: [`GbaRailTable.cs`](../../src/NeversoftMultitool/Core/Formats/Gba/GbaRailTable.cs) (THPS2),
  [`GbaLaterRailNetwork.cs`](../../src/NeversoftMultitool/Core/Formats/Gba/GbaLaterRailNetwork.cs) (THPS3 through Sk8land),
  [`GbaRailGeometryWriter.cs`](../../src/NeversoftMultitool/Core/Formats/Mesh/Conversion/GbaRailGeometryWriter.cs)
  and [`GbaLaterRailGeometryWriter.cs`](../../src/NeversoftMultitool/Core/Formats/Mesh/Conversion/GbaLaterRailGeometryWriter.cs).
- Rider texture pages: [`GbaRiderTexturePage.cs`](../../src/NeversoftMultitool/Core/Formats/Gba/GbaRiderTexturePage.cs) (THPS3),
  [`GbaThps4RiderTexturePage.cs`](../../src/NeversoftMultitool/Core/Formats/Gba/GbaThps4RiderTexturePage.cs) (THPS4)
  and [`GbaS3dRiderTexturePage.cs`](../../src/NeversoftMultitool/Core/Formats/Gba/GbaS3dRiderTexturePage.cs) (THUG, THUG2, Sk8land).
- Rider implementations:
  [`GbaSkaterModel.cs`](../../src/NeversoftMultitool/Core/Formats/Gba/GbaSkaterModel.cs),
  [`GbaThps3RiderModel.cs`](../../src/NeversoftMultitool/Core/Formats/Gba/GbaThps3RiderModel.cs),
  [`GbaThps4RiderModel.cs`](../../src/NeversoftMultitool/Core/Formats/Gba/GbaThps4RiderModel.cs),
  [`GbaS3dModel.cs`](../../src/NeversoftMultitool/Core/Formats/Gba/GbaS3dModel.cs)
  and [`GbaDhjModel.cs`](../../src/NeversoftMultitool/Core/Formats/Gba/GbaDhjModel.cs).
- Audio layouts, corpus counts and fidelity limits are detailed in
  [GBA GAX audio support](gba-gax-audio.md).
- The binary evidence trail and rejected false leads are retained in the
  [GBA investigation record](../../tools/research/gba-3d/FINDINGS.md).
