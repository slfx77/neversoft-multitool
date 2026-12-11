# Proving Ground PS3 Tony torso vertex binding

Retail BLUS30071, August 31, 2007. The mesh declares UV0 at byte `04`. The two textured vertex programs take logical UV0–UV4 from RSX inputs `v[8]`–`v[12]`. The physical offsets feeding the other four inputs and the program pair selected for a particular torso draw remain unresolved. The file links Default P0 to pair 0 below. That link alone does not establish which pass the game submitted. [Existing shader findings](../game-compatibility.md#proving-ground-ps3-torso-shader)

## Mesh evidence

In `DATA/MODELS/SKATER_PRO/PRO_HAWK.SKIN.PS3`, the material at `0x1440` names `15AA8666` and its shader field at `0x14E0` names `E577E1E5`. The mesh record at `0x1F90` repeats the material at `+0x14`. Its eight declaration bytes are `01 55 05 FE 14 18 24 20`. The UV0 declaration at `+0x1E` gives `0x24 − 0x20 = 0x04` in the separate attribute stream. The companion `PRO_HAWK.SKIV.PS3` holds 627 rows at `0xBB00`, stride `0x18`, length `0x3AC8`. Its 1,334 big-endian index words at `0xF5C8` expand to 864 nondegenerate triangles using all 627 rows. [Retail fixture](../../tests/NeversoftMultitool.Tests/Core/Formats/Mesh/Conversion/ProvingGroundPs3SkinLayerTests.cs)

| Physical byte offset | First pair, raw half words | Comparison across all 627 rows |
| --- | --- | --- |
| `04 / 08 / 0C` | `31A1 389C` at each offset | The three pairs are byte-identical on every row. Only `04` has the UV0 declaration. |
| `10` | `A400 3BF8` | Differs from each of the other four on every row. |
| `14` | `3434 3836` | Differs from each of the other four on every row. |

Swapping any two of the first three lanes gives the same vertex values on every triangle. An image comparison cannot distinguish those permutations. Preserve the physical lane names until array-binding evidence identifies them.

## Shader selection and breakpoint

The uncompressed `DATA/FXFILES/MATERIALLIBRARY.BIN.PS3` contains five pairs for the template. Addresses below are file offsets to microcode. The signature is the first four fragment instruction bytes in file order.

| Pair | Vertex | Fragment | Fragment signature |
| ---: | ---: | ---: | --- |
| 0, Default P0 reference | `20D438` | `201158` | `117E4180` |
| 1 | `1C71F8` | `1C72C8` | `1E7E7E00` |
| 2 | `20D438` | `2023B8` | `90801700` |
| 3 | `20E858` | `203698` | `9E801700` |
| 4 | `20D438` | `2051E8` | `3E020101` |

The Default P0 references are at `0x3E6E0` and `0x3E6F0`. The textured vertex programs each reflect UV0–UV4 as resources `0x849`–`0x84D`. Their first five instructions read `v[9], v[8], v[11], v[10], v[12]`. Pairs 0, 2 and 4 share the entire vertex program.

For a future retail capture, break at **`NV4097_DRAW_INDEX_ARRAY` for the torso color pass**. Identify the strip by its index prefix `0000 0001 0002 0003 7FFF 0004 0005 0006 0007 7FFF` and its vertex data. At that draw, read the effective `NV4097_SET_VERTEX_DATA_ARRAY_OFFSET` and `NV4097_SET_VERTEX_DATA_ARRAY_FORMAT` state for slots 8–12, including writes made before the draw. For slots backed by the 24-byte stream, subtract its relocated row-zero address to recover the physical offsets. Record the bound fragment program from `NV4097_SET_SHADER_PROGRAM`; match its first instruction and corroborate with the instruction stream, allowing for patched immediate constants. Repeat per pass if the material is submitted more than once.

The local retail executable is an SCE container. The checked retail directory, NMT evidence directory and installed RPCS3 folder supplied no game ELF or saved RSX draw capture for this title. Static-only review, December 2. SHA-256 prefixes for reproduction are `070821e58c169992` (SKIN), `2dbb39941e228293` (SKIV), `6d02ba0548d35417` (MATL) and `3af42643b4edb560` (EBOOT).
