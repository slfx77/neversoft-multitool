# Zodiac THPS4 native collision, rails and occlusion

`ZodiacNativeData` reads static data from `Tony Hawk 4.prc`; it never executes
the application or its native routines. `zodiac-native "Tony Hawk 4.prc" -o
output` exports nine native level records, their collision/rail binary pools,
structured rail coordinates and cell links, and eight authored occlusion masks.
The JSON manifest retains every source offset and decoded block hash. Coordinates
remain their original signed integers: no unverified world transform is applied.

## Source identity and resource location

The imported package is the `thps4-zodiac` variant in
`Sample/Builds/mobile-catalog.json`. The PRC is 745,131 bytes, SHA-256
`9688fd555fc5c497ff88752be28e69fb322c79841a38c037acb5059161b5404f`.
Its Palm resource database has type/creator `applTHSL`, 15 resources, and an
`ARMZ` resource with id 1. Resource table rows are big-endian
`{four-byte type, u16 id, u32 file offset}`, at file offset 78, stride 10;
the resource count is the big-endian halfword at 76. The reader validates the
directory rather than treating the gzip stream's observed file offset as a
universal constant.

For this PRC, ARMZ occupies `[0x138A,0xB5756)`, 738,252 bytes. Its gzip stream
decodes to 2,032,060 bytes, SHA-256
`d5dfa574470175fb48d18cba5a0239ee919498694a1321536185512739f34dc7`.
**All offsets below are relative to this decompressed image.** The native reader
requires this exact decoded executable identity before using the version-specific
level table. Other revisions fail with an explicit unsupported-revision result.

## Native level and collision records

The parent table is at `0xA39D0`, with nine records of stride `0x3C`. Its field
`+0x34` addresses the collision header; `+0x38` addresses the separate occlusion
table or is zero. The parent dimensions and source association retain the same
level order as GBA THPS4's table at ROM offset `0xB0D98`. The same level pairs
also have identical collision cell grids, cell-record spans and rail bodies.
The names below identify these corroborated associations.

| Index | Level | Collision header | Grid cells | Cell-record span | Rail nodes | Rails |
| ---: | --- | --- | --- | ---: | ---: | ---: |
| 0 | cal_coll | 0x140284 | 47x37 | 935 | 1150 | 392 |
| 1 | alcatraz | 0x134274 | 44x43 | 636 | 723 | 216 |
| 2 | kona | 0x151204 | 43x43 | 741 | 833 | 248 |
| 3 | shipyard | 0x16DAA0 | 50x46 | 948 | 1389 | 354 |
| 4 | zoo | 0x122004 | 39x47 | 1022 | 1263 | 361 |
| 5 | london | 0x15D4E0 | 54x44 | 1046 | 1397 | 402 |
| 6 | zone | 0x11A87C | 54x44 | 515 | 517 | 154 |
| 7 | skatshop | 0x151004 | 10x10 | 2 | 1 | 0 |
| 8 | cellblock | 0x14FC68 | 30x20 | 69 | 31 | 12 |

The 48-byte collision header starts with u32 width/height and ten ARM-relative
pointers. The fields used here are grid at `+8`, records at `+12`, surface
objects at `+16`, and rail nodes at `+28`. Unlike the GBA layout, the native
pools are not necessarily adjacent or sorted by address. The grid is a u16
record index per cell. A 12-byte record retains s32 base height at `+0`, u16
surface index at `+4`, u16 material at `+6`, u16 rail-node index at `+8`, and
shape byte at `+10`; the following flag byte is preserved separately in the
raw record. Index `0xFFFF` means no rail chain.

Pool spans end after their highest referenced record, surface or node. A span
does not claim that unrelated bytes between native pointers belong to that pool.
All 15,065 cell indices and their complete addressed record spans match GBA
THPS4 byte-for-byte. Surface objects remain 40 bytes, including three native
function pointers followed by seven words. Their function offsets are relocated,
and several composite-object pointers are zero before runtime initialization.
The export preserves these original bytes; it does not call the height functions
or claim to reconstruct the collision surface from the base heights alone.

## Rail graph

Each eight-byte node is `{u32 railOffset, u32 nextOffset}`, with zero pointers
meaning null. Cell lists close without cycles, reach every one of 7,304 nodes,
and identify 2,139 distinct 48-byte rail records across the nine levels. The
reader validates source bounds, alignment, list termination and the known
handler pairs. It preserves aliases: two cells listing the same rail remain
linked to that same source offset.

A rail is `{u32 snapHandler, tangentHandler, flags; s32 P0.xyz, P1.xyz, C.xyz}`.
Every flags/coordinate body (40 bytes after the two handlers) matches the
corresponding GBA rail exactly, as does every linked-list relationship.

| Native handler pair | GBA snap handler | Classification | Records |
| --- | --- | --- | ---: |
| 0x81449, 0x81691 | 0x0800B5A5 | Line | 1861 |
| 0x81769, 0x81BC1 | 0x0800B8AD | Arc | 268 |
| 0x8194D, 0x81ABD | 0x0800BCC9 | Ground-following | 10 |

The aggregate SHA-256 of those 40-byte bodies, in parent-table order then
ascending native rail address, is
`1aa0d0ad17c5cf5f8def0c59346728304644821e772a347ba2504c69448debf5`.
`rails.bin` preserves full 48-byte native records in that address order; the
manifest includes their original addresses, handlers, integer coordinates,
flags, enable indices and each cell's ordered rail offsets. Source similarity
does not establish Zodiac's runtime image-to-world transform, so the command
does not silently convert these records into placed geometry. The ten
ground-following paths additionally require evaluated native collision heights.

## Authored occlusion coverage

Eight parent records address a 28-byte table with pointers to map, objects,
grids, metatiles, elements, the signed depth-profile field described below, and a
flags word.
The tables are `0x9479C`, `0x94780`, `0x94748`, `0x94710`, `0x946F4`,
`0x94764`, `0x9472C`, and `0x947B8` in level order, excluding the shop.
Flag bytes at `+24`, `+25`, `+26` select BIOS LZ77 for map, objects and metatiles;
grids and elements are compressed in all eight records. Raw fields have their
lengths determined by their references, not the next address in the executable.

All 40 decoded fields match GBA THPS4 exactly: 717,306 bytes, SHA-256
`55c24296ef0133d3af0de77c233e09308d39280959021176adeb122b26dfe8dd`
in parent order and map/object/grid/metatile/element order. A 32-byte element
contains sixteen little-endian u16 rows, bit zero first. Four elements make a
32x32 metatile; u16 grids select metatiles. Each 12-byte object supplies four
unsigned byte bounds at offsets 0..3 and a u16 byte offset into its grid at +8.
The renderer uses the shared coverage interpretation, corroborated by the native
consumer below. Depth-dependent draw ordering and other uses of the object
fields remain separate from the exported union.

The map contains signed-halfword object-run starts, strictly increasing through
nonempty cells. Native `LDRSH` treats every negative value as empty; the corpus
uses `0xFFFF`. Each map cell is 64x64 image pixels. Map dimensions
use `(parentTileDimension*8+32)/64`, which can round above or below the baked
art dimensions. The command preserves this authored coverage extent rather
than stretching the mask to fit a scene PNG. It paints the union of set bits
white with opaque alpha, leaving uncovered pixels transparent. This is an
inspectable coverage asset, not a simulation of runtime occlusion or sorting.

## Reproduction and validation

```text
python tools/research/mobile-native/inspect_zodiac_native.py --render output/zodiac-native-reference --json output/zodiac-native-reference.json
```

This independent script finds ARMZ through the PRC directory, verifies its
identity, walks every native rail chain, compares source records against the
actual GBA ROM when available, decompresses all occlusion fields and optionally
renders coverage PNGs. `ZodiacNativeDataTests` exercise invalid pointers, cycles,
unknown handlers/revisions, signed coordinates, aliases and coverage bit order.
Corpus tests compare all cell records and rail memberships to GBA and compare
all eight coverage images against the existing GBA occlusion renderer. The CLI
uses explicit `Utf8JsonWriter` serialization and preflights every destination
against source aliases before writing any files.

The initial coordinated net10 CLI build successfully ran `zodiac-native` against
the imported PRC, producing nine levels, 2,139 rails, 76 binary blocks and eight
coverage PNGs in `output/zodiac-native-smoke`. Independent script output in
`output/zodiac-native-reference.json` matched every exported block hash, every
rail handler/flags/coordinate record and all eight actual PNG RGBA digests.
The College coverage export was also visually inspected. Its full RGBA digest is
`85bbf8264f94fffca85614f88164d60e58d4414eb6ef02f6b415a3889ca7e5b7`.
This records the earlier smoke before sixth-field export; the revised 84-block
validation appears at the end of this document.

Additional static native source proof: the caller at `0x5774` reads parent field
`+0x38`, supplies the parent pixel width, and calls veneer `0x5840`, which reaches
Thumb routine `0x87CD8`. That loader unconditionally decompresses the element and
grid streams, checks flag bytes `+0x1A`, `+0x18`, and `+0x19` for metatiles, map
and objects, respectively, and computes `(pixelWidth+32)/64` at `0x87E90–0x87EA0`.
This confirms the table and codec selection in native code, independently of
the byte-for-byte comparison with the GBA payloads.

The native coverage consumer at `0x59F34` directly confirms unsigned object
bounds: `LDRB` reads `rec[1]` at `0x59F48`, `rec[0]` at `0x59F6C`, `rec[3]`
at `0x59FC8`, and `rec[2]` at `0x5A00C`. The explicit metatile-grid stride is
`rec[4]`, read at `0x5A020`; it equals `(right-left)/32` for every corpus object.
The u16 grid byte offset is read at `0x59FA4`, with its low bit cleared. The
element lookup at `0x5A040–0x5A060` combines the metatile id and local two-by-two
quadrant. Element zero is skipped at `0x5A068`; all eight element-zero payloads
are in fact blank.

The caller at `0x5A1B0` uses a signed map halfword to obtain a run start, and
walks 12-byte objects until `rec[5]` is nonzero (`0x5A3A8–0x5A3B4`). The reader
now follows these native terminal flags. Zoo's final map start is object 2272,
which is not terminal: object 2273 at `0xF09D8` completes that chain and ends
exactly at the next native pool (`0xF09E4`). Its GBA counterpart is identical at
ROM offset `0x6AC084`. Sizing a raw table as greatest map start plus one had
omitted those twelve bytes. The added object contributes no new union pixels;
all eight corrected PNG RGBA digests remain unchanged. Grid iteration derives
width from the unsigned bounds and uses `rec[4]` independently as row stride.
`rec[6]` indexes a runtime enable-byte table
(`0x5A268–0x5A278`). The u16 at `rec+10` indexes the sixth
occlusion field; signed piecewise depth thresholds are evaluated at
`0x5A27C–0x5A328` before calling the coverage blitter. Exported PNGs intentionally
show the authored union without selecting runtime gate state or a skater depth.

## Sixth-field depth profiles and runtime gates

The sixth pointer addresses signed, piecewise depth profiles. Every object
retains its runtime gate index, chain terminal, grid stride and depth-profile
offset in the JSON manifest; `occlusion-depth-profiles.bin` preserves the exact
referenced source span. The eight additional blocks bring native binary exports
to 84. Gate values describe indices into mutable runtime state, not an assumed
enabled/disabled state for a level export.

Each profile is `s16 pointCount; s16 startU,startV; (s16 deltaU,deltaV)[pointCount-1]`.
The count includes the initial absolute point. Every adjacent profile closes
exactly at `2+pointCount*4` bytes; interpreting the count as the number of deltas
would read the following record. All 725 profiles, totaling 10,286 source-span
bytes across eight tables, match GBA exactly. Their table-span aggregate SHA-256
in native level order is
`18f66266c3a80afed55219e532b49887d454aa74310a6271b52bf6024b05bd6f`.

The native caller rejects `U < startU`, advances cumulative signed pairs while
`U >= segmentEndU`, then tests
`deltaV*(U-segmentStartU) <= deltaU*(V-segmentStartV)` with signed 32-bit integer
arithmetic. `DepthProfile.TryEvaluate` reproduces this predicate while the
addressed segment belongs to the authored profile. At or beyond the final
endpoint, the original routine can look ahead into neighboring records; the
API reports evaluation unavailable there. Its caller's coordinate constraints
must be proved before assigning a meaning to that lookahead. U/V remain native
caller coordinates. The later [native projection audit](mobile-zodiac-projection.md)
closes the rider caller's relationship to raw world and projected-image coordinates
from ARM code; this relationship is not inferred from profile appearance. It also
proves that the native caller chooses the first enabled passing object, while
these existing PNGs continue to preserve authored coverage unions.

Raw object-chain walks stop before the nearest later pool referenced by any of
the eight native occlusion tables, as well as at the image boundary and explicit
object/chain count limits. This matters because Zoo's terminal object ends at
London's object pool. Tests distinguish a grid's width from a larger row stride,
exercise an early chain terminal, and treat `0x8000` as an empty signed map cell.

The revised actual CLI smoke in `output/zodiac-native-depth-smoke` exported
84 source blocks, 725 depth profiles, 14,078 occlusion objects, 2,139 rails and
eight coverage PNGs. Independent Python validation matched every exported block
hash, profile pair, object field and rail coordinate; all eight PNG RGBA hashes
remain unchanged. Zoo now preserves all 2,274 objects. The PRC hash remained
unchanged. The coordinated focused test run passed all 88 GBA/native/scene tests,
including the shared GBA terminal-chain correction and its 37-level corpus.

The later [native projection export](mobile-zodiac-projection.md) adds nine
source origin profiles and all 6,417 projected rail points to schema 2. With the
optional matching `--scene-art THSL.dat`, the actual CLI also exported eight
unchanged scene PNGs and eight SVG rail overlays. Independent comparison verified
every point and pixel hash while confirming the existing 84 blocks, masks,
depth profiles and object records remain unchanged. Shop's 480×960 atlas is
preserved as distinct from its native 240×160 parent, without an assigned overlay.

The later [actor scene exporter](mobile-zodiac-actor-scene.md) supplies authored
start positions/headings, initializer gates, signed raster origins and separate
rigid rounding. Its source-bound mask evaluator can also read the one additional
literal delta pair addressed by the native loop, only inside the preserved
original depth pool and with exact byte/offset provenance. This closes every
authored gameplay start in the independent actor census without changing the
conservative owned-record contract of DepthProfile.TryEvaluate or these coverage
union PNGs.
