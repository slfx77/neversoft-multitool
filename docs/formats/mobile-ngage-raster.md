# N-Gage raster rules

Read without running it (December 8, 2026) from `system/apps/tonyhawk/tonyhawk.exe` of the 2003-10-1 final. The
gzip member inflates to the LXCE image `aaff134e…4746e`. Addresses are virtual addresses in that image. Code is at
`0x401000`, data at `0x4D4000` and bss at `0x4DE000`.

## Summary

The port runs the PS1 M3d renderer, translated to ARM, on an emulated GTE. The GTE registers are in memory at
`0x63BFA4` (data) and `0x63C024` (control). The renderer builds ordinary PS1 GPU packets into an ordering table.
A software PS1-GPU emulator then draws that table into the display bitmap: 176 × 208 pixels, 12-bit `0x0RGB`.
There is no depth buffer, no perspective correction, no texture filtering and no dithering.

## Frame and ordering table

- Frame buffer: 176 × 208, row stride `0x160`. It is the display bitmap (`0x49B27C`, re-read each frame at
  `0x48FBD4`). Texture pages follow it at `+0x11E00` (`0x4C0B08`). A pixel is `R4 << 8 | G4 << 4 | B4`.
- Ordering table:
  - `players << 12 | 2` entries (`0x42C7F0`).
  - Cleared reverse-linked (`0x42FD00`).
  - Drawn from the last entry toward entry 0 (`0x42C954` → `0x42EF08`).
  - A new packet goes first in its slot.
- Face slot (`0x4080F4`):
  - `maxZ` is the largest corner Z (`0x408684`–`0x408700`).
  - Face flags `0x2000`/`0x4000` add one of two per-item biases.
  - Below 0 the face goes to slot 0; at `0x4000` and above to slot `0xFFF`; otherwise to slot `maxZ >> 2`.
- Back faces (`0x408504`–`0x408574`):
  - A triangle is drawn when NCLIP > 0. A quad is drawn when either half is.
  - A mirror flag negates the test.
  - Face bit `0x200` is not tested there.
- The GPU emulator itself never culls.

## Packet dispatch

`0x42EF08` dispatches on the top three bits of each word (table `0x4D43E0`):

- polygons `0x490D10`;
- rectangles `0x491130`;
- lines `0x42E8B0`;
- fill `0x42E678`;
- environment `0x42EDC4`. E1 is the draw mode and E2 the texture window. E3/E4 set the drawing area, E5 the offset.
  E6 is ignored, and so is E1's dither bit.

A polygon's mode index is:

- `depth + 1` when textured (4-bit 1, 8-bit 2, 15-bit 3);
- `8` when untextured and opaque;
- `+ 0x10 + 0x10·ABR` when semi-transparent;
- `| 4` when gouraud (unless raw).

Mode indices `0x17`, `0x23`, `0x27`, `0x36` and `0x37` point to an empty routine, so those primitives draw nothing.

## Two rasterizers

**Fast path** (`0x490F90`): opaque 4-bit or 8-bit textured, flat, gouraud or raw (`0x497688`, `0x4974E0`).

- The polygon is oriented, not culled.
- It is clipped to the drawing area as a polygon (`0x4269B8`).
- It is drawn as one convex polygon by scanline edge walking (`0x4970F8`):
  - A quad is not split. Its UV and intensity follow the ring `v1, v0, v2, v3` along the left and right edges.
    They are then interpolated across each span.
  - Spans are queued and drawn by `0x49A5F0`.

**Generic path** (`0x490710`): everything else.

- A quad is split into `(v1, v0, v2)` and `(v1, v2, v3)`, the PS1 0-1-2 / 1-2-3 pair.
- Each triangle has constant plane gradients.
- Each span is scissored to the drawing area.

Both paths:

- Edges start at `x << 20 | 0x7F000`. Pixels run from `xl >> 20` inclusive to `xr >> 20` exclusive. Rows run from
  the top y inclusive to the bottom y exclusive.
- Slopes use the reciprocal table `0x100000 / n` (`0x4905D8`).
- UVs are affine and sampled nearest.
- The texel address is `((v >> 13) & vmask) + ((u >> 21) & umask)`, in 32 KB page blocks with 128-byte rows. Nibble
  order is the PS1's.

## Shading

Only the packet's red byte is used for a textured face, as a grey intensity `I`. The main face routine also clears G
and B of corner 0 (`0x408094`), so an untextured face from it draws `(R, 0, 0)`.

Texels pass through 64 shade tables built at start (`0x49052C`):

```text
f(c5, k) = min(15, ((8k + 7) * (8c5 + 7)) >> 12)
pixel    = f(R5,k) << 8 | f(G5,k) << 4 | f(B5,k)      (CLUT colour, STP stripped)
```

- Fast path: `k = Gamma[I >> 3]`. `Gamma` is row 3 of the table at `0x4DC3CC`, selected by `0x4DC3C8`. That value is
  set to 3 at game start (`0x44F064`); the stored value is 8. Row 3 reads
  `00 06 0A 0D 10 13 15 18 1A 1C 1E 20 22 24 25 27 29 2A 2C 2E 2F 31 32 34 35 37 38 39 3B 3C 3E 3F`, so intensity 128
  gives `k = 41`.
- Generic path: `k = I >> 2`, with no gamma.
- Raw textures use `I = 128`.
- Untextured colours are `c8 >> 4` per channel.

Depth cue:

- Per face, `IR0 = (maxZ − near) << shift`, or 0 when `maxZ ≤ near` (`0x408704`).
- Colours then move toward the far colour: `c + IR0·(FC − 16c) >> 16`.
- `near` and `shift` come from `0x45A81C`:
  - default `(6000, 2048)`;
  - TRG `0x68` SetFoggingParams.
- The far colour is read from `0x65A78C`–`0x65A790`. Their writer was not found.

## Transparency

Semi-transparent faces always take the generic path. The STP bit is ignored: every non-key texel blends. With `F` the
shaded front and `B` the frame buffer, both 12-bit:

| ABR | Result |
| --- | --- |
| 0 | `((F & 0xEEF) + (B & 0xEEF)) >> 1` |
| 1 | `s = (F & 0xEEF) + (B & 0xEEF)`; `c = s & 0x1110`; `((c − (c >> 4)) \| s) & 0xFFF` |
| 2 | `s = (B \| 0x1110) − (F & 0xEEF)`; `c = (s & 0x1110) ^ 0x1110`; `s & ~(c − (c >> 4)) & 0xFFF` |
| 3 | front shaded with `k = I >> 4`, then a saturating 4-bit add per channel |

The colour key differs by path:

- Generic path: CLUT colour `0x0000` is skipped (`0x491574`).
- Fast path: only the first CLUT index whose colour is `0x0000` is skipped (`0x471CC4`, `0x471D90`).

## Sprites, sky and surface effects

- GPU rectangles (`0x491130`) draw one texel per pixel through the generic spans, with the red intensity.
- The background-layer path exists, but the supplied TRGs register no layer.
- The backdrop clear truncates to 4 bits per channel (`0x42E678`).
- Colour pulses (`0x45464C`) use the PS1 arithmetic. UV wibbles are at `0x454168`.
- Both run on a tick counter (`0x4DD2B4`). The ticks are elapsed time divided by 20 units of a 64-bit timer shifted
  right by 10 (`0x490290`, `0x4A99A0`). That is about 48.8 Hz if the timer counts microseconds.

## Differences from the PS1 engine

Same as PS1:

- data and packets;
- texture addressing;
- affine nearest sampling;
- ordering-table order;
- no GPU cull;
- the generic quad split;
- pulse arithmetic.

N-Gage only:

- 176 × 208, 12-bit output, no dither;
- red-only intensity;
- shade tables with gamma row 3 in the fast path and linear `k` in the generic path;
- opaque 4/8-bit quads interpolated as polygons;
- one key index per CLUT in the fast path;
- STP ignored;
- 12-bit blend arithmetic;
- the five mode indices that draw nothing;
- item tint by CLUT row offset (`0x405730`).

## Not established

- the far colour's source;
- double-sided faces;
- the vertex clip flags;
- large-face subdivision (`0x407670`) and near clipping (`0x407BD8`);
- the depth used by the alternative corner path at `0x4085C0`;
- what TRG `0xC8` SetFadeColor does to distant faces (`0x40873C`);
- the timer import;
- the untextured semi-transparent spans.

## The NMT route

One picture of a registered N-Gage level region (a browser tile, a PNG) draws through its own route,
`NgageLevelSceneRoute`, not the PS1 packet route. It takes the scene the PS1 v4 adapter admits and draws the opaque
faces with the arithmetic above:

- the packet's R alone for a textured face, and `(R, 0, 0)` for a flat untextured face (corner v0's G and B cleared);
- `k = Gamma[I >> 3]` with the accumulator biases (`0xFF000` intensity, `0x7F000` or flat `0x5F000` texel
  coordinates), then the shade tables;
- untextured channels `c8 >> 4`, or the `0xF0000`-biased accumulator for gouraud faces;
- 4-bit channels shown as `c4 << 4`, the port's BMP writer's rule (`0x490010`), without dither;
- an opaque textured quad interpolated along its ring `v1, v0, v2, v3` as one polygon, and an untextured quad as
  the generic path's triangle pair;
- the fast path's colour key, where the port's palette loader cannot change it (below);
- the whole-face NCLIP test for every face.

The pixel stage reads one record per triangle (`NgageLevelFaces`) by primitive id and projects the face's corners
itself. `NgageRasterArithmetic` is the same arithmetic on the CPU, and the Core tests check it.

### Colour key

Every opaque textured level face takes the fast path:

- The main face routine (`0x4080F4`) writes PS1 polygon packets. The page word carries the texture's page and depth,
  and the blend rate from the face flags (`0x4089F0`).
- The polygon command forms the mode from the packet (`0x490D10`): `depth + 1`, plus `0x10` and more when
  semi-transparent, and `| 4` for gouraud.
- `0x490F90`–`0x490FCC` sends modes 1 and 2 (4-bit and 8-bit, opaque, with or without the 4) to `0x497688` and
  `0x4974E0`.

The route checks that each texture is a 4-bit or 8-bit CLUT record in its library. The texture loader was not read,
but a page's depth must match its texels for the port to read them, so a 16-entry CLUT record is a 4-bit page and a
256-entry one an 8-bit page.

The fast path keys only the first CLUT index whose colour is `0x0000` (`0x471CC4`, `0x471D90`). A later `0x0000` entry
draws black, and the shade tables strip bit 15. The PSX library marks its key as `0x7C1F`; the port's palette loader,
which turns that into the GPU's `0x0000`, was not read. Its key can only work if it writes the first `0x7C1F` entry
as `0x0000`. The route relies on that and on nothing else the loader does.

`NgageClutKeys` reads each bound texture's CLUT and texel indices again, from the library the decoder used
(`PsxTextureOriginTable`). It judges the whole texture, not each face's texels.

- **Drawn:** the texels use no key or black entry. Or they use only the CLUT's first key entry, stored as exactly
  `0x7C1F`, and black entries after it. A later black entry is black on the port whichever way the loader writes it:
  as `0x0000` it is a second key, which draws black, and with bit 15 it shades to 0. NMT's decoder makes that key
  transparent and draws black opaque, so both draw the same texels.
- **Left out, with their count in the Not drawn list:**
  - texels that use a later key entry, which the loader may write as `0x0000` (black) or leave as a colour;
  - a key or black texel with a black entry before the first key, or with no key at all, which depends on whether
    the loader sets bit 15 on raw black;
  - a first key stored with bit 15 (`0xFC1F`);
  - a texture whose CLUT and texels could not be read again.

The decoder's rule, every `0x7C1F` transparent, is never used for those faces. No level face reaches the generic
path's key (`0x491574`) in this batch, because semi-transparent faces are left out.

The census test (`NgageLevelFacesCorpusTests`) counts, per region:

- the bound CLUTs with more than one key entry;
- the bound CLUTs with a black entry;
- the faces left out for each reason above.

### Samples and viewers

The browser tiles and PNGs go through `NativeSceneCapture`, which asks for four samples, as the viewer does. Every
route gets that count, the PS1 packet route included. The N-Gage route uses the host's count exactly as
`PsxV6StaticSceneRoute` does, with one sample for inspection. Inside a face every sample gets the pixel-centre value.
Edge pixels are resolve averages, so they can fall outside the 12-bit palette. They change only if the host's choice
changes for both routes.

The interactive Levels and Models viewer keeps its PS1 presentation in this batch, and the Not drawn list says so.

Whether a row is a registered region is read from its trigger script once, the first time a picture of the row is
prepared. The answer stays in memory for as long as the row's source does.

### Left out

The route leaves out, by name in the picture's Not drawn list:

- semi-transparent faces (their 12-bit blends);
- fog;
- the ordering table (depth decides);
- subdivision and the near clip: a face reaching past the view's near plane is left out whole;
- double-sided faces' own rule (they are culled like every face);
- the textured faces whose colour key depends on the unread palette loader (above);
- the far-face fade, the `0x4085C0` corner path, item tints and the white flash, and the mesh LOD chain;
- running pulses and wibbles, which wait for the timer.

When the route cannot take a level, the PS1 route draws it and says so.
