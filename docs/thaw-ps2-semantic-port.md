# THAW PS2 Semantic Port

The mesh CLI also accepts physical WAD, PRE, PKR and PAK files containing
THAW PS2 worldzone PAKs. For example, use `mesh DATAP.WAD -o worldzones`
to export directly from the disc archive with the original sibling textures.

## Status

**Updated 2026-07-18: the replay layer this document planned has SHIPPED as the
production path.** `ThawPs2SkinFile.Parse` now routes through the replay engine
(`ThawPs2ReplayEngine.cs`, formerly `ThawPs2Replay.cs`) and extracts meshes from
replayed kicks (`ThawReplayKickExtractor` / `ThawReplayKickMeshBuilder`) rather than
the bespoke heuristic VIF walk. The milestone plan and seam descriptions below are
kept as design context; the "planned" seams (`GsVertexEvent`, replay-driven
extraction) now exist under `Core/Formats/Mesh/Ps2Scene/Replay/`.

## z_sm Worldzone Audit (2026-05-08)

This section audits the current THAW PS2 worldzone path against Santa Monica
`z_sm`. It is intentionally separate from the THAW skin replay plan below: the
worldzone converter already uses the `Ps2GeomFile` / `Ps2GeomVifVertexDecoder`
path, while skin replay is still being replaced.

Audit command:

```powershell
dotnet run --framework net10.0 --project src\NeversoftMultitool\NeversoftMultitool.csproj -- mesh "Sample\Builds\Tony Hawk's American Wasteland (2005-8-22, PS2 - Final)\DATAP\worlds\worldzones\z_sm\z_sm.pak.ps2" --worldzone-time-of-day all --scale 0.01 --format blend --blender-helper "C:\Program Files\Blender Foundation\Blender 5.1\blender.exe" -o TestOutput\audit_z_sm_blend -v
```

THAW worldzones now always flow through the `MeshModelParser` / `ModelDocument`
pipeline. The old `--worldzone-debug-textures` and
`--worldzone-debug-leaf-colors` flags are intentionally rejected so they cannot
select the legacy worldzone exporter.

### File Coverage

Input `z_sm.pak.ps2` is 8,101,680 bytes. Its extracted entry payloads total
7,378,029 bytes; the remaining bytes are PAK container overhead.

| Region | Bytes | % of PAK | Current coverage |
| --- | ---: | ---: | --- |
| `.mdl` entries | 2,920,544 | 36.05% | Converter opens all 5 MDLs; 2 convert, 3 skip. |
| converted MDL entries | 2,912,656 | 35.95% | `00009C40.mdl` + `003A0780.mdl`, 55,230 `.blend` triangles. `003A0780.mdl` is logically extended by 2,704 bytes from the following COL prefix before parse. |
| `.tex` + `.stex` dictionaries | 3,192,144 | 39.40% | Texture catalog decodes them, plus sibling zone texture dictionaries. |
| `.pfx` (`A7DEA591`) node-name prefix indices | 55,020 | 0.68% | Look up named nodes in companion QB arrays. The original Santa Monica PS2 tables use both the world and sound node arrays. |
| `.col` collision | 690,446 | 8.52% | Collision itself is not part of this render/export path. The first `0xAB0` bytes of `00665640.col` are a level-MDL preamble overlap/continuation; the converter consumes the new `0xA90` bytes from that prefix for `003A0780.mdl`. |
| `.91E1028D` placement/unknown blobs | 222,544 | 2.75% | Not consumed for the level shell export. |
| `.ska` + `.ske` animation/skeleton | 263,192 | 3.25% | Not consumed for static worldzone shell export. |
| `.img`, `.shd`, misc unknown | 34,139 | 0.42% | Mostly outside the current worldzone geometry path. |

Worldzone ModelDocument conversion result for `z_sm.pak.ps2`:

| Item | Result |
| --- | ---: |
| MDLs in PAK | 5 |
| MDLs converted | 2 |
| MDLs skipped | 3 (`0004B780`, `0004CAA0`, `0009B5A0`) |
| converted placements | 2 |
| triangles written | 55,230 |
| ModelDocument materials | 762 |
| ModelDocument textures | 584 |
| `.blend` mesh objects | 3,027 |
| `.blend` images | 764 |
| billboard-pattern chunks | 150 parsed, suppressed in static `.blend` |

Skipped MDL details:

| MDL | Size | Standalone result | Why the worldzone export skips it |
| --- | ---: | --- | --- |
| `0004B780.mdl` | 2,192 | 0 triangles | Has a VIF/GIF setup-looking stream at `0x70C` and a `CDCDCDCD` sentinel at `0x6D4`, but no `MSCAL` / position-bearing mesh batch is decoded. |
| `0004CAA0.mdl` | 5,584 | 80 triangles | Contains small local-space object geometry, not positioned world shell geometry. Its valid DMA/VIF chunks are at `0x760` and `0x10A0`; decoded bounds are centered near origin, so the worldzone filter drops it as `IsLocalSpace`. |
| `0009B5A0.mdl` | 112 | unsupported / file too small | No VIF start and no preamble; the bytes are a tiny packed 16-bit sequence/list, not a renderable MDL under the current parser. |

The main level MDL is `003A0780.mdl`. Its PAK table size is 2,903,776 bytes,
but the render preamble continues into the following `00665640.col` entry. The
logical render slice is therefore 2,906,480 bytes after adding the 2,704-byte
continuation. The level-MDL byte audit, using the same leaf flag and `K`
derivation as production code, shows:

| `003A0780.mdl` measurement | Value |
| --- | ---: |
| derived data base `K` | `0xA70` |
| PAK-table MDL size | 2,903,776 bytes |
| logical render-slice size | 2,906,480 bytes |
| preamble records | 4,016 |
| leaf records | 2,876 |
| valid leaf VIF chunks | 2,876 / 2,876 |
| leaf chunk byte union | 2,566,864 bytes |
| VIF payload byte union | 2,543,856 bytes |
| preamble + leaf chunk byte union | 2,888,144 bytes |
| preamble + leaf chunk coverage | 99.37% of the logical render slice |
| static VIF inventory | 3,058 position-bearing batches, 3,208 MSCALs |
| billboard-pattern chunks | 150 parsed, suppressed in static `.blend` |

The remaining 0.63% of the logical main MDL is 18,336 bytes that are not
converted from the authoritative preamble leaf list. These bytes are metadata or
small control gaps, not missed drawable VIF payload:

| Range / category | Bytes | What it appears to contain |
| --- | ---: | --- |
| `0x000000..0x000A70` | 2,672 | Pre-data-section header/setup bytes. No valid leaf DMA prologue was found here. |
| `0x000A70..0x0036B0` | 11,328 | Data-section root/skeleton metadata before the first referenced leaf chunk. Starts with root offset `0x002767D0`. |
| inter-leaf gaps | 4,288 | 28 small gaps between referenced leaf chunks. They look like count/offset control tables, not VIF vertex payloads. |
| `0x277240..0x277270` | 48 | Root-node prefix immediately before the preamble table. |

The earlier audit flagged `0x272C10..0x277240` as an unreferenced VIF chunk run:
33 valid DMA/VIF chunk-shaped records immediately before the root node, with 28
position/UV/color-bearing chunks. Investigation showed those chunks are not
orphaned. The following `00665640.col` entry starts with a preamble
overlap/continuation, and its records at COL offsets `0x10..0xA10` have
`Field40` values pointing back to `0x272C10..0x277150` inside `003A0780.mdl`.
One more continuation record is a non-leaf/terminator. The PAK table MDL end is
`0x00665660`, the COL entry starts at `0x00665640`, and actual collision-looking
data begins at COL `+0xAB0`.

After stitching that continuation, the converter exports the 33 additional
leaves. They add 308 triangles and 33 material rows: 28 NightOverlay glow rows
and 5 Base rows using glow texture `0x16D82D6A`. The glow/light-flare TEX0 states
are `0x2016B345DD30ABE0` for texture `0xC8E4B7A9` and
`0x2006B3859930ABC0` for texture `0x16D82D6A`.

For object MDLs like `00009C40.mdl`, the level-leaf audit only accounts for
2,752 / 8,880 bytes because that file uses the object-MDL scanner path; it still
converts to 106 triangles.

`z_sm_net.pak.ps2` is the network-play variant and is out of scope for this
non-net audit. The only relevant interaction is that the current texture catalog
scans sibling zone texture dictionaries; the `z_sm.pak.ps2` geometry export
uses the non-net texture entries before collapsing emitted rows into
ModelDocument materials.

### Material And Texture Coverage

The texture catalog decoded 590 unique textures from 5 zone texture entries:

- `z_sm.pak.ps2`: 728 catalog rows.
- `z_sm_net.pak.ps2`: 674 catalog rows.

For the `z_sm.pak.ps2` geometry export, all emitted mesh rows resolve against
`z_sm.pak.ps2` texture entries. The ModelDocument export collapses those into
762 Blender materials and 584 source texture records. The emitted rows cover
566 unique used texture checksums and no untextured material rows. Most
resolutions are exact material-group matches; destination-alpha synthesized
variants are still generated for C=Ad consumers.

Alpha classification for emitted `z_sm.pak.ps2` `.blend` objects:

| Alpha mode | Rows |
| --- | ---: |
| `OPAQUE` | 1,246 |
| `MASK` | 242 |
| `BLEND` | 1,539 |

Render-layer classification:

| Render layer | Rows |
| --- | ---: |
| `Base` | 2,873 |
| `NightOverlay` | 154 |

Callout leaves from the Blender comparison:

- `003A0780_world_leaf_01712` (powerline, texture `0xB8968FAE`) now remains
  `BLEND` / `BLENDED`; the Blender importer no longer promotes broad translucent
  surfaces to the dither/clip render path. The PC `z_sm` material using this
  texture (`0x36438118`) is a single-pass blended material, which supports the
  removal of the converter-side dither rewrite.
- `003A0780_world_leaf_00453` is one of the 150 Format-B billboard descriptors.
  These parse for audit counts but are suppressed from the PS2 static `.blend`
  until the runtime billboard transform/camera-facing path is modeled. The PC
  `z_sm` baseline also contains 150 billboard sectors/meshes, so suppression is
  a debugging quarantine, not proof that those effects are absent in-game.
- `003A0780_world_leaf_03005` is a broad standard source-alpha pass using the
  same exact-bbox texture as an earlier opaque sibling (`003A0780_world_leaf_03155`,
  texture `0x34623305`). The PC baseline uses `0x34623305` as one pass of a
  four-pass terrain material (`0xF1E1AD2C`, with `0xF2D86A26`, `0x19399741`,
  and `0xE6BE2F91`), so the PS2 standalone overlay is not semantically correct.
  Suppressing it makes the static export less misleading, but the real fix is
  multi-pass terrain/material reconstruction.

### PC Baseline

The PC build can now be used as an asset-level baseline for the non-net `z_sm`
worldzone. Its extracted large MDL entry starts with a small worldzone wrapper;
the normal THAW scene payload begins at `0xCC0`, where the material list
contains 951 rows and ends exactly at the `0xBABEFACE` sentinel at `0x44F10`.

Baseline command:

```powershell
dotnet run --framework net10.0 --project src\NeversoftMultitool\NeversoftMultitool.csproj -- mesh "Sample\Builds\Tony Hawk's American Wasteland (2006-3-1, PC - Final)\Installed\program files\Aspyr Media, Inc\THAW\Game\data\worlds\worldzones\Z_SM\z_sm.pak\007858E0.mdl" --tex "Sample\Builds\Tony Hawk's American Wasteland (2006-3-1, PC - Final)\Installed\program files\Aspyr Media, Inc\THAW\Game\data\worlds\worldzones\Z_SM\z_sm.pak\00319D60.tex" --scale 0.01 --format blend --blender-helper "C:\Program Files\Blender Foundation\Blender 5.1\blender.exe" -o TestOutput\audit_z_sm_pc_baseline_mesh_scaled_v2 -v
```

Current PC baseline result:

| Item | Result |
| --- | ---: |
| output | `TestOutput\audit_z_sm_pc_baseline_mesh_scaled_v2\007858E0.blend` |
| triangles | 48,455 |
| sectors | 1,126 |
| mesh primitives | 2,425 |
| materials in source scene | 951 |
| materials emitted to Blender | 923 |
| decoded PC textures | 577 |
| embedded images | 469 |
| billboard sectors/meshes | 150 |

PC material sanity after the 2026-05-10 baseline refresh:

| Check | Result |
| --- | ---: |
| Blender materials marked `Opaque` | 470 |
| Blender materials marked `Mask` | 289 |
| Blender materials marked `Blend` | 163 |
| Materials with at least one clamped texture axis | 326 |
| `WrapU=ClampToEdge` | 235 |
| `WrapV=ClampToEdge` | 323 |

The PC THAW material record stores per-pass texture addressing as packed
16-bit U/V fields where `0` is wrap and `1` is clamp. These are now parsed and
normalized before export. PC `.blend` import also trusts ModelDocument
`AlphaMode` instead of treating XBX/PC `sorted` or low `alphaCutoff` values as
proof of transparency, and it disables PS2-specific luminance-alpha synthesis
and vertex-alpha-driven transparency for `XbxScene` packages.

Every exported PC primitive has `POSITION`, `NORMAL`, `COLOR_0`, and
`TEXCOORD_0`. That makes the PC asset useful for verifying PS2 UVs, texture
checksums, material/pass intent, billboard placement, and reconstructed normals.
It is not a renderer-perfect baseline: PC and PS2 have different runtime
renderers, and PS2 GS behavior still needs capture-based validation.

### Current Semantic Mapping

| Semantic | Current parser/export behavior | Audit status |
| --- | --- | --- |
| Position | VIF `V4_16` / `V4_32`; position scale is `1/16`. Level MDLs use identity placement because raw vertices are already in the Y-up glTF convention. Object MDLs use placement resolution when bones/trailers exist. | Good for level shell coverage; still needs GS camera-space comparison for exact runtime transform parity. |
| UV | VIF `V2_16` / `V2_32`, plus THAW worldzone `V3_16` at VU address `0x007` where the first two components are S/T. UV scale is `1/4096`; export flips V because decoded PNGs are top-down. | Covered. `003A0780.mdl` static inventory sees 3,049 UV-bearing batches, including 107 `V3_16` UV batches. |
| Normals | VIF `V3_16`, normalized by `1/32767`. Missing normals use a flat per-triangle fallback during ModelDocument strip emission; `.blend` exports no longer smooth those fallback normals across strips. `GltfNormalSmoother` may still replace/merge normals in GLB output. | Sparse in z_sm: only 8 batches in the main MDL inventory carry normal-looking data. Final PS2 normals are therefore mostly reconstructed. The PC baseline has normals on every primitive and is the best current asset-level comparison target. |
| Tangents | No tangent stream is parsed and no tangent attribute is emitted. | Missing. Any tangent-space normal/specular comparison will fail until tangents are derived or replayed from a known source. |
| Vertex color / lighting | VIF `V4_8` and `V3_8` colors are parsed. PS2 color range is treated as `0..128`, then clamped to glTF `0..1`; missing color defaults to 128. Worldzone exports do not apply synthetic sun/normal lighting by default. | Covered as parsed vertex color, not as a full PS2 lighting model. `Ps2WorldzoneLighting` exists as an explicit opt-in option record only. |
| Blend mode | Per-batch GS context is scanned from VIF/GIF setup and inherited across leaves: `TEX0`, `TEX1`, `MIPTBP1/2`, `CLAMP`, `ALPHA_1`, `TEST_1`, `TEXA`, `FRAME_1`. glTF/Blender alpha modes approximate source-alpha, fixed-alpha, additive/subtractive, alpha-test mask, and destination-alpha cases. Blender import no longer rewrites broad `BLEND` materials to the dither/clip path. | Good approximation, not GS-exact. PC material passes can validate intent for many textures, but destination-alpha behavior still needs PS2 GS capture correlation. |
| Texture path | PS2 data does not provide a normal filesystem texture path. The exporter resolves `TEX0` plus material group through zone texture dictionaries/owner blobs and emits generated PNG names/checksums in debug output. | Strong for current z_sm export: 566 unique used checksums, zero untextured material rows. Exact runtime TEX0 parity still needs GS correlation. |
| Coordinate system | Level worldzone vertices are currently treated as already Y-up/glTF-friendly and are emitted with identity root placement. `CoordinateScale` is a scalar only. | Visually plausible in overview render; not yet proven against a GS-derived view/projection/camera path. |

### GS Capture Comparison

The durable implementation is the C# `gsdump` command:

```powershell
dotnet run --project src/NeversoftMultitool -- gsdump "<snaps>\Tony Hawk's American Wasteland [Collector's Edition]_SLUS-21295_20260507234210.gs" --json-only --dump-vertices
```

`GsDumpCommand` parses the PCSX2 dump container and GIF register stream and can
emit both audit reports and post-VU1 vertex CSVs. Its replay coverage is pinned
by the `GsDump` test suite; converter coupling remains a separate comparison step.

The replay reads DIMX, COLCLAMP and PABE from the captured state and later GIF
writes. It uses source alpha bit 7 to gate blending when PABE is enabled. The
RGB result applies signed dither before saturation or byte wrapping. Packet
and snapshot tests cover the 127/128 alpha boundary, signed overflow, and the
16-bit framebuffer's dither. [PCSX2 state format](https://github.com/PCSX2/pcsx2/blob/master/pcsx2/GS/GSState.cpp#L3346-L3363) · [Software pixel pipeline](https://github.com/PCSX2/pcsx2/blob/master/pcsx2/GS/Renderers/SW/GSDrawScanline.cpp#L1430-L1527)

The replay and both THAW WorldZone raster paths agree on the GS destination
alpha test (DATE). The stored alpha bit selects the 32-bit or 16-bit
fragments that may write color and depth. On 24-bit targets, enabling DATE
suppresses both writes for either DATM value. Destination-alpha blending
uses a factor of 128 for 24-bit targets and the stored bit as 0 or 128 for
16-bit targets. It uses the stored five-bit RGB fields with the low bits
zero-filled. TEXA still applies to texture samples.
[PCSX2 24-bit hardware test](https://github.com/PCSX2/pcsx2/blob/master/pcsx2/GS/Renderers/SW/GSRendererSW.cpp#L893-L903) · [Software pixel pipeline](https://github.com/PCSX2/pcsx2/blob/master/pcsx2/GS/Renderers/SW/GSDrawScanline.cpp#L1251-L1276)

The retail SLUS-21295 executable clears PABE in calls to the GIF A+D writer
at `0x1C35C8` and writes both COLCLAMP values along the same code path. The
Santa Monica main MDLs leave those registers to the game. A matching
multiplayer dump is still needed to resolve the effective state at the
concrete-shadow and window pixels.

Sampled historical captures from the user-supplied PCSX2 snaps directory:

| Capture | XYZ writes | Unique runtime TEX0 | Exact TEX0 overlap with `z_sm` export |
| --- | ---: | ---: | ---: |
| `20260507234210.gs` | 115,214 | 254 | 145 |
| `20260507234126.gs` | 112,779 | 243 | 142 |
| `20260507234026.gs` | 142,080 | 302 | 175 |
| `20260507233949.gs` | 86,632 | 177 | 92 |
| `20260507233934.gs` | 132,260 | 261 | 147 |

The preamble-continuation light/glow leaves match exact runtime texture states in
the captures. In the latest capture (`20260507234210.gs`), TEX0
`0x2016B345DD30ABE0` (`0xC8E4B7A9`) accounts for 5,902 XYZ writes and TEX0
`0x2006B3859930ABC0` (`0x16D82D6A`) accounts for 472 XYZ writes. Other sampled
captures also use those exact states, so the continuation data is active
in-game rendering data, not stale geometry.

The latest capture is almost entirely VU1 output: 10,573 Path1New transfer
packets, 23,019 GIF tags, and 115,214 XYZ writes. Runtime primitives are mostly
triangle strips (`108,726` XYZ writes), with sprites and triangle fans also
present. This confirms the in-game frame contains data outside a static
worldzone GLB comparison: HUD, skater, particles/effects, dynamic props,
camera/view state, and runtime GS state.

#### Recovering the May 7 gameplay cameras

These five nighttime captures match the offline Santa Monica park, `z_sm.pak.ps2`.
The camera fit pairs each unique source texture register and authored UV with its
world position and the corresponding post-VU screen position and reciprocal depth.
It uses the first field's triangle strips. Ambiguous UVs are discarded. Holding out
entire draw leaves tests the recovered camera on geometry outside the fit.

| Capture | Eye in game units | Target in game units | Held-out vertices within one GS pixel and 0.3% depth |
| --- | --- | --- | ---: |
| 23:39:34, planter | -10088.34,-64.34,13220.62 | -10557.43,-364.82,12390.16 | 530 / 547 |
| 23:39:49, pavement | -10678.22,-27.43,11998.54 | -9828.56,-552.33,11947.84 | 398 / 412 |
| 23:40:26, glass façade | -13711.15,493.18,13618.16 | -13108.56,437.92,12822.03 | 822 / 822 |
| 23:41:26, courtyard | -11220.39,470.24,13960.76 | -11059.06,-34.67,13112.80 | 477 / 481 |
| 23:42:10, courtyard | -11183.56,600.87,13954.39 | -11162.43,230.75,13025.65 | 373 / 379 |

Run the ordinary native preview from the retail park directory. Substitute a row's
eye and target to inspect another capture.

```powershell
NeversoftMultitool mesh-render z_sm.pak.ps2 --worldzone-time-of-day night --sky-background --camera-eye=-10088.34,-64.34,13220.62 --camera-target=-10557.43,-364.82,12390.16 --camera-fov=57.175 --camera-size=960x540 -o previews
```

The GS viewport spans 640 × 448 coordinates and the screenshots display at 16:9.
Use the original viewport dimensions, the recovered up direction, and the
projection aspect independently when comparing source pixels. For the planter:

```powershell
NeversoftMultitool mesh-render z_sm.pak.ps2 --worldzone-time-of-day night --sky-background --camera-eye=-10088.336457,-64.342395,13220.620246 --camera-target=-10557.425032,-364.822144,12390.157826 --camera-up=-0.169700,0.953485,-0.249136 --camera-fov=57.175449 --camera-aspect=1.7777778 --camera-size=640x448 -o previews
```

The command opens the park in its fresh-career state. For the 23:39:34 planter frame,
set the broken courthouse roof flags and the planter shadow's captured texture phase.
At 7.5 seconds, the shadow samples the captured offset of `(40, −23) / 4096`.

```text
--worldzone-state NODEFLAG_Z_SM_COURTHOUSEROOF_BEFORE=hidden --worldzone-state NODEFLAG_Z_SM_COURTHOUSEROOF_AFTER=visible --time 7.5
```

This pose uses the center of the original viewport. The resulting comparison
still needs exact projection, shading and coverage checks. These views expose differences in
planter shadows, sky brightness and visible scenery. The street markings, mud and
window shots in B13 use different cameras and the multiplayer package
`z_sm_net.pak.ps2`. Matching positions in these offline captures verifies geometry
and provides a lighting reference. Exact B13 pixel comparisons require a matching
multiplayer game frame.

For the multiplayer comparison, capture one original GS field and the matching
software-rendered PNG for each surface in the [B13 camera list](backlog/app-feedback-2026-08-17.md).
Use the retail PS2 multiplayer Santa Monica package. Record the variant, time of
day, game clock and GS viewport for each field. One field can cover the mud and
windows if both have interior pixels available for comparison. Recover the
original projection from the GS data before comparing pixels. The mud check
should follow leaf 1683 after grass leaf 2797 and read the alpha that grass wrote.

At GS pixels `(102,281)` and `(102,282)`, the native preview with this phase
follows the same five planter layers as the capture replay and ends within two
levels per RGB channel. The base layer (`003A11E0` leaf 1230) emits vertex alpha
0 in the capture. NMT fills the missing alpha from its three-byte VIF color
with 128. Later layers carry explicit four-byte colors. The EE manual leaves
the fourth lane of a three-component VIF unpack indeterminate, so the retail
draw path still needs tracing before changing that default. [EE User’s Manual, §6.3.5](https://studylib.net/doc/25813272/emotion-engine-user-s-manual)

## Locked Decisions

- Keep `Ps2SceneGltfWriter` as the first downstream consumer.
- Replace topology reconstruction upstream of glTF export, not export semantics first.
- Port only the needed PCSX2 behavior into repo-native C#.
- Do not embed PCSX2, shell out to PCSX2, or add native dependencies.
- Scope replay to the THAW PS2 skin path only:
  - VIF stepping and `vif_next_code` behavior
  - `STCYCL`, `BASE`, `OFFSET`, `ITOP`, `STMOD`, `STMASK`
  - `UNPACK` addressing, `FLG`, `USN`, and CL/WL write behavior
  - double-buffer state: `TOPS`, `TOP`, `DBF`
  - `MSCAL` and `MSCNT` save-and-flip behavior with `XTOP`-visible batch starts
  - the subset of VU1 output behavior needed to explain kicked strip data
  - `XGKICK` and GIF packet interpretation for vertex emission
  - GS queue semantics for strip reconstruction, specifically `XYZ` and `ADC`
- Explicitly exclude rasterization, texture sampling, full GS emulation, and unrelated
  PS2 scene formats.

## Internal Seams

The replay implementation is split into four internal seams. These are the units that
later milestones should expand instead of adding more parser heuristics.

- `VifReplayState`
  - Owns VIF register state and double-buffer state per command.
  - Tracks `CL`, `WL`, `BASE`, `OFFSET`, `TOPS`, `TOP`, `DBF`, `ITOP`, `STMOD`,
    and `STMASK`.
- `Vu1BatchSnapshot`
  - Captures replay-state facts at each `MSCAL` or `MSCNT` boundary.
  - Holds `XTOP`, pre/post `TOPS`, written-memory span, decoded parser tag, and the
    set of `UNPACK` commands that produced the batch.
- `GifKickPacket` and `GsVertexEvent`
  - `GifKickPacket` is the replay-side packet summary that already exists.
  - `GsVertexEvent` (implemented in `Replay/`) carries the ordered GS queue events,
    including `ADC/no-kick`, for deterministic strip emission.
- `ThawReplayKickExtractor` / `ThawReplayKickMeshBuilder` (planned here as `ThawReplayMeshExtractor`)
  - The shipped replacement for the `c2/c3`-driven topology reconstruction path.
  - Input is replayed kick and vertex events, not parser heuristics.
  - Output remains `Ps2Mesh` and `Ps2Vertex` so the existing writer stays in place.

## Corpus And Proving Set

The rollout and validation corpus is all THAW PS2 skins. The fixed proving set is:

- `skater_lasek`
- `skater_hawk`
- `acc_backpack01`
- `body_f_torso`
- `pro_vallely_head`
- `sec_jimbo_xen`

`skater_lasek` stays first because it exposes both missing faces and incorrect
connections.

## Current Heuristic Inventory

This is the replacement map for the current parser behavior.

| Current behavior | Classification | Replay outcome |
| --- | --- | --- |
| `FLUSH+DIRECT` setup detection | True format fact | Survives as format decoding |
| pre-first-`FLUSH` preamble batches | True format fact | Survives as format decoding |
| `NLOOP` output-window bounding | Inferred VU1 behavior | Disappears into replayed kick packets |
| setup-local slot buffers | Inferred VU1 behavior | Disappears into replayed VU1 state |
| constrained second-pair copies | Unsupported guess | Removed when replay emits real kick events |
| address-gap fallback splitting | Unsupported guess | Validation-only fallback during rollout, then removed from THAW path |
| oversized-triangle restart filter | Exporter workaround | Validation-only diagnostic after replay is complete |
| odd-slot parity tracking | GS strip fact | Survives, but becomes replay-derived instead of heuristic |

## Architecture

`ThawPs2SkinFile` should converge on a thin orchestration role:

1. Parse the THAW container and entry tables.
2. Find setup ranges, including the preamble range before the first setup boundary.
3. Hand VIF chains to the replay layer.
4. Convert replayed kick output into `Ps2Scene`.

The current writer stays unchanged except for metadata it already supports, such as
strip parity or restart markers sourced from replay.

Diagnostics stay available, but they remain separate from shipping parser code. The
Python simulator and scratch tools are truth-discovery inputs, not production
dependencies.

### Live WorldZone drawing

The exact input is `Ps2WorldzonePreparedScene.Draws`. A live route needs the
original interleaved draw order, per-draw float GIF depth tag and GS register
state. A pixel records its previous RGBA bytes and tested depth for destination
alpha, framebuffer masks and alpha-fail write modes. The existing WorldZone
rasterizer consumes the ordered input for PNGs and pixel traces.

Shared `3964042e` supports explicit source order for admitted rigid placements
through `NativeSceneDrawSchedule`. Its admission excludes billboards. The
existing `IDirect3D12NativeSceneDrawRoute` records individual draws after
Shared binds the current render targets. `NativeSceneDrawContext.Frame.ColorTarget`
can identify the final resolve target, so the route needs a frame-scoped
contract for its own ordered color and depth buffers.

NMT supplies original draw identity and state from `Ps2WorldzonePreparedScene`.
The host needs to let a route initialize its frame buffers before the first
draw and composite their completed result after the last. Color capture,
interactive presentation and inspection need to consume the same ordered
snapshot. The native picker currently reports an instance and triangle from
a two-by-two query; a WorldZone implementation also needs the preceding
fragment writes in that query to apply destination-alpha tests.

Direct3D 12 rasterizer-ordered views are a candidate for implementing the
prior-pixel updates in a shader. Query `ROVsSupported` on the selected adapter.
The renderer still needs to preserve source submission order, GS arithmetic
and depth conversion, and compare color and draw identity at the same pixels
as the original frame. [Microsoft’s D3D12 rasterizer-ordered views](https://learn.microsoft.com/en-us/windows/win32/direct3d12/rasterizer-order-views)

The 16 × 16 NMT test `TracePreservesRejectedSampleAndDestinationAlphaDependency`
checks the ordering contract before a retail frame comparison. At pixel `(8, 8)`,
the ordered draws leave packed RGBA `0x10505050` and display RGBA `0xFF505050`.
Moving the alpha-only framebuffer-mask write ahead of the preceding
destination-alpha test changes the packed result to `0x10808080`. The live
route needs to match the ordered result across the opaque and blended draws.

The Santa Monica network world supplies a retail regression at pixel
`(618, 552)`. The grass draw writes alpha `0x7B`. An intervening write
changes it to `0x7C`, which the mud draw consumes to produce packed RGBA
`0x80366767`. The CPU trace checks the draw order, RGBA writes, and tested
depth. The equivalent live draw path remains open.

The offline pier supplies a separate test for the reflection pass. In MDL
003A11E0, leaf 2299 uses VU1 slot 62 to generate texture coordinates from the
camera and original signed normals. Its GS packet also sets ALPHA_1 to 0x54,
so the blend reads the alpha already in the framebuffer. The live renderer
needs both rules on the same draw. The retail regression checks the register
and the resulting UVs from two camera bases. The multiplayer B13 window still
needs its matching original GS field.

The prepared scene also carries the source story choices, including the
authored default and the effective choice used for the same draw snapshot.
The capture command validates explicit story flags against those descriptors.

## Rollout

### Milestone 1

Trace-parity scaffolding for `skater_lasek`.

- Land replay-state types and `ReplayBatches(...)`.
- Verify VIF register transitions and `XTOP` snapshots against the Python reference.
- Do not switch the production parser.

Stop/go gate:

- replay-state trace parity first
- no production THAW parser regression

### Milestone 2

Replay-driven mesh extraction for the fixed proving set.

- Add ordered GS queue events.
- Add the replay-driven extractor (shipped as `ThawReplayKickExtractor`).
- Compare replay-driven strips against the current heuristic output and PC meshes.

Stop/go gate:

- batch-level replay parity
- visible topology improvement on the proving set

### Milestone 3

THAW-wide rollout across all skins.

- Switch THAW skin parsing from heuristic reconstruction to replay extraction.
- Keep THAW-wide zero-failure conversion and glTF validation as hard gates.

Stop/go gate:

- replay parity holds across the proving set
- THAW-wide conversion remains zero-failure
- glTF validation remains clean

### Milestone 4

Delete obsolete heuristic branches.

- Remove setup-local slot-buffer reconstruction.
- Remove constrained second-pair copy logic from the THAW shipping path.
- Keep only replay-backed metadata and validation diagnostics.

## Acceptance Checks

### Replay Parity

- VIF register transitions match the reference trace for proving files.
- `XTOP` snapshots match at every batch boundary on proving files.
- Kick-packet counts and `ADC/no-kick` placement match the replay reference.
- Double-buffer phase changes and batch boundaries are identical.

### Mesh Parity

- Compare exported non-degenerate triangle counts against PC companions.
- Keep unique unordered triangle-set comparison, but do not treat it as the only metric.
- Keep `skater_lasek` as the first visual review file.

### Regression Gates

- Existing THAW parser tests stay in place until replay fully replaces the heuristic path.
- THAW-wide zero-failure conversion remains required.
- glTF validation remains required.
- “Count matches but topology is still wrong” is detected by:
  - unique unordered triangle-set comparison
  - proving-set visual review
  - replay-event parity against the reference trace

## Implementation Notes

- The replay layer is intentionally additive until Milestone 3.
- The shipping parser should not depend on replay-only interpretations until replay
  parity is strong enough to replace the current topology reconstruction path.
- The Python simulator and scratch harnesses should be treated as reference or analysis
  tools only; the production target remains repo-native C#.
