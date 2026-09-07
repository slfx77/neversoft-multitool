# THPS3 immutable sprite catalog promotion

`GbcThps3SpriteCatalog` promotes the source/native results in
[THPS3-SPRITES.md](THPS3-SPRITES.md). The exact 1 MiB ROM is copied and gated by
SHA-256 `1320a14ccfcd0e36a578620ea943da13655f85ed2a99f31eb96bd43b7bde57ec`.
The catalog renders 3,389 source-bound frames in five numeric group contexts.
It retains three additional ROM frames with no proven artwork owner and the
runtime frame/palette pointers `D74B`/`D76B` as inspection metadata.

Each frame keeps its far-pointer record, exact source extent, four original
bounds bytes, ordered piece triples, raw or sparse artwork source and decoded
artwork hash. Group tables keep independently referenced end owners. The
compression-selector table has five bytes; adjacent code is not interpreted
as group 5/6 compression flags. All raw getters return copies, and `ReadSource`
accepts only a registered source record belonging to the catalog snapshot.

The default `RenderFrame(contextIndex, frameIndex, token)` uses the group's
authored palette and no flip. `RenderFrameTransformed` additionally accepts
native flip bits `00`, `20`, `40`, or `60` and an optional pair of explicit
numeric character/menu-level selectors. Both selectors must be present; the
135 source palette variants are permitted for source groups 0/1 only. This
operation does not assert that every chosen group/character pairing occurs
in gameplay. Every palette keeps its original three opaque RGB555 component
triples. Generated color-zero words are transparent placeholders and do not
claim ownership of native clear/fade values.

Native initializer `2:40CD..40D8` indexes `2:4000` with `D775`, then creates
the object with the selected group. Each player palette variant records this
`InitialPlayerGroupIndex` and its original one-byte source. The fifteen-byte
prefix for the known palette selectors is
`000000000101000000010000000000`: selectors 4, 5 and 9 initially use group 1;
the others initially use group 0. This source prefix does not establish a
global bound on `D775`. Later controller changes are separate: for example,
`2:5775` temporarily selects group 4 after preserving the earlier group.
Explicit transformed palette rendering remains possible in either source
player group, with its controlled source-domain scope stated above.

The isolated canvas uses signed source X offsets and native X/Y flip
transforms. Original source piece order controls overlap. Canvas origin and
object anchor remain explicit and can lie outside the image. Native display
routine `166B` reorders some multi-object batches; its reversal is not applied
to an isolated frame. Actor state, pending DMA, scanline quotas, live fades,
world position, controller scheduling and timeline stepping are outside this
catalog. The separately researched timeline routines `37A9`/`37BE` do not
change these boundaries.

## Independent fixtures and tests

Root's frozen `GoldenFiles/GbcThps3Sprites.json` is produced by
`thps3_sprites.py` directly from ROM. It contains all 3,389 source/art owners,
all four orientations for each frame, and frame 0 in both player groups with
all 135 palette variants: 13,826 rasters and 10,645,696 pixels. The source
renderer and native instruction/capture evidence remain separate from C#.

`generate_thps3_sprite_catalog_reference.py ROM --output
tests/NeversoftMultitool.Tests/GoldenFiles/GbcThps3SpriteSources.json` produces
the additional compact source fixture. It records group/table/evidence bytes
and hashes, palette triples and packed opaque colors, and two exact ordered
digests. Pointer digest records contain physical offset `u32le` plus the three
original pointer bytes: 3,393 records, 23,751 bytes, SHA-256
`42ca931e8e2dd895f710831c8ff8a7edee4ca597257bd27039562d7176ab95b1`.
Template digest records contain group `u8`, source frame `u16le`, four raw
bounds bytes, count `u8`, and ordered X/Y/palette triples. The 3,392 ROM
templates and 29,781 pieces produce 116,479 bytes, SHA-256
`287f8c8d2cde027970e6ade328f54aeba1af7ca15e866ce6a26f22a63c85e259`.
Runtime group 6 contributes its pointer only. Instruction entry windows are
identified as windows, not invented full routine extents.

Seven focused `GbcThps3SpriteCatalogTests` cover every independent raster,
anchor, artwork extent/hash, pointer, bounds byte, piece triple, group/player
palette, source table and instruction window. They also check immutable
copies, registered-source membership, identity gates, selector bounds,
cancellation, and the inspection-only groups. Build/test execution is
coordinated by the root agent; this promotion task does not run a build.
