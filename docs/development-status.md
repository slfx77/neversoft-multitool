# Development status (unreleased)

The [game compatibility matrix](game-compatibility.md) tracks NMT's remaining work by build and media type alongside the framework milestones. Edit ratings there, then run `python tools/scripts/sync-game-compatibility.py` to refresh the README table.

## Project 8 skaters and the American Wasteland Xbox 360 roster

Opening a Project 8 PS3 skin uses its matching geometry and texture files. For Tony, keep `pro_hawk.skin.ps3`, `pro_hawk.skiv.ps3`, `pro_hawk.tex.ps3` and `pro_hawk.tvx.ps3` together. Use `mesh pro_hawk.skin.ps3 --format blend -o out` for a static Blender model. The ordinary mesh and skinned-animation exports use the diffuse texture and color declared by each supported skin shader. The original normal maps, specular response and character customization layers still need shader support. The default PS3 SkinShader takes alpha from the diffuse texture. Nyjah’s hair discards samples below 20/255 and Bob Burnquist’s glasses use straight-alpha blending. The editable Blender shader also handles the ten `pro_adams` draws that test alpha before blending. The stock native preview and standard glTF viewers blend those ten draws without the additional cutoff. NMT preserves their original cutoff in the exported material metadata.

Use the PS3 install folder or its `DATA/PAK/qb.pak.ps3` to list 17 supported fixed outfits from the 32 original profile records. These include the twelve standard pros, Travis Barker, Christian Hosoi, Kevin Staab, Officer Dick and Jason Lee. For Tony, his profile selects the outfit and the `Pro_Hawk` model record supplies the `PedM_Idle00_xx` standing action. These are character models. Project 8 defines boards separately.

```powershell
NeversoftMultitool mesh skater "<PS3 install>"
NeversoftMultitool mesh skater "<PS3 install>" hawk --format blend -o out
NeversoftMultitool mesh skater "<PS3 install>" hawk --format glb -o out
NeversoftMultitool mesh-render "<PS3 install>" --skater hawk -o previews
NeversoftMultitool generate-actor-thumbnails "<PS3 install>" -o portraits
```

The last two commands render PNGs on Windows. The portrait command produced all 17 portraits from the retail install. Both model exports read the original skater through NMT’s internal model document. Blender reopened Tony with 101 bones, his standing action and six distinct packed source textures connected to materials. The Ubuntu GLB export retained the same rig, action, six images and 7,828 triangles.

On Project 8 Xbox 360, `mesh skater` accepts the retail install folder or its `DATA/COMPRESSED/PAK/qb.pak.xen`. Both inputs list the same 17 named outfits. Select `hawk` to export Tony Hawk with one 101-bone rig, the original `PedM_Idle00_xx` standing action and six diffuse images across thirteen draws. The named selector reads the packaged skeleton and idle directly.

```powershell
NeversoftMultitool mesh skater "<Xbox 360 install>"
NeversoftMultitool mesh skater "<Xbox 360 install>" hawk --format blend -o out
NeversoftMultitool mesh skater "<Xbox 360 install>" hawk --format glb -o out
```

For a static Xbox 360 model, open `DATA/COMPRESSED/MODELS/SKATER_PRO/pro_hawk.skin.xen` beside `pro_hawk.tex.xen`. The copy in `cas_shared.pak.xen` uses its sibling `Pro_Hawk.stex.xen`. NMT reads the original shader's diffuse sampler and color. The default Xbox 360 SkinShader in `DATA/FXFILES/MaterialLibrary.bin.xen` samples the diffuse texture on sampler 1 and writes its alpha directly to the output. Tony's three hair draws blend the strands over his face, and Nyjah's hair uses a 20/255 alpha cutoff. Normal maps and specular response still need shader support.

American Wasteland on Xbox 360 selects `pro_Hawk` and `Pro_hawk_Head` for playable Tony. The skateshop script uses `Pro_Idle01` as one of its standing poses. The separate `skater_hawk` on the same disc carries the Underground 2 outfit. Its 3,463 triangle surfaces and all 20 texture IDs match the original Xbox Underground 2 model. A search of the shipped QB and SQB scripts found references to the playable body and head and none to `skater_hawk`. Its use outside those scripts is unconfirmed.

On Windows, `mesh-render pro_hawk.skin.ps3 -o previews` renders the Project 8 skin with its original diffuse textures in bind pose. For American Wasteland on Xbox 360, `mesh skater "<install>"` lists the 13 playable pros in roster order. Use `mesh skater "<install>" hawk --format blend -o out` for Tony's playable body, head, selected board and shop idle. Choose `--format glb` for glTF, or use `mesh-render "<install>" --skater hawk -o previews` on Windows for a posed PNG.

## Project 8 PlayStation 3 Skate Park

The PS3 level script names `Z_Cretepark` “Skate Park” and `Z_Ghetto` “Slums” and lists `Z_Skateshop` by its internal name. Run `mesh level "<PS3 install>"` to list these three scenes. NMT reads each main scene and texture dictionary from its own primary package and the associated geometry and texture pixels from its sibling VRAM package under `DATA/ZONES`. It also accepts each primary package directly.

```powershell
NeversoftMultitool mesh level "<PS3 install>" "Skate Park" --format blend -o out
NeversoftMultitool mesh level "<PS3 install>" "Skate Park" --format glb -o out
NeversoftMultitool mesh-render "<PS3 install>" --level "Skate Park" --azimuth 35 --elevation 35 --size 960 -o previews
```

The Windows PNG preview, Blender export and GLB export use the terrain’s original geometry, vertex colors and primary diffuse textures. The park has 30,143 exported triangles. Reading the scene texture slot separately from the RSX sampler unit corrects two bindings that selected normal maps as diffuse and brings the source diffuse count to 106. The corrected preview awaits a fresh render. The `.blend` opens with the neighborhood and concrete park framed together. Terrain layer blending, foliage transparency, console lighting, sky and gameplay objects remain open. The material metadata preserves the other source samplers.

## Project 8 PlayStation 3 Slums

`mesh level "<PS3 install>" "Slums" --format glb -o out` selects the original `z_ghetto` scene. Four techniques verified against the retail PS3 material library and shader instructions supply the original diffuse sampler, UVs and tiling for 11 Slums materials. The Windows offscreen renderer produced a base-diffuse preview from the original package. Layered terrain, reflections, lighting and shadows still need renderer support.

## Project 8 PlayStation 3 Skate Shop

`mesh level "<PS3 install>" Z_Skateshop --format glb -o out` selects the scene named in the retail level script. Its 929 source draws use 42 distinct primary diffuse textures from the paired packages. Fifteen additional techniques have verified diffuse slots, UV sets and tiling. The Windows offscreen renderer opened the scene. Khronos glTF Validator reported zero errors and zero warnings for its GLB. Layered materials, reflections, lighting and shadows remain open.

The base-color projection for `DiffuseTerrain3` techniques 8 and 15 now
multiplies the original diffuse texture and vertex color by the authored
`m_psPass0MaterialColor` RGB. The opaque path accepts authored alpha 1.
This covers 428 nonwhite source draws across Skate Park, Slums and Skate Shop.
Updated previews and exports await the grouped build.

Skate Shop's direct Blender export also retains technique 15 ambient and
shadow inputs. They use physical UV5 and UV6 respectively. The source maps
cover 642 draws, with ten draws lacking an authored shadow checksum excluded.
The editable layer contains the packed source images and multiplies ambient
RGB by shadow RGB with a floor of 0.3 per channel. The active surface uses
the portable base color while the console sampler behavior is investigated.

Cartoon and Funpark still need water and animated materials. The retail shader and
material tables leave 32 Cartoon draws and 10 Funpark draws outside the
base-diffuse preview after accounting for the verified static bindings. The water
materials have no base-diffuse sampler.

The original Wibbler technique 2 offsets UV1 with eight material parameters.
For each axis it reads the `.X` lanes for velocity, amplitude, frequency and phase,
in that order. It computes `raw = t * velocity + amplitude * sin(t * frequency + phase)`
and adds `sign(raw) * 8 * frac(abs(raw) / 8)` to the coordinate. The diffuse
sample uses that result. Its mask uses UV2 and multiplies the vertex-modulated
alpha by the mask's red channel. The PS3 shader reads `t` from `g_Time.x`.
The game clock upload still needs verification. As a signed-wrap check, supplied
shader time 4.25 gives Funpark material `FC80E803` a V offset of −0.5.

## Project 8 Xbox 360 Skate Park

The retail Xbox 360 install uses `DATA/COMPRESSED/ZONES/z_cretepark.pak.xen`.
The corrected archive reader found all 24 records, including the main scene
and the texture bank named by its parent key. The rigid reader recovered
352 sectors, 901 draws, 56,815 vertices and 30,169 source triangles. It keeps
the original normals, vertex colors, and UV channels.

The named park is available to `mesh level` and the Levels browser. On Windows,
`mesh-render --level "Skate Park"` rendered 30,143 triangles with the shared 3D
renderer using the original vertex colors. The direct Blender export manifest
requests framing from the park bounds. Blender 5.3 reopened the saved export
and found 13 editable Shader Editor frames with packed source images, UV0,
vertex colors, and the authored color multiplier. Their outputs are available
for editing, and the base surface remains connected. The Windows Levels
browser check remains pending.

The `VertexColorOnly` materials cover 41 of the 901 source draws and bind
seven images. The Blender export retains each image's complete 24-byte Xenos
fetch descriptor with its decoded base image. All seven stored descriptors
declare unsigned RGBA, repeat addressing, point filters and packed mip chains.
The material library declares three sampler overrides whose effective values
still need verification. [Xenia fetch layout](https://github.com/xenia-project/xenia/blob/master/src/xenia/gpu/xenos.h#L1114)

The direct Blender export also prepares editable graphs for the 14 Skate Park
`Decal` materials used by 30 source draws. Their RGB comes from the UV0 diffuse
image, pass color and vertex color. Their alpha comes from the diffuse image
and pass color. The graphs retain the source depth-bias property and sampler
override words for inspection. Reopening the graphs in Blender is queued.

For the 13 `VertexColorOnly` materials in the main scene, the Xbox shader
samples the original diffuse image using UV0 and multiplies it by vertex
color and `m_psPass0Color`. These draws sample mixed alpha and carry nonzero
alpha references. The effective comparison and sampler state remain open.

## Proving Ground PlayStation 3 BW Bridge water

The direct Blender export retains the original `WaterCubeRefraction` material inputs in a labeled Shader Editor frame. It includes the blend map, the two normal sampler bindings, all six reflection cube faces, and the authored material controls. The active surface still uses the existing base material. The original live ripple passes and effective depth and blend state remain open.

## Your Skate Lounge on Proving Ground PS3

The retail level script names the base `z_crib` scene **Your Skate Lounge**.
The named park route resolves its original geometry and VRAM packages.
`mesh-render "<PS3 game folder>" --level "Your Skate Lounge" -o "<directory>"`
rendered the base scene on Windows. It uses 1,315 triangles and 18 of the 21
base images declared by the scene's materials. The separately packaged lounge
themes and the desktop check remain open.

Models lists all eight Warehouse props from the retail install or the original
`CRIB_OBJECTS.PAK.PS3` and `RIGGER_PIECES.PAK.PS3` archives. For CLI export, use
`mesh "<original PAK>" --entry "<full member path>" --format blend -o "<directory>"`.
Choose `--format glb` for GLB. Keep the paired VRAM archives and shared textures
in the install.

The retail source check found 17 draws and 1,240 triangles across the eight
models. Every drawn base texture resolves in its original local dictionary or
the shared environment bank. Camera Stand has an empty local dictionary and
uses the shared bank. Windows preview and Linux export checks of the current
batch are pending. Warehouse placement and layered effects remain open.

## Proving Ground Xbox 360 Warehouse props

Open the retail install or its original `DATA/COMPRESSED/PAK` archives in
Models. For the default Warehouse layout, `CRIB_OBJECTS.PAK.XEN` supplies six
props and `RIGGER_PIECES.PAK.XEN` supplies Small Kicker and Camera Stand. For export, use
`mesh "<original PAK>" --entry "<full member path>" --format blend -o "<directory>"`.
Choose `--format glb` for GLB. Keep the original material library and
`GLOBAL_ENV_TEX.PAK.XEN` in the install.

The retail files contain 17 draws and 1,240 triangles across the eight
models. Four props use the shared environment dictionary for at least one
base texture. Camera Stand uses it for both draws. Windows preview and Linux
export checks are pending. Warehouse placement and layered effects remain open.

The original ramp catalog offers Small Kicker, Large Kicker, Boost Kicker and
Funbox. The three additional ramps open individually from `RIGGER_PIECES` on
PS3 and Xbox 360. Focused tests verified seven draws, 744 triangles and base
texture bindings on both consoles. The Windows CLI rendered Large Kicker
from each original package.

The PS3 and Xbox 360 Lounge imports retain all 43 default Warehouse placements
in the model document's native source when level objects are included. The
retail script archives agree on source order, model selections, positions and three-component
orientations. The retail Wii and PS2 executables both recover the positive
quaternion scalar and store the same matrix coefficients
(`skate9cf.elf` `0x800EA964`, `0x8019DE10`; `SLUS_216.16` `0x00202588`,
`0x002C7F80`). Applying that matrix directly to the Xbox 360 kicker meshes
makes paired ramps intersect. The Xbox 360 and PS3 effective model transforms
still need verification before placement. The Xbox 360 Warehouse shell reader
now resolves the base sampler for each of its 34 ordinary draws, including
the 136-triangle decal that uses the shared environment dictionary.

## Proving Ground PS3 PB Bridge

Open the retail install or `Z_PB_BRIDGE.PAK.PS3` in Levels. The named CLI route
is `mesh level "<install>" "PB Bridge" --format glb -o "<directory>"`. Use
`--format blend` for a direct Blender export. Keep the matched VRAM package
beside the original archive.

The retail scene has 428 sectors, 1,056 draws, and 52,006 source triangles.
Earlier source preparation produced 51,890 nondegenerate triangles. Both
retail consoles store the same nonfinite half-float U at one corner. The PS3
route reads the separately authored UV2 for that corner after checking that
the other 23 components agree with UV0. The native input retains the original
value. Console sampling of that value still needs verification.

The retail material library identifies diffuse sampler, UV, tiling, and color
inputs for 34 more draws across seven shader families. The original local
dictionary and global environment bank supply all the referenced base images.
The source now identifies 144 base images. Three portable opaque materials use
alpha one. The native materials retain the authored 1.4 and 1.5 factors.
The Windows rendering and export checks, Linux export, layered effects, and
runtime blend and depth behavior remain open.

## American Wasteland PS2 Santa Monica pier

The native WorldZone preview renders the pier deck selected by the original career startup flags. It now uses the PS2 single-sided triangle rule for supported static geometry in both perspective and fitted views. This fixes the dotted band across the solid wall at the pier. The WorldZone PNG command uses the CPU rasterizer on Windows and Linux. Its result is independent of the Direct3D feature level. The direct Blender export includes the deck and uses Blender materials.

When a texture declares only its base level (`TEX1.MXL=0`), the WorldZone preview uses the original magnification filter at every distance. This makes the wood grain on the Santa Monica pier deck slightly sharper in the view below.

To reproduce the pier view, run this command from the game’s `DATAP/worlds/worldzones/z_sm` directory.

```powershell
NeversoftMultitool mesh-render z_sm.pak.ps2 --camera-eye=-10749.33,124.401,19323.5 --camera-target=-10111.73565,-407.58885,19880.68959 --camera-fov 45 --camera-size 1686x1105 --worldzone-time-of-day day --sky-background -o previews
```

## American Wasteland Xbox 360 parks

Santa Monica’s offline Xbox 360 package contains both the main park and a separate effects scene. Their extracted filenames can both contain `sfx`. NMT reads the resource identifiers inside the original package to select the main scene and its texture bank. Keep the original `.pak.xen` beside its expanded `.pak` directory when opening an extracted scene.

From the game’s `Compressed/Worlds/worldZones/Z_SM` directory, this Windows CLI command renders the main terrain directly from the original package.

```powershell
NeversoftMultitool mesh-render z_sm.pak.xen --entry worlds/worldzones/z_sm/z_sm_sfx_01D7F000.scn.mdl.xen --size 800 -o previews
```

For an editable Blender scene, run `NeversoftMultitool mesh z_sm.pak/worlds/worldzones/z_sm/z_sm_sfx_01D7F000.scn.mdl.xen --scale 0.01 --format blend -o out` from the same directory. Santa Monica has 48,083 exported triangles and 481 distinct base diffuse textures. The Ferris wheel eye uses the same texture in two materials. One cuts out the transparent background and the other blends it. For supported cutouts the preview uses the threshold matched to the PC version. Additional passes, additive effects, gameplay objects, sky and Xbox lighting still need support.

## THPS1 through THPS4 PlayStation parks

Open the US game folder containing `SLUS_008.60` (THPS1), `SLUS_010.66` (THPS2), `SLUS_014.19` (THPS3) or `SLUS_014.85` (THPS4). Levels shows each fixed park's original menu photograph and location. The CLI lists the parks in the game's menu order. THPS1 has nine parks. THPS2 has ten, including Chopper Drop and Skate Heaven. Skate Heaven has no location caption in the original menu. THPS3 has nine parks from Foundry through Downhill. Airport, Canada and Downhill have empty location captions. Downhill shares Suburbia’s menu photograph. THPS4 has eight fixed parks from California College through Little Big World. Its level selector skips image slot 4. The gallery reads the original 156 × 150 photographs from the disc or an extraction, including older copies that retain their hexadecimal `.dat` filenames. Select a park to open its 3D geometry. The scanner reads extracted assets under `CD` or the paired `CD.WAD` and `CD.HED` alongside the executable.

Run `mesh level "<install>"` to list the parks. To export a park with its placed objects, use `mesh level "<THPS1 folder>" Warehouse --format glb -o "<output>"` or `mesh level "<THPS2 folder>" "The Hangar" --format blend -o "<output>"`. Choose `--format both` for both exports, or add `--no-level-objects` for terrain alone. The output uses the game's geometry stem, such as `skware.glb` or `skhan.blend`. For THPS3, `mesh level "<THPS3 folder>" Tokyo --format glb -o "<output>"` exports `aajap.glb`. To export the THPS4 PlayStation version of Alcatraz, use `mesh level "<THPS4 PS1 folder>" Alcatraz --format glb -o "<output>"`.

The Windows 3D preview uses the compatibility renderer. For parks identified from the PlayStation menu, textures interpolate across the screen as on the console. The preview sorts individually exported translucent terrain faces by the farthest original corner and the park's depth offset when those inputs are known. Placed props and other unmarked surfaces use the viewer's usual sorting. Drawing opaque and translucent packets together in the original order and reproducing framebuffer blending remain open. The gallery photograph comes directly from the game menu.

## THPS4 Windows parks

Open the installed game folder to browse the parks named in `Game/data/scripts/Levels.qb`. The game defines 13 scenes, including the skate shop and two layouts named Created Park. Each tile shows the original loading image. Selecting a park opens its geometry with the sky and any outer shell assigned by the game.

Run `mesh level "<install>"` for the names, geometry stems, and main scene filenames. Export College with `mesh level "<install>" College --format glb -o "<output>"`. Use `--format blend` for Blender. For the two Created Park layouts, select `sk4ed` or `sk4ed2`.

On Windows, `mesh-render "<install>" --level College --azimuth 45 --elevation 32 -o "<directory>"` renders the same terrain and sky as Levels. Use `--level sk4ed` or `--level sk4ed2` to render a Created Park with its original outer shell.

## THPS4 PlayStation 2 parks

Open the US game folder or `SKATE4.WAD` in Levels to see the 13 scenes defined in `SKATE4/Scripts/Levels.qb`, each with its original loading image. The two entries named Created Park have different geometry, skies and outer shells. Their scene identifiers, `sk4ed` and `sk4ed2`, distinguish them.

Run `mesh level "<install>"` to list the parks. To export Alcatraz with its sky directly from the disc archive, run `mesh level "<install>/SKATE4.WAD" Alcatraz --format glb -o "<output>"`. Keep the matching `SKATE4.HED` beside the WAD.

Add `--collision-overlay` to include collision from the package selected by the park's load script. For the two Created Park layouts, use `sk4ed` or `sk4ed2` to include the corresponding outer shell's collision along with the park dictionary.

Motox uses Hoffman's sky geometry. Its own scene package omits the matching sky texture dictionary, so the archive preview and export show that sky untextured.

## THPS4 scripts

For the retail PS2 and Windows releases, the Scripts browser and the `qb` command read the original random branches and numbered script lines. For example, run `qb "<PS2 install>/SKATE4/Scripts/skateshop.qb" -o "<output>"` and find `SkateshopAI` in the decompiled text. The Windows release keeps the corresponding script under `Game/data/scripts`. The browser can also open the PS2 script inside `SKATE4.WAD` under `pre/qb.pre`.

## THPS4 PlayStation 2 skate shop

Open the retail game folder or `SKATE4.WAD` in Models to browse the named skaters. The PS2 shop supplies their clothes, deck artwork, body proportions and idle animations. Steve Caballero's guitar uses its own two-joint rig and plays in time with his idle. Jango Fett uses his Hover board and `Idle_Jango`. Keep the matching `SKATE4.HED` beside the WAD.

Run `mesh skater "<install>"` to list supported appearances and their IDs. For example, `mesh skater "<install>/SKATE4.WAD" caballero --format blend -o "<output>"` exports Steve and his guitar directly to Blender. Use `--format glb` for glTF. On Windows, `generate-actor-thumbnails "<install>" -o "<portraits>"` writes a portrait for each supported skater. Use `mesh-render "<install>" --skater steamer -o "<renders>"` for Elissa's full-body view.

The PS2 applies an alpha test while blending parts of Andrew Reynolds's head, Kareem Campbell's shirt and Bam Margera's head. The preview and exports preserve the blend, so some faint edge pixels the console discards may remain visible. Chad Muska's stock appearance is omitted because its headgear uses a PS2 subtractive blend.

## THPS4 Windows skate shop

Open the folder containing `Skate4.exe` in Models and select **Jango Fett** to see the original Hover board, its Jango deck graphic, and his shop idle. The gallery portrait frames his helmet and shoulders. The full-body view includes the board. Both use the viewer's inspection lighting.

From the CLI, `mesh skater "<game folder>"` lists supported shop appearances. Export Jango with `mesh skater "<game folder>" jango --format blend -o "<output>"` or select `--format glb`. On Windows, `generate-actor-thumbnails "<game folder>" -o "<portraits>"` writes the gallery portrait and `mesh-render "<game folder>" --skater jango -o "<renders>"` renders the full actor.

Use `mesh skater "<game folder>" hawk --format both -o "<output>"` for Tony Hawk in his shop idle, wearing the pants selected by his retail profile. The GLB and Blender writers each read the assembled, weighted model. Pro appearances can select artwork for another part, as when Bam Margera's head option supplies the skin on his torso. Shirt logos and tattoos use the texture coordinates authored for each layer. Where two sides of a body share the base texture but have different artwork, the export assigns each side its own material.

Named shop appearances apply the skater's stance and the selected shop animation's flip state. For the keys as stored in the animation file, use the `ska --skin` workflow below.

The Windows retail shop has 18 named appearances. Steve Caballero's `caballero` entry includes his guitar. The shop plays `Idle_Caballero1` on his 50-joint skeleton and the guitar's separate two-joint rig. Both use the same timeline, so you can edit the guitar independently of the skater.

Select **Eddie** in Models or use the roster ID `eddie` in the same commands. Eddie uses the Default board with his own deck artwork and Generic 9 griptape. His skin follows the game's per-joint proportions, and the assembled actor and board use the shop's 1.2× scale.

Select **Daisy** in Models or use her original roster ID, `jenna`. Her shop outfit includes the tube top, shorts, high heels and Banana board. The shorts hide the underlying body triangles specified by the game. The shop enables her shoes and uses several idle sequences. The gallery uses `Idle_JennaPose1`, one of the standalone poses in that sequence.

Use `mesh skater "<game folder>" jenna --list-shop-animations` to list Daisy's five supported shop clips. Add `--shop-animation Idle_JennaBend --format blend -o "<output>"` to export the selected action. Blender reopened the file with 50 editable source joints, hidden outfit bindings and an active action that moves the weighted mesh. Choose `--format glb` for the independent GLB export.

## THPS4 Windows skinned animation export

From the retail install's `Game/data` directory, export Jango Fett with his skate shop idle using the original clip, skin and human skeleton.

```powershell
NeversoftMultitool ska "anims/skateshop/Idle_Jangoska.dat" --skin "models/Skater_Secret/skater_jangoskin.dat" --ske "skeletons/human.ske" --format blend -o "C:\Exports\Jango"
```

The command uses the skin's matching texture dictionary, the game's compression tables, and the rig's original default pose. Choose `--format glb` for a skinned glTF export or `--format both` to write both formats directly from the model document. Eddie uses `skater_eddieskin.dat` and `Idle_Eddieska.dat`. Daisy's files use her internal name, `skater_jennaskin.dat` and `Idle_JennaPose1ska.dat`. For pro outfits made of separate body, clothing and board meshes, `--skin` exports the selected piece.

## Underground PlayStation 2 parks

Open the US retail install folder or its `SKATE5.WAD` in Levels. The catalog resolves 19 named scenes, each with ordinary and network geometry. The gallery uses the names and loading images from `SKATE5/Scripts/game/Levels.qb`. The two versions of New Jersey share a title and loading image. Their scene identifiers, `NJ` and `NJ_net`, distinguish them.

Run `mesh level "<install>"` to list the available scenes. Use `mesh level "<install>" "New Jersey" --format blend -o "<output>"` for the ordinary park or `mesh level "<install>/SKATE5.WAD" NJ_net --format glb -o "<output>"` for its network version. Keep `SKATE5.HED` beside the WAD. Both versions use the original `NJ_Sky` geometry.

## Underground 2 PlayStation 2 parks

Open the US retail install folder or its `DATAP.WAD` in Levels to browse the 15 parks from Training through Airport, each with ordinary and network geometry. The gallery uses the original loading image and both versions open with the sky named by the game. Run `mesh level "<install>"` to list the 30 scenes. Use `mesh level "<install>" "The Triangle" --format glb -o "<output>"` to export the ordinary park or select `SE2_net` for its network version. Keep `DATAP.HED` beside the WAD.

## Underground 2 Windows and Xbox parks

Use `mesh level "<Game>"` on the retail Windows game folder to list the 15 parks in menu order. Each has an ordinary and a network scene. The Levels gallery uses the park names and loading pictures from the game. Open the original Xbox game folder to browse the 15 ordinary parks directly from their PRX files in `data/pre`. Extracted park folders also work.

Use `mesh level "<Game>" "The Triangle" --format glb -o "<output>"` to export the ordinary park and its sky. On Windows, choose `SE2_net` for the network version. On Xbox, `mesh level "<Game>/data/pre/DJscn.prx" DJ --format glb -o "<output>"` opens Downhill Jam from its scene package alongside the original `qb_scripts.prx`.

To render Downhill Jam as a PNG on Windows, run `mesh-render "<Xbox game folder>" --level "Downhill Jam" --azimuth 45 --elevation 32 -o "<output>"`. The command uses the gallery’s native park scene, including its terrain textures and camera-relative sky. In Levels, turning on collision shows the surfaces from the park’s original collision file. The renderer draws the prepared park materials. Reproducing the Xbox’s original multipass blending and draw order remains open.

Keep `DJ_scripts.prx` beside `DJscn.prx` in an Xbox install. Downhill Jam’s level script identifies the water that resets the skater. The opening view frames the course and still draws the water. With the script absent, the camera includes the full park.

## Underground 2 Windows and Xbox skater animations

Run `cas profiles "<game folder>"` to list the 18 original character-select entries in menu order. They include 16 named skaters, Custom Skater and the Secret Skaters chooser. Use `cas profiles "<game folder>" --skater hawk` to inspect Tony's selected body, board, deck graphic and griptape. On Xbox you can also open `data/pre/qb_scripts.prx` directly.

Use `mesh skater "<game folder>"` to list the fixed outfits and their IDs. For example, `mesh skater "<game folder>" hawk --format both -o "<output>"` exports Tony, his board, the selected deck and grip, and the shop's standing idle. Blender and GLB are written independently from the assembled model. The Models gallery and `generate-actor-thumbnails` use the same roster. The frontend hides the board during the standing idle.

For a single skin and clip, run the following command from the Windows game's `Data` directory. It writes a Blender file containing Tony Hawk's body and the pedestrian idle as an editable action.

```powershell
NeversoftMultitool ska "anims/Ped_M_Idles/Ped_M_Idle1.ska.xbx" --skin "models/Skater_Pro/Skater_Hawk.skin.xbx" --ske "skeletons/THPS6_Human.ske.xbx" --format blend -o "output"
```

For an extracted Xbox install, pass the loose clip from the `anims` archive and the rig from the `skeletons` archive. Keep `Skater_Hawk.tex.xbx` beside the skin to include Tony's textures. Choose `--format glb` for a GLB of the same animated body. Each writer reads the internal model document directly. The skateboard is a separate game asset.

## Tony Hawk model previews on Windows

For the US PlayStation release of THPS1, open the game folder containing `SLUS_008.60`. Models reads all 12 named outfits from the game, including Officer Dick and Private Carrera, and loads each skater's starting deck. Gallery portraits frame the face and shoulders at the opening character-select pose. The full-body view includes the board.

Run `mesh skater "<install>"` to list outfit IDs. Use `mesh skater "<install>" hawk --format blend -o "<output>"` for Tony's editable Blender model, or choose `--format glb` for glTF. Both writers use the internal model document. The original character-select action has 29 frames at 30 Hz. Opening a loose gameplay model such as `hawk.psx` also loads the action when its matching menu bank is beside it. On Windows, `mesh-render "<install>" --skater hawk -o "<output>"` renders the full outfit, and `generate-actor-thumbnails "<install>" -o "<portraits>"` renders the roster.

Tony's saved action has 19 bones and 133 editable Blender curves. Compared with the decoded game animation at the original frames and three points between each pair, the maximum surface difference was 0.003483 model units in Blender and 0.0000873 in GLB.

For supported skaters, `mesh-render` faces the current pose by default. Its `object-review` preset uses that same direction for the front and rear views. Pass `--azimuth` to choose an absolute single-view angle.

The Models gallery reads the named THPS3 PS2 skaters from the retail outfit profiles, including their head, clothes, colors and board. It samples the original gameplay idle at 0.8 seconds and frames the posed head and shoulders at a slight three-quarter angle, with a light on the visible side of the face. A loose `skater_m.skn` can also use the idle clip. When that clip is missing, the loose model uses the bind pose and the thumbnail tooltip identifies it.

For the US PlayStation release of THPS2, open the install folder containing `SLUS_010.66`. Models reads the 13 pros and three named unlockable skaters from the game roster. Select a skater to see their full outfit, board and player-select animation. The gallery frames the face and shoulders. NMT reads either the extracted `CD` assets or the original `CD.WAD` and `CD.HED` beside the executable.

To export the same skater, use `mesh skater "<install>/SLUS_010.66" hawk2 --format glb -o "<output>"`. Use `--format blend` for an editable Blender model. The ID is the default outfit's filename without its extension, such as `steam2` for Elissa Steamer or `secret3` for Spider-Man. Elissa's two exports contain 19 joints, 11 textures and her 1.5-second player-select action. The reopened Blender action has 133 editable curves.

For THPS3 on the original US PlayStation, open the folder containing `SLUS_014.19`. The game has 15 named skaters, including Bam Margera, Officer Dick and Wolverine. Run `mesh skater "<install>"` to list their names and outfit IDs. Use `mesh skater "<install>" secret2 --format blend -o "<output>"` for Wolverine with his original deck and character-select action. Choose `--format glb` for a GLB. On Windows, `mesh-render "<install>" --skater steam2 -o "<output>"` renders Elissa's full outfit and board. `generate-actor-thumbnails "<install>" -o "<portraits>"` renders the roster's head-and-shoulders gallery portraits.

For THPS4 on the original US PlayStation, open the folder containing `SLUS_014.85`. Models lists 15 skaters, including Little Person and Bam Margera. Use `mesh skater "<install>" secret1 --format blend -o "<output>"` for Little Person with his original board and player-select animation. NMT reads the packed disc and previously extracted files.

Wolverine's original 64-frame action holds the board away from his body. The opening view frames Wolverine. To see the parked board as well, choose an angle with `--azimuth` or use `--preset object-review`. Both model exports retain the board's original placement. NMT displays the model's own proportions. The original character-select screen also scales Wolverine's whole body for that menu.

The native preview and gallery also handle rigid THPS1 PlayStation models with opaque surfaces or texture cutouts. The original `CD/items.psx` pickup bank contains nine meshes and six embedded textures. The gallery faces the lettering and adds a camera-facing fill to bring out details in its baked shadows. The ordinary `mesh-render` command preserves the original packet shading. Use `--preset object-review` for inspection lighting on its review views.

Both retail assets were checked with the Windows gallery renderer offscreen at 96 and 320 pixels.

Opening the THPS2 Game Boy Advance cartridge or its install folder exposes the same 15 skaters. Each portrait uses the first outfit, the visible body parts selected by that roster entry, and the cartridge's standing pose (frame 0). The gallery fits the square to the face and upper shoulders, including a visible hood or ponytail. For inspection lighting it chooses a shade from each material's original 12-color ramp. The full model preview still frames the whole skater.

The Windows gallery renderer produced all 15 portraits at 96×96 from the retail install folder offscreen. To inspect a full model from the cartridge at the command line, use `mesh-render "<game>.gba" --entry models/00_tony_hawk.chr.gba --azimuth 90 --size 96 --output "<directory>"`.

THPS3 on Game Boy Advance includes 16 named skaters, including Wolverine, Shaun Palmer and Mindy. Each uses the outfit and deck selected by a fresh career in the USA/Europe cartridge. Faces hidden by that outfit are omitted. To render Elissa, use `mesh-render "<game>.gba" --entry models/11_elissa_steamer.chr.gba -o "<directory>"`.

THPS4 on Game Boy Advance exposes its 18 named skaters alongside the six model records. Each skater uses the starting outfit, visible face groups and deck art from the cartridge. Mindy's outfit also changes the deck mesh. To render her full model, use `mesh-render "<game>.gba" --entry models/14_mindy.chr.gba -o "<directory>"`. The portraits use pose frame 0.

The GBA versions of *Underground*, *Underground 2* and *American Sk8land* also expose named skaters in Models (17, 10 and 8 respectively). Each selection uses the outfit and deck linked to its original roster record. For example, `mesh-render "<American Sk8land>.gba" --entry models/01_mindy.chr.gba -o "<directory>"` selects Mindy. Portraits frame the head at pose frame 0. The full-body camera uses the direction of the face.

These cartridges animate skaters with vertex poses. Exports keep the selected clip's first pose as its base mesh. The selected outfit controls which face groups are visible. Rigid accessories retain their decoded translation. Their rotation is still unresolved.

## Underground 2 Remix PSP parks

Open the game folder or its `PSP_GAME/USRDIR/datap.wad` in Levels to browse the 19 parks in game menu order, with the original level-select signs. In the CLI, `mesh level "<game folder>"` lists their names and scene stems. For example, `mesh level "<datap.wad>" TRAINING --format glb -o "<output>"` exports the selected park with its authored layers and supported startup objects. Use `--no-level-objects` to omit the startup objects. Use `TR_net` to export multiplayer Training from the WAD. An exact loose `_net.psp_level` path also works.

On Windows, run `mesh-render "<install or datap.wad>" --level TRAINING -o "<directory>"` for a PNG of the park. Add `--no-level-objects` to omit the startup props.

In **Levels**, select a Remix park and enable **Include Level Objects** to include its supported startup props. Training has eight, including the “for lease” sign and yard gates. The reader gets geometry and textures from the park and each prop’s name, position and angles from its companion node script. It can read the extracted files or their original entries in `datap.wad`.

GLB keeps each prop on one named node. Blender splits a prop by material, with each editable mesh at the prop’s original transform. For example, the Training yard gate has five textured meshes in Blender.

This covers ordinary Remix props that the level script creates at startup. Scripted movement and later spawns remain open.

The Remix **Models** gallery reads the fixed skaters’ original player-select icons. They are white, full-body silhouettes on transparent backgrounds. Select one to inspect or export the artwork. On Windows, `generate-actor-thumbnails "<install or datap.wad>" -o "<directory>" --size 96` exported all 21 icons from the retail install at their original 32×64 resolution. The Windows CLI can request posed head-and-shoulders portraits with `generate-actor-thumbnails "<install or datap.wad>" --rendered-portraits --size 192 -o "<directory>"`. The renderer samples the original `Ped_M_Idle1` at 0.5 seconds and writes `<id>-portrait.png`. The existing `<id>.png` files still hold the original player-select art. The outfit reader admits the neutral board scaling declared by Surfer Dude and Voltraman. DJ Skater uses separate head, torso and leg skins in the original part order. The Windows CLI wrote all 21 original icons and all 21 posed portraits from the retail `datap.wad`. Both modes wrote their own files in the same output directory. The posed images are 192 × 192.

## Project 8 PSP parks

Open the game folder or `PSP_GAME/USRDIR/datap.wad` in **Levels** to browse the eight career parks and seven classic parks from the retail level selector. The gallery uses the game's level-select poster when present and the park's own loading picture when its poster is unavailable. Both PSP retail revisions use these menus.

`mesh level "<game folder>"` lists the parks in menu order. Use `mesh level "<datap.wad>" Chicago --format glb -o "<output>"` to export Chicago with its sky, or `mesh-render "<datap.wad>" --level Chicago -o "<output>"` for a Windows PNG. Chicago's default inspection view looks across the warehouse from the original player-one restart at NMT's walk eye height. An explicit azimuth selects an orbit view. Use `Z_CH_net` with `mesh level` to export multiplayer Chicago with its original sky. The Windows CLI capture opened the network park inside the warehouse at the restart tagged for multiplayer in the original package. Training has no authored sky. The game marks Marseilles as a developer-only menu entry. Its scene file remains available directly.

In **Levels**, open Marseilles (`z_ms.psp_level`) and toggle **Include Level Objects** to show or hide its original startup object. The park's node script places the object at its initial position. Its 106 triangles use two materials from the park. The network variant (`z_ms_net.psp_level`) uses the same starting placement. The terrain and sky come from the original `datap.wad` or its extracted files. The later rotation triggered during play remains open.

## Game Boy Advance maps

Opening a THPS2, THPS3 or THPS4 retail install folder lists the cartridge's level records (nine, nine and eight respectively). The native 3D adapter and the 2D collision overlay align the artwork using the level's stored pixel origin. This also works for all ten *Underground*, seven *Underground 2* and twelve *American Sk8land* level records. Sk8land stores artwork and level records in different orders and links them by pointer.

Surfaces seen edge-on in the original artwork can show texture stretching when you orbit. Rail and boundary visibility follow the display options. The THPS2 reader also supplies entity markers. Heights that depend on gameplay use the collision decoder's offline state on later cartridges.

For an offscreen Windows capture of Hangar, use `mesh-render "<game>.gba" --level Hangar --azimuth -45 --elevation 35.26 --size 256 --output "<directory>"`. Underground's ten cartridge records are selectable by table index, from `--level 0` through `--level 9`. Exact carved member paths also work through `--entry`.

## Nintendo DS levels from install folders

Opening a retail DS install folder exposes the same named levels as opening its cartridge. The Windows Levels scanner lists eight entries for *American Sk8land*, seven for *Downhill Jam* and eight for *Proving Ground*. Each count includes the frontend scene. Level previews and exports resolve geometry, textures and sky from the selected cartridge, including when a folder contains multiple games.

`mesh level "<game>.nds"` lists parks. For example, `mesh level "<American Sk8land>.nds" Alcatraz --format blend -o "<directory>"` writes the editable park. The same command accepts the install folder and supports `--format glb` or `both`.

The native Windows renderer draws Alcatraz's terrain, sky and placed objects from the retail *American Sk8land* cartridge. Use `mesh-render "<game>.nds" --level Alcatraz -o "<directory>"`. Add `--no-level-objects` for terrain and sky alone, or clear **Include level objects** in Levels. Static NPCs and pickups use the game's ground query, rotation and level lights. The gallery and opening camera frame the park's solid collision surfaces. Overlapping translucent surfaces can blend twice where the DS would suppress a second blend with the same polygon ID.

## Nintendo DS cartridge audio

Audio discovery in the Windows app now scans a Nintendo DS cartridge selected
directly or found in an install folder. The same archive reader opens effects
in `main.gob` and streamed tracks in `sound_stream.sdat`. Each row keeps its
source cartridge for preview and export. Windows tests decoded all 335 Sk8land
effects and 30 streamed tracks. Live Audio folder browsing awaits a GUI check.

`NeversoftMultitool audio "<cartridge.nds>" -o "<directory>"` exports supported
SWAV, STRM and HWAS entries directly from the cartridge, including GOB and SDAT
members. Each WAV uses its original sample rate. The CLI regression awaits the
grouped build.

## Nintendo DS cartridge videos

Open the Proving Ground DS install folder or cartridge in Video to find its 16
interviews. Folder rows resolve to the original cartridge members for posters,
playback and conversion. An accepted conversion keeps its input if you switch
to another source.

## J2ME levels

Project 8's five original levels can be discovered from the JAR, its containing
folder, or the extracted game files. A folder can list several original JARs
independently. An extracted copy shares the JAR's rows when its level inputs
match the original files byte for byte. Windows tests retained a second JAR
with different level inputs and compared overview pixels across original and
extracted files. Live Levels folder browsing awaits a GUI check.

The THPS4 handset release has two 176×208 scenes. Open its JAR or extracted install folder in **Levels** to view the original rider at the reset position and export the composite as a PNG. The rows use the source names `alc` and `cal`.

In **Images**, select a THPS4 handset sprite sequence and choose **Save
sequence as ZIP** to export its numbered PNG frames. Every frame uses the
preview's fixed canvas and source offsets. Repeated and transparent steps
are included. The grouped build and Images desktop check are pending.

Downhill Jam uses textured 3D models. Run `mesh level "<install or JAR>"` to list its ten tracks, then `mesh level "<install or JAR>" cn_01 --format blend -o "<directory>"` to export the selected course. The companion `cn_01_sky.blend` contains the sky that follows the game camera. Both Blender and GLB exports read the model documents directly.

## Proving Ground J2ME rider

In Models, an admitted Proving Ground J2ME package exposes a Rider row. Choose
an original clip and keyframe, or enter a phase to inspect the interpolated
pose. PNG export saves the displayed frame at its native pixel dimensions.
`generate-actor-thumbnails "<install or JAR>" -o portraits` exports the same
opening pose used in the Models gallery. A ZIP with one original JAR also works.
The pose source rendered a visible opening pose for all 63 catalogued retail
packages. Two nested JARs produced the same selected pixels as their standalone
copies and the existing CLI. The Models desktop check is pending. [Proving Ground animation](formats/mobile-pg-animation.md)

The current source adds Play and Pause to the Project 8 and Proving Ground
rider previews. Playback uses the selected clip's original base duration and
phase calculation. It keeps the handset canvas fixed as the rider moves. Pause
to export the frame on screen as a PNG. The grouped build and desktop checks
are pending.

## Tony Hawk's Pro Skater on N-Gage

The Levels folder scan now looks for the original `game_data.dz` and lists the geometry regions registered by the supplied game’s trigger scripts. Preview and export use the original archive entries. For Roswell’s two-player geometry, the ordinary object-bank preview can now resolve textures from `SkRos_L.psx`, the library that the original startup script loads.

The browser retains its existing region defaults. Use `ngage-scene` with `--players` and `--mode` to select explicit startup inputs independently of the geometry. Runtime visibility and motion still need separate validation. [N-Gage startup and original mesh bindings](formats/mobile-ngage-scene.md)

## THPS3 PlayStation 2 parks

Open the retail game folder or `SKATE3.WAD` in Levels to browse the 13 named parks with their original loading pictures. Other BSP worlds, including editor and test scenes, keep their filenames.

Use `mesh level "<install>"` to list the 13 single-player parks from the retail game. Select a park by its menu name or BSP stem. For example, `mesh level "<install>/SKATE3.WAD" Tutorials --format glb -o "<output>"` exports `tut.glb` with the beach sky from its separate package. Keep `SKATE3.HED` beside the WAD. An extracted game folder also works. Use `--format blend` for a Blender scene.

For Burnside, Cruise Ship, Foundry, Tutorials and Warehouse, named exports use the original static sector draw lists. They share vertex indices within a material and omit the faces the loader removes from those draws. Cruise Ship's main world contains 39,225 submitted triangles and Warehouse contains 2,644. A separately loaded sky keeps its own materials and textures.

Add `--collision-overlay` to a named export to include the park's collision surface. For example, `mesh level "<install>/SKATE3.WAD" Tutorials --collision-overlay --format blend -o "<output>"` includes the original beach sky and the Tutorials collision mesh. Its 17,440 collision triangles are grouped by the 27 flag values in the source BSP.

The level's GLB scene extras and Blender scene metadata include the selected load script and its declared clipping distances where present. The player-one restart carries its original node name, position and angles. Warehouse's load script leaves its clipping distances unspecified.

Foundry exports its five cooling-vat barrels and one crate as individually named, textured objects at their original single-player starting positions. Both the Blender scene and the GLB include them by default. For the terrain alone, add `--no-level-objects` to `mesh level "<install>/SKATE3.WAD" Foundry`. In Levels, use **Include level objects**.

Named THPS3 PS2 parks open in Blender with the view centered on the playable geometry. The orbit distance and clipping range scale with the park. Blender displays metric dimensions using one inch per source unit.

Foundry's terrain contains 39,778 triangles from the game's sector and material batches. The second UV set is present on the 37,242 terrain triangles where it contains finite coordinates. The six startup objects add 192 triangles. Their placement describes the start of play, before collisions move them.

Single-player Foundry opens with fog disabled. Its load script sets a black background and near and far clipping distances of 12 and 20,000. The engine clears the world fog flag on unload, and neither Foundry's load script nor its startup script enables it. Native display and PNG capture still need the original sector draw order, framebuffer blending and depth behavior.

The retail PS2 executable (`SLUS_200.13`) maps those clip planes to about 65,528 and 6.55 in a reversed 16-bit depth buffer. Depth between them varies with the reciprocal of camera-space Z (`0x22CD50–0x22CDC0`). The world VU emits X and Y in sixteenths of a pixel and truncates vertex depth to an integer through packed XYZF2 (`0x305390–0x305408`). World draws accept equal or greater depth (`0x17B718–0x17B748`, `0x24C498–0x24C4D0`). Material flag `0x10` suppresses depth writes independently of the sector draw queue (`0x25BA08–0x25BA54`).

The original Foundry BSP contains 1,231 nonempty BinMesh commands. Its material flags hide 88, leaving 1,143 draws across all sectors. Of those, 284 use source-over, fixed subtract, or fixed add. In the same order, 96, 3, and 88 of those batches also write depth, for 187 in total. The WORLD hook keeps the old depth when the source alpha test fails. A native renderer needs to preserve that rule for blended draws as well as for opaque draws.

The prepared terrain carries the strict zero-reference alpha comparison,
reversed depth comparison, depth-write flag, and original submission order.
Preparation rejects any material whose original WORLD program it cannot
resolve. The integer GS blend equation stays with each material program.

The current Shared D3D12 route splits opaque and blended draws and cannot
preserve the WORLD order across those passes. Foundry needs a renderer that
can apply its integer blend against the previous pixel while honoring the
independent depth-write flag. The review site's Workbench texture view used
studio lighting and skipped the exported material graph and baked vertex
colors.

## THPS3 PlayStation 2 playable profiles

`mesh skater "<install>"` lists the named skaters in game order. You can also open `SKATE3.WAD` directly with its matching `SKATE3.HED` alongside it. To inspect Tony Hawk's outfit, board and texture selections on the disc, run `cas profiles "<install>/SKATE3.WAD" --skater hawk`.

The Windows Models gallery and the skater export command read the same model document. Tony's profile supplies his shirt, shorts, deck artwork, body proportions and gameplay idle. The Blender and GLB writers each read that document directly.

THPS3 PS2 uses inches for world positions, and both skater exports retain those numeric coordinates. Across Tony's 1.067-second idle, the reopened files matched the bind positions and UVs of all 8,739 triangle corners. At 289 sampled times, the largest posed-position differences from NMT were 0.01571 mm in Blender and 0.0009683 mm in GLB. Editing a hand bone's key moved its fully weighted vertex. Tony's outfit uses one bind palette. [Measurement and scale reference](thps3-ska-animation-correctness-handoff.md#named-skater-export-accuracy)

**Render GIF** uses the named skater's native scene and authored idle for a single selection or checked roster rows. Auto faces the skater and fits the whole loop to one camera. A retail offscreen export of Elissa Steamer at 6 fps produced six distinct frames over 1.07 seconds, with her board in view.

```powershell
mesh skater "<install>/SKATE3.WAD" hawk --format both -o "<output>"
```

On Windows, use `mesh-render "<install>/SKATE3.WAD" --skater hawk -o "<output>"` for Tony's posed full body, or `generate-actor-thumbnails "<install>/SKATE3.WAD" -o "<portraits>"` for the roster's head-and-shoulders portraits.

## Generating skater portraits

The Windows CLI writes the Models gallery's skater portraits as individual PNGs. Pass an install folder and an output directory. On PlayStation, the verified retail rosters include THPS1 (12 portraits), US THPS2 (16), US THPS3 (15) and US THPS4 (15). All four can render the roster from the original executable, WAD and HED. The THPS3 PlayStation 2 roster has 21 skaters. On Project 8 for PlayStation 3, the command resolves 17 skaters from the install or its original `DATA/PAK/qb.pak.ps3`. On Game Boy Advance, the rosters include THPS2 (15), THPS3 (16), THPS4 (18), Underground (17), Underground 2 (10), American Sk8land (8) and Downhill Jam (24).

```
NeversoftMultitool generate-actor-thumbnails "C:\Games\THPS3" -o "C:\Portraits\THPS3"
```

The default size is 96 × 96 pixels. Use `--size 256` for larger portraits. The command prints the paths it writes. If an actor cannot be rendered, it reports the actor and reason, continues with the roster, and returns exit code 1.

The Windows command wrote all 16 THPS3 portraits from the original GBA
cartridge. It wrote all 33 US retail THPS2 N64 outfit portraits using their
original outfit IDs as filenames. The three alternate Spider-Man outfits
`secret3b`, `secret3c` and `secret3d` use the original draw group's texture
coverage in the static portrait. [Retail draw details](backlog/app-review-2026-08-12.md#b5-thps2-alternate-spider-man-outfits--draw-dispatch-traced-december-1-2026)

## THPS2 Nintendo 64 skaters

`mesh skater "Tony Hawk's Pro Skater 2 (USA).z64"` lists 33 outfits for 15 named
skaters in retail roster order. The command also accepts the folder containing
that cartridge. Select an original outfit ID, for example `hawk2b`, and use
`--format glb` or `--format blend` to export the textured model. The roster's model
name and geometry bank identify each outfit. These exports use the static model.

Models can preview rigid Nintendo 64 objects directly in the shared renderer
when their materials use the ordinary opaque, masked or source-over modes.
The preview retains the prepared corner normals, colors and texture bindings.

On Windows, `mesh-render "<cartridge or folder>" --skater hawk2b -o previews`
selects the same outfit and writes a static model PNG.

## Inspecting Xbox DDM and PlayStation PSX models

`mesh info <file.ddm>` reads the original object bank and looks beside it for a same-stem DDX texture archive.
Use `--json` for a machine-readable report or `-v` for details about source records and writer support.
For example, `mesh info frontend/earth.DDM --json` reports 347 points and 540 triangles for the THPS2X globe, plus the 1024×512 BC1 “Mother Earth” texture from `earth.DDX`.
DDM inspection covers the object bank. Level placements belong to its separate PSX companion.

For THPS1 PlayStation skaters, `mesh info` reads the stitched mesh, HIER joints, embedded textures and the original animation slot table. On retail `CD/hawk.psx` it reports 383 source vertices, 318 polygons, 11 textures and 78 compressed animation slots. The normalized clip count is zero. The command exits 1 because the source-preserving GLB and Blender writer plans require material preparation for the PlayStation draw packets. The ordinary NMT `mesh --format both` path can export the textured rig.

`mesh info` also reads static PlayStation v4 banks with packet colors and embedded 4-bit or 8-bit indexed textures. It counts stored points and authored polygons, so a quad counts as one face. In the original Tony Hawk’s Pro Skater, `CD/skburn_o.psx` has 65 points and 64 polygons. `CD/items.psx` has 215 points, 209 polygons, six 4-bit textures and six texture palettes alongside its vertex-color palette. Each texture keeps its source palette association. Use `mesh formats` to see the supported reader families and output writers.

Use `mesh dump CD/skburn_o.psx > skburn.json` to inspect the full `ModelDocument`, including the stored polygon topology. Add `--native` to include the original bank bytes in the JSON. Both commands use the same source readers and companion lookup.

On Windows and Ubuntu, `mesh dump --native` preserved the original bank bytes for all three files above. For `items.psx` and `earth.DDM`, `mesh info --json` reports `Completed` and returns exit code 1 because the GLB and Blender writers require material preparation. The `writers` array gives the reason for each format.

For the retail THPS1 PlayStation character, `mesh CD/hawk.psx --format both` produced a textured, rigged Tony Hawk in each format. The GLB contains 542 UV-textured triangles, 11 embedded images and a 19-joint skin. Blender 5.3 opened the independent `.blend` with 19 bones and all 11 packed images connected to materials. No animation was selected.

## PS2 texture upload adapters — November 15, 2026

The application byte/nibble transport and dimension gates now use explicit
selection and range predicates around the existing Shared mappings. The retained
contracts include partial inputs, non-power-of-two dimensions, explicit 16-bit
upload preference and independent output arrays. Shared mappings and caches are
unchanged.

Both Full builds pass, with 83 focused cases passing, including 30 new cases,
five pinned PS2 image decodes and two independent PSP RGB comparisons. The broad
explicit corpus sweep was deliberately not run. Owned source has no new
analyzer findings; all 211 preserved file identities and the built DLL/PDB copies
match. See [the scoped review](complexity/ps2-swizzle-adapter-20261115.json).

This is technical compatibility qualification. Historical THUG/THAW provenance,
notices and the separate PS2 exclusions remain. Rewriting the adapters and passing
these checks do not establish licensing clearance, original-console parity,
GUI acceptance or current Linux delivery.


## PS2 GS display alpha — November 15, 2026

GS dump display composition now uses the stored PSMCT16/PSMCT16S alpha bit
(0 or 128) independently of TEXA texture-alpha expansion. The bit is retained
after framebuffer masking and FBA with its framebuffer-width cache entry.
Texture samples and diagnostic snapshots preserve their existing alpha behavior.

The portable Full build and 118 runnable focused cases pass, including all 34
new cases. Two existing original-capture cases skip because their local GS dump
is absent. The final Windows Full build passes with no new owned diagnostic.
This fixes the recorded opaque-alpha approximation; it does not qualify AMOD,
exact hardware rounding, other display placement/timing, or GUI/game parity.
See [the scoped review](complexity/pcrtc16-alpha-20261115.json).


## Canonical normalization-bound adoption — November 11, 2026

The source pin advances from `765d29a9` to exact canonical Shared
`fee94feb96ec10d26d1966a4dcebf225fa032939`. Its four Core production changes tighten
Granny native proof bounds without changing tolerances, work limits, packages or
existing public contracts. Clean AWE-consumer qualification passes 258 Core,
40 application and 10 Blender cases, with PE/PDB/source checks.

NMT has no production Granny proof producer; its static adapter rejects those
tracks. The common numerical qualification is reused. No NMT build or native
capture is claimed for this adoption; compile/payload checks join the next normal
integration batch. The 207 inherited working files remain byte-exact. Existing
published binaries retain their recorded earlier source identity.


This document follows development on `main`. It is not a support list for the
downloadable application. The published stable baseline when this tracker was
introduced on 2026-09-09 is **v1.3.4**; root `README.md` is reserved for release
documentation under the [release policy](release-policy.md).

Keep implementation progress and proposed README additions here or in the linked
documents. Their parser, CLI, corpus, and native-reference results do not by
themselves establish verification in the GUI. Some individual GUI checks may be
recorded there; a release review must select and verify the exact claims to ship.

## Work awaiting release review

| Area | Development references | Release documentation status |
|---|---|---|
| Shared Explore and glTF boundary | [Adoption and scoped verification](shared-explore-adoption.md) | Unreleased isolated snapshot; no new game-support claim |
| GBA Tony Hawk titles | [Support matrix](formats/gba-tony-hawk-support.md), [GAX audio](formats/gba-gax-audio.md), [rider animation](backlog/gba-rider-model-animation-handoff.md) | Pending review of each advertised GUI flow |
| GBC THPS1–3 | [GBC support](formats/gbc-support.md) | Pending review of each advertised GUI flow |
| J2ME, N-Gage, and Zodiac | [Mobile support](formats/mobile-support.md), [asset coverage and limits](formats/mobile-parity.md) | Pending review; distinguish dedicated CLI commands from GUI features |
| N64, DS, Wii, PSP, Xbox 360, and PS3 additions | [Corpus audit](corpus-robustness.md), [format references](formats/README.md) | Pending review by game, platform, and feature |
| Improvements to previously documented platforms | [Format references](formats/README.md), [corpus audit](corpus-robustness.md) | Promote only changes verified for the release candidate |

This is a review queue, not a claim that these areas lack implementation or that
every feature has the same validation status. Preserve detailed evidence and
remaining limits in the relevant reference document.

## Original mesh PNG capture (unreleased)

The Windows CLI exposes native PNG capture using the Models tab's preparation
and renderer:

```powershell
NeversoftMultitool --no-gui mesh-render "path/to/model.ddm" -o "renders" --size 768 --preset object-review
```

This reads the original mesh and its companions directly, without a GLB
intermediate. `object-review` produces five named views. Omit the preset to use
one view with `--azimuth` and `--elevation`; the default long edge is 512 pixels.
Existing PNGs with the same names are overwritten. Use `mesh-render --help` for
the format-specific texture options.

For a mesh retained in an original archive, select its full relative path:

```powershell
NeversoftMultitool --no-gui mesh-render "path/to/original.wad" --entry "models/model.ddm" -o "renders"
```

`--entry` uses the existing Models archive readers, including their ZIP route.
It selects one case-insensitive full path (either slash style), rejects missing
or duplicate matches, and resolves companions within that same archive using
existing directory-local and ambiguity rules. It does not extract files or
open a nested archive automatically. Output still uses the mesh basename and
defaults beside the physical input. Without `--entry`, loose-file behavior is
unchanged. The retained archive outlives preparation and capture, including
retryable cleanup.

On November 16, the corrected Full solution build compiled both portable and
Windows applications; its only compiler error was a missing required archive
backend argument in a new test. The corrected test-only Full build passed with
zero errors, followed by 61 focused cases passing with no skips. Subsequent
ownership annotations change no executable body and are not a new build claim.

The original Apocalypse `CD.WAD --entry items.psx --size 512` capture then exited
zero and wrote a 512 x 76 `items.png`. The saved image was viewed: all six textured
pickup objects are visible against the black background. This qualifies the
exact archive-member CLI route, without an original PlayStation pixel-parity or
new GUI qualification claim.

The command admits the existing static native profiles for DDM, supported DFF,
rigid unlit PSX v3, PSX v6 and carved GBA character files. PSX v3 preserves
authored object offsets, packet colors and opaque or binary-cutout textures;
animated, lit and semitransparent profiles remain unsupported. Its native
preview, picking and thumbnails are qualified for the original Apocalypse
pickup bank; original PlayStation raster parity is not established.

DDM files with a same-stem PSX companion
use the existing placed-world preparation, preserving authored placements and
source coordinates. This route retains the native world's material and geometry
restrictions. A filename alone does not establish support; unsupported inputs
fail explicitly, without a compatibility-renderer fallback. The current command
accepts one loose source or explicitly selected archive entry; other world
formats and general animation capture remain unsupported. The portable CLI reports that native Direct3D 12 rendering
requires Windows.

The source-state DDM map route under development uses opaque PNG output so that
source-alpha and additive surfaces blend against the selected background in the
original display color domain. It retains authored base/detail texture levels,
filtering, vertex colors, cutout threshold, culling and transparent object-sphere
ordering. It selects the original normal-startup antialiasing profile and integer
24-bit depth.

On November 11, the original Warehouse map from **Tony Hawk's Pro Skater 2X
(Xbox, 2001)** completed one windowless native CLI capture at 3840 x 3742. The
saved PNG shows the textured map, ramps, rails and placed props. The command,
source hashes and saved image are recorded in the
[current Warehouse checkpoint](foundation-common-workflow-handoff-20261008.md#current-warehouse-native-capture-checkpoint---november-11).
This verifies that capture on the current built candidate only. Vans capture,
pointer picking, browser thumbnails and GUI interaction have not been newly
qualified by this run; neither have exported GLB or Blender scenes.

This route does not claim bit-identical original GPU interpolation or depth
rounding, alternate runtime antialiasing overrides, or the opaque draw order that
depended on texture pointers in the original process. Unsupported sky, dynamic,
cube and auxiliary texture programs remain explicit refusals. GLB and Blender
exports retain their separately reported portable compositing limitations; the
native map work does not qualify their output.

The PS2 parser also retains ordered GS setup writes and complete-packet identity.
That preserves source information for subsequent native rendering work; it does
not establish the effective state of a later VU-generated draw or add a PS2
native actor renderer.

## Preparing a support claim

For each candidate addition, record the proposed user-facing wording, the game
and platform, whether it is GUI or CLI-only, the tested input/build and steps,
the observed preview/export result, and remaining limitations. Move accepted
claims into `docs/releases/<version>.md` during release preparation and update
root `README.md` only with that release. Unverified claims stay here or in their
format document and can be committed alongside ordinary development changes.

## November 11 canonical Shared adoption

The Shared gitlink now targets `1733868e9acce5af76b8e813e53f2ebd9c292db7`.
The audio source contracts follow the current owned-input and localization paths;
the export test helper locates the pinned Khronos validator through Shared's
verified override/cache lookup while retaining legacy repository candidates.
There is no download or PATH search, and a corrupt tool is a failure.

The corrected locked Fast portable/test build passed with seven warnings and zero
errors; 81 affected cases passed. Sixteen original-file cases were explicitly
excluded from that run. A separate three-case continuation passed with no skips,
validating six actual GBA/PS2 GLBs with Khronos 2.0.0-dev.3.10, zero errors and zero
warnings. The other 13 explicit cases were not rerun or newly qualified. Windows
passed with 46 warnings and zero errors in 4m16.25s. Logs remain under
`TestOutput/resume-canonical-pin-20261111`.

The candidate included 207 inherited paths preserved byte-for-byte and left
uncommitted; this scoped adoption does not establish a clean release candidate,
new GUI acceptance, native rendering parity, or current Linux qualification.

## November 11 follow-up Shared convergence

The consumer pin moves from `1733868e9acce5af76b8e813e53f2ebd9c292db7`
to `765d29a9f6d45dc93af05bafb18564c44dba57fb`, over NMT
`69861601cb56a8c8c594140ee90e8918a937a70c`. The only intervening Shared
production change adds the already qualified exact portable Blender 5.1.1 image
to the inverse-runtime qualification table, retaining the earlier image. NMT's
static-DDM Shared writer route rejects animation and skin; it does not enter that
inverse qualification branch. No consumer API or dependency change is involved.

The locked Fast portable/test build passes with 56 warnings and zero errors in
2m46.86s; all 17 ordinary `SharedDdmBlendExporterTests` pass without skips in
7.618s under the actual application runtime configuration. No opt-in or Blender
process was used. The [runner](../TestOutput/resume-canonical-pin-20261111/run-pin-765.ps1)
reuses the existing inherited-file manifest; all 207 inherited files, their hashes
and their status remain exact. Existing warning/dependency debt remains open.

This scope adds no Windows/GUI/Linux/native-runtime qualification. Existing
published binaries and delivery receipts retain their original `1733868e`
provenance; this source-pin adoption does not relabel or republish them.

### Animation preparation retains the accepted preview

The Models animation selector now keeps its accepted row, scene, running clock,
camera and capture source while another same-character choice is parsed and
material-checked. Character and animation-catalog inputs retire before handoff;
failed, canceled or stale preparation cannot publish a different choice. Native
refusal that already has an eligible compatibility path is prepared before handoff.
The accepted row changes only with actual preview publication, separately from
optional visibility metadata. Checked multi-clip exports keep their own selections.

This boundary ends when the existing viewer handoff begins. Native staging/mount
failure keeps its existing fallback behavior; no first-Present rollback is claimed.
Source switches and shutdown still drain work and retain failed input cleanup for
retry. The portable admission tests cover delayed reads/retirement, same-row newer
requests, stale success/failure, cancellation, and the viewer's completion wrapper
for callback cancellation and final cleanup failure. The Full-profile test-project
build and all 57 focused portable tests pass (0 failed, 0 skipped), with no diagnostics
on this feature's compiled changed lines; the test PDB matches current authored
sources. GUI behavior has not been requalified.
