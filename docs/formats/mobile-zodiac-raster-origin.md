# Zodiac rider raster origin and scale

This is a static source audit for the next scene-composition slice. It does not
add an actor renderer or select a runtime orientation, camera or animation
cadence. The source gate is the same ARMZ SHA-256 documented in
[native projection](mobile-zodiac-projection.md).

`tools/research/mobile-native/inspect_zodiac_raster_origin.py --census` saves
bounded disassembly and checks the relevant interworking veneers. Its outputs
are `output/mobile-zodiac-raster-origin/evidence.json` and `census.json`.

## Projection matrix and logical raster

The model constructor at Thumb `0x8F2AC–0x8F2DC` initializes the projection
matrix at model offset `0x134` to these Q30 rows:

```text
-1    1    0
 0.5  0.5 -1
-1   -1    0
```

ARM `0x5FDBC–0x5FE34` copies the actor's orientation matrix at offsets
`0x34–0x54` to model `0x110–0x130`. The remainder of that routine applies
explicit state-dependent rotation adjustments. The renderer must use this
adjusted matrix, rather than assume a pose clip carries the actor's facing.

ARM `0x7E1F0` multiplies projection × adjusted orientation through the veneer
at `0x7E858`, Thumb wrapper `0x8814C` and the signed Q30 matrix routine at
`0x3D5C`. Its 64-bit sums are shifted right by 30. The result is shifted right
another eight bits at `0x7E20C–0x7E2B4` before raster projection.

The level loader explicitly passes zero through `0x55E8 → 0x5830 → 0x8EF04`.
That selects the normal 64-pixel logical raster, centre 32 and XY shift 24.
The alternative mode uses centre 64 and shift 23. The native postprocessor's
128-pixel output does not establish a different logical scene coordinate scale.

For an identity actor orientation, the normal raster therefore projects signed
model coordinates with a factor of 1/4. Comparing this to native world-image
projection gives a factor of 64 between source model coordinates and raw world
coordinates. That comparison concerns the continuous transforms; the two native
render stages round separately, so a combined transform is not pixel-equivalent.
No physical unit name is assigned to those integers.

## Frame anchors centre the raster

Frame-selection code reads the first three signed header bytes into model
`0x54–0x56`. At `0x7E2B8–0x7E410`, the renderer projects that anchor and writes
signed raster-origin bytes `0x68–0x6A`:

```text
origin = signedByte(32 - ((rasterMatrix × frameAnchor) >> 24))
```

The body-vertex routine `0x7F89C` adds those signed origin bytes to projected
vertex coordinates and stores the resulting XYZ as bytes. The face routine
`0x7F648` reads them back as signed bytes, uses signed screen winding for
backface selection and buckets faces by their average projected depth.

At the final placement step, `0x5FC08–0x5FC58` projects the actor's visual
position into screen space and subtracts those same signed origin bytes.
The centering anchor thus cancels in the final body-vertex image position,
provided the vertex remains inside the raster's supported range. The existing
portable GLB deliberately contains anchor-relative model poses; simply placing
that GLB at the native actor position would omit the corresponding anchor
compensation. This is a scene-binding issue, not evidence of an error in the
standalone model export.

`0x6002C` derives the visual position from raw actor XYZ at `0x58/0x5C/0x60`
and an orientation-dependent offset. The ordinary branch uses the orientation's
third column; state byte 4 uses its first column, negated when its Z component
is negative. Each component is processed as
`rawPosition + (((columnComponent >> 15) * 0x600) >> 15)` with native integer
arithmetic. Those state choices are not inferred from animation names.

## Rigid parts round separately

At `0x7E648`, the raster matrix is multiplied by the selected part's native Q30
rotation. The translation is projected separately at `0x7E724–0x7E7B4`, rounded
down, added to the raster origin and stored as a signed byte. `0x7F89C` then
projects the rigid vertices with the combined matrix and adds that stored byte.
Collapsing rotation and translation into a floating pose and rounding only at
the end changes actual pixels.

The independent census covers all six models, the native part-2 replacement,
and every frame at four explicit cardinal analysis orientations: 47,160 frame
evaluations. Only vertices referenced by the selected native face masks are
included. It finds **2,086,380 component differences** between the source's
separate rigid rounding and the collapsed-floor alternative. All selected
vertices remain inside the 64×64 logical raster for these tested orientations.
This is a bounded census, not a proof for every possible runtime orientation.

Authored initial position/heading bindings, initializer mask state and bounded
mask selection are now closed in the
[actor scene exporter](mobile-zodiac-actor-scene.md). That slice preserves native
signed corners and separate rigid rounding while naming its triangle-fill and
authored-64px sampling preview policy explicitly. Full state-dependent model
orientation and exact native RGB565/triangle pixels remain separate fidelity
work; no runtime camera or animation cadence is inferred.
