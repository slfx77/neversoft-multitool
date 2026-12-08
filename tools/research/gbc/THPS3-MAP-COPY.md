# THPS3 dynamic visual/collision map copies

The supplied THPS3 cartridge owns twenty literal ten-byte copy descriptors and
one descriptor producer. Original fixed-bank routine `34DA` copies live visual
metatile words and collision indices together. These are map mutations using
the existing level assets; they do not establish another mesh or video format.

The bounded transcription matches **113 original-instruction copy calls** and
**120 original trigger-gate calls**. The final maps also produce **42 independent
research-renderer rasters**, covering 79,913,984 RGBA pixels. There are **zero
native copy-boundary observations**. This proof does not execute task scheduling,
establish natural trigger reachability, or compare the results to native LCD
pixels.

## Retained evidence

- Cartridge SHA-256:
  `1320a14ccfcd0e36a578620ea943da13655f85ed2a99f31eb96bd43b7bde57ec`.
- [Research transcription and original-instruction runner](thps3_map_copy.py).
- [Final proof](../../../TestOutput/gbc-thps3-map-copy-03/proof.json):
  4,108,688 bytes, SHA-256
  `57fb082a7b31eb561dd2747e038ee929acb6ad92ca349a8eedb4abd4a40087ac`.
- [Exact original source excerpts](../../../TestOutput/gbc-thps3-map-copy-03/source.txt).
- [Earlier proof before raster expansion](../../../TestOutput/gbc-thps3-map-copy-01/proof.json)
  remains unchanged: 4,063,091 bytes, SHA-256
  `637218735db593c0f3853f598e6729dfe5a3a92b02829e522711e2f8f053a445`.
- The [first raster expansion](../../../TestOutput/gbc-thps3-map-copy-02/proof.json)
  also remains unchanged. The final `-03` run corrects its obsolete top-level
  "no rendering" scope label; all case and raster results agree.
- [Task ownership proof](../../../TestOutput/gbc-thps3-map-task-bindings-02/bindings.json):
  472,165 bytes, SHA-256
  `a7da4990a0cdad6db88755cd44cac157dc6af122b637fc956b53b121bee96926`.
  Its conservative call graph binds all 24 raw `CALL/JP 34DA` sites to source
  level task roots. Fixed helpers and unresolved dispatch remain explicit;
  source control-flow ownership is distinct from runtime reachability.

Reproduce into a fresh directory:

```powershell
python -B tools/research/gbc/thps3_map_copy.py --output TestOutput/gbc-thps3-map-copy-review
```

The runner hash-gates the original ROM and retained task report, preserves the
original ROM bytes and modification time, and does not launch an emulator.

## Descriptor and source ownership

`34DA..353E` consumes `[width:u8, height:u8, sourceX:u16le, sourceY:u16le,
destinationX:u16le, destinationY:u16le]`. Dimensions count 16-pixel metatiles;
coordinates are stored pixel coordinates. No camera offset, coordinate clamp,
collision dictionary lookup, or VRAM upload occurs in this routine.

| Level selector | Literal descriptors in ROM bank 3 | Literal count |
|---|---|---:|
| 0 | `46E0, 46F4, 4708, 471C, 4730, 4744` | 6 |
| 1 | `4108` | 1 |
| 3 | `4534, 4548, 455C, 4570, 4584` | 5 |
| 4 | `436D, 4381, 4395, 43A9` | 4 |
| 7 | `489A, 48A4, 48AE, 48B8` | 4 |

These exact level associations come from the retained task graph. No extra
descriptor is inferred from adjacent bytes. Level selectors 5, 6 and 8 have
null entries in both owned task-pointer tables; this does not prove an absence
of all possible map writers for those levels.

Fifteen descriptors for levels 0, 3 and 4 are also the tails of twenty-byte
trigger records. The first byte is a task mask; the following nine bytes go to
`3:4916`. On success, that original helper returns with HL exactly at the
ten-byte copy tail. The conditional copy sites are `3:4309`, `3:44CA` and
`3:467A`. The proof preserves both parent-record and tail ranges as aliases of
the same bytes. Eight imposed gate inputs per record verify the successful
pointer advance, source endpoint behavior and rejected conditions. They do not
claim that normal gameplay reaches each successful condition.

Level 2 owns a separate generated descriptor at fixed WRAM `C9D2..C9DB`.
Original task `3:4222..4264` sets dimensions 1×16, source Y=`0320`, destination
Y=`0220`, and advances X from `0340` down to `0000` in 53 descending columns.
The producer constructs the descriptor before `CALL 34DA` at `3:424E`.
Its task creation is explicitly selected at `3:420E..4217`; it is not a
twenty-first literal ROM descriptor. The proof executes the original producer
and each copy, pauses at the 53 scheduler calls `3:4255 → 141A`, and explicitly
resumes at `3:4258`. It does not replace those skipped scheduler calls with a
claim of task execution or timing.

## Exact live-state behavior

The live state is eight 4096-byte WRAM pages. Width is the little-endian word
at fixed `C9AB..C9AC`. Visual low-byte maps occupy pages 2 and 4, corresponding
high-byte maps pages 3 and 5, and collision indices pages 6 and 7. The existing
level loader's six decoded map streams populate those pages without changing
their physical layout.

For each row, the routine walks columns in source order. Row and column byte
offsets add 16 modulo 256. Thus the offset repeats after sixteen cells; a
dimension byte of zero means **256 iterations**, because the native loops
decrement after performing the copy. A 17-column descriptor visits offset zero
twice. Coordinates add the byte offsets modulo 65536 using the original
`RST38` and `RST28` helpers at `0038` and `0028`.

Original helpers `342D` and `33F9` compute
`index = ((y >> 4) * width + (x >> 4)) mod 65536`. They select the second map
page by index bit 12 and clear only that bit before adding `D000`. Higher bits
are not silently masked into a valid map offset. The bounded transcription
rejects indices outside `0..8191`; this is its explicit supported-address
boundary, not an invented native bounds check. For every accepted access, it
retains the exact native physical page and address.

Each cell performs this order:

1. Select/read the source visual low page, then select/read its high page.
2. Select/write destination low, then select/write destination high.
3. Select/read the source collision page, then select/write its destination.

Later cells read the state left by earlier writes. Overlapping rectangles
therefore preserve forward source-order propagation; they cannot be
implemented by taking a snapshot of the complete source rectangle. The proof
checks all three map reads, three map writes and six `FF70` writes per cell,
plus the final `FF70=1` write. The ROM bank and `FF8B` remain unchanged.

On a successful return, A=1, B=0, C retains the raw width byte, HL is the input
descriptor address +2, D is `(rows*16) mod256`, and E is
`(columns*16) mod256`. F is `C0`, or `D0` when the row count is divisible by 16.
SP advances by the caller's return word. Original stack scratch is present in
the source runner; it is separate from the complete 32KiB WRAM map state, using
an isolated HRAM stack for these bounded calls. Original copy instructions
write no fixed-WRAM byte.

## Proof coverage and rendering bounds

The final proof retains seventeen complete input WRAM states and compares the
entire 32KiB after every copy. Sixty independent calls cover each of the twenty
ROM descriptors on its actual decoded level maps and on independently seeded
live maps, plus twenty edge cases. The edges include overlap in both axes and
directions, same-cell copies, page crossings, pixel-coordinate low bits,
coordinate wrapping, dimensions 17/255/0, and nonzero high width bytes.

The 53 producer copies retain every intermediate input/output hash, ordered
memory action, returned register value and copied cell. Altogether the copy
proof checks 2,153 cells, 6,459 map writes and 13,031 bank writes through
1,207,274 original instructions. The 120 gate cases add 6,178 instructions.
Malformed descriptor length, unsupported map addressing and the explicit
4096-cell research budget are rejected before original execution; those three
cases are labeled as research rejections.

All twenty authored rectangles and every generated level-2 cell remain within
the owning level's logical `width*height`, including their source cells.
No authored rectangle overlaps itself. Their results introduce neither visual
words nor collision indices absent from that level's initial logical map.
Consequently the existing source-owned visual/collision dictionary prefixes,
tile uploads and palette remain sufficient for these particular mutations.
This containment assertion does not generalize arbitrary padding or synthetic
live map values into owned artwork.

`resultingAuthoredRasters` records twenty individual descriptor results and the
complete 53-call producer result. Every context has a logical visual-map
u16le hash, collision-map byte hash, background RGBA hash and native-diagnostic
style collision RGBA hash, generated by the existing independent Python level
renderer. Both renders resolve only the already-owned dictionary and uploaded
tile prefixes. These are independent source-renderer expectations, not native
LCD comparisons. No extra image files or preview assets are promoted here.

The retained boundary audit examines 31 THPS3 `trace.tsv` files containing 968
rows. None stops at `34DA` or `353E`. The report retains each trace's path and
hash; no earlier nearby frame is relabeled as a native copy result.

## Bounded Core API and portable fixture

The new immutable `GbcThps3MapCopyCatalog` is gated by the exact cartridge, exposing
twenty source descriptors, their fifteen optional trigger-record aliases,
known task/level bindings, and the level-2 producer's 53 indexed descriptors.
Literal descriptor ownership remains distinct from the producer instruction
source and fixed `C9D2` destination. `Sources` enumerates its unique registered
ranges, and `ReadSource` accepts only those ranges and returns copies. Initial
map-stream and renderer sources retain their existing level-catalog owners.

`ApplyDescriptor`, `ApplyGeneratedDescriptor` and `ApplyRawDescriptor` operate
over an explicit complete 32KiB WRAM input. They accept a catalog-owned
descriptor or an explicitly named raw-descriptor path
for imposed live state. The raw path needs exactly ten bytes plus the original
descriptor address to report the native HL result. Restrict raw descriptor
storage to fixed WRAM `C000..CFF6` and require those input bytes to match that
location. Banked descriptor storage can change meaning during the routine's
own bank selections and is outside this proof. Generated calls similarly
require the caller to install the selected descriptor at `C9D2` first; those
producer writes remain separate from the copy's ordered action ledger.
A width word comes from the
supplied `C9AB/C9AC`, not from a silently substituted initial level. An explicit
initial selected WRAM page records the pre-call state; completion always
reports page 1.

The immutable result contains copied WRAM, native register/flag results,
ordered physical map/bank actions, and source provenance. A chosen cell budget,
cancellation and two-page address checks cannot publish partial results.
Repeated writes remain present even when values are unchanged. Original stack
effects stay documented rather than treating the private research stack as
part of a caller-owned gameplay stack.

`CreateInitialWram` is an explicit source projection, not a game initializer.
`ReadVisualMap` and `ReadCollisionMap` project the selected level's exact
logical dimensions for explicit live-map rendering APIs. Those renderers
validate map length and source-owned dictionary and tile references
independently. The default level catalog continues to represent the original
initial maps. Implementing trigger
scheduling, redraw service `301D`, camera updates or a full gameplay controller
is outside this bounded copy API.

An independent read-only review found no semantic blocker in the arithmetic,
overlap, bank/read/write instrumentation, gate-tail aliases or scheduler-boundary
qualification. It identified the obsolete `-02` scope label corrected above.
No emulator change was made in this pass.

The [portable fixture](../../../tests/NeversoftMultitool.Tests/GoldenFiles/GbcThps3MapCopy.json)
contains 1,667,485 bytes, SHA-256
`9d7e8add1ea3858b7796ee38e65faec8e1f835211622777b81ebf81fb600c1a7`.
[Its packager](make_thps3_map_copy_reference.py) reads only the pinned original
proof; it does not execute Core. Action records are seven-byte packed tuples,
while all input WRAM seeds, original output hashes/registers, descriptor and
gate sources, and 21 resulting-map raster contexts remain portable. Four new
Core facts cover source/alias ownership and all initial map projections,
sixty independent copies, the 53 progressive copies with separate descriptor
preparation, and transactional rejection/cancellation/defensive copying.
The coordinated build passed with zero warnings/errors and all52 focused
map/level/audio/CLI checks passed. The four copy facts and three explicit-map
rendering facts are included. [The CLI export](THPS3-MAP-COPY-EXPORT.md) also
passed actual source/instruction/PNG verification for all21 contexts and two
selected exports. Original-native task or LCD timing claims remain unchanged.
