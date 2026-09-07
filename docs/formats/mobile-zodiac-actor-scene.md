# Zodiac actor scene: source-bound export

The actor exporter is implemented and validated. All 12 focused tests pass with no skips. CLI/test
build completed with 23 warnings and no errors, and the Windows build completed
with 8 warnings and no errors. It binds the
original rider model and outfit/board pages to authored
start positions in the eight gameplay images. It preserves separate background,
unoccluded actor, selected mask, visible actor and composite layers.

The code is gated to the audited ARM image
d5dfa574470175fb48d18cba5a0239ee919498694a1321536185512739f34dc7,
the exact decoded model bank/rider and texture bank, and all nine scene-member
hashes established by the native projection reader. The shop is an unmatched
atlas and is not assigned a world actor placement.

## Position, pose and source state

The research script inspect_zodiac_starts.py follows the collision-header
pointer at +0x2C through 0x5820 → 0x83E60 and 0x5F2D8 → 0x83EF8.

| Offset | Stored field |
| --- | --- |
| +0 | unsigned 32-bit matching mask; zero terminates the table |
| +4 | unsigned heading byte |
| +5..7 | retained opaque bytes |
| +8..13 | three signed 16-bit coordinates |
| +14..15 | retained opaque bytes |

There are 76 records, including one shop record. The other 75 belong to the
eight gameplay images. With no nearest-position input, the source chooses the
first matching record. Constructor 0x29838 requests mask 1 for numeric mode 0
and mask 2 otherwise. At 0x5F14C–0x5F1B4 each signed coordinate is shifted left
eight bits and passed with the heading to 0x5F7BC.

The heading is multiplied by 16 in a 4096-step turn. ARM 0x3FC0 applies the
source sine table to identity as Q30 rows (cos,sin,0), (-sin,cos,0), (0,0,1).
The exported pose uses this as an **explicit heading-only adjusted orientation**.
Later actor-state rotation adjustments are not silently applied.
Frame 0 is an export choice; the command does not label it as the native initial
animation or assign an FPS. The initial-animation and update-clock trace is
documented separately in [the animation clock note](mobile-zodiac-animation-clock.md).

An explicit raw position requires an explicit heading. The actor-state byte
controls only the source visual-position column and depth offsets in this static
export. All source start records, selected mask/index, raw position, heading,
frame bytes, orientation matrix, outfit/board records and literal gate overrides
remain in the manifest.

## Native raster coordinates and painter order

[The raster-origin audit](mobile-zodiac-raster-origin.md) establishes the Q30
projection, Q22 raster matrix, signed anchor/origin bytes and separate rigid-part
rounding. The actor layer uses those native integer corner coordinates.
The top-left is the unscrolled visual-position projection minus the signed
origin; it is not obtained by placing an anchor-relative portable GLB.

The source still transforms **24 slots** for the alternate rigid part at
0xD60, even though only 20 belong to its authored replacement block. The last
four overlap following model bytes. They remain in projected-slot metadata,
while only the native selected face records can reference drawable vertices.
The alternate faces reference the first 20 slots, so no extra geometry is added.

At 0x7F648, XYZ are read as signed bytes. The ordinary winding mode keeps
nonpositive signed screen area; zero-area faces remain in source metadata.
Depth uses the signed sum of three Z values divided by three with truncation
toward zero, then clamps to 0..255. Each accepted face is inserted at its bucket
head. Buckets are visited from 255 down to 0, following that linked list:
later inserted faces draw first within an equal-depth bucket.

The bounded disassembly provides these exact joins:

| Operation | ARM offsets |
| --- | --- |
| Signed Z reads | 0x7F69C, 0x7F6C8, 0x7F6F4 |
| Sum of three Z values | 0x7F75C–0x7F76C |
| Signed divide by 3 | 0x7F770–0x7F778: SMULL by literal 0x55555556 and sign correction |
| Clamp to 0..255 | 0x7F77C–0x7F788 and 0x7F844 |
| Save former bucket head in record +3 | 0x7F7F8–0x7F7FC |
| Replace head with current face index | 0x7F800 |
| Start at bucket 255; decrement | 0x7F4C0; 0x7F4D8 |
| Follow record +3 | 0x7F4F0–0x7F4F4 |
| Stop after bucket 0 | 0x7F60C–0x7F610 |

Source ranges and hashes are retained in the actor-reference and raster-origin
research output. Both source face order and derived draw order are exported.

Pixel colors use the named policy
**64px-authored-texture-affine-pixel-centre-inclusive-edge-v1**: doubled integer
pixel-centre edge tests, inclusive boundaries, affine raw 6.2 UV interpolation,
nearest authored 64px page lookup and its index-zero transparency. Native
128px RGB565 enhancement, lighting and exact triangle edge rules remain outside
that preview policy. Source corners, raw material/face bytes and selected
texture bindings are retained for subsequent raster fidelity work.

## One selected native mask

The initializer at 0x83FF0 clears the 32 gate bytes at ARM-relative 0x1CEF40,
sets index 0, then invokes the paired setter 0x840B4 for odd indices 3..31.
The resulting bytes are [1,0,0,1,0,1,...,0,1]. The setter also mirrors gate 4
into gate 2. The static export starts with these exact initializer bytes;
explicit overrides are literal bytes and do not simulate later paired
transitions. The same gate-array literal is independently joined at 0x5A3A0,
0x84090 and 0x840FC.

The rider caller 0x5FCA8 constructs a 64×64 rectangle. Predicate U is the
visual position's image X; predicate V is (D+255)>>8, minus 3 for actor-state
byte 3 or minus 9 for byte 5. At 0x60DC0, the rectangle's top-left is rounded
down to multiples of 16 and the lookup extent becomes **80×80**. The original
low four bits of X and Y are retained as phases. The mask is sampled back at
(phaseY+y)*80+phaseX+x for the original 64×64 layer.

The selected cell at 0x5A1B0 is truncateTowardZero((alignedTopLeft+8)/64) on
each axis. A negative signed map word means empty. The first enabled object
whose depth predicate passes supplies the mask; other records are not unioned
into it. The blitter 0x59F34 subtracts the cell origin and clips the selected
object's unsigned local bounds against the lookup rectangle, uses its explicit
row stride, and addresses the 32px metatiles and 16px one-bit elements. Element
zero is blank. The reference checks the final 64px crop in image coordinates.

## Literal final-pair lookahead

The stored depth-profile count describes points: one starting pair and
count-1 owned delta pairs. The native loop at 0x5A2A4–0x5A32C uses the stored
count as a delta-loop bound, so it can address **one additional pair** after
the owned record. An earlier conservative pass stopped there.

The bounded follow-up reads those four literal bytes only when they are inside
the already preserved original depth pool. It does not construct an endpoint or
assign semantic meaning to the neighboring profile. Native signed wrapping
arithmetic and the count check are applied to that pair. The manifest records
its ARM offset, raw bytes and signed delta words whenever it is addressed.
At the physical pool end the decision remains explicitly unavailable and the
export retains the full unoccluded layer; it does not try a later object.

For every authored gameplay start at explicit frame 0, the conservative pass
reported 23 unavailable decisions. All 23 first extra reads lie inside their
original depth pools. Replaying the exact bounded source accesses resolves all
75 starts: **44 select an object, 25 have no passing object, and 6 use empty
cells**. Complete chains address 29 extra pairs. Among the 16 mask-1/mask-2
initializer selections, 11 select an object, 4 have no passing object, and 1 is
empty. None remains unavailable in this bounded census.

## Reproduction and validation

    python tools/research/mobile-native/inspect_zodiac_actor_scene.py --native-lookahead --output output/mobile-zodiac-actor-lookahead-reference --golden-output output/mobile-zodiac-actor-staging/ZodiacActorScenes.json

The script reads original resources and saves bounded disassembly with code
hashes. The independent golden covers all 75 authored gameplay starts plus
three explicit fractional-raw-coordinate states with alternate outfits, board
189, asymmetric headings and frames 327, 2027 and 5843. It compares full ordered
projected-slot/face metadata through a specified little-endian digest, exact
actor/mask/visible pixels, every visited record and literal lookahead.
Four authored starts actually remove actor pixels, totaling 191 removed pixels
under the stated preview policy.

Tests additionally distinguish separate rigid floors, signed negative cell
rounding, differing grid stride, owned versus extra endpoint, physical pool
end, cancellation, source-revision mutations and late adjacent-original
collisions. The command snapshots both carriers through held bounded streams,
protects immediate adjacent originals, checks every output path, materializes
all PNG/JSON outputs within a 512 MiB encoded-byte budget, then rechecks the
whole plan before publication.

The isolated actual-run snapshot is under output/mobile-zodiac-actor-smoke-bin.
The independent actual verifier completed 65 invocations and 79 exported states:
both default mask selections, all 75 distinct authored gameplay starts, and three
explicit alternate states. Cellblock's two initializer masks intentionally refer
to the same start, so there are 78 distinct states.

All 460 production PNGs match the independent original-resource reference:
65 texture pages plus five layers for each of 79 states. Comparisons include
the complete saved background and composite image, every actor/mask/visible
pixel, ordered projected-slot and face metadata, all source start/appearance
records, source carrier/member hashes and all 30 addressed literal lookahead
pairs. Actual statuses are 48 selected, 25 no passing object and 6 empty cells,
with no unavailable decisions. Four distinct starts remove 191 rider pixels.
All three immediate adjacent original files from the carrier directories
retained their SHA-256 hashes.

Results are saved in output/mobile-zodiac-actor-smoke/validation.json.
The all-levels-contact.png and occluded-starts-contact.png were visually
inspected. The default poses align coherently with the authored scene surfaces.
Other starts retain their raw positions with explicit frame 0; this does not
claim a gameplay state or collision adjustment for each record.

    python tools/research/mobile-native/validate_zodiac_actor_export.py --dll output/mobile-zodiac-actor-smoke-bin/NeversoftMultitool.dll --run

No supplied game executable is run by this research or export workflow.
