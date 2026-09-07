# Zodiac native image projection

This source audit closes the relationship between the native rail coordinates,
the level image origin and the baked scene artwork. The exporter is implemented
and its actual outputs have been compared with the independent reference.

The exact ARMZ image is 2,032,060 bytes with SHA-256
`d5dfa574470175fb48d18cba5a0239ee919498694a1321536185512739f34dc7`.
All offsets below address that decompressed image. No game code was executed.
`tools/research/mobile-native/inspect_zodiac_projection.py` reads the original
PRC and THSL members, saves bounded disassembly and performs the independent
census. It can reproduce both the image overlays and the compact test reference:

```powershell
python tools/research/mobile-native/inspect_zodiac_projection.py --render --golden-output output/mobile-zodiac-projection-staging/ZodiacProjection.json
```

## Projection and source origins

ARM `0x15330–0x15398` takes pointers to three signed integer coordinates and
replaces them with fixed image U, image V and depth. With signed 32-bit wrapping:

```text
sum = X + Y
half = (sum + (unsigned(sum) >> 31)) >> 1
U = originU + Y - X
V = originV + half - Z
D = -X - Y
imageX = U >> 8
imageY = V >> 8
```

The half operation truncates toward zero after the sum has wrapped. Pixel
conversion is an arithmetic shift, so negative fractional coordinates round
down. This distinction is tested separately from ordinary positive corpus data.
No portable 3D unit convention is inferred from these raw coordinates.

The level loader at `0x56D4–0x570C` reads the same level index used for the
native parent records. Its literal pool supplies definition base `0xF8C2C`
and stride `0x1624`; the final two words at definition offsets `+0x161C` and
`+0x1620` are passed to `0x5850`. That setter writes globals `0x18DC90` and
`0x18DCB4`, exactly the globals read by `0x15330`. The definitions' intermediate
bytes are retained in the source and have not been assigned speculative roles.

| Index | Member | Raw origin U,V | Native image size | Rails |
| --- | --- | --- | --- | --- |
| 0 | cal_coll | 577536, 256000 | 3840×2960 | 392 |
| 1 | alcatraz | 442112, 38912 | 3584×2224 | 216 |
| 2 | kona | 454400, 81920 | 3520×2336 | 248 |
| 3 | shipyard | 516096, 0 | 4096×2400 | 354 |
| 4 | zoo | 454656, 256000 | 4000×3200 | 361 |
| 5 | london | 655360, 255744 | 4800×3632 | 402 |
| 6 | zone | 663552, 255744 | 4096×3104 | 154 |
| 7 | skatshop | 40192, -25600 | 240×160 | 0 |
| 8 | cellblock | 368640, 256000 | 1664×1760 | 12 |

The eight gameplay images match their native parent dimensions exactly.
`skatshop.lvc` is a 480×960 atlas, whereas its parent describes a 240×160 image.
The audit preserves that mismatch and does not assign an overlay to the atlas.
Each scene binding is gated by its decoded SHA-256, as recorded by the
independent reference, in addition to the ARM gate.

All 2,139 rail records supply P0, P1 and centre triples. The independent signed
integer evaluator and a separate NumPy rational calculation agree on all
6,417 triples. Concatenating fixed U,V,D as little-endian signed 32-bit words,
in level order, ascending rail offset and P0/P1/centre order, gives:

`310ecbdf727895b39b01312be92d719c30c8ce0f778451fe4743f1b08ab429f2`.

The independent overlays at `output/mobile-zodiac-projection/*-rails.png`
show only native straight paths. College and London were visually inspected:
the projections follow the authored ledges, handrails, ramps and roof edges.
This visual check supports the source trace; it does not supply the transform.

## The occlusion caller's coordinates

The rider caller `0x5FCA8–0x5FDA0` obtains a visual position from `0x6002C`,
calls the projector, and passes projected image X as predicate U. Predicate V
is `(D+255)>>8`, then reduced by 3 for actor state byte 3 or by 9 for byte 5.
Other actor states receive no adjustment here. These are distinct from the
rail enable indices and the per-occlusion-object gate indices. Names for those
actor states are not assumed.

The caller forms a 64×64 logical image rectangle using two signed raster-origin
bytes exposed through `0x154C4` and `0x154A4`. The 128×128 rider raster is
masked in corresponding 2×2 pixel blocks by `0x60DC0`. Closing the model's
native raster origin and scale is separate work; the current model GLB
coordinate convention must not be substituted for those source transforms.

`0x59E38` forwards to `0x5A1B0`. The latter selects a map cell using the
rectangle midpoint minus 32, divided by 64 with signed truncation toward zero.
Its signed map entry is empty when negative. It walks consecutive 12-byte
objects, skips a zero runtime gate value, and evaluates the signed depth
predicate documented in [the native table format](mobile-zodiac-native.md).
The **first enabled passing object** is sent to `0x59F34`; the function then
returns. A failed object advances to the next record unless its terminal byte
ends the chain. A union of all authored masks is therefore a useful coverage
export, but is not the result of this source selection routine.

The profile parser still declines evaluation at or beyond an authored final
endpoint. Native lookahead can then address the following bytes. The selected
cell's caller constraints must be closed before giving that lookahead an asset
rendering meaning. This projection work does not change the existing coverage
PNGs or select a runtime depth, actor state or gate array.

## Implemented export and validation

`ZodiacProjection` provides source-gated profiles, exact `ProjectRaw` arithmetic,
the rider's explicit depth adjustment and exact scene-member bindings. The
optional `zodiac-native --scene-art THSL.dat` extension emits eight `scene.png`
files and eight companion `rails.svg` overlays, alongside the existing native
records. Each SVG references its adjacent unchanged scene PNG. Straight rails
receive line segments; arc and ground-following records receive endpoint markers
with no invented curve. Every raw flag, handler, endpoint and centre remains in
the manifest, with fixed and integer image coordinates added.

The schema-2 manifest preserves origin offsets, scene carrier/member
hashes, archive byte ranges, the shop mismatch and the caller depth policy.
PRC and THSL reads hold their bounded streams throughout export, with 16 MiB and
128 MiB limits and cancellation checks between 64 KiB chunks. Whole-plan source
protection covers both carriers and immediate adjacent originals before the first
output write; that inventory is bounded to 16,384 files and 512 MiB.
Synthetic tests cover negative rounding, signed overflow, actor
state distinctions, source mutations and cancellation. Corpus tests compare
all projected points and origins to the independent reference, preserve the
unmatched shop atlas, and test late output aliases before exporting anything,
including a distinct unselected original beside the second input carrier.
The coordinated CLI/test build completed with zero errors and 22 warnings. All
25 tests in the combined projection/scene batch passed, with none skipped.

The real application snapshot at
`output/mobile-zodiac-projection-smoke-bin/NeversoftMultitool.dll` successfully
exported the source PRC with its matching THSL archive. The reproducible check is:

```powershell
python tools/research/mobile-native/validate_zodiac_projection_export.py --cli output/mobile-zodiac-projection-smoke-bin/NeversoftMultitool.dll --render
```

`output/mobile-zodiac-projection-smoke/validation.json` verifies every raw rail
field, all 6,417 projected triples, every SVG line/endpoint and all eight scene
RGBA hashes. The 84 previous binary blocks, eight coverage PNGs, 725 depth
profiles and 14,078 occlusion objects are unchanged. Both source carrier hashes
remain unchanged. The College preview and eight-level contact sheet were
visually inspected; the exported segments align with the authored level edges
and rails. Shop remains explicitly unmatched. The Windows batch is tracked
separately by the coordinating agent.

The next [rider raster-origin audit](mobile-zodiac-raster-origin.md) preserves
the remaining actor scale, rounding and placement questions separately from
this completed rail/image projection export.
