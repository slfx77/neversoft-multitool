# Development status (unreleased)

The [game compatibility matrix](game-compatibility.md) tracks NMT's remaining work by build and media type alongside the framework milestones. Edit ratings there. Run `python tools/scripts/sync-game-compatibility.py --stdout` to preview the README with one J2ME row per game. Follow the [release documentation policy](release-policy.md) when updating the root README for a stable release.

## PlayStation level records

Explore Data shows the location, trigger, sound-bank name, competition status, initial lock status, and menu artwork where the executable supplies those verified Tony Hawk level fields. THPS4 uses a shorter row layout. Its records include location, trigger, and artwork.

The retail US THPS3 executable's Movies records show the title, disc path, declared dimensions and end frame. A separate field reports whether the named file is present beside the executable in the current source.

Trick records include the point assignments authored in the trick script. When a script assigns several values, they appear in script order.

Records includes the original gap names, IDs, base scores and table slots in the retail US PlayStation releases of THPS1, THPS2 and THPS3. It also displays the categories authored in THPS2 and THPS3.

THPS4's retail US PlayStation level-select overlay supplies 285 score and name records in 38 category tables. Records shows the original overlay as the source.

The retail US PlayStation THPS1 level records include the tape and medal counts checked when unlocking a level.

Competition levels in the retail US PS1 releases of THPS1, THPS2, and THPS3 show the gold, silver, and bronze score thresholds read by the judging routine.

## PlayStation game records in Explore

The D2 candidate uses the Shared Overview and Records controls for the current Explore source. It adapts the existing PlayStation readers for level names and goals, skater profiles and decks, trick names and animation slots, Spider-Man cheats and character sheets, and Create-A-Skater parts and presets. The record detail names the source file. Presets require an unambiguous parts file in the same source directory.

Explore > Data opens the new views. The existing TRG and QB decompiler is available under Data > Scripts.

Records > Text reads the English `GameText` arrays from the retail US PlayStation releases of THPS1 through THPS4. It shows the original table index and executable for each entry, including repeated and blank entries. The four tables contain 157, 478, 511 and 517 slots respectively.

## Files layout

In Explore → Assets → Files, Details uses the shared resizable Name, Details and Size columns. Details shows the file type and, for recursive results, the relative folder. Select the Details header to sort by type. The Sort menu also offers Folder when the listing contains nested paths. Switching between Details and Thumbnails keeps preview focus separate from the export checks.

The compact navigation rail keeps Archive Extractor on one line. The hamburger opens the app navigation, while the pane button next to Filters toggles the asset tree.

## Explore Assets location

The Assets gallery uses the Shared location bar for the current folder or container, Up navigation, and Include subfolders. The Windows candidate built successfully. Native interaction verification is pending.

## Explore Assets container counts

Explore Assets prepares member rows and counts in the background for supported PSX texture containers and WAD archives at the current location and in folders expanded in the tree. The existing image readers decode textures when needed.

## Explore Assets PlayStation level names

The Assets gallery, tree and Details use the in-game level name when the PlayStation executable identifies the file. Assets resolves the boot executable for nested extracted CD folders and disc CD.WAD archives using the same resolver as the native viewer.

## Project 8 skaters and the American Wasteland Xbox 360 roster

Opening a Project 8 PS3 skin uses its matching geometry and texture files. For Tony, keep `pro_hawk.skin.ps3`, `pro_hawk.skiv.ps3`, `pro_hawk.tex.ps3` and `pro_hawk.tvx.ps3` together. Use `mesh pro_hawk.skin.ps3 --format blend -o out` for a static Blender model. The ordinary mesh and skinned-animation exports use the diffuse texture and color declared by each supported skin shader. The original normal maps, specular response and character customization layers still need shader support. The default PS3 SkinShader takes alpha from the diffuse texture. Nyjah’s hair discards samples below 20/255 and Bob Burnquist’s glasses use straight-alpha blending. The editable Blender shader handles the ten `pro_adams` draws that test alpha before blending. Standard glTF retains their blend and NMT records the original cutoff in the exported metadata.

The native static and posed skin adapters now carry the PS3 SkinShader’s inclusive alpha test to Shared. For Nyjah’s hair, pixels at or above 20/255 retain every raster-covered sample. For Lyn-z Adams Hawkins, three blended draws retain their 16/255 cutoff and seven retain 32/255. An enabled test applies to color and inspection. The Xbox 360 skin and Skate Park records still need independent confirmation of the comparison function before using the same native rule. Windows color and inspection checks are pending.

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

For a static Xbox 360 model, open `DATA/COMPRESSED/MODELS/SKATER_PRO/pro_hawk.skin.xen` beside `pro_hawk.tex.xen`. The copy in `cas_shared.pak.xen` uses its sibling `Pro_Hawk.stex.xen`. NMT reads the original shader's diffuse sampler and color. The default Xbox 360 SkinShader in `DATA/FXFILES/MaterialLibrary.bin.xen` samples the diffuse texture on sampler 1 and writes its alpha directly to the output. Tony's three hair draws blend the strands over his face. The retail executable sets alpha compare to GREATER at `0x8235E4BC–0x8235E4D8`. The material binder at `0x82355EB0` converts the byte at `+0x38` to a float reference, enables the test from flag `0x40`, and selects blend mode separately. The native preview applies a strict test to Nyjah's 20/255 cutout and the other enabled positive references in the retail pro roster, including Lyn-z's 16/255 and 32/255 blended draws. A GPU comparison against original hardware is pending. Normal maps and specular response still need shader support.

American Wasteland on Xbox 360 selects `pro_Hawk` and `Pro_hawk_Head` for playable Tony. The skateshop script uses `Pro_Idle01` as one of its standing poses. The separate `skater_hawk` on the same disc carries the Underground 2 outfit. Its 3,463 triangle surfaces and all 20 texture IDs match the original Xbox Underground 2 model. A search of the shipped QB and SQB scripts found references to the playable body and head and none to `skater_hawk`. Its use outside those scripts is unconfirmed.

On Windows, `mesh-render pro_hawk.skin.ps3 -o previews` renders the Project 8 skin with its original diffuse textures in bind pose. For American Wasteland on Xbox 360, `mesh skater "<install>"` lists the 13 playable pros in roster order. Use `mesh skater "<install>" hawk --format blend -o out` for Tony's playable body, head, selected board and shop idle. Choose `--format glb` for glTF, or use `mesh-render "<install>" --skater hawk -o previews` on Windows for a posed PNG.

## Project 8 PlayStation 3 Skate Park

The PS3 level script names `Z_Cretepark` “Skate Park” and `Z_Ghetto` “Slums” and lists `Z_Skateshop` by its internal name. Run `mesh level "<PS3 install>"` to list the available scenes. NMT reads each main scene and texture dictionary from its own primary package and the associated geometry and texture pixels from its sibling VRAM package under `DATA/ZONES`. It also accepts each primary package directly.

```powershell
NeversoftMultitool mesh level "<PS3 install>" "Skate Park" --format blend -o out
NeversoftMultitool mesh level "<PS3 install>" "Skate Park" --format glb -o out
NeversoftMultitool mesh-render "<PS3 install>" --level "Skate Park" --azimuth 35 --elevation 35 --size 960 -o previews
```

The Windows PNG preview, Blender export and GLB export use the terrain’s original geometry, vertex colors and primary diffuse textures. The park has 30,143 exported triangles. Reading the scene texture slot separately from the RSX sampler unit corrects two bindings that selected normal maps as diffuse and brings the source diffuse count to 106. The corrected preview awaits a fresh render. The `.blend` opens with the neighborhood and concrete park framed together. Terrain layer blending, foliage transparency, console lighting, sky and gameplay objects remain open. The material metadata preserves the other source samplers.

Levels uses the native isometric thumbnail route for admitted PlayStation 3
and Xbox 360 parks. The thumbnail supplies the opaque background required by
display-space blending. CPU preparation and 96- and 192-pixel framing passed
for Skate Shop and Slums on PS3, Your Skate Lounge on PS3 and Xbox 360, and
Santa Monica on Xbox 360. Skate Shop retained its baked-light inputs. The
Windows gallery still needs a rendered check.

The catalog source also adds Cartoon, Capitol, Factory, Funpark and Suburbia
with their retail names and exact package keys. The existing readers decoded
each scene and resolved every diffuse texture used by the material passes they
can project. Cartoon has 53,430 source triangles and 147 such textures.
Some shaders lack a qualified diffuse projection, and the new catalog entries
still need the rebuilt CLI and desktop checks.

The retail Decal technique 1 routes vertex color to RGB and calculates
alpha as diffuse texture alpha times `m_psPass0Color.a`. The four Skate Park
draws for `6F4873C4` use diffuse texture `4B15D406` and an authored alpha
multiplier of about 0.669. The scoped straight-alpha projection covers
27 source draws in Skate Park and 22 in Slums. The native preview and direct
Blender material apply the recorded 3/255 cutoff to filtered alpha. GLB
uses standard `BLEND` and carries the raw reference and raster state in
material extras. A same-camera software GLB check verified the visible
change on the selected Skate Park decal.

In retail BLUS30011 v01.02, the material setup reads the alpha-test enable
from property flags at `+0x24` and the reference byte at `+0x34`.
`0x5A9594` emits RSX ALPHA_FUNC and ALPHA_REF at `0x5A966C` with
`GREATER` (`0x204`). The cached path at `0x5A9990` checks the reference
before skipping that write. The alternate indexed-draw setup loads the same
property offsets and emits the same comparison at `0x5A9330`.
Blend mode 0 disables blending and mode 3 uses source alpha and inverse
source alpha. [RSX method and comparison constants](https://github.com/RPCS3/rpcs3/blob/master/rpcs3/Emu/RSX/gcm_enums.h)

Skate Park's `861D5712` now uses a cutout at 15/255 on two draws and
`923A179D` uses a 55/255 cutoff before source-over blending on one draw.
Both use the original `C32972BB` diffuse texture. The NMT model retains
the raw reference. Native preview and direct Blender reject equality, and
GLB MASK applies the same boundary. GLB BLEND carries the comparison and
reference in extras for readers that understand the source material.
Depth behavior and submission order still need a matching retail frame.

City Park and the School exterior now have catalog entries. City Park's two
draws with no UV stream retain their geometry and source material. The School
exterior keeps nine billboard quads and verifies that each stored pivot matches
the draw center. The texture bindings and camera-facing behavior still need a
matching render check. Bedroom mesh 111 uses material `A0EE1D2D`. Its diffuse
shader reads RSX vertex input 9, and the retail binder clears that slot's
enable bit for both fresh and cached declarations. The other Bedroom draws
using this material bind their own UV1 arrays. Mesh 111's consumed UV value
still needs an original RSX check. The School interior, Hilltop and Main
Street store nonfinite UV words for some textured triangles. Their mapping
remains open.

## Project 8 PlayStation 3 Training

`mesh level "<PS3 install>" Training` and Levels select the original main
scene and its paired VRAM and texture records. Its initial view has 6,506
triangles and 75 diffuse images. Fourteen techniques use original UV0 and
their recorded diffuse scale and color. The three road draws use a scale of
0.25. The seven `_ENGINE_Default_Diffuse` draws sample source UV1.

One draw declares no UV stream. Its owned BC1 texture is opaque white across
all 85 blocks in its four authored mips. The diffuse projection retains that
image and the draw's blue vertex color. The original no-UV declaration stays
in the source model. The original Special Abilities tutorial script creates
and removes this 84-triangle overlay during the lesson. Levels offers the
overlay as an unchecked visibility group. Enabling it adds the geometry to
the view and to exports of that selection. Both states passed CPU checks
through native scene preparation, GLB encoding and the direct Blender package.

With the installed game's `PAK/qb.pak.ps3` available, Training also reads
the five lesson flags declared off by the original story-reset script in
`chapter_info.qb`. The flags join 42 prop sectors through the inherited
node declarations. Levels exposes the Ollie, Vert, Manual, Grinds and Combos
props as individual toggles. Their meshes remain in local space and use the
positions and yaw in the original nodes. Enabling all six controls restores
the full 13,849-triangle scene. The baseline represents the story reset.

The Havok overlay uses those same lesson toggles and placements. The 57
initial surfaces retain the static collision and the Special Abilities
trigger. Enabling all lessons adds 63 surfaces, including 21 bodies with
no corresponding render mesh. The original PS3 renderer still needs a
comparison for the four rotated Ollie props and the order in which each
Training entry point initializes its flags.

Levels, gallery thumbnails and automatic `mesh-render --level Training`
captures start inside the course.
NMT places the inspection eye 1.65 model units above the original Player 1
restart and looks into the enclosure. The game sets its cinematic camera
separately. Explicit capture cameras can still select another viewpoint.

```powershell
NeversoftMultitool mesh-render "<PS3 install>" --level Training --camera-eye=-10,4,-18 --camera-target=-18,4,30 --camera-fov=55 --camera-size=960x540 -o previews
```

The geometry check from this camera shows the course and roof supports. A
Windows render and gallery check, a saved Blender check, and the authored
culling, layered lighting and blend states remain open.

## Project 8 PlayStation 3 Slums

`mesh level "<PS3 install>" "Slums" --format glb -o out` selects the original `z_ghetto` scene. Four techniques verified against the retail PS3 material library and shader instructions supply the original diffuse sampler, UVs and tiling for 11 Slums materials. The Windows offscreen renderer produced a base-diffuse preview from the original package. Layered terrain, reflections, lighting and shadows still need renderer support.

Slums and Skate Park share the cutout projection for the original
`DiffuseTerrain3` technique 8. In the PS3 material library, `0x15706C`
samples the diffuse RGBA, `0x15707C` multiplies it by the material color, and
`0x1570CC` writes that alpha to the output. The vertex color contributes
RGB at `0x15709C`. The [RSX operand layout](https://github.com/RPCS3/rpcs3/blob/master/rpcs3/Emu/RSX/Program/RSXFragmentProgram.h)
identifies the output masks and swizzles.

The importer retains the authored vertex bytes in the original mesh and
uses unit vertex alpha in the projected material shared by the native
viewer, GLB, and direct Blender export. The original 99/255 cutoff on Slums
material `77D0D7C5` now applies to all three storefront draws. The third
draw retains its zero-alpha source vertex, which is used by two triangles.
The focused retail check prepared 44 Slums cutoff draws and the existing 16
Skate Park draws. The game's RSX comparison and depth state still need a
matching capture.

Direct Blender export applies the cutoff to filtered alpha and keeps the
authored RGB tint on the projected masks. A Blender 5.1.1 save-and-reopen
check covered the Slums material `407CD7F7` at `50/255` and verified that its
texture remained packed. An inside-level visual check is pending.

## Project 8 PlayStation 3 Skate Shop

`mesh level "<PS3 install>" Z_Skateshop --format glb -o out` selects the scene named in the retail level script. Its 929 source draws use 42 distinct primary diffuse textures from the paired packages. Fifteen additional techniques have verified diffuse slots, UV sets and tiling. The Windows offscreen renderer opened the scene. Khronos glTF Validator reported zero errors and zero warnings for its GLB. Layered materials, reflections, lighting and shadows remain open.

On Windows, use the native renderer to capture a view inside the shop:

```powershell
NeversoftMultitool mesh-render "<PS3 install>" --level Z_Skateshop --camera-eye=13.65,1.58,-2.15 --camera-target=10.15,1.35,3.35 --camera-fov=45 --camera-size=960x540 -o previews
```

The eye and target use the original Y-up level coordinates. The explicit
camera uses a near plane at 0.06 level units and an infinite far plane. Both
are inspection settings. When a projection aspect is supplied, the native
camera crops to fill the output without stretching it.

The older 60° view included an uncovered region on the left. Six sampled rays
there missed the original render mesh, the Havok collision and the prepared
geometry. The 45° view aims farther into the shop. All 32,400 sampled rays hit
the prepared geometry. A rendered check with the new camera remains pending.
The same explicit camera options are available for admitted Project 8 and
Proving Ground parks on either console and American Wasteland on Xbox 360.

The base-color projection for `DiffuseTerrain3` techniques 8 and 15 now
multiplies the original diffuse texture and vertex color by the authored
`m_psPass0MaterialColor` RGB. The opaque path accepts authored alpha 1.
This covers 428 nonwhite source draws across Skate Park, Slums and Skate Shop.
The Windows development build passed the focused park tests.

Skate Shop's direct Blender export also retains technique 15 ambient and
shadow inputs. They use physical UV5 and UV6 respectively. The source maps
cover 642 draws, with ten draws lacking an authored shadow checksum excluded.
The editable layer contains the packed source images and multiplies ambient
RGB by shadow RGB with a floor of 0.3 per channel. The active surface uses
the portable base color while the console sampler behavior is investigated.
Blender 5.3 reopened the exported rows with both UV sets and all four packed
images.

NMT's native D3D12 inspection program now binds technique 15's diffuse,
ambient and shadow textures on UV0, UV5 and UV6. The retail fragment program
multiplies diffuse, material color, vertex color and ambient RGB by twice the
filtered shadow RGB, with a floor of 0.3 per shadow channel. The Windows Models
preview, gallery thumbnails and `mesh-render` use the same application draw
route on the Shared renderer for admitted opaque draws. Draws without both
lighting textures keep the base-diffuse path. A CPU check using the retail
Skate Shop package confirmed 642 routed draws, four unique light-map images
and ten draws that retain base diffuse. The inspection program uses NMT's sRGB
diffuse and repeat-linear level-zero light maps read as raw channel factors.
Windows rendering and comparison against the console's runtime sampler and
color-transfer state are pending.

A street-level Slums capture and an interior Skate Shop capture use the native
Windows renderer. In the shop, the opaque preview drew solid black borders on
11 cone and shelf light draws using material `F9067CA7`. The native preview
uses source-alpha additive blending for that material. A same-camera capture
shows the boards and shelves through the light. The retail RSX blend state,
depth behavior, and draw order are documented below. The remaining effect
materials still need verification.
The candidate applies the same additive inspection to the five overhead
lamp quads using `B6541A1D`. They use the same authored blend value as the
cones. The source texture has a black rim and bright center, with opaque
alpha at all six mip levels. The black rim contributes zero light and
lets the ceiling remain visible. A source-linked check admitted all five
lamp draws alongside the 11 cone draws. A live view of the lamps is pending.
The direct Blender recipe now carries that same inspection choice as editable
texture, vertex color, alpha, and additive emission nodes. Opaque park materials
also use the prepared diffuse filter already used by the Windows viewer. The
saved Blender file and interior pixels still need checking.

Retail BLUS30011 v01.02 selects separate RGB and alpha factors at PPU
`0x5C46D8`. Mode 1 adds source RGB times source alpha and replaces the
framebuffer alpha. The state binder at `0x5A9594` uses a strict greater-than
alpha test with reference 0 for cones and 50/255 for lamps. Both use LEQUAL
and write depth. A black lamp texel adds zero RGB and can still write depth.
The ordinary draw list places the lamps after the group-0 solids, then the
mode-3 materials, cones, and the separately grouped final solid. Within each
band, admission and order depend on the viewport.

The direct Blender light shader applies the original alpha comparison before
scaling emission. The export records the original RSX blend factors, depth
state, and authored sort value for both light materials. Blender and the
native additive preview still need the original framebuffer depth, alpha,
and mixed opaque/translucent submission behavior to match the retail draw.

## Project 8 PlayStation 3 Cartoon and Funpark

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

The direct Blender export builds editable graphs for eight straight-alpha
draws and six cutout draws in Cartoon, plus two straight-alpha draws in
Funpark. It packs both source images and retains both original UV sets and
source vertex RGBA. Cartoon materials `C41A9233` and `6F25A10B` use
coverage `diffuse alpha × vertex alpha × mask red` with a 50/255 cutoff.
Funpark's `FC80E803` uses a 1/255 cutoff and blends surviving fractional
alpha. The preview applies an inclusive edge. The exact retail comparison,
depth state, and Cartoon's additional packed `0x100` flag remain open.

In Scene Properties, set or keyframe **Project 8 Shader Time** to inspect
the effect at a supplied time. The graph starts at time zero and uses
repeating, linear texture sampling for inspection. The original clock and
sampler register writes remain unverified. Other Wibbler techniques and
blend states, water materials, native viewer animation, and GLB animation
remain open.

Cartoon has nine water draws and Funpark has seven. The material library
binds two normal maps, a blend map, and a reflection cube. Fifteen draws
also sample a runtime ripple texture on RSX unit 12. Cartoon draw 117
(`ABDA6A03`, `WaterCubeRefraction`) reads that texture in projected screen
coordinates. The retail water manager clears a shared color target and adds
the RGB of active ripple stamps. It replaces alpha on each stamp. The default
target is a linear 320 × 180 A8R8G8B8 image with one mip. Stamp age advances
with frame time. The viewport's active water list controls redraw.
Cartoon draw 1037 (`9056FB00`, `Water`) uses only the four authored texture
inputs. Funpark uses the same material and texture keys with a different
shader that also reads unit 12. Native NMT previews still need the runtime
ripple pass.

Direct Blender export retains the original sampler inputs for all 16 draws
in the Shader Editor. It packs the two normal bindings, blend map, six
reflection cube faces at mip 0, and the named material vectors from each
park's own texture bank. Cubemap `02360408` has five mips per face. The reader
uses the verified face stride to extract the base levels. The water frames
show the missing runtime ripple input where it applies.

Cartoon draw 1037 has an editable inspection surface in the direct Blender
export. It uses the original uniform normal and binormal, samples the
scrolling normal maps on UV0, and mixes reflections and refractions from the
six packed cube faces. The user can set **Project 8 Shader Time** and
**Project 8 Water Shader Set** in Scene Properties. The supplied view and
time drive the export from the program's embedded ShaderSet default of 0.
Blender 5.3 reopened the isolated ten-vertex draw and rendered it at times 0
and 4.25. ShaderSet 2 rendered opaque black as it does in the shader.
The inspection surface uses linear filtering, repeating 2D textures and
clamped cube faces. The original runtime inputs, mip choice, depth and blend
state, and RSX half-precision rounding still need comparison.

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

Levels and the mesh commands accept an extracted main `.mdl.xen` when its
original `.pak.xen` is beside the extraction folder. NMT compares the selected
scene bytes to the exact package member before resolving its textures and
authored collision. The retail extraction contains matching mains for Bedroom
and Skate Shop. Both matched their packed scene in native preparation and
in-memory GLB encoding. Skate Shop retained its 5,150 collision triangles.
The Windows picker and rendered output still need checking.

The Levels gallery uses the park's native vertex-color scene for its isometric
thumbnail. Source checks fit the full Bedroom and Skate Shop bounds at both
96 and 192 pixels. The Windows gallery image still needs checking.

The retail online menu cards store 668×491 visible pixels with a 768-pixel
row pitch. The Xbox 360 IMG decoder now uses the recorded pitch, which removes
the bands in the menu art. All 13 cards matched between the packed and loose
copies. [Xenos fetch layout](https://github.com/xenia-project/xenia/blob/master/src/xenia/gpu/xenos.h#L1141-L1154)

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
alpha references. The shader uses the bound sampler's filters. The texture
bank supplies the original fetch descriptor. The game’s final bound sampler
state and alpha comparison remain open.

## Proving Ground PlayStation 3 BW Bridge water

The direct Blender export retains the original `WaterCubeRefraction` material inputs in a labeled Shader Editor frame. It includes the blend map, the two normal sampler bindings, all six reflection cube faces, and the authored material controls. The active surface still uses the existing base material. The original live ripple passes and effective depth and blend state remain open.

## Your Skate Lounge on Proving Ground PS3

The retail level script names the base `z_crib` scene **Your Skate Lounge**.
The named park route resolves its original geometry and VRAM packages.
`mesh-render "<PS3 game folder>" --level "Your Skate Lounge" -o "<directory>"`
rendered the base scene on Windows. It uses 1,315 triangles and 18 of the 21
base images declared by the scene's materials. The separately packaged lounge
themes and the desktop check remain open.

The retail PS3 script `crib_get_default_settings` selects `Z_Crib_Default`,
shown in the theme menu as **Warehouse**. The game ships this theme in a
separate scene with 6,099 triangles. A separate script restores 43 objects
using eight models from `RIGGER_PIECES.PAK.PS3` and `CRIB_OBJECTS.PAK.PS3`.
The PS3 and Xbox 360 scripts contain the same 43 placements. The restore path
reads `crib_default_pieces` in `67A113DD.qb`, calls
`cap_restore_pieces_from_array` in `Cap.qb`, and forwards the stored `quat`
to `CreateCompositeObject` as `Params.orientation` in `16CC6FFB.qb`.
The three stored values contain only a Y component throughout this layout.
For the two pairs of Slums Dumpsters, a quaternion half-angle predicts a
yaw magnitude of 0.813°, close to the 0.806° and 0.776° angles between the
instance positions. Their X-aligned mesh supplies a sign check. The older
Underground engine reconstructs a positive scalar and would turn that axis
opposite to the slope of the placement lines. Proving Ground's native
matrix and any model-facing adjustment still need a direct check.
The PS3 material reader now selects the original base
texture for 34 of its 59 draws, including the layered decal. The other draws
use 24 billboards and a depth-softened edge effect.

All 24 billboard draws use material `8A94610F` and have an authored quad
with a separate center pivot. Its `Billboard_Fast` shader (`A17D40ED`)
offers ScreenAligned, UpAxisAligned, and RollConstrainedScreenAligned. The
three variants accept the same vertex inputs and sample texture `45E6A153`
through UV0. The material's first state word is 1 here and 0 on PB Bridge's
material for the same shader. Project 8 used this word as a zero-based
technique index, which would select UpAxisAligned for Warehouse. A retail
draw trace can verify that selection by the 17-, 40-, or 32-instruction vertex
programs, respectively, in `MATERIALLIBRARY.BIN.PS3` at `0x293D88`,
`0x294598`, and `0x294F48` (starts of the instruction streams).
The 40-instruction `UpAxisAligned` program rotates each world-space offset
around its authored pivot. It locks up to world Y and takes its horizontal
facing direction from the XZ projection of `g_InvView[2]`. When that projection
is zero, it uses positive Z. The pinned Shared evaluator supports a camera-plane
aim with a locked axis and requires a nonzero projection. Matching the retail
program would also require its vertical-view fallback. A retail draw trace is
still needed to confirm that Warehouse selects this program.
[RSX vertex instruction fields](https://github.com/RPCS3/rpcs3/blob/5e3a745c470ca58f9f83e79adaaea6a322d2dc77/rpcs3/Emu/RSX/Program/RSXVertexProgram.h#L64-L196)

Warehouse's 32-triangle soft-edge draw uses material `A9B46BC4` in
scene `8864B978`. `EnvSoftEdge_pass1` samples projected screen depth on
texture unit 12, reconstructs both depths with `g_invProjMat`, and scales
opacity by the clamped absolute difference divided by the material's fade
distance of 2. The fragment program starts at `0x3E69D8` in
`MATERIALLIBRARY.BIN.PS3`. Its texture fetch is at `+0x110` and the
absolute value and clamp are at `+0x270`. The packaged material leaves slot
12 empty. A retail draw trace still needs to identify the bound depth
surface, its format, and when the game populates it.
[RSX fragment instruction fields](https://github.com/RPCS3/rpcs3/blob/5e3a745c470ca58f9f83e79adaaea6a322d2dc77/rpcs3/Emu/RSX/Program/RSXFragmentProgram.h#L26-L84)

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

## Your Skate Lounge on Proving Ground Xbox 360

Open the retail install, its `DATA/COMPRESSED` folder, or the original
`DATA/COMPRESSED/ZONES/z_crib.pak.xen`. Use
`mesh level "<install>"` to list the park,
`mesh level "<install>" "Your Skate Lounge" --format glb -o "<output>"`
to export it, or
`mesh-render "<install>" --level "Your Skate Lounge" -o "<output>"`
to render the base environment on Windows.

The original base scene rendered offscreen with 1,315 triangles and all 18
diffuse textures used by its draws. Its GLB has the same triangle count and
all 18 images embedded. The Khronos validator reported zero errors and zero
warnings. This package supplies the surrounding streets and buildings. The
separate lounge theme and placed props are still open on Xbox 360.

The default **Warehouse** theme ships in `z_crib_Default.pak.xen`. Its main
scene `8864B978` names its texture dictionary `2FA5BD2A` in the archive.
The geometry reader decodes all 37 sectors, 59 draws and 6,099 triangles.
The soft-edge draw's 32 triangles use a reordered allocation header. The
reader preserves its three UV sets. Its shader reads the original depth
buffer on sampler 12. The layered decal also needs the authored masks and
lighting.

The other 24 draws are camera-facing quads. Each 36-byte vertex stores a
position, a second position, the raw word `7FC00000`, ARGB and a half-float
UV pair. The second position is shared by all four vertices of each quad.
It differs from the bounds center by up to 0.000031 game units. The material
library supplies three alignment techniques. The live technique selection
still needs verification.

The retail restore script supplies 43 ordered placements. Each keeps a
piece type, an index within that type, a position and the original
three-component orientation. The eight named prop models each point to
their own texture record in `rigger_pieces.pak.xen` or
`crib_objects.pak.xen`. `ConstructionTypes` in `EDF534BF.qb.xen` links the
ramps catalog in `D75DBED6.qb.xen` and carries the Special array. Its first
ramp is the Small Kicker used by 19 placements. Its first Special entry is
the Camera Stand used by one. The bling catalog in `8C45B2F7.qb.xen`
supplies six models for the other 23 placements. The loader filters that
list by piece type in its original order before resolving each index. The
native orientation conversion still needs verification before composing
the placements.

The eight prop models contain 17 draws and 1,240 triangles. Every nonzero
texture identifier used by those draws resolves from its prop's dictionary
or the original `global_env_tex.pak.xen`. The Xbox material reader resolves
the base texture and UV settings for all 17 draws. Three draws use sampler 3
and UV1. The Slums Dumpster record preserves the authored alpha reference
of 90. PB Natas's `C73EA4C2` omits the UV annotations. The Xbox vertex
program exports UV0 in `o0.xy` at `0x6BFD88` of `MaterialLibrary.bin.xen`.
The pixel program multiplies those coordinates by `c2.x` at `0x6C04F4`
and samples the local texture `9B78A861` through sampler 0 at `0x6C0548`.
The layered prop materials still need their native shader behavior for full
rendering.

## Proving Ground Xbox 360 Bedroom

Select Bedroom in Levels or run `mesh level "<Xbox 360 install>" z_bedroom`.
The original `z_bedroom.pak.xen` contains scene `AB0B6E29`, bound to texture
dictionary `0CCA6A7B`. Source checks prepared its 20 sectors and 72 draws
with all 35 base textures from the local and environment dictionaries.
Draws 54 and 55 retain the same eight UV0 pairs `(0x7FFF, 0x3C00)` as on PS3.
Display and export project those U values to zero, matching the neighboring
corners' zero or smallest positive half. Packaged Windows and Linux checks
are pending.

The Bedroom's five shadow materials use the red channel from their mask
texture for opacity. Their six draws use matching diffuse and mask coordinates
and opaque diffuse alpha. The Xbox pixel program samples the mask at
`0x2808F4` and exports its product with diffuse, tint and vertex alpha at
`0x2809C0`. The rug material `44982A95` uses source-alpha blending and
tests for alpha greater than the normalized reference byte 100. Both
materials use the original blend in native preview. Blender preserves the
alpha test alongside blending, and GLB records the test and depth flags in
extras. The stock native path still differs from the original on depth writes
for partially transparent fragments.

`D_N_S_Prop_ChkBox` covers nine draws. Its Xbox default pass samples diffuse
unit 0 at `UV0 × c2.x` and multiplies by the color in `c1`. All five materials
use tiling 1. The pass also uses the normal, specular and projected shadow
inputs. The diffuse fetch is at `0x6B3BA8` in `MaterialLibrary.bin.xen`.

The room's four `Wibble` draws add `fmod(g_Time.x × velocityV, 8)` to V on
UV1. The signed wrap ends at `0x384D40` and the diffuse texture fetch is at
`0x385270`. The executable uploads `g_Time.x` in seconds from the accumulated
game timer. The timer starts at engine initialization and preserves its phase
across rate changes. NMT starts playback at zero. The original phase on
entering the room is still unmeasured.

All four draws sample diffuse slot 0 with linear filtering and repeat U. The
retail material setter applies its packed address override, including clamp V
on three materials despite the texture's packaged repeat default. Mask
`D729D3B1` has red 255 throughout and the used vertex alpha values are 255.
The projected coverage therefore tests the diffuse alpha against the original
strict reference before blending additively.

| Material | V units per second | V addressing | Alpha reference |
| --- | ---: | --- | ---: |
| `55F3DE78` | 0.7 | Clamp | 100 |
| `C8CC1926` | 0.49999997 | Clamp | 100 |
| `D1D72867` | 0.9 | Clamp | 100 |
| `AC3D0627` | 0.2 | Repeat | 150 |

Levels uses independent Shared texture-offset tracks. Sixty timeline samples
from the actual prepared scene agreed with the game operation within
`0.00000716` UV units. The direct Blender export uses the keyframeable
`Proving Ground Shader Time` scene property. Blender 5.3 loaded the saved
graphs and rendered changing samples for all four materials. GLB retains
the native parameters in extras and uses a static portable material.
Standalone native still-image routes sample the reset phase.

The diffuse preview approximates the game's lighting. Original projected
shadow and specular contributions, simultaneous additive depth writes, and
the hardware anisotropy cap still need qualification. Windows in-app and
packaged Linux checks are pending for this change.

## American Wasteland PS2 Santa Monica pier

The native WorldZone preview renders the pier deck selected by the original career startup flags. It now uses the PS2 single-sided triangle rule for supported static geometry in both perspective and fitted views. This fixes the dotted band across the solid wall at the pier. The WorldZone PNG command uses the CPU rasterizer on Windows and Linux. Its result is independent of the Direct3D feature level. The direct Blender export includes the deck and uses Blender materials.

The Levels gallery now produces a fitted daytime thumbnail from the original
WorldZone draws and authored startup flags. It uses the same ordered texture,
depth and framebuffer rules as the PNG command. The gallery build and retail
desktop check are pending.

The new `mesh-render` source accepts the yaw and pitch copied by Levels for a
THAW PS2 WorldZone. It preserves the supplied eye, field of view and viewport.
The existing eye/target/up form remains available for field comparisons. The
copied Santa Monica mud camera is covered by a pending retail regression.

Levels source now mounts an interactive Direct3D 12 WorldZone preview for
admitted THAW PS2 levels. It prepares the original PAK directly and
defers compatibility parsing and GLB encoding until fallback is needed. Fly,
Orbit, Frame and Copy View use Shared's viewport input in original game units.
The tiled compute pass keeps texture sampling, depth and framebuffer blending
in source draw order. Offscreen WARP output matched the CPU rasterizer at all
603,840 pixels of the retail pier view, including the authored sky. Four of
1,366,885 pixels differed by one channel value in the retail concrete-shadow
view. The mud probe matched the raw framebuffer color and depth. Application
build, interactive frame times, and matching original-game captures are pending.
The embedded production shaders initialized together on WARP. A separate
scanout check verified every pixel of a 29 by 21 BGRA8 render target.
The renderer now uploads immutable textures to the device-local buffer once.
The Shared recorder discarded an abandoned initial copy and verified the
same 1,024 bytes on each of two subsequent offscreen frames.

On discrete GPUs the candidate stages the per-frame triangle, draw and tile
records in device-local buffers. Each retired frame slot owns both the upload
and the shader input. The compute pass reads the same ordered records. RTX
timings and pixel comparisons for this change are pending.

The candidate compute shader also skips fog and texture work for draws that
disable those effects. It only evaluates texture gradients when the original
filter can use them. The retail window, shadow and mud views prepared no draws
that needed the gradient test. GPU timings and pixels still need checking.

A 24-view 1080p pier probe measured 7,346,016 bytes per frame with fresh CPU
staging buffers and 552 bytes per frame with the viewport's two reusable
buffers. Median CPU preparation was 15.4 ms and 15.6 ms respectively. These
numbers cover camera projection and tile lists before GPU work.

Tile preparation now drops references when an edge excludes every pixel
center in the tile. At the reported Santa Monica window camera it reduces the
shader's candidate references from 647,793 to 272,611. Both the window and
asphalt views matched the CPU renderer over all 1,366,885 pixels on WARP
after the change. The window trace shows four writing passes. The bare road
sample changes from RGB (196, 174, 141) to (75, 69, 55) under the authored
darkening pass, and the separate lettering pass uses the darkened road.
The production renderer completed the pier on an RTX 4080
with 23 of 603,840 pixels differing from the CPU reference by up to three
channel values. The original-size window's first hardware run, before the
tile change, could not confirm retirement within the recorder's wait. The
same 1237 × 1105 view later reported `DXGI_ERROR_DEVICE_HUNG` using the built
Windows application's embedded shaders. Splitting the dispatch into smaller
tile rectangles also hung. The hardware issue and interactive frame times
remain open.

The NVIDIA driver recorded GPU memory-access faults near both failed runs.
The candidate now binds sized raw-buffer views from each retired frame slot.
The display shader keeps helper-lane reads inside the framebuffer on odd-sized
viewports, and the texture sampler keeps its second tap inside the available
mip levels. The raster and display shaders compile and both Direct3D 12 root
signatures serialize. The faulting instruction and the result on the original
1237 × 1105 hardware case remain unverified.

When a texture declares only its base level (`TEX1.MXL=0`), the WorldZone preview uses the original magnification filter at every distance. This makes the wood grain on the Santa Monica pier deck slightly sharper in the view below. The GS dump replay uses the same rule for its captured sampler state.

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

Blender exports of named PlayStation parks save an opening view framed around the level geometry.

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

THPS3 on Game Boy Advance includes 16 named skaters, including Wolverine, Shaun Palmer and Mindy. Each uses the outfit and deck selected by a fresh career in the USA/Europe cartridge. Faces hidden by that outfit are omitted. Run `mesh skater "<cartridge or install folder>"` to list the roster. To export Elissa, run `mesh skater "<cartridge or install folder>" 11_elissa_steamer --format blend -o "<directory>"`. Use `--format glb` for GLB. On Windows, `mesh-render "<cartridge or install folder>" --skater 11_elissa_steamer -o "<directory>"` saves a PNG of the full model in its rest pose.

The same commands accept the supported THPS2, THPS4, Underground, Underground 2, American Sk8land and Downhill Jam GBA cartridges. The current source was checked against all seven retail cartridges by comparing the direct and folder listings, exporting one GLB per title, and resolving the corresponding native preview input. [GBA cartridge coverage and commands](formats/gba-tony-hawk-support.md#practical-routes)

THPS4 on Game Boy Advance exposes its 18 named skaters alongside the six model records. Each skater uses the starting outfit, visible face groups and deck art from the cartridge. Mindy's outfit also changes the deck mesh. To render her full model, use `mesh-render "<game>.gba" --entry models/14_mindy.chr.gba -o "<directory>"`. The portraits use pose frame 0.

The GBA versions of *Underground*, *Underground 2* and *American Sk8land* also expose named skaters in Models (17, 10 and 8 respectively). Each selection uses the outfit and deck linked to its original roster record. For example, `mesh-render "<American Sk8land>.gba" --entry models/01_mindy.chr.gba -o "<directory>"` selects Mindy. Portraits frame the head at pose frame 0. The full-body camera uses the direction of the face.

These cartridges animate skaters with vertex poses. Exports keep the selected clip's first pose as its base mesh. The selected outfit controls which face groups are visible. Rigid accessories retain their decoded translation. Their rotation is still unresolved.

## Underground 2 Remix PSP parks

Open the game folder or its `PSP_GAME/USRDIR/datap.wad` in Levels to browse the 19 parks in game menu order, with the original level-select signs. In the CLI, `mesh level "<game folder>"` lists their names and scene stems. For example, `mesh level "<datap.wad>" TRAINING --format glb -o "<output>"` exports the selected park with its authored layers and supported startup objects. Use `--no-level-objects` to omit the startup objects. Use `TR_net` to export multiplayer Training from the WAD. An exact loose `_net.psp_level` path also works.

On Windows, run `mesh-render "<install or datap.wad>" --level TRAINING -o "<directory>"` for a PNG of the park. Add `--no-level-objects` to omit the startup props.

The Levels file picker also accepts an extracted `.psp_level` from its original
directory, including multiplayer variants. Keep the companion files in place.
The desktop picker still needs a live check.

In **Levels**, select a Remix park and enable **Include Level Objects** to include its supported startup props. Training has eight, including the “for lease” sign and yard gates. The reader gets geometry and textures from the park and each prop’s name, position and angles from its companion node script. It can read the extracted files or their original entries in `datap.wad`.

GLB keeps each prop on one named node. Blender splits a prop by material, with each editable mesh at the prop’s original transform. For example, the Training yard gate has five textured meshes in Blender.

This covers ordinary Remix props that the level script creates at startup. Scripted movement and later spawns remain open.

The Remix **Models** gallery reads the fixed skaters’ original player-select icons. They are white, full-body silhouettes on transparent backgrounds. Select one to inspect or export the artwork. On Windows, `generate-actor-thumbnails "<install or datap.wad>" -o "<directory>" --size 96` exported all 21 icons from the retail install at their original 32×64 resolution. The Windows CLI can request posed head-and-shoulders portraits with `generate-actor-thumbnails "<install or datap.wad>" --rendered-portraits --size 192 -o "<directory>"`. The renderer samples the original `Ped_M_Idle1` at 0.5 seconds and writes `<id>-portrait.png`. The existing `<id>.png` files still hold the original player-select art. The outfit reader admits the neutral board scaling declared by Surfer Dude and Voltraman. DJ Skater uses separate head, torso and leg skins in the original part order. The Windows CLI wrote all 21 original icons and all 21 posed portraits from the retail `datap.wad`. Both modes wrote their own files in the same output directory. The posed images are 192 × 192.

For the posed model, the native Remix adapter keeps the authored normal on both raster sides when the original GE draw writes culling off and supplies normals for all vertices. The original PSP lights its vertices before classifying triangle faces. Windows `mesh-render` rendered Tony's posed model from the retail install with this rule. The preview still uses its own light, and original GE lighting and pixel arithmetic remain open.

The portable CLI can now export the same original Remix icons from the install
folder or `datap.wad`. The Linux build and export check are pending.

Named skater commands and posed portrait export now retry the install's
original `datap.wad` and `datap.hed` when a loose extraction yields no roster.
Selecting a loose `datap` directory or profile directly reads that source alone.

## Project 8 PSP parks

Open the game folder or `PSP_GAME/USRDIR/datap.wad` in **Levels** to browse the eight career parks and seven classic parks from the retail level selector. The gallery uses the game's level-select poster when present and the park's own loading picture when its poster is unavailable. Both PSP retail revisions use these menus.

`mesh level "<game folder>"` lists the parks in menu order. Use `mesh level "<datap.wad>" Chicago --format glb -o "<output>"` to export Chicago with its sky, or `mesh-render "<datap.wad>" --level Chicago -o "<output>"` for a Windows PNG. Chicago's default inspection view looks across the warehouse from the original player-one restart at NMT's walk eye height. An explicit azimuth selects an orbit view. Use `Z_CH_net` with `mesh level` to export multiplayer Chicago with its original sky. The Windows CLI capture opened the network park inside the warehouse at the restart tagged for multiplayer in the original package. Training has no authored sky. The game marks Marseilles as a developer-only menu entry. Its scene file remains available directly.

In **Levels**, open Marseilles (`z_ms.psp_level`) and toggle **Include Level Objects** to show or hide its original startup object. The park's node script places the object at its initial position. Its 106 triangles use two materials from the park. The network variant (`z_ms_net.psp_level`) uses the same starting placement. The terrain and sky come from the original `datap.wad` or its extracted files. The later rotation triggered during play remains open.

The Levels file picker accepts these extracted `.psp_level` files from their
original directories. The desktop picker still needs a live check.

## Project 8 PSP portraits

An install-folder selection can recover the 17 original roster portraits from
its `DATAP.WAD` when the loose extraction yields no roster. Selecting the
extracted `datap` folder or a loose script package keeps that source scoped.

Native portraits retain authored texture mips when every draw sharing a texture
slot requests linear magnification and trilinear minification. The GE alpha test
still runs before blending. The Windows CLI rendered all 17 stock portraits at
192 × 192 from the retail Rev1 `datap.wad`. Same-pose portraits of Nyjah and Lyn-Z
show changes along hair and clothing edges. Their appearance still needs a
comparison with the original game.

Nyjah's two blended textures peak at 252/255 and 254/255 alpha. The earlier
native preview wrote depth only at full opacity, so neither draw wrote depth.
Both retail executables replay a depth-enabled, depth-writing GE state before
Skinner and set a −0.5 automatic mip bias.

The December 4 private candidate (`3fd0196d` with Shared `5d6fd0a1`) carries
the authored draw order, depth writes after the inclusive 2/255 cutoff, and
the bias on qualifying trilinear samplers. The earlier paired 768 × 768
captures still show pale strands with those changes. The controlled sampler
comparison shows that byte filtering and continuous filtering can disagree
at the cutoff. A matched retail portrait, the integrated GPU sampling check,
and the original selector lighting remain open.
[PSP hair material evidence](formats/psp-ge-mesh-textures.md#project-8-portrait-hair)

## Game Boy Color terrain diagnostics

THPS2's Levels tab and `gbc-levels --level N --collision-diagnostic` now expose
the cartridge's 512 × 32 terrain lookup for levels 1, 3, and 5. Each pixel encodes
one raw lookup word. The diagnostic uses the lookup's own coordinate frame.
An independent cartridge read matched all 49,152 words in the existing fixture.
The rebuilt CLI and Levels checks are pending. [GBC terrain diagnostics](formats/gbc-support.md#initial-level-export)

`gbc-levels` also accepts a ZIP containing one `.gbc` cartridge. A source-level
check exported THPS3 level 2, map copy 20, from the loose ROM and the ZIP. Both
PNGs matched byte for byte. A ZIP with two cartridge members produced no output.

The audio-event, audio-program, packed-wave, collision, terrain, generic sprite,
OAM and font commands also open a ZIP containing one `.gbc` cartridge. For
commands that take a saved state, pass the state files separately. Manifests
record the supplied filename and the embedded cartridge's identity. A focused
retail check exercised all eight commands and matched 601 files across ten
loose-ROM and ZIP comparisons after accounting for the input filename.

The Levels gallery uses the initial map artwork for the five THPS1, seven THPS2
and nine THPS3 GBC levels. It fits the complete map to the tile from native image
strips, preserving the original orientation and aspect ratio. This uses the
same cartridge catalog for loose files and ZIP members. THPS3 map-copy and tile
states remain selectable in the map viewer. The desktop gallery check is pending.

## Game Boy Advance maps

Opening a THPS2, THPS3 or THPS4 retail install folder lists the cartridge's level records (nine, nine and eight respectively). The native 3D adapter and the 2D collision overlay align the artwork using the level's stored pixel origin. This also works for all ten *Underground*, seven *Underground 2* and twelve *American Sk8land* level records. Sk8land stores artwork and level records in different orders and links them by pointer.

Surfaces seen edge-on in the original artwork can show texture stretching when you orbit. Rail and boundary visibility follow the display options. The THPS2 reader also supplies entity markers. Heights that depend on gameplay use the collision decoder's offline state on later cartridges.

For an offscreen Windows capture of Hangar, use `mesh-render "<game>.gba" --level Hangar --azimuth -45 --elevation 35.26 --size 256 --output "<directory>"`. Underground's ten cartridge records are selectable by table index, from `--level 0` through `--level 9`. Exact carved member paths also work through `--entry`.

## Nintendo DS levels from install folders

Opening a retail DS install folder exposes the same named levels as opening its cartridge. The Windows Levels scanner lists eight entries for *American Sk8land*, seven for *Downhill Jam* and eight for *Proving Ground*. Each count includes the frontend scene. Level previews and exports resolve geometry, textures and sky from the selected cartridge, including when a folder contains multiple games.

`mesh level "<game>.nds"` lists parks. For example, `mesh level "<American Sk8land>.nds" Alcatraz --format blend -o "<directory>"` writes the editable park. The same command accepts the install folder and supports `--format glb` or `both`.

The native Windows renderer draws Alcatraz's terrain, sky and placed objects from the retail *American Sk8land* cartridge. Use `mesh-render "<game>.nds" --level Alcatraz -o "<directory>"`. Add `--no-level-objects` for terrain and sky alone, or clear **Include level objects** in Levels. Static NPCs and pickups use the game's ground query, rotation and level lights. The gallery and opening camera frame the park's solid collision surfaces. Overlapping translucent surfaces can blend twice where the DS would suppress a second blend with the same polygon ID.

The native scene retains the original GX polygon attribute word and each
display list's polygon ordinals. Both triangles of an authored quad carry the
same ordinal. Material grouping can interleave the original submission order,
so the renderer can recover the order within each display list from these
attributes. The application still needs the original inter-list ordering and
per-pixel polygon ID behavior before claiming translucent framebuffer parity.

Retail *Proving Ground* Washington DC A now prepares its native terrain, sky
and placed objects together. The five `start_sf` placements use a four-slot
bank whose first texture uploads only two rows of an 8×8 GX image. The original
ARM9 passes the recorded eight-byte length through allocation and upload. The
ten triangles using that slot sample T in [0, 1.9375], entirely inside the
uploaded rows. NMT binds this texture only when the referenced coordinates
stay inside stored rows. Washington DC A prepares 581 draws, including all
20 `start_sf` draws. A focused source run prepared all eight retail *Proving
Ground* level entries with placed objects. Native GPU comparisons are pending.

*American Sk8land* Downtown now prepares 510 native draws with placed
objects. Its five `shoes` pickups draw slot 1 of their named bank. The cartridge
blob for unused slot 0 is shorter than its bank declaration. NMT validates the
slots used by a named model and retains the full bank checks for automatic
texture discovery. East LA now prepares 460 native draws. The janitor and five
crates use the game's type-10 pose, which probes the floor from the authored
height, moves directly to the hit and uses the authored yaw when evaluating
the level lights.

*Downhill Jam* Hoover Dam and Rio now prepare 340 and 1,003 native draws,
respectively. Their 42 construction barrels use the first KDT collision tree
and the game's default level rig. All initial heights and authored yaws match
the constructor and collision trace. Focused source checks prepare all 23 US
retail DS level entries with objects. GPU image comparisons are pending.

The Windows native capture command also accepts a DS install folder with
`--level`. A source check selected Alcatraz from the folder and directly from
the cartridge. Both resolved the same GOB geometry member and all 1,908 bytes
matched. The rebuilt command still needs an end-to-end PNG check.

The Images folder scan now opens Nintendo DS cartridges through the same
archive reader as direct cartridge selection. Each texture bank retains its
original pixel companion for preview and PNG export. A headless check of the
updated scanner found the same ordered source identities through both routes
for 196 American Sk8land banks, 115 Downhill Jam banks, and 151 Proving Ground
banks. One preview per cartridge matched byte for byte. The rebuilt Windows
application still needs checking.

## Downhill Jam and Proving Ground Nintendo DS skater actions

The named skater picker can list the original action indices and select an
action for preview or export. For a retail cartridge, run
`mesh skater "<game>.nds" hawk --list-nds-animations`. Choose an index with
`--nds-animation 7` and the normal GLB or Blender output option. The roster
still opens on its character-select action by default.

The original North American Downhill Jam banks carry 231 actions. Its clock
holds the final stored pose for one extra sample in each action, including
the board. The Proving Ground banks carry 214 actions with one stored pose
per clock sample. Head, torso, legs and board share the selected action clock.
Exports use NMT's existing 30 fps sample spacing. The original gameplay
speed changes and looping rules still need runtime verification.

A source-linked check listed every index for all seven Downhill Jam and
15 Proving Ground skaters. Tony's clip 7 reopened as a single GLB action
with 57 samples on each body and board track in both games. The Windows
Models picker and packaged CLI checks remain in the grouped rehearsal.

On Windows, `mesh-render "<game>.nds" --skater hawk --nds-animation 7 --time 0.5 -o "<directory>"`
prepares the same indexed action for native PNG capture. The action starts
at frame zero when `--time` is omitted. Captures use the `hawk_clip_007`
stem. A focused check prepared both retail scenes at the requested time.
Rendered PNG validation remains pending.

## Nintendo DS texture export

The `image` command accepts original DS cartridges, GOB/GFC pairs, and loose
`.textureinfo.bin` banks with their texel companions. For a single bank in a
cartridge, pass `--entry "gob-path::bank-path"`. For a loose GOB/GFC pair, pass
the bank path by itself. Cartridge fixtures for American Sk8land, Downhill Jam
and Proving Ground pin the original member, PNG dimensions, and a decoded
pixel. The rebuilt command checks are pending.

## Nintendo DS cartridge audio

Audio discovery in the Windows app now scans a Nintendo DS cartridge selected
directly or found in an install folder. The same archive reader opens effects
in `main.gob` and streamed tracks in `sound_stream.sdat`. Each row keeps its
source cartridge for preview and export. Windows tests decoded all 335 Sk8land
effects and 30 streamed tracks. Live Audio folder browsing awaits a GUI check.

The Audio file picker also accepts individual `.swav`, `.strm`, `.hwas` and
PSP `.at3` files. Each valid selection creates a single row for preview and WAV
export. The picker, playback and export still need a live Windows check.

`NeversoftMultitool audio "<cartridge.nds>" -o "<directory>"` exports supported
SWAV, STRM and HWAS entries directly from the cartridge, including GOB and SDAT
members. Each WAV uses its original sample rate. The CLI regression awaits the
grouped build.

## Nintendo DS cartridge videos

Open the Proving Ground DS install folder or cartridge in Video to find its 16
interviews. Folder rows resolve to the original cartridge members for posters,
playback and conversion. An accepted conversion keeps its input if you switch
to another source.

The current CLI source also accepts `sfd "<original.nds>" -o "<directory>"`
to export the cartridge's Bink movies. `--entry` selects a single ROM member.
Retail batch conversion from the rebuilt executable is pending.

An individual DS model can be selected with `mesh "<original.nds>" --entry
"<GOB path>::<geometry member>"`. It keeps the original texture companions.
Use `--nds-animation` to attach a specific source clip. Static export from the
rebuilt executable is pending.

For named American Sk8land DS skaters, `mesh skater "<cartridge.nds>" hawk
--list-nds-animations` lists the indices with a synchronized body and board.
Use `--nds-animation 7 --format glb -o exports` in place of the list option to
save `hawk_clip_007.glb`. The regular named export still opens the original
character-select clip. Both components follow the executable's sample count,
written at the existing 30 Hz export cadence.

The original cartridge contains 225 synchronized clips for Tony Hawk. Daewon
Song's body has no member at index 140. The list skips that index and retains
the applicable later clips through 224. A source-level GLB check of Tony's clip
7 matched sampled body and board vertices against the original GX poses at
frames 0, 28 and 56. The direct Blender package for clip 7 also contains both
57-sample matrix tracks.

Models lists the same source clips in its Animations pane and opens on the
character-select action. The Play and seek controls operate on the selected
body and board together. Export buttons in that pane use the action accepted
by the viewport. Gameplay actions can interpolate across a skateboard toon
ramp boundary. The renderer now looks up the ramp per pixel on those draws.
CPU preparation passed Tony's clips 0, 7, 42 and 66 and Daewon Song's clip
224. The grouped build, desktop playback, pixel comparison and Blender
readback remain pending.

## Downhill Jam J2ME riders

Open an original Downhill Jam JAR or its extracted install in Models to find
Tony Hawk, Ammon, Gunnar, Kyla and Mackenzie. The Models rows use each rider's
original mesh, normals, shared indexed texture and stored static pose. The
Levels catalog continues to use the ten authored tracks.

Run `mesh skater "<original JAR or extracted install>"` to list the roster.
Use `mesh skater "<input>" tony --format blend -o "<directory>"` for the
editable mesh or choose `--format glb` for the separate glTF export.

A source-linked check listed all five riders through the ordinary command
on eight original JARs. The install, its `Contents` folder, and the original
JAR produced matching Models rows. Tony's GLB reopened with the shared
texture, and the ordinary Blender command wrote his static model. All five
rest meshes passed the Shared native material checks with the original
nearest/clamp sampler and portable lighting for Models and gallery tiles.
Live Models checks, original runtime lighting, and editable animated
exports remain pending. The existing `dhj-animation` command exports
explicit source-tick poses.

## J2ME levels

Project 8's five original levels can be discovered from the JAR, its containing
folder, or the extracted game files. A folder can list several original JARs
independently. An extracted copy shares the JAR's rows when its level inputs
match the original files byte for byte. Windows tests retained a second JAR
with different level inputs and compared overview pixels across original and
extracted files. Live Levels folder browsing awaits a GUI check.

The THPS4 handset release has two 176×208 scenes. Open its JAR or extracted install folder in **Levels** to view the original rider at the reset position and export the composite as a PNG. The rows use the source names `alc` and `cal`.

The current Levels scanner uses the same scene catalogs when browsing a folder
containing original THPS4, Underground, or Underground Level Pack JARs. Each
row retains the package and member that supplied it. The grouped build and a
desktop check of folder browsing are pending.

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

## American Wasteland J2ME rider clips

`generate-actor-thumbnails "<original JAR or extracted install>" -o portraits`
exports `rider.png` using the same source pose as the Models gallery. The
extracted `game.0` file also works when its original companion files are present.
Source-level command checks produced the same 96 × 75 PNG through all four input
routes for each of the seven available original builds. The grouped build and
Linux checks are pending.

Use `rider-clip "<original JAR>" --clip 2 -o rider.zip` or **Save clip as ZIP**
in Models. The ZIP records each frame's authored time and whether the sequence
loops or holds the final frame. It preserves the 140 × 110 viewport and the
selected facing. Sequence 2 has five keys in a 700 ms loop.

The existing renderer checked all 32 sequences, in both facings, for each of
the audited 1.2.67 and 1.0.83 releases. Pixels held between authored keys and
after the final key of non-looping sequences. The rebuilt ZIP and desktop
checks are pending. [Rider export usage](formats/mobile-parity.md#export-a-j2me-rider-clip)

## Project 8 and Proving Ground console collision

The mesh workflow reads supported Havok collision files from Project 8 and Proving Ground on PS3 and Xbox 360. Project 8's Bedroom sample contains nine rigid-body subparts, 945 positions, and 1,635 triangles. Another Bedroom file contains two rotated box triggers. The same mission file on both consoles combines a rigid triangle mesh and a trigger box. The original Project 8 PS3 PAK/PAB also contains a two-box model companion accessible through `mesh --entry`.

Proving Ground's Bell files contain twelve oriented trigger boxes on both consoles.
A second Bell file contains four triangles and two rotated boxes in one extended
mesh. The Anim zone supplies a triangle-only fixture with 56 positions and
30 triangles. The matching console files decode to the same geometry. The reader
applies each serialized child transform and accepts lists with all children
enabled. The Windows and Ubuntu CLI checks exported the loose Bedroom mesh and
the two-box model from its original PS3 archive.

The next source batch adds the packed Project 8 cylinder companion and the
Proving Ground Bell cylinder on both consoles. The model retains the endpoints,
radial axes, radius, and stored convex margin in collision coordinates. The
preview and exported mesh use a capped, 32-sided base cylinder. GLB and Blender
receive the cylinder parameters as metadata. The build and export checks are
pending.

The Project 8 PS3 Skate Shop overlay resolves the Havok child of the original
main scene. All 4,090 collision positions also occur in the render geometry.
The model uses the same scene scale for the collision and render layers. The
overlay contains 5,150 triangles from 129 collision surfaces. The Levels
checkbox and `mesh level "<PS3 install>" Z_Skateshop --collision-overlay`
use the same composition. On Windows, `mesh-render "<PS3 install>" --level
Z_Skateshop --collision-overlay -o previews` requires the overlay in the
prepared scene before writing a PNG. Rebuilt capture, export and desktop
checks are pending.

City Park's owned collider also uses Havok trees that point to compound lists.
The reader follows those lists and keeps their nested meshes, box transforms,
and cylinder parameters. The source check decoded 395 surfaces and found
6,517 exact position matches with the render geometry.

The source batch also handles translated spheres in the original Project 8 PS3
Skate Park and Slums collision. The retail files contain one and two spheres,
respectively. The overlay, GLB and Blender paths keep the original center and
radius and use a triangulated sphere for display. The following source batch
handles the rotated capsule owned by the School exterior. It preserves the
transformed end centers and original radius for export. Product checks for
both batches remain pending.

Project 8 Xbox 360's Skate Shop, Skate Park, City Park and Slums expose their
original Havok companions in Levels and in
`mesh level "<Xbox 360 install>" z_cretepark --collision-overlay`.
The native Windows capture uses the same prepared overlay. The four Xbox 360
collision meshes match their PS3 counterparts in decoded vertices and indices.
Skate Park and Slums retain the original centers and radii of their three
spheres. City Park retains the nested collision meshes and primitive transforms.
Source checks passed for ownership, composition, and native scene preparation.
Packaged CLI and desktop checks are pending.

Proving Ground's Your Skate Lounge now resolves the original Havok companion
of its main scene on PS3 and Xbox 360. The reader accepts the retail
`offsetSet` and `rotationSet` booleans when the primitive subpart stores an
identity transform. The two original companions produce identical 42 surfaces,
510 positions and 546 triangles. Twenty collision positions also occur in
each console's original render geometry. The main companion covers part of
the displayed scene. The Levels collision checkbox and
`mesh level "<install>" z_crib --collision-overlay` use the owned companion.
The packaged command and Windows viewport and capture checks remain pending.

## Proving Ground PS3 Bell

The Bell row in Levels selects the original `z_bell` terrain and its exact
PS3 VRAM geometry and texture resources. The source reader retains all 779
draws in 364 sectors, including the seven quads with point bounds. The
prepared terrain has 76,896 triangles and 116 images. Its original Havok
companion contributes 36,584 collision triangles in 788 surfaces. There are
15,786 exact position matches between collision corners and render vertices.

The native material input retains the retail 1.5× RGB multiplier. GLB keeps
that multiplier in material extras beside its unit-range base color. NMT's
compatibility viewer uses the retained value, and direct Blender export reads
the original model document. The packaged Windows viewer and Blender checks
are pending. The Xbox 360 terrain has the same source positions and collision.
Ten draws on both consoles use `Wibble_Simple_Billboard` with separate corners
and pivots. NMT retains the PS3 pivots and both UV sets in the source model
and uses Shared's camera-plane billboard evaluator for those ten native
draws. A CPU check matched all forty original corners to the authored
pivot formula within 0.00004 source units in Shared's camera basis. GLB
retains the pivots in mesh extras, and Blender receives the same source
metadata.

The original PS3 ScreenAligned program transforms the pivot by the world
matrix and the corner offset by the inverse-view basis. Its diffuse V
offset is `0.15 * sin(13 * time)` for Bell. The pixel program
multiplies diffuse RGB by material tint and vertex RGB. Alpha uses diffuse
alpha, material alpha, and the red channel of the mask sampled at the
unanimated second UV. All four original environment-mask mips are white,
and the ten PS3 quads have white, opaque vertex colors. The original mask
now resolves from the shared environment texture bank. The retail ScreenAligned
sampler tables agree in color mode 0 and alternate mode 2. Both bindings repeat
U and V and use linear magnification and trilinear minification, with 2×
anisotropy for diffuse and 1× for the mask. The native scene now retains
all six original diffuse BC3 levels from 128×128 to 4×4 and binds the
authored diffuse sampler to the Bell billboard material. A focused retail
file check compared all 87,360 decoded RGBA bytes. Native preview requires
the authored lower mips. Portable exports can still use a readable base
image alone. Windows and Linux application checks, native diffuse
animation, draw ordering, and blend and depth behavior remain pending.

## Proving Ground Xbox 360 Bell

Levels and the named-park command open the original Bell terrain and its owned
Havok child. A source check decoded 364 sectors, 779 draws, 116 base textures,
and the separate environment mask. The collision child contributes 36,584
triangles, with 15,786 corner positions also present in the terrain. Eleven
diffuse textures resolve from the original advertising bank. NMT preserves the
1.5× RGB factor on two draws.

The Xbox shader uses the same pivot, UV displacement, and alpha equation as the
PS3 shader. NMT retains both UV pairs and the common pivots of the ten quads for
Shared's camera-facing geometry. The Xbox texture dictionaries store the base
surfaces and lower levels in separate allocations. The model retains six lower
diffuse levels through 2×2 for Shared and four lower environment-mask levels
from the original archive. Every mask level is opaque white. The isolated Bell
preview binds the diffuse using the renderer's initial 4:1 anisotropy cap
with repeat and trilinear minification. The original frame can inherit a
previous sampler-cap write. Animated UVs, the retail draw schedule,
blend/depth behavior, and packaged checks remain open.
[Xenos packed mip layout](https://github.com/xenia-project/xenia/blob/95a5c3ee250f80c3b9d139658649d9ffb6db3eec/src/xenia/gpu/texture_util.cc#L116)

NMT retains the 779 physical draw IDs, their separate traversal ranks, source
bounds, and raw ordering fields. Drawable primitives preserve that identity
in the native scene. The original ordinary color queue compares one unsigned
key across the three observed classes (610, 167, and 2 draws). Replaying it in
Shared requires a combined queue and the original per-view distance scale,
technique bytes, and equal-key behavior.

## Underground 2 PS2 and Remix PSP bitmap fonts

The Images browser recognizes the version-1 `.fnt.ps2` and `.fnt.psp`
atlases from the retail games. It exposes individual glyphs from a loose
font or an original archive. The `fnt` command exports a PNG atlas and
metrics JSON with the stored character codes, including duplicates, source
rectangle coordinates, and baselines. PS2 and PSP retain their respective
palette alpha conventions.

Source checks covered 16 retail fonts and matched all eight PS2 font banks
read from the original WAD to their loose copies. The checks included 1,270
stored glyphs and compared their decoded pixels. Packaged execution and an
Images desktop check remain pending.

## Particle images

Open a loose `.pimg`, `.pimg.ps2`, `.pimg.ngc` or `.pimg.xen` file in Explore
and choose Images to preview and export it. Folder and archive scans also find
these files. The `image` command exports the same RGBA to PNG.

The decoder read all 1,582 loose occurrences in the sampled American Wasteland
PS2, PC, GameCube and Xbox 360 builds and both retail Project 8 PSP revisions.
Source-linked checks covered direct preview in all six builds and identical
pixels from a PS2 file, its platform-suffixed copy, and the same copy in a ZIP.
The ordinary CLI exported all 76 particle PNGs from the retail PS2 global
PAK/PAB pair. The updated desktop picker and packaged application still need
verification.

## PS2-layout shadow packets

Use `mesh shadow-packet "<file.shd>"` to list the original VIF batches.
For a PAK or APK, add `--entry "<exact member path>"`. The optional
`--records` flag includes the four raw lanes for each record, plus the
THAW input position encoding, finite bounds and distinct narrow-packet
matrix bases. Source-linked CLI checks covered a retail packet in both
loose and packed form, a retail wide packet and header-only output.
All 50,214 input positions across 151 retail THAW PS2 packets were finite.
The same packet layout parses 28 retail Proving Ground PS2 and Wii files.
The decoded summary applies the THAW PS2 interpretation to that layout.

In retail American Wasteland PS2, the shadow component obtains the packet
at `0x1A6200` and attaches it to render geometry or to a skinned model at
`0x1A6460` or `0x1A6488`. The two paths load the stored pointer from the
geometry at `+0x34` or from the model at `+0x6C`. Both call the same
renderer at `0x1E2B10`. After checking the `SHDW` signature, that renderer
emits a DMA CALL to packet offset `+0x10` and invokes VU microprogram
entry `0x74`. The skinned path can upload joint transforms before the call.

The draw setup at `0x1DCAD0` loads the VU code starting at microaddress
`0x64` from the DMA chain at `0x495280`. At `0x74` the program reads
`TOP` and `ITOP` and takes six setup vectors. The wide record loop at
`0x86` uses the supplied floats. The narrow loop at `0x9E` extracts
the fourth lane with `MTIR` before `ITOF4` converts signed coordinates
at 1/16 unit. The extracted value addresses four palette rows at quadword
offsets 5 through 8. After normalization, bit `0x2000` ends an input
strip run, bit `0x4000` controls the oriented edge test against the VU
MAC flags, and bit `0x8000` restarts projected-strip parity and clipping.
[VU instruction reference](https://github.com/PCSX2/pcsx2/blob/master/pcsx2/VUops.cpp)

The VU program submits the projected strips at `0x23F` and clipped fans
at `0x2EE`. Both GIF templates select context 2 with blending enabled and
submit RGBAQ and XYZF2. The main strip emits alpha byte zero and projected
depth. The GS draw state determines the effect those values have.

In the EE filter routine at `0x1DCE50`, two intermediate textured sprite
passes use context 2 and `ALPHA_2` values `0x40000000A8` and
`0x80000000A8` for half and unity source RGB. The pass at `0x1DE590`
samples the filtered texture with RGBA modulation and draws to CT32
framebuffer page zero. `ALPHA_2 = 0x8000000044` selects source-over
using the modulated source alpha, and `FBMSK = 0xFF000000` preserves
destination alpha. The retail receiver state and the exact pass order
against the scene still need a matching GS frame.
[GS register reference](https://github.com/PCSX2/pcsx2/blob/master/pcsx2/GS/GSRegs.h)

`PushShadowVolumeDrawPriority` and `PopShadowVolumeDrawPriority`
save and restore the shadow render list's priority at offset `+0x04`
(`0x1DA040` and `0x1DA078`). In multiplayer Santa Monica, the concrete
shadow sample traces to WorldZone leaf 1566 with texture `4A7F5C17`.
The street, mud, concrete and windows still need a matching retail
multiplayer frame for direct pixel comparison. [WorldZone trace](formats/thaw-worldzone-mdl.md#perspective-depth)

## Downhill Jam Wii ghosts

Use `qb ghost "<original Ghost_ file>"` to inspect its QB metadata and the
offset and length of the stored replay. `-o <path.json>` saves the result.
Add `--frames` to export the replay header and its stored keys. The header
declares the number of 40-byte keys. Each key carries its original simulation
tick, accumulated time in seconds, ghost distance, animation checksum, XYZ
position and Euler angles in radians. A zero animation checksum means there
is no new animation at that key. The JSON preserves the recorded values
without resampling.

Pass `--appearance-source "<Wii install>/pak/qb.pak.ngc"` to include the
saved character and board appearance. The original script package supplies
the compact QB name table. The export keeps the stored appearance separate
from the replay frames and retains both when the options are combined.

With the original installation available, the same command reports the
event's starting zone, author-selected sky, and the original scene and
texture keys, offsets and lengths. The event declaration and level loader
bind 210 of the 212 retail saves to 43 starting zones. Both Hong Kong saves
resolve to `Z_HK` and `HK_Sky` while retaining their individual replay data.
The two saves for `BD2F466B` report `ambiguous` because the retail Rio script
declares both `Load_Z_RIO` and `Load_Z_RIOMR1` for that event. Course playback
through streamed zones remains open.

The command also reports the authored reachability from each starting zone
in `course.reachableZones`. The retail `SkateZones` table contains 474 node
identities with 1,252 ordered links. The ordinary Hong Kong ghost reaches
the headzone and 12 additional sections. Its first links are `Z_HK01`
and `Z_HK02`. Alternate courses can link to different node IDs for the
same physical scene. Both Hong Kong ghosts start above the same
`Z_HK01` render triangle. The matching collision face uses the same three
original vertex indices. The coordinates agree at the stored world scale.
The authored graph gives course connectivity. Per-frame loading, visibility
and world-frame replay preview still need verification. The ordinary Wii
level export uses the same graph for its static course geometry.

A source-level check read 137,284 keys and all 212 retail appearance
structures. It exercised the CLI's JSON output for ordinary ghost and superghost
`1059779E`. The pair contains 1,065 and 860 keys respectively. The retail DOL
copies keys with a 40-byte stride at `8020754C`, stops at the header's
exclusive end tick and builds keyed poses at `80207C88`. In row-vector order,
the keyed rotation is `Rx(-x) * Ry(y) * Rz(-z)`, followed by translation from
the stored position. Between keys, the game mixes positions and ghost
distance linearly. At angles under two degrees it mixes and normalizes the
basis rows. At larger angles it scales an axis-angle rotation from the start
pose.

Use `--sample-times 0 0.09166667 0.18333334` to export poses at three
consecutive simulation updates. Supply accumulated seconds starting at zero.
The cursor emits the position, orientation basis, ghost distance and animation
cue for each update. Large time jumps advance the original key cache one step
per update until the endpoint. Use `--frames` alongside it when the stored
keys are also needed. A focused CLI check compared both retail rotation
branches against poses derived from the original executable and replay.
Packaged CLI qualification and in-app playback remain open.

Add `--animation-clips` with `--appearance-source` pointing at the game's
original `pak/qb.pak.ngc`. The report follows the saved creation profile to
the target and reference skeletons, then resolves each distinct recorded
cue by its 32-bit sum with the reference checksum. It gives the original
archive, decoded track count and duration for each resolved clip. The
saved body and creation profile can differ. The ordinary `1059779E` ghost
has Kevin's body but uses Tony's rig and records `tony_dip`. Its superghost
counterpart carries Wild's rig and records `Wild_dip`.

The source-level check decoded 10,326 of 10,371 distinct-per-replay cue
entries across all 212 originals, including every cue in the ordinary
ghosts. The 45 unavailable entries use 11 Armando cue checksums across
13 superghosts. The report retains each cue as `missing` and identifies the
same `Default` animation the original Source node selects after a failed
lookup. It resolves to asset `56357C76` in the permanent animation bank.

Add `--appearance-assets` to resolve the saved body and board through
the original pedestrian appearance tables and text dictionary. The
command loads their paired mesh and texture files, binds both to the
saved actor's rig and reports the individual triangle counts. All 212
saves resolved to 23 body descriptors and 17 board descriptors. The
source check composed all 79 distinct combinations of body, board,
and rig without a missing asset or an unbound draw.

Both `1059779E` saves select the Goddess of Speed low-resolution skin.
Its 206 triangles share the actor rig with Kevin's 4,086 or Wild's 3,318
body triangles. The board's GX weights address the board root, nose,
tail and two trucks. The original `Wild_boost` action has rotation
keys for the board root and both trucks.

With `--appearance-assets --sample-times ...`, each requested update
also reports the model's `actorBindBounds` after Shared's pose evaluator
places both parts in replay world coordinates. The evaluator retains the
original elapsed seconds even for consecutive updates at the same time.
All 79 distinct appearances passed the Shared evaluator at their opening update.
Across six updates of each `1059779E` save, all 140,688 vertex samples
agreed within three float rounding steps per component with applying
the replay transform once to the assembled actor in bind pose.

The original `playGhost` sender creates a `Ghost_AnimBranch_Standard`
branch for each emitted nonzero cue, including a repeat of the same cue.
It requests a 0.1-second blend. With `--frame-deltas`, each supplied
interval advances the ghost and then its animation tree. Each branch
times a nominal second and maps that progress onto the selected clip's
own duration. The blend updater decays older branches before advancing
surviving timers. The last replay update retains the preceding evaluated
animation pose when the game suspends the tree.

With `--appearance-assets --frame-deltas ...`, `actorPoseBounds` covers
the skinned body and board together once a branch has evaluated. The nine
original profiles share the reference's 52 joint indices. Each uses its own
serialized neutral joint translations, and the sampler follows the original rotation key
selection and shortest-hemisphere normalized linear blend. The additional
actor joints use their serialized neutral physics inputs. Wild's ten hair and
shirt joints can then move under live physics in the game. That simulation and
original-game pose comparison are pending. The existing
`--sample-times` path continues to report placement and `actorBindBounds`.

A source-linked CLI check sampled both original `1059779E` files
and preserved their opening world transforms. Each resolved a different
clip and produced different skinned bounds. At update 12 of the Wild
Superghost, a CPU preview drew the recorded cue with original body and
board textures at the same scale as the bind pose. A separate check of
Armando's `1734B387` replay resolved cue `F5D7B11B` to the original
`Default` asset when the clock dispatched it.

## Downhill Jam and Proving Ground Wii meshes

NMT now reads the Wii course files directly from their zone packages. The
GX material reader accounts for extended color-key blocks and the variable
word within the 44-byte pass records. Each original geometry record uses
its typed texture-parent key to select the matching bank in the same PAK.
Texture lookup stays tied to that same member for model thumbnails and
when the output name changes. The Windows Levels scanner recognizes these
zone scenes by their original GX layout and archive keys. A row covers the
selected zone. Source-linked checks prepared all 13 original Hong Kong
sections with the ordinary GX geometry writer. They produced 201,311
triangles and 1,185 section-local image bindings.

Run `mesh level "<Wii install>"` to list 50 original playable courses.
The Levels browser uses the same catalog when it scans the extracted
installation or opens its `pak/qb.pak.ngc`. Selecting a course prepares
the linked zones and original sky for the mesh viewer. The row offers
the same GLB and direct Blender exporters as the named CLI course.
The Levels gallery reads the original event art for 49 course starts.
It follows each event's loader reference to its course and decodes the
selected image from the original main-menu package at its display size.
For courses shared by several events, the first authored event with a
color image present in the original package supplies the thumbnail.
Chicago Medium Race 1 has no matching event image in the retail data checked.
The original `pak/qb.pak.ngc` also works as the input. If a display name
appears more than once, select the exact zone ID from the list.
`mesh level "<Wii install>" Z_HK --format glb -o "<output>"` prepares Hong
Kong's connected sections and its original sky. Use `--format blend` for
the direct Blender writer. Both writers use the same internal model and
keep section prefixes and original world positions. Blender puts the sky
in its own collection and frames the course geometry on open.

The GLB writer check exported all 13 Hong Kong sections and the 80
triangles and eight images from `HK_Sky`. Add `--no-level-objects` to omit
sectors classified as moving level objects by each zone's original
`NodeArray`. Add `--collision-overlay` with that option to include the
authored terrain collision. The retail collision initializer at
`8003931C` binds each COL object to the original scene's shared GX position
pool. NMT checks the static collision corners against the authored object
and scene bounds before exporting the overlay. The Hong Kong terrain-only
check retained 182,846 draw triangles and 94,813 collision triangles across
all 13 sections. The GLB contains 2,247 terrain collider meshes, including
the original HK01 collider under the ghost start.

A source-linked sweep verified all 164 physical zones reachable from the
50 courses and generated 1,261,286 terrain collision triangles. Twenty-six
zones use auxiliary texture display-list patches and three indexed GX
normal-basis members per vertex. NMT validates their patch ranges and keeps
all three basis vectors in the source vertex identity. Course node reads use the authored
literal tables and skip unrelated executable QB functions.

The Wii mesh reader now keeps the additional indexed texture coordinates.
Both retail GX initializers use signed S/T with six, eight and ten
fractional bits in vertex formats 5, 6 and 7 respectively. An Alps draw
preserves both authored UV sets in the model, GLB and direct Blender package,
including on vertices with overbright color. A second Alps draw preserves a
UV1 seam across two corners that share their position, normal, color and
UV0. All 164 reachable Downhill Jam zones passed the source-linked check.
The existing reader still accepts the 1,494 previously supported payloads
from the two Wii builds in the standalone and Proving Ground zone sweep.
The exporters retain TEX0 and a complete TEX1. The GX reader also retains
TEX2 and TEX3. The Missing Persons auxiliary material uses an indirect
texture offset and a regenerated `lightspecmap_IA8` lighting lookup. The
retail game updates that lookup before drawing the world (`80168940`) and
uploads it to texture unit 7 (`8017DCFC`). The ordinary viewer still needs
the original runtime lighting context for this effect.

The Wii dictionary reader decodes tiled IA8 and RGBA8 entries with their
original mip extents and an internal alpha channel. This let all 26
auxiliary-bearing course banks load their 2,672 base images in original
record order in a source-linked check. The Alps bank now supplies its
ordinary rock texture as well as its IA8 image. The texture export writes
the base mip. Wii RGBA8 materials now select the separate chain per draw
for the two verified one-pass TEV programs. The original zone sweep found
12 matching bindings. Eleven read green and multiply it by vertex alpha.
The MP08 draw `2EE4AE38` reads blue and renders opaque. Source-linked
readbacks verified both packaged texture channels in the model and GLB.
The direct Blender importer uses the standard texture-and-vertex alpha
shader with the material's original cutoff. NMT's GLB preview uses the
exported depth, cull and cutoff metadata.

Each qualified texture now projects color and its selected coverage
channel from the same authored mip level. The GLB preview can install the
whole original ladder without regenerating it. The direct Blender package
packs the same levels as separate editable images and uses level zero for
its active material. Med02 retains all five levels from 128×128 through
8×8. Source readback at mip 4 yields alpha 26 where box-downsampling level
zero would yield 25. Wii LOD bias, intermediate RGB saturation and exact
GX integer arithmetic still need qualification.

NMT retains the original UV0 base and UV1 overlay for seven opaque MP08
materials across 16 meshes and 1,338 triangles. Six multiply the overlay's
separate green mask by vertex alpha. Material `78805EBA` multiplies the
original overlay alpha by vertex alpha and keeps the original base RGBA.
Source-linked checks read back two distinct overlay images in the GLB and
direct Blender texture package. Enabling the overlay changed 35,000 pixels
in the software thumbnail of sector `18086CA2` and 7,815 pixels in sector
`BDECD7A8`. The browser preview, software thumbnail and direct Blender
importer approximate GX intermediate arithmetic with floating-point math.
Generic GLB viewers show the base image.

The Alps and Edinburgh additive material `BF1AE32D` binds four original
UV sets and textures across 16 draws in `z_alp`, `z_alpsr2`, `Z_EDN`,
`z_ednmr1` and `z_ednsr1`. The second UV set scrolls at −1 U per second
with the game's signed 16-unit wrap. The retail matrix update uses the
engine's millisecond clock at `8017E22C` in the Wii executable. The source
reader preserves the bank-local textures, the original sampler bias and
clamp, the three authored levels of the third texture, and the correct GX
CMPR color and green mask. Source-linked readback verified the four GLB
texture bindings and the smallest authored mip in both texture packages.
The CPU rasterizer evaluated the same Alps draw at 0 and 0.625 seconds
over an opaque backdrop and changed 14,147 pixels. The browser uses the
original integer combiner stages with WebGL sampling and blend ordering.
The editable Blender graph uses viewport alpha compositing and retains all
authored mip images for inspection.

Indirect bump is separate. The retail course sweep found 68 non-network
programs in 26 zone archives and 68 corresponding network programs. They
use one or two indirect stages with five through thirteen TEV stages.
The first typed family covers 24 world material records and 24 network
counterparts with the six-stage opaque program. Qualified draws carry the
original normal, tangent and binormal, both authored mip ladders and the
original register values for their samplers and coordinate scales. GLB
retains the basis as floating-point custom attributes. The direct Blender
package retains editable basis vectors and the auxiliary intensity and
alpha in separate channels.

Edinburgh material `2464C8AD` uses half-scale indirect S/T and matrix
exponent 15 in the world package. Its network counterpart uses full-scale
S/T and exponent 16. The original global archive supplies the 64×64 IA8
lighting lookup `AA49E0D7`. The source-linked CPU evaluator regenerates
that lookup from explicit lighting inputs and applies the indirect offsets
and integer TEV stages. All six Edinburgh head-zone script packages and
their network counterparts specify bump-light pitch 45 degrees, heading
180 degrees, ambient 0.7 and specular strength 1. The base Edinburgh
startup script passes that record to `TODManager_SetTempTOD`. Zone
`z_edn09` has no local override in its script package. Composed Wii course
exports retain the startup script and state checksums and authored light
values at scene scope in both GLB and the direct Blender package.
Headless GLB rendering uses that startup light for the verified opaque
draw family on static, untransformed meshes. It regenerates the lookup for
the chosen camera and interpolates the GX coordinates through near-plane
clipping. An isolated zone export carries its original material inputs
and renders with the portable material until it has a sourced course
light. The mesh viewer uses the same startup light and source mip levels
for its WebGL material. It updates the specular lookup as the camera
turns. An offscreen browser run drew the original Edinburgh rail from
two views and kept the portable material when the startup light was
absent. Live time-of-day transitions, original framebuffer parity,
the packaged Windows Levels route, and Blender appearance remain
unverified.

The ordinary export places original moving sectors and vehicles whose node
declares `CreatedAtStart`. It hides the original unplaced copies of moving
sectors and composes the node's X, Y, Z rotations with its position.
Hong Kong contains 157 placed sector meshes, one Civic and seven taxis.
The cars use their same-package models and texture banks. Each wheel uses
its original parent and setup matrix. The direct Blender package resolves
each part's world matrix before writing it. The retail course sweep
assembled all 119 literal startup vehicle declarations across 14 zone
packages, with 292 distinct rigid meshes and 152 bound texture images.

Event-controlled changes, vehicle motion, moving-object collision, retail
material effects and sky motion, live Levels browsing, and opening the
direct Blender export still need qualification.
The retail startup disables the original moving sector's collider.
Bouncy objects build rigid-body shapes from authored contact points and
recenter them before the first physics update. The terrain overlay
continues to use the original static COL faces.

NMT's Models and `mesh` routes recognize the Wii revision of the shared GX
scene format. The reader checks the 40-byte texture directory records and
44-byte material passes before using their offsets. It binds the original
vertex normals and texture ordinals from the companion `.tex.ngc`. A
source-level layout census cataloged 392 retail Downhill Jam scene, model, and skin
files and 1,199 Proving Ground files. The Wii-specific layout accounted
for 382 and 1,165 of those files respectively, with the remainder using the
common layout. The matching American Wasteland GameCube and Downhill Jam Wii
pigeons each yielded 45 triangles and material `86402E3D`.

Wild's stock body exported 3,318 triangles and 11 embedded images from its own
texture bank. The independent `default_hirez` board exported 1,464 triangles
and five images. Both GLBs passed Khronos validation with zero errors or
warnings. The verified files show the source rest geometry. Wild's retail
profile binds the 62-bone Wii `th_wild` rig and uses the 52-bone
`thps7_human` reference rig for animation. For the verified Wii GX models,
`mesh --ske <rig.ske.ngc>` accepts an explicitly selected Wii v2 bind pose.
The source-level check decoded all 17 rigs in Downhill Jam's retail global PAK
(792 bones), preserved 62 joints and weights on all 11 Wild draws in GLB,
and mapped all 52 reference bones by checksum and parent. Proving Ground's
four v1 global rigs still parse through the existing reader. A CPU
preview sampled the original `Wild_dip` at 0.35 seconds with all 52
reference tracks mapped to Wild's rig. The assembled replay model
now includes the saved body and board. Replay clock integration and
packaged Windows and Linux CLI and desktop checks are pending.

## Standalone Nintendo PAK archives

The archive reader now recognizes the self-contained big-endian table used
by Downhill Jam and Proving Ground on Wii and some American Wasteland
GameCube packages. Each offset is relative to its own table record. The
reader checks the complete table, aligned nonoverlapping payloads, and the
original terminal record and marker before using primary-file offsets.
Proving Ground mission tables keep their paired mission keys. A real
companion still uses the existing split-archive route.

A source-linked run opened 450 Downhill Jam Wii, 184 Proving Ground Wii,
and six American Wasteland GameCube archives through the ordinary archive
filesystem. All 28,070 member ranges matched the retail headers. The
first member of each archive also returned the original bytes in a bounded
read. The raw sound-bank files that share the suffix remain outside this
table layout.

The published Windows CLI from NMT `72ec6414` on Shared `3964042e` extracted
1,076 files from eight retail archives, including the Proving Ground
`m_c2_revman` mission and the Downhill Jam `z_med11_net` zone. An independent
big-endian table reader matched all 10,601,552 extracted payload bytes to
their source ranges and checked the 1,054 embedded paths. The Windows
Explore-tab check remains pending.

## Raw Nintendo SFX banks

`audio "<install>/sounds/pak/z_Love_sfx.pak.ngc" -o "<output>"` converts
Proving Ground Wii's bank to mono PCM WAV. Add `--entry F27829EA` to export
only the sample with that checksum. The same route accepts American
Wasteland GameCube and Downhill Jam Wii banks. It joins the raw payload
to the exact original `*_sfx_dat_ngc.qb.ngc` member in the zone package
or in `pak/qb.pak.ngc` for global and Downhill Jam headzone sounds. The script
supplies the bank length, source ranges, ADPCM nibble counts, coefficients,
initial and loop state, loop flag, and any explicit sample rate. The WAV
contains one authored pass. In-game mixing and loop repetition are pending.

The American Wasteland DOL's optional Freq lookup starts at 22,050 Hz
at `0x801B1D90`. Proving Ground's standalone Wii ELF supplies the same
rate for zone and global sounds at `0x8012DF0C` and `0x80200FE4`.
Downhill Jam's retail US Wii executable initializes the same rate in its
global and headzone loaders at `0x80211CC8` and `0x8018CC54`. An authored
`Freq` overrides the default. The verified American Wasteland and
Proving Ground loaders set the active DSP address two nibbles after the sample's base,
set the inclusive endpoint from AdpcmNibbles, and loop from the first
playable sample when requested. These defaults cover all 2,561 samples
from the 58 nonempty retail banks in those two games. Source-linked
conversion decoded all of them. The CLI also wrote the selected Love
Park WAV through the normal `audio` command.

Source-linked conversion also decoded all 8,883 Downhill Jam samples
across 217 nonempty banks. The authored rates were 11,025 Hz on 103
samples. The other 8,780 used 22,050 Hz. Eight empty banks opened with
no samples. A San Francisco headzone sample passed the DSP probe and
exported to WAV through the sample source used by the Audio tab.

The Windows Audio tab can scan an extracted installation or select a
bank directly. Each checksum and occurrence appears as an ordinary DSP
row and uses the existing preview and WAV conversion path. The source
retains original inputs for the browsing and export lifetime. Packaged
Windows and Linux builds and the live Windows Audio tab check are pending.

## Proving Ground Wii stream playback

All 20 flagged DSP streams among the 4,706 distinct retail US WAD ranges
store `2` in the loop-start, loop-end, and current-address fields. Every
flagged range is present in all five language indexes. The restart predictor
and history match the initial decoder state. In standard DSP addressing,
nibble 2 is sample zero, so the header pair describes a single sample if
taken literally. [Independent DSP header and loop conversion](https://github.com/vgmstream/vgmstream/blob/71e2361042531fe767fb98300cf8c1ee95e539a0/src/meta/ngc_dsp_std.c#L369-L376)

The retail `skate9cf.elf` streaming callback derives its AX voice addresses
from the DSP nibble count (`0x8032C72C`) and the two 16 KiB buffer halves.
After the final read, it clears the AX buffer-wrap flag at `0x8032CB3C`.
The higher-level update calls `AdvanceStreamFile` when the voice stops
(`0x8032AC04`) and starts a new voice when that call returns an entry.
`AdvanceStreamFile` decrements a nonzero wrap count and resets the queue
index (`0x8011A660`–`0x8011A680`). `ScriptPlayStream` defaults the count
to zero and reads `num_loops` at `0x80179398`. The object path reads that
same parameter at `0x8012EE34`. In `scripts/game/skater/skater_sfx.qb.ngc`,
`SFX_Pigeon_idle` calls `Obj_PlayStream Pigeons_Cooing num_loops=-1`.
`arcade_mzk_background` also passes `num_loops=-1`, as does `BG_SFX_Play_Bed`
for the level-select table's bed. The original stereo path resolves the cue
to a master in `streamsnef.hdp`, then finds its slave via `streamsnef.hds`
at `0x8032B780`–`0x8032B7A8`. Those tables bind all nine stereo beds to their
exact left and right WAD ranges. Both channels of each pair agree on frame
count and rate. The level-select table names eight beds. Together with the
two mono cues, this accounts for repeat requests on 18 of the 20 flagged
ranges. The ninth bed, DC Moon, has confirmed channel ownership and an
unverified cue repeat count.

Run `audio "<install>/streams/streamsnef.hdp"` to list cues selected by
the original English index. Add `--entry SK9_BG_BMORE_CITY -o out` to
write `94AAED5A.wav`. The five retail language indexes resolve 26 pairs
each, except Spanish, which resolves 27. The index lookup follows the
game's binary search when a checksum has both mono and stereo entries.
The selected pair exports one interleaved stereo pass. A focused CLI
source check matched all 4,128,768 Baltimore City PCM samples against an
independent decode of the two original WAD ranges. The retail executable
routes the HDP master left and the HDS partner right.

The Audio tab accepts the individual HDP file and uses that language's
exact lookup. Folder and WAD scans select the first available locale,
starting with English. Cue rows retain the index name in their paths and
show the original cue names when known. Direct archive browsing preserves
its original mono entries. The prepared playback WAV, Audio export through
the retained source, and CLI WAV matched byte for byte for Baltimore City.
Live Audio tab playback, Windows package and Linux CLI qualification, and
cue-driven repetition remain open.

The packaged Windows CLI converted the English index's `pigeons_cooing`
range (WAD sector 70) into a mono 22,050 Hz WAV with 244,048 signed 16-bit
samples. The output has `fmt ` and `data` chunks. The audio sample covers
the archive stream decoder, separate from the raw Nintendo SFX banks above.

## QB node-prefix lookup tables

`qb prefixes <file.pfx>` reads the original table and node indices. For an archive, pass `qb prefixes <file.pak.ps2> --entry <member.pfx>`. Use `--resolve-names` to annotate recognized QB keys and `-o <file.json>` to save the result. The reader preserves encoded subsets even when an original prefix also matches other nodes in the companion QB. Command validation is pending.

## QB rail-node tables

Use `qb rails "<loose RNB file>"` or `qb rails "<PAK or APK>" --entry
"<member>"` to inspect authored rail nodes. The JSON contains raw coordinates,
directed links within the table and the original trailing bytes. Add
`--resolve-names` to annotate known checksums or `-o <path.json>` to save the
result. Retail tables contain both reciprocal and one-way links, including a
link to node zero. The August 22 PS2 loader reads the two header words and
then 88 bytes per node at `0x25A888–0x25AA64`. It copies zero-initialized
96-byte runtime records back over the input at `0x25AA74` and resolves the
flagged links to pointers. It hands the table to the rail manager at
`0x25ACF4` when the second header word is nonzero. It never reads the
trailing bytes on this path. Those bytes include unrelated strings in some
retail files and are kept opaque. Command validation and the individual
position roles remain pending.

## Navigation geometry

Use `qb nav "<file.nav>"` to inspect the stored positions, triangles, centers,
edge neighbors, and spatial ranges. Use `--entry "<exact member path>"` to read
from an original PAK or APK. All seven sections of American Wasteland's
`z_at` asset agree across the PS2, GameCube, and Xbox 360 editions. JSON
retains unknown fields for comparison. The rebuilt command and in-game
navigation behavior remain unverified.

The Models file picker accepts loose NAV geometry including PC `.nav.wpc`
and Xbox 360 `.nav.nav.xen`. Direct open, folders and archives use the same
geometry admission. The native preview, GLB and direct Blender paths retain
the source coordinates and triangle winding. The `z_at` reference has 250
triangles facing +Y at Y = 390.625. Alignment with a rendered level still
needs verification. Empty NAV tables are available through the JSON
inspection command. The updated Models picker still needs a live check.

## PlayStation 3 PAK companions

The case-sensitive archive routes now look for the uppercase PAB used by
retail Proving Ground, with a lowercase extension fallback. The verified
`DBGQ.PAK.PS3` lists one 1,612-byte QB stored in `DBGQ.PAB.PS3`.
Linux regression execution is pending.

## Tony Hawk's Pro Skater on N-Gage

The Levels folder scan now looks for the original `game_data.dz` and lists the geometry regions registered by the supplied game’s trigger scripts. Preview and export use the original archive entries. For Roswell’s two-player geometry, the ordinary object-bank preview can now resolve textures from `SkRos_L.psx`, the library that the original startup script loads.

The ordinary `mesh level` command now uses the same catalog. Point it at the N-Gage install folder or `game_data.dz`, then pass a listed region such as `SkRos_2` to export it through the standard GLB or Blender writer. Validation of the new CLI route is pending.

The browser retains its existing region defaults. Use `ngage-scene` with `--players` and `--mode` to select explicit startup inputs independently of the geometry. Runtime visibility and motion still need separate validation. [N-Gage startup and original mesh bindings](formats/mobile-ngage-scene.md)

The named character source now reads all eleven N-Gage front-end outfits
directly from `game_data.dz`. Folder and archive selectors returned the same
roster in the source replay. All eleven in-memory GLBs contained textured
geometry, 19 joints and one 29-sample selection action. Tony's had 542
triangles and 11 textures. The grouped app build and visual gallery checks
are pending. [N-Gage character export](formats/mobile-ngage-assets.md#geometry-and-animation)

## THPS3 PlayStation 2 parks

Open the retail game folder or `SKATE3.WAD` in Levels to browse the 13 named parks with their original loading pictures. Other BSP worlds, including editor and test scenes, keep their filenames.

Use `mesh level "<install>"` to list the 13 single-player parks from the retail game. Select a park by its menu name or BSP stem. For example, `mesh level "<install>/SKATE3.WAD" Tutorials --format glb -o "<output>"` exports `tut.glb` with the beach sky from its separate package. Keep `SKATE3.HED` beside the WAD. An extracted game folder also works. Use `--format blend` for a Blender scene.

For Burnside, Cruise Ship, Foundry, Tutorials and Warehouse, named exports use the original static sector draw lists. They share vertex indices within a material and omit the faces the loader removes from those draws. Cruise Ship's main world contains 39,225 submitted triangles and Warehouse contains 2,644. A separately loaded sky keeps its own materials and textures.

Add `--collision-overlay` to a named export to include the park's collision surface. For example, `mesh level "<install>/SKATE3.WAD" Tutorials --collision-overlay --format blend -o "<output>"` includes the original beach sky and the Tutorials collision mesh. Its 17,440 collision triangles are grouped by the 27 flag values in the source BSP.

The level's GLB scene extras and Blender scene metadata include the selected load script and its declared clipping distances where present. The player-one restart carries its original node name, position and angles. Warehouse's load script leaves its clipping distances unspecified.

Foundry exports its five cooling-vat barrels and one crate as individually named, textured objects at their original single-player starting positions. Both the Blender scene and the GLB include them by default. For the terrain alone, add `--no-level-objects` to `mesh level "<install>/SKATE3.WAD" Foundry`. In Levels, use **Include level objects**.

Foundry's Blender export saves a level overview with clipping distances fitted to the scene. Loose RenderWare BSP exports also frame the level when the companion scripts and objects are unavailable.

Named THPS3 PS2 parks open in Blender with the view centered on the playable geometry. The orbit distance and clipping range scale with the park. Blender displays metric dimensions using one inch per source unit.

Foundry's terrain contains 39,778 triangles from the game's sector and material batches. The second UV set is present on the 37,242 terrain triangles where it contains finite coordinates. The six startup objects add 192 triangles. Their placement describes the start of play, before collisions move them.

Single-player Foundry opens with fog disabled. Its load script sets a black background and near and far clipping distances of 12 and 20,000. The engine clears the world fog flag on unload, and neither Foundry's load script nor its startup script enables it.

The retail PS2 executable (`SLUS_200.13`) computes reversed 16-bit depth as a scaled reciprocal of camera-space Z plus an offset (`0x22CD50–0x22CDC0`). The active camera from the retail save stores 786734.6875 and −32.779296875 for the scripted 12 and 20,000 clip distances. The prepared scene uses those saved terms, which preserve a one-unit depth difference that host rounding can lose. The world VU emits X and Y in sixteenths of a pixel and truncates vertex depth to an integer through packed XYZF2 (`0x305390–0x305408`). Projected vertex depth is 65,528 at the near plane and 6 at the far plane. World draws accept equal or greater depth (`0x17B718–0x17B748`, `0x24C498–0x24C4D0`). Material flag `0x10` suppresses depth writes independently of the sector draw queue (`0x25BA08–0x25BA54`).

The GS packet builder writes `FRAME_1` and `ZBUF_1` from the selected draw
environment (`0x24E3C8–0x24E3EC`, `0x253B44–0x253B4C`). The executable also
supports a wider depth path (`0x24D230–0x24D280`). A playable Foundry save state
of the retail PS2 build (`SLUS-20013`, disc CRC `F77E2FB5`) records context-one
`FRAME=0x0A0A0046` (PSMCT16S, zero write mask), `ZBUF=0x3A00008C` (PSMZ16S,
depth writes enabled), `TEST=0x5800D`, `FBA=0`, and `DTHE=1` with
`DIMX=0x6071243571603524`. The game's saved EE cache agrees on the formats,
mask, and depth test. These values describe the saved instant. A frame dump
is still needed to track register changes between draws and compare pixels.

The saved WORLD viewport points to the gameplay camera at EE `0x0052EC70`.
Its eye is approximately `(-4846.329, -6.637, -1725.380)` and its view window
is `(0.979588, 0.514286)`. Forward is `(0.978213, -0.178871, -0.105374)` and up
is `(0.177860, 0.983873, -0.018996)`. VU1 slots 1015–1017 retain the viewport
scale, depth coefficients, and GS coordinate offsets. The source raster
is 640 × 448. The embedded PCSX2 screenshot presents that raster at 640 × 360
inside a 640 × 480 letterbox. The ordinary WORLD program emits `U/W`, `V/W`
and `1/W` for perspective texture sampling (`0x305340–0x3053F0`).

Foundry's material preparation rebuilds `TEX1` and `CLAMP` from the authored
sampler and raster header. All 260 textured materials keep their original
filter and wrap modes. The 18 mipmapped materials use their authored levels
and the original LOD bias of −4.

NMT's PS2 framebuffer code now applies the signed `DIMX` offset after blending
and before storing 16-bit RGB. It applies the forced alpha bit after the source
alpha test and honors the framebuffer write mask. The WorldZone reader passes
through these settings when it finds them in bounded register writes. Focused
CPU checks used Foundry's matrix, and the production compute shader compiled.

The original Foundry BSP contains 1,231 nonempty BinMesh commands. Its material flags hide 88, leaving 1,143 draws across all sectors. Of those, 284 use source-over, fixed subtract, or fixed add. In the same order, 96, 3, and 88 of those batches also write depth, for 187 in total. The WORLD hook keeps the old depth when the source alpha test fails. A native renderer needs to preserve that rule for blended draws as well as for opaque draws.

The prepared terrain carries the strict zero-reference alpha comparison,
reversed depth comparison, depth-write flag, and original submission order.
Preparation rejects any material whose original WORLD program it cannot
resolve. The integer GS blend equation stays with each material program.
Camera traversal selects indices into the prepared mesh in the original draw
order. On the retail BSP, two opposing views selected 135 and 236 draws and
matched the original sector and material traversal in both views.

The Foundry frame builder uses the original GS texture levels and the WORLD
material equations. Its color input uses the authored prelight bytes and the
ordinary material RGBA multiplier written at `0x25BB0C–0x25BBC4`. The saved VU
route clips near, far, Y−, Y+, X−, X+ in that order and interpolates UV and RGBA
before projection (`0x32D6C8–0x32DFA8`). At the saved camera, the main terrain
produced 230 draws and 3,638 projected triangles. The software reference uses
the same vertices and register state as the packed GPU frame.

Levels routes Foundry's terrain and six admitted startup props to the same
PS2 framebuffer renderer when the selected source has the original draw
inputs and no collision overlay is requested. Clear **Include level objects**
to show the terrain on its own.
**Export Render as PNG** uses the software PS2 renderer with the selected
direction and image size. The portable CLI takes a retail install directory
or `SKATE3.WAD` with `--level Foundry`. A loose `Foun.bsp` can open directly
with its original manifest and adjacent assets. Use `--no-level-objects`
for a terrain-only capture.
Use `--camera-eye` with `--camera-target` or a copied yaw and pitch to capture
a particular interior view.

```text
mesh-render "<THPS3 PS2 install>/SKATE3.WAD" --level Foundry -o "<output>"
```

The rebuilt Windows viewport and comparison against a matching retail packet
capture remain open.

Native preparation keeps the original terrain batches and texture data in
memory. The Shared inspection scene, including its PNG textures, is built
only when requested. Startup object preparation retains 192 triangles in the
original DFF strip order and resolves their three original rasters.

The original frame flushes the ordinary WORLD materials, traverses ordinary
clump atomics, flushes the late WORLD materials, then calls the separate
atomic pass (`0x10DE08`). The six retained props all select the ordinary atomic
pass in the retail save. The clump list visits barrels 06, 04, 03, 02 and 01,
then the crate. The crate's material flag `0x08` does not move it into the late
WORLD queue. `Load_Foun` calls `SetUpFoundryLights` in the owning
`Scripts/lights.qb` before loading the geometry. The composed importer reads
that setup from the expanded install or its original PRE/WAD. It retains all
three directional definitions and the separate ambient. All six clumps'
`IgnoredLights=[0,1]` leaves directional slot 2 and ambient at the atomic draw.
Slot 2 has RGB bytes `(142,116,98)`, pitch 45°, and heading 0°. Its saved
frame `At` is `(0,-0.707107,0.707107)`. The executable applies pitch about X
before heading about Y in row-vector order (`0x17DFE8–0x17E194`). Ambient
uses RGB bytes `(51,47,44)`. The saved clumps have no per-object strength
override, so the authored dynamic modulation factors do not scale these
draws. The final vertex colors and inherited GS registers still need a
matching retail frame with the props visible.

The rigid instancer converts the source normals to signed bytes at
`0x26E3B0–0x26E464`. VU1 interprets each byte in units of 1/128 and uses
the dot product with the negated local light direction. It adds the
positive directional term and ambient to the original prelight, using the
material's diffuse and ambient coefficients. It clamps the accumulated
color before applying the material RGBA multiplier.

The native scene submits the rigid draws in the same frame as the WORLD.
It uses the original raster sampler with alpha blending
enabled, a source-color ALPHA equation, writable depth, and no backface cull
for the saved stock mode. A 640 × 448 view of the cooling vat at
`(-3860,-42,535)` inserts all six prop draws after 142 ordinary WORLD draws
and before the remaining 29 late draws. A source-linked run of the WAD
command changed 5,620 pixels at this camera when level objects were disabled.
Both exports retain the original RGB5 framebuffer output. The default loose
`Foun.bsp` capture matched the WAD capture pixel for pixel.
The composed frame is available for comparison with a prop-visible retail
capture.

Shared `3964042e` schedules supported blended placements after opaque draws
and sorts those placements by camera depth. Foundry needs its original mixed
WORLD order, the previous pixel for the integer blend, and independent depth
writes. The existing source preparation retains those draw identities and
states.

The Levels PNG software fallback honors the export's unlit material flag.
It uses the vertex and texture colors without adding the software renderer's
inspection light. This path still approximates the original WORLD blend and
depth behavior.

The review site's Foundry image used Workbench with studio lighting. That
view skipped the exported material graph and baked vertex colors. For a
material preview, run `tools/validation/mesh/render_blend.py` with
`--material-graph`. It uses Eevee and the Standard view transform with the
same fitted camera. The resulting image is a preview of the Blender material.

The direct Blender exporter now packs the original raster for qualifying
opaque Foundry materials and applies GS byte modulation to the editable
prelight layer. A prelight byte of 128 preserves the texture byte. Blender
supplies texture filtering and vertex interpolation for this material. A
retail comparison render is pending.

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

The command also accepts a selected THPS1–4 PlayStation executable. It uses
that executable's roster and the models from its installation. A US retail
THPS2 regression compares the 16 portrait filenames from an executable passed
by basename and from its install folder. The Windows render check is pending.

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
