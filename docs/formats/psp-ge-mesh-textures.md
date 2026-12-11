# Native PSP GE model textures

Implementation/evidence update: 2026-09-06. This concerns `C0EDBABE` model/skin
payloads, including those inside wrappers and CUT/PAK entries. `.psp_level`
containers have their own section/ownership contract.

A compact representative is Remix's
`PSP_GAME/USRDIR/datap/models/arrow/arrow.mdl.psp`; it contains one T4 image
with four authored mip levels. Peach's `at_peachsceneprt1.cut.psp` exercises
multiple textures, palettes, alpha states, native skinning, and animation.

## Address and palette contract

The header stores a texture-blob offset/size at `+14/+18`, vertex-buffer offset/size
at `+20/+24`, and display-list offset/size at `+2C/+30`. On disk the runtime-pointer
slots `+1C/+28/+34` are zero and byte `+40` has mask `02` clear. Relocated memory
images are not interchangeable with these disk payloads.

The three shipped PSP executables independently prove the model-loader contract:

| Build | `.text` file offset | Loader VA range | Frame CLUT setup VA |
| --- | --- | --- | --- |
| Remix final | `80` | `7A2C8..7A4E0` | `788C0` |
| P8 final | `74` | `B1CCC..B1EC4` | `B02D8` |
| P8 revision 1 | `74` | `B198C..B1B84` | `AFF98` |

`PspGeTextureRuntimeTests` pins complete BOOT hashes, loader ranges, and the
palette-setup instructions. The loader adds `fileBase + header[14]` to serialized
`TEXADDR0..7` and `CLUTADDR` offsets. Address-high fields are generated from that
base; `TEXBUFWIDTH` retains only its low eleven width bits. GE additionally
down-aligns effective pitch to sixteen bytes (minimum one tile), rather than
rounding arbitrary widths up. Thus texture addresses
are **blob-relative**, including for a payload embedded after a wrapper prefix.

Both frame setup and ordinary model submission emit `C500FF03`: RGBA8888 CLUT,
shift zero, mask 255, start zero. None of the corpus model lists writes C5 itself.
This is an executable-proven inherited state, not a guessed GE reset default.
Runtime CAS/material texture overrides are a separate live-pointer branch and
are not synthesized by this static embedded-resource decoder.

`LOADCLUT` copies the selected palette at command time. Changing `CLUTADDR` alone
must not switch the loaded palette; a repeated identical `LOADCLUT` argument
still performs a new load. The current strict resource contract requires every
referenced index to fit that load; it does not reconstruct an older partially
retained CLUT tail from external runtime state.

## Texture bytes and inherited draw state

The full named-candidate census has 10,052 files: 9,509 valid payloads (9,495
nonempty, fourteen empty) and 543 wrappers with no payload magic. There are
1,023,922 PRIM commands, of which 1,021,284 enable texturing. Those draws have
complete palette/mip state and stored UVs, although some select generated mapping.

Across 9,328 texture-bearing files, the independent pixel walk finds 27,703
per-file texture states and 109,729 authored mip images containing 62,492,053
logical pixels. Formats are T4 (17,217
states, sixteen-entry RGBA palettes) and T8 (10,486 states: 6,178 with 128-entry
palettes and 4,308 with 64-entry palettes). Every logical mip pixel is in the
declared texture blob and within its loaded palette.

The swizzle address for byte-column `x` and row `y`, with aligned byte pitch `p`, is:

```text
((y / 8) * (p / 16) + x / 16) * 128 + (y % 8) * 16 + x % 16
```

Tiles remain 16 bytes by eight rows for short mips. In three physical copies of
`veh_blimp_shaba`, a T8 mip at blob offset `B20` has logical dimensions 32×4 and
pitch 32: its last read is byte 191, not byte 127. The actual blob contains those
bytes. Compacting each partial tile to four rows changes the sampled pixels;
inventing zero padding or rejecting every short mip is also wrong. Production
checks the actual tiled extent against the full owning blob, including this case.

GE texture/material registers survive `FF`. That command only delimits this
format's consumed vertex groups; it does not reset hardware state. Materials
are snapshotted at PRIM, with explicit texture disable preventing the previous
draw's image from leaking into an untextured draw. Texture resources and material
states have separate identities: wrap/alpha changes need not duplicate raw pixels.

The hardware register definitions and state behavior are independently documented
in [PPSSPP's GE state implementation](https://github.com/hrydgard/ppsspp/blob/master/GPU/GPUState.h)
and [command dispatch](https://github.com/hrydgard/ppsspp/blob/master/GPU/GPUCommonHW.cpp).
The native loader determines the serialized address convention; hardware
documentation alone cannot establish that file-relative relationship.
Pitch masking/minimum behavior is independently described by
[PPSSPP's texture decoder](https://github.com/hrydgard/ppsspp/blob/master/GPU/Common/TextureDecoder.cpp).

## Current viewing/export boundary

`PspGeMeshFile` exposes every decoded authored image through ordered `MipLevels`;
its existing dimensions, RGBA property and checksum-to-PNG resolver remain
aliases for mip zero. The no-pixel inspection path validates the same source
fetches without retaining decoded RGBA arrays. The shared
model parser binds ordinary-UV MODULATE/RGBA textures per draw, retaining UV scale
and offset. This works for rigid models and existing caller/authored-rig skins,
including Remix CUT animation exports. No external texture companion is needed.

Native PSP state is not passed through the legacy Xbox framebuffer compositor.
Explicit wrap, filtering, ordinary source-alpha blending, and
enabled GEQUAL alpha tests have scoped portable projections. A nonzero alpha
reference does nothing when command 22 disables the test.

### Authored mip retention and native-aware viewing

Native model mips are decoded independently from their source pointers and the
latched palette, never generated by shrinking mip zero. Each level has its own
logical dimensions, RGBA pixels and cached PNG. Resource identity includes the
complete source mip ladder and loaded palette. The parser attaches the ladder
only within the exact parsed model payload; its synthetic texture checksums are
not cross-file ownership keys. Wrap variants may share source pixels without
confusing two resources whose base image matches but whose lower art differs.

GLB keeps the ordinary glTF base image and sampler as a portable fallback, and
adds this data-only contract for native-aware consumers:

- Scene extras `neversoftPspGeMipChains` contain `version: 1` and a `chains` array.
  Each chain has an integer `id` and ordered `levels`, including mip zero; each
  level stores `width`, `height` and an embedded base64 `png` (not an external URI).
- Material extras `neversoftPspGeMipChain` select that exact chain ID. IDs are
  document texture slots carried through material conversion, not image names,
  native checksum guesses or glTF image indices. The marker keeps materials with
  identical portable images but different authored ladders distinct during deduplication.
- Only chains referenced by emitted, texture-bound GE materials enter the GLB
  library. Generated-coordinate resources remain decoded but deliberately
  unbound; this does not resolve their mapping or turn them into ordinary-UV draws.

The in-app browser validates the bounded descriptor and PNGs, decodes all levels
before replacing a tagged material's map, preserves its sampler/transform state,
and disables mip generation. Its immutable WebGL texture allocation uses exactly
the supplied chain, including chains ending before 1×1, as bounded by the
[OpenGL ES immutable-level rules](https://registry.khronos.org/OpenGL/specs/es/3.0/es_spec_3.0.pdf)
(equations 3.14/3.15). Invalid or unsupported
chains retain the portable map with an explicit warning. Canceled/stale model
loads cannot install their textures into a newer selection; disposal restores
owned maps and releases the decoded images. Untagged and other-platform textures
keep their existing path. The CPU renderer still uses the portable base image.

This is **authored image content with WebGL LOD**, not native GE LOD selection,
bias, integer filtering, quantization or lighting. Ordinary glTF consumers ignore
the custom extras and may generate their own lower levels. The existing
`nativeMipChainUnapplied` material flag continues to describe that portable
projection, not the absence of the retained source images.

Blender packages retain all document-owned ladders, including unbound resources,
as `NativePspMipLevels` entries with `Level`, `Width`, `Height` and `RgbaPath`.
Mip zero references the ordinary base payload. The importer packs separate
`CHANNEL_PACKED` image datablocks per source slot, keeps them with fake users,
and records their exact image/level mapping as `neversoft_psp_mip_images` on the
base image and bound materials. Materials still sample the base image through
their existing portable shader; lower-level retention is explicitly `data_only`
with `neversoft_psp_native_lod_applied=false`. No native Blender LOD sampler is
installed, and repeated terminal 1×1 source slots are retained as data.

The independent current corpus rescan finds zero ladders longer than
`floor(log2(max(width,height))) + 1`. The GE decoder still preserves such accepted
source ladders; only the WebGL consumer declines their incompatible repeated
terminal levels. The separate `.psp_level` decoder/export path is unchanged.

### Native-aware browser RGB blend projection

The native-aware viewer now consumes the five remaining measured `DF` patterns
as continuous RGB blend equations, without changing the portable GLB fallback.
Here `S`/`D` are fragment/destination RGB in the viewer's output domain, `As` is
the material/map/vertex alpha product, and `A`/`B` are numeric fixed RGB weights.

| DF | Draws | RGB equation before clamping |
| --- | ---: | --- |
| `AA` | 7,181 | `S*A + D*B` |
| `A2` | 2,235 | `S*As + D` |
| `2A2` | 793 | `D - S*As` |
| `2AA` | 347 | `D - S*A` |
| `2A` | 20 | `D*As` (fixed A is zero) |

[PSPSDK](https://github.com/pspdev/pspsdk/blob/master/src/gu/sceGuBlendFunc.c)
encodes the source selector in bits 0–3, destination in 4–7 and operation in 8–10;
E0/E1 supply independent fixed colors. Every used fixed register is explicit.
AA's 6,214 complementary pairs and 967 fixed-A-plus-ONE pairs fit a single WebGL
blend constant. The other measured profiles use the exact zero/one constraints
shown above. Only used fixed registers participate in validation: stale E0 in
A2/2A2, or absent E1 in 2A, cannot change their selected equation. Unrelated fixed
pairs, unknown profiles, malformed registers and unsupported alpha tests retain
the portable material with a visible warning.

Coefficients are decoded low-byte R, then G/B, each divided by 255; they are not
sRGB colors. The consumer owns a separate blend-color object, so neither shared
original colors nor source pixels are rewritten. It applies the explicit
GEQUAL/full-mask test before blending, or honors explicit test disable. Zero
reference keeps equality; fixed-source RGB can contribute even when source alpha
is zero if the test permits it. Ordinary DF=32 materials retain the separate
alpha consumer below.

The new projection promotes its formerly OPAQUE portable material to Three's
transparent queue. It **preserves existing depth-write/depth-test and object
render-order settings**, because E7/E8/E9 and depth/stencil/framebuffer context
are absent from every native model. `forceSinglePass` avoids Three's extra
back-face/front-face partition of a double-sided draw, but does not reconstruct
global native submission order. Destination alpha is independently preserved
with ADD(ZERO, ONE), explicitly a viewer policy—not PSP stencil emulation.
Owned material fields and annotations are restored on unload.
Only compatible Basic/Standard/Physical materials are admitted; a Physical material
must have exactly zero transmission because its transmission path changes alpha
after testing and uses a separate render pass. Unsupported states remain unchanged.

Material annotations identify `neversoftPspGeBlendProjection=webgl_rgb_equation`,
`neversoftPspGeNativeBlendArithmetic=false`, destination-alpha preservation,
unchanged portable depth state and single-pass/portable object sorting. Raw
`blendUnapplied` and `alphaTestUnapplied` continue to describe ordinary glTF.
No native integer/framebuffer equivalence is claimed: the
[software pixel pipeline](https://github.com/hrydgard/ppsspp/blob/master/GPU/Software/DrawPixel.cpp)
uses independently rounded integer terms and stencil-owned framebuffer alpha.

The raw-state population is **10,576 nonempty PRIMs in 631 physical files**:
Remix 10,160/485, P8 Final 212/75 and Rev1 204/71. Of these, 4,206 use authored UVs,
6,356 select still-unprojected generated coordinates and fourteen are untextured.
These counts describe eligible source states, not guaranteed renderable triangles
or complete appearance: the tiny untextured `fireball.mdl.psp` has four coincident
positions and emits no triangle. Lighting/RGB doubling, generated mapping, GE byte
rounding, framebuffer/stencil and whole-model ordering remain separate gaps.

### Native-aware browser alpha projection

Standard glTF cannot combine `BLEND` with a separate alpha test. The browser now
consumes the retained GE state for explicitly enabled `DF=32` source-alpha blending
plus an enabled `DB` GEQUAL/full-`FF`-mask test. On compatible Three
Basic/Standard/Physical transparent materials, it discards the floating-point
material/map/vertex alpha product below `reference/255`, keeping equality and
preserving fractional surviving alpha for blending. Untextured draws qualify;
reference zero is a valid no-op. No histogram, luminance or texture-alpha rewrite
is involved. Unknown/unsupported operations remain unprojected; malformed enabled
registers or incompatible portable state retain their original material with a
visible warning.

The consumer runs after material clone-swaps and cutout tweaks, never replaces
shader hooks, and restores only its own alpha-test/annotation changes on unload.
The generic alpha-to-coverage heuristic explicitly excludes PSP materials, so
existing PSP MASK thresholds also survive absent or rejected authored-mip data.
Non-PSP materials keep their existing behavior. The per-consumer annotations are
`neversoftPspGeAlphaTestProjection=gequal_float_before_blend` and
`neversoftPspGeNativeAlphaArithmetic=false`; the raw portable
`alphaTestUnapplied` flag remains true for the combined operation.

The existing independent raw census identifies **122,147 eligible draws in 5,464
physical files**: Remix 84,649 draws, P8 Final 18,771 and P8 Rev1 18,727. Of these,
121,820 have nonzero references, 30,777 have references above two, and 185 are
untextured. This counts eligible draws, not guaranteed visible changes. Remix's
`models/gameobjects/projectiles/shrimp/shrimp.mdl.psp` supplies five ref-150 draws;
both P8 `pak/multiplayer/multiplayer.pak/00011D90.mdl` files supply two ref-198 draws
plus six explicitly opaque controls. The P8 witness disables lighting and RGB
doubling independently.

This is the same **floating-point projection** as Blender's supported operation,
not a bit-identical cross-consumer or native GE result: multiplication order can
differ at a three-factor float threshold. The native byte-rounding counterexample
below remains intentionally distinct. Native lighting, sampler/interpolation
arithmetic, framebuffer blending, depth policy and draw sorting remain open.

### Blender alpha projection

PSP materials now select a dedicated shader by `psp_ge_material` metadata, even
under a generic source-kind container. It multiplies material, vertex and bound
texture alpha, preserves authored constant/zero image alpha, and never substitutes
luminance or applies the legacy Xbox/PS2 framebuffer recipes. OPAQUE ignores
alpha; MASK uses binary `alpha >= AlphaCutoff` coverage with the already-normalized
cutoff; BLEND applies the alpha product once. Eevee's current `BLENDED` enum is
set explicitly instead of silently passing the obsolete `BLEND` spelling.
RGB remains a linear base/vertex/texture product, not native GE lighting.
PSP images use `CHANNEL_PACKED` interpretation, as Blender's glTF importer does,
without rewriting pixels. Blender 5.1's
[image-texture shader](https://github.com/blender/blender/blob/v5.1.0/source/blender/nodes/shader/nodes/node_shader_tex_image.cc)
otherwise implicitly premultiplies straight-image RGB when the alpha output is
unused, which incorrectly darkens even OPAQUE draws. File-backed PSP image loads
are isolated so this interpretation cannot leak into other platforms' materials.

For BLEND plus an enabled full-mask GEQUAL test, Blender additionally discards
fragments below the raw reference divided by 255, retaining fractional alpha
above/equal to it. glTF cannot express that combined operation, so shared
`alphaTestUnapplied` metadata remains true; the `.blend` material separately
identifies `gequal_float_before_blend`. Unsupported compares/masks remain
unprojected. This does **not** claim integer GE coverage or native draw sorting.

The independent raw-state census finds 885,068 draws with neither test nor blend,
6,131 with test only, and 132,723 with both. Of the combined draws, 122,147 use
standard `DF=32` blending and 10,576 use the other five RGB equations above
(unprojected in portable glTF and Blender). There are
no blend-only draws. Standard blended draws include 10,760 all-zero-alpha images,
12,711 all-opaque images, 8,100 constant-fractional images, 90,391 varying-alpha
images and 185 untextured draws. Uniform alpha is therefore meaningful data.

The verified Remix and Project 8 `53=3`/global-alpha-`FF` setup and PPSSPP's
[lighting arithmetic](https://github.com/hrydgard/ppsspp/blob/master/GPU/Software/Lighting.cpp)
preserve stored vertex alpha for the corresponding skinned-model passes.
Native MODULATE uses `floor((A+1)*T/256)`, not the portable floating-point product.
For source alpha 153, texture alpha 213 and reference 128, the native byte result
is 128 (passes), while the float product is 127.8 byte units (fails). Exact
quantization, runtime lighting, and native interpolation remain separate work.
The census report/script are retained in `TestOutput/psp-ge-alpha-census.*`.

A separate raw eligibility sweep rules out a multiply-only native-alpha shortcut.
All **6,348** explicitly unlit, authored-UV MODULATE/RGBA draws with enabled tests
use four authored mips, filter `107`, and no authored `C8` LOD mode/bias.
Of these, **3,174** have constant primary alpha and identical constant texture alpha
across every mip; all are renderable, but their opaque texture alpha makes native
and portable alpha/coverage identical. The nontrivial inputs therefore still need
runtime LOD and quantized sampling proof; varying primary alpha additionally needs
the absent `50` shade-mode ownership. The two hashed future witnesses (`hud_arrow`
and `pickups/skunk`) deliberately do not qualify as native-coverage proof yet.
Reproduction and input-manifest hashes are retained in
`TestOutput/psp-ge-unlit-alpha-eligibility-census.py` and its JSON report.

### Front-face and culling projection

Explicit `1D=1` plus `9B=0/1` now produces a single-sided material. PSPSDK's
[`sceGuFrontFace`](https://github.com/pspdev/pspsdk/blob/master/src/gu/sceGuFrontFace.c)
maps counter-clockwise faces to `9B=0` and clockwise faces to `9B=1`.
The native-to-model `(x,z,-y)/16` basis is a proper rotation and positive scale,
so it does not reverse orientation. The writer preserves list/alternating-strip
order for mode zero and swaps the final triangle's second/third corners for
mode one, including every UV, normal, colour and skin influence. This matches
glTF's counter-clockwise front faces. Blender's Eevee importer honours the same
projected culling flag; this is not a claim about Cycles back-face behavior.

Of 1,023,922 nonempty PRIM submissions, **636** have enabled, known culling
(519 mode zero, 117 mode one). Four enabled first draws in physical Remix
crystal-ball copies (loose GEOM/MDL and two PRE GEOMs) omit `9B` and remain
double-sided with `cullUnapplied=true`. The other
1,023,282 explicitly disable culling: no winding is changed for those draws,
even if they carry a previous clockwise mode. The real Remix `IsuzuTruck`
contains enabled examples of both modes and both list/strip topology.

### Why RGB doubling is still open

Command `17` is now retained per material as `lightingEnable`, independently
of `C9`. The full corpus has exactly these draw profiles:

| Texture enabled | C9 | Lighting enabled | Draws |
| --- | --- | --- | --- |
| Yes | `010100` (RGB double) | Yes | 1,010,341 |
| No | `010100` (inactive) | Yes | 1,593 |
| Yes | `000100` | No | 10,943 |
| No | `000100` (inactive) | No | 1,045 |

Every authored double draw enables GE lighting; none supplies the material-update,
ambient/diffuse, material-alpha, individual-light-enable, global-ambient or
light-mode setup. These are runtime inputs, not permission to assume hardware
zeros. The source RGBA4444 is therefore not a proven post-lighting primary colour.
`lightingUnapplied` distinguishes explicit lighting disable from missing/enabled
state. `rgbDoublingUnapplied` is false when texturing is explicitly disabled,
because `C9` is inactive then; that does not claim native lighting is reproduced.

Authored `57` material-specular RGB24 and `5B` float24 exponent payloads are
also retained, including in material identity, as `materialSpecularColor` and
`materialSpecularExponentRaw`. Both are nullable integers: absence, zero and
unusual float encodings remain distinct. They are not computed lighting values
and do not enable the missing lighting path. The independent raw-state blend
oracle compares these fields too, rather than treating material records that
differ only in specular state as equal.

The hash-pinned Remix `BOOT.BIN` supplies an independent runtime witness:
code offsets `7897C..78A04` establish white ambient/diffuse, alpha `FF`, zero emissive,
material-update `53=3` (vertex ambient/diffuse), and separate specular `5E=1`.
`78A08..78AC8` zeroes per-light ambient, enables lights 0–2 and disables light 3.
`78ACC..78BA8` reads runtime ambient floats, scales by `128.0`, truncates and
packs command `5C`. The following three-light loop emits directional
diffuse/specular types (`5F..61=1`), diffuse colors (`90/93/96`) from runtime
floats scaled by 128, and float24 directions (`63..6B`) in X,-Z,Y order.
These instructions prove dependencies, not actual light values or asset ownership.

Project 8's retail frame setup emits the same material-alpha, material-update,
and separate-specular commands. In Final/Rev1 `BOOT.BIN`, the instruction
sequences start at virtual addresses `B03C8/B0088` (`58=FF`),
`B03F4/B00B4` (`53=3`), and `B040C/B00CC` (`5E=1`). The global ambient
alpha is `FF` at `B0474/B0134` (`5D`). These writes belong to the Skinner
pass. Its material-update bits select the stored vertex alpha when a vertex
has color. With global ambient alpha 255, the GE ambient product retains
that alpha, including Nyjah's 255 and Lyn-Z's zero-alpha head vertices.
Individual lights supply RGB and have no alpha component.
[GE software lighting](https://github.com/hrydgard/ppsspp/blob/master/GPU/Software/Lighting.cpp)

### Project 8 portrait hair

In both retail revisions Nyjah's skin has 62 blended draws and Lyn-Z's has
147. Each declares `DF=000032` and `DB=FF0207`, which blend source-over
after an inclusive alpha reference of 2 on all eight bits. Every draw uses
`C6=000107` and `C2=030001` with four authored mips. Nyjah's blended
textures repeat on both axes. Lyn-Z's clamp. The posed gallery applies these
samplers and cutoff to the bound texture slots.

The skinned-model pass sets one further sampler input before submitting the skin
lists. The retail executable labels both calls `Skinner` and passes arguments
0 and 1 to the same setup routine. Rev1's calls are at `9B2C8` and `9B410`.
The routine writes `C8F80000` at `AFFC0` before it calls the model-list
submitter at `B0468`. Final has the corresponding instructions 0x340 higher.
This sets automatic mip selection with a signed bias of −8 sixteenths, or
−0.5 mip levels. The two hair skins contain no `C8` write. The earlier native
preview used the original mip images and minification filter with zero bias.
The private NMT candidate `3fd0196d` with Shared `5d6fd0a1` applies the bias
to declared trilinear samplers for these roster portraits. A draw's own
qualifying automatic texture-level command takes precedence.
[GE texture level fields](https://github.com/hrydgard/ppsspp/blob/master/GPU/GPUState.h)

Nyjah's two blended slots have vertex alpha 255 and maximum texel alphas of
252 and 254 across their mip chains. In the earlier native preview the
sampled alpha stayed below one, so the ordinary blended draw's separate
alpha-one pass wrote no depth. Lyn-Z has two blended slots with some
255-alpha texels and a third with 128 head-weighted vertices whose stored
alpha is zero. The private candidate uses one ordered source-over draw
with depth writes after the inclusive alpha test and retains destination alpha.

Both skins leave `23`, `DE`, and `E7` to inherited state. In Rev1 the
batch producer calls the cached state list at `9B1C8` and `9B378`, after
terrain and before each Skinner call. Its builder at `96BD0..96C18` writes
`E7=0` (depth writes enabled), `23=1` (depth test enabled), and `DE=7`
(GE GreaterEqual). Skinner and its list writers leave those fields unchanged.
Final has corresponding instruction sequences 0x340 higher. The candidate
maps the GE comparison to LessEqual in the native depth domain. Nyjah's
authored order ends with 50 hair draws and 12 necklace-atlas draws.

The decoded retail executables establish the reset and command order at the
inspected call sites. A matched retail selector frame is still needed to
observe live lighting and register values. The controlled four-mip hair
fixture shows a cutoff case where GE byte filtering rejects a sample that
continuous filtering keeps. Its UVs have yet to be located in that frame.

Nyjah's two blended slots have the same display-list offsets in both retail
revisions. Their first PRIM words are at `0x7D68` and `0x7F60` in the
original skin. The corresponding `A0` texture and `B0` palette offsets are
`0x3F00/0x3EC0` and `0x4EC0/0x4E80`, relative to that skin's texture
data. These pairs identify the draws after the runtime relocates their
texture storage.

The encoded `61CB8` operand is **not a fixed runtime address**. Remix is a
relocatable PSP PRX: three exact `.rel.text` records patch code-segment HI16/LO16
instructions relative to load segment 1. Its file extent is `1A14` and memory
extent `716C8`; offset `61CB8` is in non-file-backed state. The interpretation
matches [PPSSPP's PRX relocation loader](https://github.com/hrydgard/ppsspp/blob/master/Core/ELF/ElfReader.cpp#L106-L211).
Neither reading the same numeric offset from the file nor treating BSS as
draw-time zero supplies the missing lighting inputs. `PspGeLightingRuntimeTests`
pins the Remix BOOT, original and extended `78850` spans, the three-light loop,
and the relocation records. The Project 8 fixture pins the Skinner calls and
texture-level write. Active RGB light values still require a runtime capture.

PPSSPP's [software sampler](https://github.com/hrydgard/ppsspp/blob/master/GPU/Software/Sampler.cpp)
models MODULATE with 8-bit primary/texture arithmetic, RGB-only doubling, and
unchanged alpha scaling. Its [rasterizer](https://github.com/hrydgard/ppsspp/blob/master/GPU/Software/Rasterizer.cpp)
distinguishes affine colour interpolation from perspective-correct UVs. Neither
brightening a PNG nor doubling independently linearized vertex RGB reproduces
that pipeline. The existing PS1 packet shader also adds PS1-only quantization,
dither and sampling behavior, so it is not a PSP renderer.

Full native appearance remains **partial**. Raw registers and unapplied-state
flags are retained as `psp_ge_material` metadata in Blender manifests and
`neversoftPspGeMaterial` GLB extras. In particular:

- C9 bit16 doubles the native fragment RGB; raw embedded pixels are not brightened
  as a substitute for that operation.
- 8,026 draws select generated/environment coordinates (`C0=000102`); their
  resources decode, but are not incorrectly attached using stored vertex UVs.
- Unsupported blend arithmetic, integer alpha-test/blend fidelity, native draw
  ordering, live lighting and CAS overrides are not claimed to match the game.
- Blender's scoped alpha projection above does not promote full native colour
  fidelity; other platforms retain their existing shader recipes unchanged.
- The ordinary glTF fallback carries the base image; the native-aware browser
  consumes the separately retained authored ladder. Blender retains lower images
  as data only. Native mip selection and quantized sampling remain unimplemented.
- Blender's PSP mixed-wrap path now addresses repeat/clamp independently at the
  base level, as detailed below. Native mip selection and integer filtering
  remain unapplied; correct portable alpha math alone is not GE equivalence.

### Blender vertex-color precision

The 2026-09-07 update generalizes the storage rule below to every portable
Color layer, without requiring native GE metadata. It also uses bulk float32
transfer because Blender's per-corner property setter clamps negative channels.
The small actual-Blender storage/save-reopen probe, eleven precision/material
cases and eight PSX pulse/carrier cases pass. The targeted builds use normal
analyzers against a pinned unchanged application; a new broad regression or
full-current-worktree build is not claimed. See the
[current verification record](../../TestOutput/blend-color-int-20260907-c40d9b1e/README.md).
The following results describe the completed, narrower 2026-09-06 increment.

PSP primitives now use `FLOAT_COLOR`, selected by their actual material's
`psp_ge_material` metadata, including Generic-source documents and mixed meshes.
The byte-backed scene-linear setter had rounded authored RGBA4444 RGB
multipliers through eight-bit sRGB storage before shading; for example, float32
`13/15` became `0.8631573915481567`. The original vertex values, packed PNGs,
shader arithmetic and native-unapplied flags are unchanged. Ordinary byte-backed,
overbright, PSX-pulse and explicit DS joint-local paths keep their existing rules.

`PspGeBlendColorPrecisionTests` passes actual save/reopen in both Generic and
XbxScene documents. Its 25 cards per case cover every `n/15` RGBA value, reversed
material indices, nonwhite textures, zero image alpha, all alpha factors, exact
MASK equality, ordinary controls and null/zero/nonzero/raw-NaN specular metadata.
Saved float channels match exactly. Independent scene-linear emission pixels
have maximum error `0.0004557371`, below the unchanged `1/2048` opaque bound
(`1/1024` for blending). This is portable input precision, not native PSP
lighting, RGB doubling or hardware framebuffer parity. See the
[integration evidence](../../TestOutput/psp-color-int-20260906-7c6a1e2d/README.md)
for build, corpus, real-source and surrounding-regression verification scope.

### Blender mixed-axis sampling

The generic image-node helper still has one extension setting for both axes;
other platforms are unchanged. PSP materials with one Repeat and one ClampToEdge
axis instead use a scoped node group: four Closest lookups share the unchanged
packed image, each integer texel index is independently wrapped or clamped, and
RGB/alpha are bilinearly interpolated separately. Negative repeat indices use
`i-size*floor(i/size)`. Both interpolation neighbors are retained at a repeat seam;
a clamp edge addresses only its edge texel. One-pixel dimensions need no special
epsilon. Equal-axis modes retain the existing image sampler.
The independent register-only rescan finds **4,971** eligible authored-UV
MODULATE/RGBA draws: 4,380 repeat-U/clamp-V and 591 clamp-U/repeat-V, with no
generated/unknown mapping exclusions. Remix has 4,553 and each P8 revision 209.

This projects the **base level**, not the native mip chain. The material records
`neversoft_psp_sampler_projection=base_level_bilinear` and
`neversoft_psp_generated_mips_unapplied=true`; it deliberately does not claim
Blender-generated mipmaps on that branch either. Four nearest lookups cost more
than one filtered lookup, and distant minification can alias. Authored lower
images are now retained separately, but this Blender shader still needs a native
LOD and quantized-filtering consumer path.

The smallest standard-blend mixed-wrap witness is Remix
`cutscenes/sk_9.cut/22be30f3.geom.psp` (1,360 bytes, 64×16 T4, `C7=100`,
U repeat/V clamp). Its four vertices span U −1.3671875…2.36328125, so collapsing
both axes to clamp loses real repetition. The opposite standard-blend witness
is `cutscenes/lv_bmw_no.cut/86a33fe9.geom.psp` (9,072 bytes, `C7=1`). A UV
fraction/clamp workaround is not a complete sampler proof: bilinear border taps,
derivatives and the different half-texel centers at each mip must be considered.
Blender 5.1 enables mip/anisotropic filtering for a Linear image node; clipping
to the base-level half-texel does not prevent opposite-edge bleed at lower mips.
PPSSPP's [software sampler](https://github.com/hrydgard/ppsspp/blob/master/GPU/Software/Sampler.cpp#L638)
confirms the `UV*size-0.5` phase and independently addressed neighbors. Its
native implementation first truncates UVs at 1/256 texel, quantizes interpolation
weights to 1/16, then truncates filtered bytes. The Blender group uses continuous
floating-point weights and linearized RGB; it is not that integer pipeline.

Texture coverage, structural GLB validity, and game-identical appearance are
distinct acceptance claims. The non-unit animation endpoint gap is also separate;
see [the affine animation design](../backlog/psp-affine-animation.md).

## Verification snapshot

The RGB-blend increment passes **229/229 targeted tests**, including the independent
full raw-state census, ten SHA-pinned renderable source/export witnesses, the degenerate
fireball boundary, and prior alpha/mip/animation/Blender regressions. Its actual-bundled-
Three material tests execute **3,115 Node assertions** covering every profile, all 256
references, active versus stale FIX fields, shader compatibility (including transmissive
Physical fallback), shared materials/colors, rollback and conditional restoration.
The default non-GBA suite passes **4,798**, with **1,128 explicit cases not run and ten
skips**, zero failures; the new explicit blend census passes in the targeted run.
Eight fresh CLI GLBs contain **2,217 triangles** and have zero Khronos errors/warnings;
the copperbike retains 134 expected unused-UV infos on unbound/untextured materials.

The source and deployed-GUI browser gates each pass **53 GPU cases / 212 RGBA8 readbacks and exact
discard/keep queries**, plus two layered depth-write checks. Its controlled continuous-
equation oracle has zero observed channel error across four RGBA backgrounds; that is
not a claim of native integer/lighting/framebuffer equivalence. Seventeen actual GLBs
and three in-memory fallback variants load and clear, including generated-coordinate,
untextured, legacy-mip, standard-alpha and native-animation controls. Four Peach clips
retain native controller activation and finite changing matrices; eight sampled poses
match descriptor-identical retained C# source-key oracles (maximum basis error
`8.940696716e-8`, translation error `1.525878906e-5`). This checks CPU/browser pose
agreement, not game-reference dynamic fidelity. No JS/WebGL errors occur.
CLI/test and Windows GUI builds pass. The deployed HTML and all four PSP viewer
modules match their source SHA-256 hashes; both exact browser profiles terminate.
The exports are under `TestOutput/psp-ge-blend-1788630863495`; centralized verification
is under `TestOutput/psp-ge-blend-verification-1788631857186`.

Earlier combined-alpha verification:

The browser combined-alpha increment passes **212/212 targeted tests**, including
the full native GE corpus gate, alpha/mip/animation regressions, and Blender checks.
The shipped module passes **1,327 Node assertions** with the actual bundled Three
materials: all 256 references, supported shader families, malformed/unsupported
state, shared-material ownership, restoration, immutable metadata, and preserved
shader hooks. Three hash-pinned source-to-GLB witnesses keep raw tests alongside
portable `BLEND`, retain mip bindings, and leave neighboring opaque controls alone.
Fresh Remix/P8 Final/P8 Rev1 exports produce **three GLBs / 68 triangles**, all
Khronos-valid with zero errors/warnings/infos. With Blender available, the default
non-GBA suite passes **4,782**, with **1,127 explicit cases not run and ten skips**,
zero failures. CLI/test and Windows GUI builds pass; the deployed HTML and all
three PSP viewer modules match their source SHA-256 hashes.

Both source and deployed-browser gates pass **44 GPU cases / 88 RGBA8 readbacks
and 88 exact discard/keep queries each**, over two opaque backgrounds; maximum channel error is one
byte. It checks threshold equality, fractional surviving alpha, material/map/vertex
factors, untextured/constant/zero-alpha inputs, opaque and unsupported controls,
double-sided one-plane versus opposed layers, restoration, and the documented
native-byte/float disagreement. Nine actual exports and three in-memory fallback
or hard-MASK variants load and clear with no JS/WebGL errors. The malformed mip
variant deliberately retains its visible fallback warning while alpha projection
still applies. The successful runs are `browser-source-v2` and `browser-deployed`.
The first source attempt caught a harness-only `QUERY_RESULT` integer-versus-boolean
comparison; the corrected query preserves exact discard/keep checks. Artifacts are under
`TestOutput/psp-ge-alpha-1788629163988`.

The preceding authored-mip snapshot remains valid for that increment:

The authored-mip increment's fresh independent raw census reconfirms **9,509
native models / 27,703 resources / 109,729 images / 62,492,053 logical pixels**, with
zero WebGL-overlong ladders. The raw report and script are retained in
`TestOutput/psp-native-mip-shapes.*`. Decoder tests now cover deliberately different
T4/T8 lower-level colours, per-level RGBA/PNG output and cache identity, no-pixel
inspection, eight distinct terminal 1×1 slots, the short-wide last fetch, and
independent hashes for all four blimp images. The existing explicit corpus test
also pins every retained level's dimensions/pixel count and the zero-overlong
finding. The full targeted run passes **203 tests with no failures/skips**, including
that production corpus gate and the existing GE alpha/wrap/culling/animation import
regressions. The final focused run passes **115**, with one explicit corpus test
omitted there but already passed in the full run. It includes transactional viewer
cleanup and missing-library regressions added after the full targeted run.

Fresh exports from all three builds produce **14 GLBs and 14 Blender files / 13,330
triangles / 16 animated clips**. GLBs retain **66 chains / 264 authored images**, with
zero Khronos errors or warnings; the blimp's 24 unused-UV information messages remain
the explicitly unprojected environment-coordinate draws. All Blender files reopen,
retaining **67 chains / 268 images**, including the blimp's four unbound source images.
Independent PNG decoding finds exact agreement for **168,215 logical RGBA pixels**
between bound GLB and packed Blender images; reopened image buffers differ by at most
0.0000000743304982 in normalized float values. All 16 native-aware Peach actions retain
their payloads and portable-fidelity labels.

Both source and deployed-GUI browser runs load eight actual exports and capture eight
visible views each with zero JavaScript/WebGL errors. A separate GPU oracle passes
**six cases / 22 readbacks** against each asset set:
deliberately different lower-level art, independent chains sharing a base image,
non-square and single-level images, fractional alpha/RGB, mixed wrapping/UV transforms,
explicit LOD and automatic minification, and clamping at a truncated final level.
These prove image retention and the WebGL sampling projection, not game-identical
lighting or native GE mip arithmetic. CLI/test and Windows GUI builds pass; deployed
viewer modules, HTML and Blender importer match their source SHA-256 hashes. The final default non-GBA
run, with Blender available, passes **4,774** tests, with **1,127 explicit cases not run
and ten skips**, zero failures. Artifacts are retained under
`TestOutput/psp-authored-mips-1788626940000`.

The completed snapshots below predate authored-mip retention.

The mixed-axis follow-up passes **159/159 focused GE tests**, with no skips,
including a new real Blender 5.1.1 test covering **86** constant-UV cards on
black and grey EXR backgrounds. Its independent four-texel oracle checks both
wrap orientations, negative UVs, exact integer seams and either side, clamp
corners, 4×4/1×4/4×1 images, separate RGB and alpha coverage, MASK boundaries,
and unchanged equal-axis/untextured controls. All four taps share the same
unchanged packed image. This does not test native mip selection or minification.
The test's scene, pixels and node/image report are retained in
`TestOutput/psp-ge-blend-sampler-86f854d9b7e94f09ac7cb6133f883e38`.

Both real mixed-wrap witnesses export to GLB and Blender: **158 triangles**,
zero Khronos errors/warnings/infos, and successful Blender reopen/renders.
The prior and current shader were both rendered with identical framing; the
U-repeat tape now repeats its authored label across the strip instead of only
the central interval. Both before/after pairs were visually reviewed. This is
a source-UV repetition check, not a reference-game rendering claim. Artifacts,
source paths, importer hashes and corpus scope are retained under
`TestOutput/psp-ge-sampler-1788607137458`.
GUI and CLI builds pass. The default non-GBA regression run passes **4,690**,
with 1,149 skipped/not-run cases and zero failures.

The Blender-alpha follow-up passes **156/156 focused GE tests**, with no skips,
including the full raw-state gates and actual Blender 5.1.1 renders. Its two
source-kind cases each cover 30 synthetic cards on both black and grey linear
EXR backgrounds: OPAQUE zero/partial alpha, constant blended images, all three
alpha factors, RGB modulation, MASK below/equal/above boundaries, and supported
or deliberately unsupported combined tests. The initial pixel run exposed
Blender's implicit OPAQUE RGB premultiplication; the final run verifies the
independent-channel correction. The default non-GBA suite passes **4,688**, with
1,148 skipped/not-run cases and zero failures. GUI and CLI builds succeed.

Five fresh native assets (Remix pedestrian shadow, TR1B fade card, cannon fuse,
airplane card, and P8 mission letter) export to both GLB and `.blend`:
**58 triangles / 9 materials / 7 GLB images**, zero Khronos errors/warnings/infos.
All five Blender files reopen and render, and all five previews were reviewed.
Their raw alpha ranges, shader wiring, cutoff, packed-channel interpretation and
projection flags are retained beside the exports. These are portable-material
checks, not reference-game screenshots. Reports and metrics are in
`TestOutput/psp-ge-alpha-1788605621132`; the synthetic EXR/node reports are in
`TestOutput/psp-ge-blend-alpha-XbxScene-251e9523f6cc4035be48a14b380b2d1f` and
`TestOutput/psp-ge-blend-alpha-Generic-f82c2963d1d54ffdb7a677f9f2488517`.

The culling/lighting-state follow-up passes **722 targeted tests**, including
the two full raw-state corpus gates and a real Blender 5.1 culling/winding round
trip, with zero failures or skips. The default non-GBA run passes **4,679**,
with 1,146 skipped/not-run cases. GUI and CLI builds succeed.
After adjusting only the new test's evidence directory, the final focused GE
rerun passes **145/145** with no skips. The retained real Blender round-trip
report and `.blend` are in
`TestOutput/psp-ge-blend-culling-a7a1bcac70db4b0cbfea1603b60fbf65`.

Fresh truck, crystal-ball GEOM/MDL, arrow, blimp, animated Voltraman and both P8
garage revisions produce **15 GLBs / 13,520 triangles / 168 clips / 80 images**.
All pass Khronos with zero errors/warnings; the 117 information messages are
unused resources/UVs in explicitly unprojected materials. Twenty software views
complete; four representative front-left views were reviewed. They verify
geometry/visibility, not complete appearance: the standalone truck retains its
raw asset pose and the crystal's environment/effect layers remain approximations.
Reports, metrics and views are in `TestOutput/psp-ge-culling-1788604315380`.

The preceding native-texture increment's final targeted suite passed 681 tests
with zero failures and one optional
Blender skip; the default non-GBA suite passed 4,642 with 1,143 skipped/not-run
cases. The targeted run includes the complete native texture and existing PSP
level, rig, and supported CUT-composition gates. GUI and CLI builds succeed.

Fresh AU5, face-test, Voltraman, Peach, arrow, blimp, and both P8 revisions'
garage/banner/wrapped-model exports yield 43 GLBs, 58,108 triangles, 477 clips,
250 images, 485 texture/sampler objects, and 510 materials. All pass Khronos
validation without errors or warnings. Thirty software renders succeed; six
representative views were visually checked for mapped art and geometry. Native
appearance limitations above remain open. GLB result counters now reflect actual
emitted objects rather than unused intermediate resources.

Generated reports, metrics, GLBs, and renders are retained under
`TestOutput/psp-ge-materials-1788601689492`. The temporary independent pixel probe
was retired after its state/pixel cases became permanent tests; its JSON report
is retained. The separate material-command census remains useful for the open
appearance work.

## Evidence and implementation

- [Native GE model parser](../../src/NeversoftMultitool/Core/Formats/Mesh/Psp/PspGeMeshFile.cs)
  and [draw-state/resource resolver](../../src/NeversoftMultitool/Core/Formats/Mesh/Psp/PspGeMeshMaterials.cs).
- [Authored mip descriptors](../../src/NeversoftMultitool/Core/Formats/Mesh/Psp/PspGeMeshTexture.cs),
  [GLB data contract](../../src/NeversoftMultitool/Core/Formats/Mesh/Conversion/PspGeMipChainExport.cs),
  and [native-aware browser consumer](../../src/NeversoftMultitool/Assets/psp-authored-mips.js).
- [Native-aware browser alpha consumer](../../src/NeversoftMultitool/Assets/psp-ge-alpha.js),
  [material/lifecycle tests](../../tests/NeversoftMultitool.Tests/Core/Rendering/PspGeAlphaViewerTests.cs),
  and [three-build source/export witnesses](../../tests/NeversoftMultitool.Tests/Core/Formats/Mesh/Conversion/PspGeAlphaProjectionContractTests.cs).
- [Native-aware browser RGB-blend consumer](../../src/NeversoftMultitool/Assets/psp-ge-blend.js),
  [material/lifecycle/shader contracts](../../tests/NeversoftMultitool.Tests/Core/Rendering/PspGeBlendViewerTests.cs),
  and [independent raw-state census and source/export witnesses](../../tests/NeversoftMultitool.Tests/Core/Formats/Mesh/Conversion/PspGeBlendProjectionContractTests.cs).
- [Pixel, state, malformed-input and corpus tests](../../tests/NeversoftMultitool.Tests/Core/Formats/Mesh/Psp/PspGeMeshTextureTests.cs).
- [Three-build executable pins](../../tests/NeversoftMultitool.Tests/Core/Formats/Mesh/Psp/PspGeTextureRuntimeTests.cs).
- [Portable material and export-accounting tests](../../tests/NeversoftMultitool.Tests/Core/Formats/Mesh/Conversion/PspGeMaterialMetadataTests.cs).
- [Front-face list/strip, skin, real-asset and corpus gates](../../tests/NeversoftMultitool.Tests/Core/Formats/Mesh/Conversion/PspGeCullWindingTests.cs).
- [Lighting state and corpus boundary](../../tests/NeversoftMultitool.Tests/Core/Formats/Mesh/Psp/PspGeLightingStateTests.cs)
  and [Remix runtime instructions](../../tests/NeversoftMultitool.Tests/Core/Formats/Mesh/Psp/PspGeLightingRuntimeTests.cs).
- [Headless Blender culling round trip](../../tests/NeversoftMultitool.Tests/Core/Formats/Mesh/Conversion/PspGeBlendCullingTests.cs).
- [Headless Blender alpha node/pixel regression](../../tests/NeversoftMultitool.Tests/Core/Formats/Mesh/Conversion/PspGeBlendAlphaTests.cs)
  and [always-on shader routing contracts](../../tests/NeversoftMultitool.Tests/Core/Formats/Mesh/Conversion/PspGeBlendShaderContractTests.cs).
- [Mixed-axis Blender node/pixel regression](../../tests/NeversoftMultitool.Tests/Core/Formats/Mesh/Conversion/PspGeBlendSamplerTests.cs).
