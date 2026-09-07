# Early J2ME Tony Hawk resource formats

Measured 2026-09-05 against `Sample/Builds/mobile-catalog.json`, restricted to
`status: imported` and title IDs `thps4-j2me`, `thug-j2me`,
`thug-level-pack-j2me`, and `thaw-j2me`. There are 20 packages. The heading is a
convenient grouping: the THPS4 package's manifest vendor is **Down2Mobile**;
these files must not all be treated as one JAMDAT engine.

Only class-file disassembly and resource reads were used. The available local
Zulu JDK 21 `javap -c -p -s <class-file>` resolves the resource loaders without
executing any game code. Bytecode offsets below are **method-relative**, not
class-file offsets. Generated disassembly is disposable under
`TestOutput/mobile-jamdat/`; all necessary provenance is retained here.

## Resource families and current implementation boundary

| Family | Imported packages | Resources | Next useful operation |
|---|---:|---|---|
| THPS4 1.0.0 | 1 | 27 PNGs, 14 `.box`, 14 `.seq`, 3 `.lst` | View PNGs; inspect animation metadata with the integrity caveat below |
| THUG 1.1.7 / `THUG.Screen` | 5 | PNGs, `anim.anm`, `anim0.spr`, `anim0.pal`, `.mod`, `.lvl`, `.obj`, `.dat`, `.ott` | `thug-sprites` exports sprites/animation; `thug-scene` exports authored level layers and placements |
| THUG Level Pack 1.1.5 / `THUG_LevelPack.Screen` | 1 | Same resource grammar with different level art and palette | Same commands; distinct themes, palette, maps and backdrop behavior |
| THUG 1.53 / 1.68.0 / `jamdat.GameMIDlet` | 2 | PNGs, `l0.bin`–`l6.bin`, `mnu.bin`, `s.box`, `s.seq`; eight loose MIDIs in 1.53, three embedded Nokia tones in 1.68.0 | `thug-gamemidlet` exports images/skater animation; `thug-gamemidlet-scene` exports typed scenes and an optional authored-spawn viewport |
| THAW 1.2.67 / 1.0.83 | 11 | `game.0`–`game.N`, one loose icon PNG | Join stream and extract its numbered object-graph members |

Across these packages, **all 120 loose PNGs** have correct PNG signatures,
chunk extents, chunk CRCs and exact EOF. Existing PNG support can consume the
original resources without reconstruction. This is a physical-copy count.

`Core/Formats/Archives/JamdatArchive.cs` implements THAW's joined stream and
top-level table. Its members retain synthetic names `member_000.bin` etc.
They contain serialized object graphs; extraction is not yet texture, level,
or animation decoding. `ReadData` supplies the validated joined byte stream
for archive browsing; entry offsets never refer solely to `game.0`.

## THAW numbered stream: confirmed layout

Open `Contents/game.0` within a catalog variant. Concatenate companions in
**numeric** order, with no bytes removed or inserted. Header fields occur only
once, at the beginning of the joined stream.

| Offset | Encoding | Meaning |
|---:|---|---|
| `0x00` | BE signed 32-bit integer, positive | Chunk size: observed 4096 or 16384 |
| `0x04` | BE signed 32-bit integer, positive | Total joined byte length, including header and directory |
| `0x08` | Compact signed 16-bit integer | Number of members; observed one byte, `52` = 41 or `54` = 42 |
| After count | `count` × BE signed 32-bit integers, positive | Absolute offsets into the joined stream |
| First member offset | Serialized object graph | First offset equals the exact directory end |

Offsets increase strictly. Member sizes are successive offset differences,
with total joined length used as the final boundary. No member names or type
identifiers are present in the outer table.

The compact short is **not** a BE u16 or ordinary LEB128. A byte carries seven
payload bits in bits 1–7 and a continuation flag in bit 0. The final byte's
bit 7 supplies the sign. At most three bytes represent a signed short. The
retained counts fit one byte (`count << 1`); the implementation checks the
signed range and canonical encoding. The source decoder's third byte retains
only the high two result bits; invalid encodings are rejected by the tool.

`JamdatArchive` accepts the two measured chunk sizes and bounds total length
to 64 MiB before allocating. It requires every expected companion with exact
size, including a correctly sized final chunk, and rejects extra numbered
files, missing chunks, duplicate indices, numeric aliases such as `game.01`,
trailing bytes, invalid offsets, and incomplete tables. The filename route
requires `game.0`; the memory route requires the complete joined image.

### Loader proof

Representative package SHA-256:
`0548febde51e5875e0efcb5e3beb0efe482bfa66d78d9ee70e9acd716599e7e7`.
Relative catalog path:
`Tony Hawk's American Wasteland (J2ME - Variants)/Variants/<package hash>/Contents/`.

| File | SHA-256 |
|---|---|
| `game.0` | `981278a874468563d87c5de9a3f06b8ca05b48e79ab80fece2bf4b73b95496e2` |
| `c.class` | `a671fb753f7a2c9e172f53c5e66fa1767e7b0b59f795256d05033335e49952d1` |
| `i.class` | `01bde93501fb395c1a2278bcbc06240e409703350754be6bbd12b5d4550b632b` |

- `c(c,int)`, branch `int == 5`: offsets 48–69 compose `/` + stem + `.`;
  73–75 open chunk zero; 114–124 read chunk size and total length.
- `i.d(int,c)`, offsets 50–75: append the decimal chunk index and pass the
  resulting path to `Class.getResourceAsStream`.
- `i.g(int,c)`, offsets 32–40: divide/remainder by chunk size to resolve an
  absolute seek into the appropriate numbered companion.
- `c(c,int)`, branch `int == 0`: offsets 228–239 discard the two BE integers;
  240–255 read the compact short count and allocate its offset array;
  258–283 populate that array using the BE integer reader.
- `i.c(short,c)` calls `i.a(c):short`; the latter's offsets 0–62 implement the
  compact signed short. `i.f(int,c)` calls `i.b(c):int`, whose memory branch
  shifts the four bytes by 24, 16, 8 and 0.
- `THAW.run`, offsets 588–607: select `offsets[memberIndex]`, seek with
  `i.g(int,c)`, and load via `i.d(c,c)`.
- `i.d(c,c)`, offsets 10–109: consume serialized graph flags, reference
  metadata and object counts, then invoke the object deserializer
  `i.a(short,boolean,boolean,c)`. This is the next decoder entry point.

### Corpus closure

All 11 imported packages reduce to exactly two joined byte payloads:

| Release | Copies | Chunk count / size | Joined size | Member count | Joined SHA-256 |
|---|---:|---|---:|---:|---|
| 1.2.67 | 5 | 15 / 16384 | 234507 | 42 | `6e1515b3d0f5ec7b645d1de322e15179af3d310de1abbdd5212015753ce33a06` |
| 1.0.83 | 6 | 62 / 4096 | 251236 | 41 | `aa46363e9299e6e536ff1d3c5c3e0e7f635e577788ed2f5f5c2f5d684426897b` |

For 1.2.67, the first six member offsets are `0xB1`, `0x212`, `0x412`,
`0x4201`, `0x4899`, `0x59F3`; the last is `0x3839F` and EOF is `0x3940B`.
For 1.0.83, the first six are `0xAD`, `0x20F`, `0x474`, `0x5435`,
`0x5B9C`, `0x7E96`, with EOF at `0x3D564`.

The 1.2.67 stream has `MThd` signatures at `0x5A06`, `0x5A81`, `0x5AE7`,
and `0x5F96`; the 1.0.83 equivalents are decimal 32425, 32548, 32650 and
33849. The object grammar below now proves exact bounds for these payloads.
Neither joined payload has PNG signatures or `IDAT` names because the loader
reconstructs those constant bytes and binds separately serialized palettes.

### THAW serialized graphs: first source-proven asset slice

`tools/research/mobile-jamdat/inspect_thaw_graph.py` is a read-only feasibility
probe. It reads the joined stream directly, preserves source/member/node
offsets and reports an explicit unsupported object when a graph's remaining
schema is unresolved. It never runs Java. On both unique releases it closes
17 complete members, including four MIDI payloads, eleven reconstructed
PNGs, ten language tables and four integer-table members. The remaining
members still require scene/object schema and dependency binding work.

The additional 1.0.83 representative is package
`1330e9a8a317e228ee45e2988caee76094c503d2cb625292c9b2602c80b4fbbb`;
its `i.class` SHA is
`6fefd9d5c277118924b124f732bf14b484e2e6c6ed66f5e66d0ad520cd6d35ca`.
The following bytecode offsets refer to the earlier 1.2.67 representative.

Each graph begins with a byte boolean, a BE32 dependency-metadata count,
that many compact shorts, a BE32 root count and a BE32 newly allocated node
count. `i.d(c,c)` reads and discards the dependency metadata, then calls
`i.a(short,boolean,boolean,c)` for each root. Object reads begin with a
compact tag: 0 allocates a new node, 1 is null, and other values reference
`tag-2` through the supplied external root tables followed by local nodes.
New nodes consume a compact type only when the caller supplies the typed
flag. Their local slot is reserved before nested reads and populated after
the constructor finishes. Dependency metadata must not be mistaken for
resolved member IDs; runtime callers supply the actual external tables.

| Type | Confirmed body | Dispatch bytecode |
|---:|---|---|
| 2 | Reconstructed PNG template plus a type-3 palette object | 219–263 |
| 3 | Compact palette color count, then `3*count+4` raw bytes (RGB plus PNG CRC) | 463–482 |
| 7 | Existing image/template reference plus another type-3 palette object | 485–529 |
| 12 | BE32 byte length and exact media bytes (`c` kind 15) | 435–460 |
| 13 | BE32 signed integer | 918–932 |
| 17 | Compact byte length and exact byte string (`c` kind 11) | 668–693 |
| 22 | Compact count and BE32 signed integer array (`c` kind 2) | 164–188 |
| -2/-3/-4 | Boolean byte / signed byte / compact signed short | 867–915 |

The PNG loader `i.a(c,o)` reads BE32 packed length, compact palette count,
compact transparency length, a retain-template boolean, then stored IHDR,
optional transparency, and IDAT bytes. The original CRCs are retained.
Class string constants provide UTF-16 character pairs that the helper
`i.a(String,byte[],int)` writes as BE16 bytes: constant 437 is the PNG
signature and IHDR prefix; 300 is `tRNS`, 439 is `IDAT`, 562 is `PLTE`, and
623 supplies the final ten IEND bytes. The raw IDAT tail already retains the
first two zero IEND-length bytes. `i.a(byte[],byte[],o)` inserts palette
length/type/data at PNG offset 33 and calls `Image.createImage`; `i.b(c,o)`
reuses a retained template with another palette. A decoder must preserve
these palette links and the template-retention rule.

Member 019 closes at 5280 bytes in both releases: 11 image roots and 22
allocated image/palette nodes. All reconstructed PNG chunk lengths, original
CRCs, IEND boundaries and Pillow RGBA decodes pass. Ten language members
close as 710 byte-string roots in 1.2.67 and 705 in 1.0.83. These are raw
byte strings at this boundary; text encoding and UI interpretation remain
separate concerns.

Members 005 and 006 are byte-identical between releases. Member 005 contains
three media roots of 117, 96 and 1144 bytes followed by six integer roots;
member 006 contains a 4171-byte media root and two integer roots. All four
media payloads are SMF MIDI, and both graphs close exactly. Their SHA-256s
in this order are:

```text
637df0779a6f6c33db699569e0b3085dbad2a666de246be06a6524d0f1151f1b
e234825a134f91083b88250de05c094c53bcc4c3824c3ead202bfd464b73747a
108cbbe13fff1dbee492a760b9bced579d364add533802c025fe82f874671b4e
b9225acc41cc112c5c96f3a674bc13aa009f3bd3fda9db44abdefbaecf5ab4c5
```

The media consumer `i.o(c)` constructs a byte-array input stream from the
decoded payload, obtains its MIME type through `i.d(c)`, and calls MMAPI
`Manager.createPlayer` (bytecode 3–29). The surrounding integer roots are
preserved as authored metadata; their runtime interpretation is not inferred
from their numerical values. Detailed node/image hashes and closure reports
are under `TestOutput/thaw-graph-0548febde51e.json` and
`TestOutput/thaw-graph-1330e9a8a317.json`.

The first production slice is `ThawGraphFile` and
`thaw-graph <game.0> -o <directory>`. It preserves every original numbered
member under `member_NNN/original.bin`, emits graph/source provenance for
every member, and exports PNG/media/byte-string/palette artifacts only from
fully parsed members. Unsupported type or external-table bindings remain
explicit partial results; malformed records in the supported grammar fail
before any output is installed. Reference records retain serialized tag
offsets, local node IDs and null/new/local/unresolved scope. PNG variants
snapshot their original palette result while preserving native retained
template behavior. JSON uses source generation, and all destinations pass
source-alias preflight before transactional writes. Input, node/reference,
nesting, image-pixel, encoded-PNG and JSON budgets are enforced.

The first 22 tests passed in the coordinated 150-case run with zero skips.
Corpus goldens cover every decoded scalar,
array value, source offset, payload hash, root binding and PNG/palette/RGBA
result in all 17 supported members for all eleven imported packages.

Actual CLI exports of both releases passed with reflection-based JSON
serialization disabled in the application. They preserve 42/41 original
members and export 17 complete graphs, 11 PNGs and four MIDI payloads each,
producing 821/814 total artifacts. The independent read-only verifier
`tools/research/mobile-jamdat/verify_thaw_export.py` matched every bundle,
member, graph, node and ordered-reference field, every output filename and
binary byte, all reconstructed PNG bytes and Pillow RGBA hashes, and the
MIDI track boundaries. All 38/85 source-file fingerprints remained unchanged.
Reports are `TestOutput/thaw-graph-cli/0548febde51e-verification.json` and
`TestOutput/thaw-graph-cli/1330e9a8a317-verification.json`.

The next production slice follows the remaining typed `i`/`h` constructors
without executing runtime mutations. It closes 24/23 members with 32 PNGs
each; every newly completed member has an empty dependency-metadata list.
`NativeFields` preserves ordered names, source offsets, exact storage kinds,
signed values, raw boolean bytes and local object bindings. Field names use
the audited 1.2.67 symbols; the 1.0.83 constructors have the same ordered
storage layout under different obfuscated names. This extension's actual
CLI exports passed both releases: 24/42 and 23/41 complete graphs, 32 PNGs
and four MIDI payloads each, producing 861/854 artifacts. Every typed field,
ordered reference, PNG/BIN/MIDI byte and Pillow RGBA hash matched the
independent verifier; all 38/85 source fingerprints remained unchanged.
Reports are under `TestOutput/thaw-graph-native-cli/`. The extension's
coordinated tests passed. Font lookup type 9
stores its allocated short-array length and first serialized short; the
remaining initial zeros are preserved, and later font-index filling is not
executed. Types 9/11/21/22 share a four-million integer-element budget checked
before allocation, including tiny fixtures that exercise cumulative limits.
The CLI additionally caps the whole batch. PNG snapshots, decoded pixels,
native fields and references have separate aggregate bounds.

| Types | Additional serialized layout |
|---|---|
| 1/4/5/6 | Image widget / ordered container / base object plus three shorts / container with selection links |
| 8/9/10/11 | Font binding / initial lookup allocation / short-table and image binding / eight-short glyph records |
| 14/15/16/18 | Image overlay / selectable overlay / text and font binding / overlay container |
| 19/20/21 | Event list / action binding and signed operation byte / compact short array |

Unresolved external tables still stop at the first reference in this slice
and are never guessed as local node IDs. Typed graph closure alone does not
establish level placement, draw order or animation timing.

### THAW external root-table source proof

`tools/research/mobile-jamdat/resolve_thaw_graph.py` follows the two audited
`i.class` profiles and rejects an unknown class SHA or mismatched member
count. `i.a(byte,boolean,l)` maps native resource keys to bundle members.
In 1.2.67, helper `i.a(int,l)` bytecode 25–95 supplies keys `[8,3,2,5,0]`;
1.0.83 supplies `[7,3,2,4,0]` at the same helper offsets. Both map to ordered
members `[3,4,8,9,selected-game-language]`. Helper `i.b(int,l)` supplies the
single image-root table from member 19 (key 15/14 respectively). The graph
reference reader walks these root tables in order, subtracting each table's
root count before trying local allocation slots. Roots and allocated nodes
are therefore distinct index domains.

| Dependent members | External member order |
|---|---|
| 2 | 3, 4 |
| 7, 12–15, 17, 20–21, 31–32 | 3, 4, 8, 9, selected game-language |
| 16 | 3, 4, 9 |
| 22 | 3, 8, selected game-language |
| 25, 27, 29 | 19 |
| 9 | selected UI-language, then member 33 only in 1.2.67 |
| 30 | 3, 4, 8, then member 33 only in 1.2.67 |

Native language selector 7 chooses UI/game language members 10/11 in both
profiles. Selectors 3 and 6 choose 34/38 in 1.2.67 or 33/37 in 1.0.83;
selectors 4, 5 and 8 select the next first, second and third pair respectively.
The resolver retains the selector, complete key-to-member map, ordered
external root tables and explicit member/node bindings. Every member's
serialized dependency-table count matches its source caller's table count.
The independent resolver closes all 42/41 members for every selector 3–8,
recovering 146/151 PNGs. The separately bounded production resolver passed
its coordinated build and all 113 focused tests, including the 498 complete
member digests described below.
All-field/member-binding reports for selector 7 are
`TestOutput/thaw-graph-resolved-0548febde51e.json` and
`TestOutput/thaw-graph-resolved-1330e9a8a317.json`.

`thaw-graph <game.0> --resolve --language-code 7 -o <directory>` loads the
adjacent `i.class` through a bounded reader, checks its audited SHA, and
resolves every member using that profile's exact resource map. Unknown
profiles, mismatched member/table counts, forward or out-of-range local
references and unresolved member bodies fail before output installation.
The bundle manifest records profile, loader SHA, native selector and full
resource-key mapping. Each graph records ordered external root tables;
root, object-field, palette and template bindings identify their owning
member explicitly. A null member ID with a non-null node ID denotes the
current member. External reference tags count table roots before local
allocation slots, including null roots. Cross-member palette templates are
shared internally while exported images remain immutable snapshots of the
palette result at construction time.

The full resolver enforces aggregate image, PNG-byte, integer-element,
node, reference and native-field budgets across the bundle, and supports
cancellation. Eighteen additional tests cover root-slot ordering, null
roots, cross-member palette snapshots, field owners, invalid table/reference
bounds, wrong loader profiles, source-safe CLI failure paths and all six
native selectors. The independent golden stores 498 complete-member field
and binding digests (83 members across six selectors), without embedding
the original proprietary assets.

The actual reflection-disabled CLI also passed independent complete export
verification for both releases using native selector 7: 42/42 complete
graphs, 146 PNGs, four MIDI payloads and 1,102 files for 1.2.67; 41/41,
151 PNGs, four MIDI payloads and 1,105 files for 1.0.83. Verification compares
all graph, native-field, reference, root and external-table metadata; all
original member and asset bytes; decoded PNG RGBA; and exact MIDI container
boundaries. All 38/85 immediate source-file hashes remained unchanged.
Reproducible checks use `verify_thaw_export.py` with `resolve=True`; reports
are `TestOutput/thaw-graph-resolved-cli/0548febde51e-verification.json` and
`TestOutput/thaw-graph-resolved-cli/1330e9a8a317-verification.json`.

The next rendering entry points are already identifiable from static code.
Members 25/27/29 have an authored level container at root 0, with 422/213/268
serialized child placements in 1.2.67. `i.a(h,m)` appends an attached child
at the tail (bytecode 115–144), first detaching any earlier parent/link.
`i.a(t,h)` then visits that linked order and calls each visible child's
`m.b(t)` (bytecode 0–29). The base shorts are x, y, width and height: the
`u.b(t)` rectangle and `h.b(t)` image paths pass them in that order.
Containers translate by `(x-h.ao, y-h.aH)` and optionally intersect the clip
before visiting children (`h.b(t)` 1376–1614). Type-1 image objects crop or
repeat their authored image depending on `h.q`/`h.bJ`; type 5 supplies an
RGB fill rectangle. Zero-sized authored rectangles remain zero-sized at
this serialized boundary; any later sizing mutation must be separately
traced.

The type-10 `s` object binds one image and a type-11 table of eight compact
shorts per frame. `s.a(int,t,short,short)` proves their order as source x/y,
source width/height, destination x/y offsets, then logical width/height;
the final two are returned by its dimension getters. Type-14 widgets call
this frame draw using authored `h.d` at `h.b(t)` 56–86. This provides an
entry point for sprite frame export without inventing an animation clock.
Action execution and authored event timing remain a separate source trace.

### THAW authored containers and sprite crops

`ThawSpriteFile`, `ThawSceneRenderer` and `thaw-scene <game.0> -o <directory>`
now implement the source-proven drawing boundary above. Coordinated CLI and
Windows builds passed with warnings only; the focused tests also passed,
including both complete art corpus cases and the native modulo regressions.
The command resolves the
audited loader profile, retains every original member and complete graph,
and exports three authored level views with every ordered placement and
raster draw. The defined viewport is the root's authored `(x,y,width,height)`
before action/layout mutations; uncovered pixels remain transparent. This
retains source coordinates and does not select a gameplay camera.

| Profile | Member | Viewport x/y/width/height | Child placements | Raster draws |
| --- | --- | --- | ---: | ---: |
| 1.2.67 | 25 | 0 / 0 / 2760 / 393 | 422 | 1,122 |
| 1.2.67 | 27 | 0 / 0 / 2734 / 380 | 213 | 665 |
| 1.2.67 | 29 | 0 / -20 / 1500 / 470 | 268 | 603 |
| 1.0.83 | 25 | 0 / -100 / 2760 / 493 | 422 | 1,167 |
| 1.0.83 | 27 | 0 / 0 / 2734 / 380 | 221 | 673 |
| 1.0.83 | 29 | 0 / -20 / 1500 / 470 | 253 | 588 |

These counts come from the independent source-derived
`render_thaw_container.py`. Its complete placement/draw reports and rendered
beach, street and warehouse views are under
`TestOutput/thaw-container-reference/{0548febde51e,1330e9a8a317}/`. Static
`h.b(t)` draw branches are equivalent across profiles after obfuscated field
renaming: image repetition is at 846–1375 in 1.2.67 and 1082–1613 in 1.0.83;
container translation/clipping is at 1376–1614 and 843–1081 respectively.
Both repeat flags enter the same two-axis tile loop. The implementation
preserves its source phase, short casts, partial tile dimensions and the
native column-progress reset after whole leftmost columns are culled.
`j.a(SSSSZIII)` proves RGB fills and `i.a(t,SSSSSS,t)` proves image-region
clipping; neither scales the source image. All 297 reconstructed PNGs use
only alpha 0/255. Untraced widget types, intermediate-alpha rendering and
repeated-child reparenting fail explicitly.

The two profiles contain 19/16 type-10 banks with 2,095/2,078 frames, including
four intentional empty font-space frames each. Frame crops cover only
356,518/358,280 pixels in total. Source x/y/width/height, destination offsets,
and logical dimensions remain distinct; PNGs contain the nonempty source
crop and empty frames have metadata with no PNG. `s.a(int,t,short,short)`
has identical eight-short semantics in both profiles. The frame table
itself supplies no clock. Action/event execution and animation timing remain
separate work.

`thaw_art_goldens.py` generates independent goldens for all 4,173 frame
records and RGBA hashes, plus six full scene pixel hashes and ordered
placement/draw digests. Synthetic tests cover clipping, visibility and draw
order, native repeat edge cases, coordinate wrapping, empty resources,
explicit unsupported paths and cancellation. Lower-only test limits check
canvas allocation, aggregate frame pixels, traversal operations and total
raster work with tiny inputs. The CLI checks its combined scene/frame
sixteen-megapixel budget before rendering, uses generated JSON metadata,
and preflights every output alias against all original files before writing.

Actual `thaw-scene` runs passed independent checks for every field and decoded
pixel in both releases: 2,179 and 2,160 artifacts, including all 83 original
members with complete graph JSON, 4,173 frame records and six scene views.
All 38 and 85 immediate source files retained their hashes. Reports are
`TestOutput/thaw-scene-cli/{0548febde51e,1330e9a8a317}-verification.json`.
`verify_thaw_scene_export.py` reproduces the complete original-byte, graph,
sprite, ordered placement/draw and RGBA comparison against the independent
Python reference.

The type-14 loader also calls `i.a(int,h)` (bytecode 0–35), which applies
the signed Java remainder by sprite-bank frame count and updates the runtime
logical size. Rendering retains this frame normalization; a negative remainder
or empty bank is invalid. The original serialized rectangle remains explicit
in placement metadata and does not clip a type-14 frame draw. Three focused
fixtures check external image ownership, offsets, positive modulo, a divisible
negative index, and rejection of a negative remainder.

### THAW animation track source recovery

`inspect_thaw_tracks.py` now independently decodes source-bound key tables,
with complete reports at `TestOutput/thaw-tracks-{0548febde51e,1330e9a8a317}.json`.
The type-21 short array begins with seven shorts: key count, track count,
component count, storage bytes per component (1 or 2), fractional bits,
interpolation selector and loop period. Key times follow, then values in
track/key/component order. One-byte values pack signed high/low bytes into
shorts; an unused final low byte is retained explicitly. Two-byte values are
signed shorts. All examined tables close at the exact calculated size, all
key times increase strictly, and every nonzero loop period exceeds its final
key time. All authored interpolation selectors are zero (step selection).
`a.a(int,int)` also has a separately traced linear branch; it is not needed
to decode these authored tables.

Times are milliseconds: `THAW.run` supplies `System.currentTimeMillis()`
minus its start/pause adjustment to `i.a(long,r)` (450–464), which computes
the previous-time delta and passes it to `k.a(int,int)` (0–18, 130–143).
The latter advances its clock with the serialized 16.16 speed multiplier.
`a.a(int,int)` applies the optional table period, selects keys, decodes
components, shifts to 16.16, then invokes its target property setter.
Property 7 on a frame widget reads the first channel and routes it through
the same modulo frame setter (`h.b(int,bool,e)`, 0–29).

Both `h.m()` profiles load exactly 32 skater tables from member-18 roots
16–47: 282 authored key times per release. Seven generated numbered parts
bind sprite roots `[2,4,6,5,3,6,7]` and track channels `[6,5,1,3,4,2,0]`.
Creation and linked draw order is `[0,1,2,3,5,4,6]`. Each part's action comes
from root `9+part`, and native animation selection replaces all seven action
tables together. Positive native direction adds half the sprite-bank count
before frame normalization. Raw key values can exceed the smaller 46-frame
bank, so modulo is essential here. Part semantics are left numbered rather
than inferred from their images.

1.2.67 additionally binds seven prop/UI actions to five distinct tables,
adding 42 key times; 1.0.83 has only the seven skater action objects. The
independent `render_thaw_skater.py` produces all 564 key poses per release
in both native directions, with exact ordered draw tuples and RGBA hashes.
Its first-key contact sheet and pose report are under
`TestOutput/thaw-skater-reference/{0548febde51e,1330e9a8a317}/`. These are
isolated composites of all seven tracks on their source logical 140×110
canvas. Runtime effect visibility, shadow placement and gameplay transitions
remain outside that definition. The production table sampler and isolated
pose export now compile and pass actual command checks; this does not
establish complete runtime scene/action playback support.

`ThawAnimationFile` preserves every table header, key, channel,
unused packed tail byte, action binding and seven-part constructor binding.
Its sampler accepts signed milliseconds and implements native period
normalization, endpoint holding and 16.16 conversion. The source linear
branch uses signed integer weighted sums with half-distance rounding before
Java-style division; synthetic cases cover negative values and interpolation
across the loop seam even though the current corpus uses only step tables.
An independent second review matched `a.a(int,int)` offsets 44–69,
71–85, 139–164, 178–262 and 280–295, plus the packed channel helper
`i.a(int,int[],int,short,short[])` offsets 0–107.

`thaw-animation <game.0> -o <directory>` defaults to all authored
key times in both native directions. `--sequence-index 0..31` selects one
sequence; `--milliseconds <signed-int>` samples a specified time. It emits
numbered PNG poses, complete original members/graphs and `animation.json`
with all table/part metadata and each ordered draw's source bank, image,
action, channel, sampled value, frame index, crop and local destination.
Both source skater roots are `(0,0,140,110)`; the manifest retains their
authored origin and the isolated canvas uses local crop offsets. The
generated parent/root translation cancels in this local view.

The CLI requires audited `h.class`, `a.class`, `k.class` and `THAW.class`
hashes in addition to the graph resolver's `i.class` gate, and records those
caller hashes. The eleven packages contain four `THAW.class` revisions:
each profile has its standard revision and a Motorola variant. Static
`javap` comparison proves the latter changes only the owner of `repaint`
and `serviceRepaints` from `Canvas` to `FullCn`; all scheduler and other
main-class instructions match. Both exact hashes per profile are allowed.
`audit_thaw_animation_callers.py` reproduces this comparison and records
every package/class hash in `TestOutput/thaw-caller-audit/audit.json`.
Each class read is capped at one MiB. Unknown, missing or
oversized callers fail before outputs. Aggregate parsing is limited to
40,000 keys and 100,000 decoded values before allocation. A whole export is
limited to 1,024 poses and sixteen megapixels before rendering, with shared
100,000-draw and 64-megapixel raster budgets. JSON is capped at 64 MiB and
every planned output is checked against source aliases before writing.

`thaw_animation_goldens.py` regenerates all table/action/root metadata and
1,128 pose pixel/ordered-draw digests independently from original bytes.
`verify_thaw_animation_export.py` checks actual command output against that
reference, including custom signed times, every original graph field,
decoded PNG pixels, caller provenance, artifact closure and unchanged
source hashes. The CLI/test build passed with zero errors and 21 warnings.
All 58 focused animation/MIDI renderer tests passed without skips, including
the complete animation goldens and caller revision tests. The following Windows
integration build passed with zero errors and eight warnings; no frame rate or
runtime visibility behavior is inferred.

All four actual `thaw-animation` invocations passed independent verification
on the compiled app, including its disabled JSON reflection configuration:

| Package prefix | Selection | Poses | Artifacts | Unchanged source files |
| --- | --- | ---: | ---: | ---: |
| `0548febde51e` | 1.2.67, all authored keys | 564 | 649 | 38 |
| `1330e9a8a317` | 1.0.83, all authored keys | 564 | 647 | 85 |
| `455cf2538c73` | Motorola 1.2.67, sequence 2 at -1 ms | 2 | 87 | 38 |
| `354c7953a710` | Motorola 1.0.83, sequence 3 at -2147483648 ms | 2 | 85 | 85 |

These 1,468 artifacts cover 1,128 authored poses plus four signed-time
samples. Every table, channel, action, constructor binding, ordered draw,
original member byte and complete graph field matched the independent
source-derived reference; every PNG matched its decoded RGBA hash. Reports
are `TestOutput/thaw-animation-cli/<package-prefix>-verification.json`.

### Authored scene sprite actions at explicit times

`ThawSceneAnimationFile` and `thaw-scene --milliseconds <signed-int>` add
bounded sampling of the five authored prop frame targets in 1.2.67. This
slice passes both actual signed-time command checks and all focused THAW tests.
The Windows integration build passed with zero errors and eight warnings. Scene members
25/27/29 have type-19 clock roots 509/284/327. Their serialized clocks all
start at zero, are unpaused and have 16.16 speed 65536. Ordered clock children
target sprite widgets 504, 278/283 and 322/324 respectively. Their type-21
tables have 8/5/24 keys and loop periods 1500/600/3000 milliseconds. 1.0.83
has no authored scene clock roots; an explicit time leaves its static views
unchanged and records that absence.

The graph field `e.enabled` and existing animation property `RawEnabled`
retain a historical name for compatibility. Static `i.a(c,e)` →
`i.a(bool,e)` proves the byte selects **absolute versus relative property
mode**, rather than action enablement: nonzero keeps `e.g=0`, whereas zero
sets `e.g=1`. The value-copy helper `i.a(int[],int,e)` adds captured initial
property values only in the relative case (16–35). All five prop and seven
skater actions are absolute. The two null-target member-33 UI actions are
relative, not disabled. This semantic correction changes no previously
validated pixels or serialized raw fields.

The timed scene path validates action targets against the full authored
placement tree, retains clock/action child order and requires the audited
normal clock configuration and absolute property-7 frame setters. Other
clocks, relative actions and other properties fail explicitly. It samples
through the shared millisecond table reader and supplies a separate frame
override map to the existing renderer; later actions on a repeated target
win in native clock order. Original graph frames and placement rectangles
remain unchanged. Selected frame dimensions, offsets, sampled values and
clock provenance appear in the optional `timing` manifest field. Default
exports retain their existing JSON shape.

`render_thaw_timed_scene.py` independently covers 61 key/boundary/signed-time
samples and all 18 distinct resulting scene views (15 animated 1.2.67 views,
three static 1.0.83 views). Its golden preserves every clock/table/action and
sample field, full scene RGBA hashes and ordered placement/draw digests.
Synthetic cases cover absolute sampling, loop normalization, clock-order
replacement, unchanged source fields, absent clocks, unsupported clock or
property modes, invalid targets/channels, aggregate action limits and
cancellation. `verify_thaw_scene_export.py --milliseconds` checks the actual
timed export against this reference, including all original graph and sprite
artifacts and exact animation caller hashes.

Both actual `thaw-scene --milliseconds -1` exports passed independent
verification using the compiled app with reflection-based JSON disabled:

| Package prefix | Timed actions | Sprite frames | Scene views | Artifacts | Unchanged source files |
| --- | ---: | ---: | ---: | ---: | ---: |
| `0548febde51e` (1.2.67) | 5 | 2,095 | 3 | 2,179 | 38 |
| `1330e9a8a317` (1.0.83) | 0 | 2,078 | 3 | 2,160 | 85 |

Every timing field, caller hash, original member byte, complete graph field,
sprite RGBA buffer and ordered scene placement/draw digest matched. The
older release's three explicit absent clocks preserved its static scene
pixels. Reports are
`TestOutput/thaw-timed-scene-cli/<package-prefix>-verification.json`.

The source-bound full graph census additionally closes prerecorded-video
applicability for these two THAW profiles. `inspect_thaw_media.py` parses all
44 Java class files without executing them: only `c.class`/`i.class` mention
media interfaces, limited to MMAPI MIDI playback and volume control; neither
profile references video control or a video MIME type. All 83 graph members
close and their eight media payloads are the four known MIDI files repeated
between profiles. All 297 reconstructed PNGs and both loose icon PNGs lack
APNG chunks. Thus no
prerecorded movie payload remains in the examined THAW resource/loader
schemas. This does not replace sprite or event animation support. The
detailed report is `TestOutput/thaw-media-census.json`.

## THUG Screen engine: confirmed sprite binding

Representative package:
`0694a1e2d11472592ff7e39b04e9f22c639e75ab8e9780c43fdc1b2e3612d2f3`,
under `Tony Hawk's Underground (J2ME - Variants)/Variants/<hash>/Contents/THUG/`.
The Level Pack representative is
`85a179b553289d8351f4a1b0081af491ce1236daa7a4baa64463e80b871f3b1f`,
under its own build directory and `Contents/THUG_LevelPack/`.

| File | THUG SHA-256 | Level Pack SHA-256 |
|---|---|---|
| `Screen.class` | `a9019b65807149cbd2d89612a74f7188d5bf089ce5b0ee7f68e015fd12871e2d` | `e2a230764e4ac6ec288e9cf839f433c8f64f9db3e3615045b2874f162f9f2904` |
| `anim.anm` | `c1c4328c64e1e32b2e55730757f54158a69ecc4500b9d4411edde5d351ceb739` | Same |
| `anim0.spr` | `bbc1837f66d0e8cef09fa463af035ec5efa81d17a97b98e68063c8b25c579dd6` | `4baeefab8d624915567235a1791095b97865e6942cb8963cc99bf399c622fc72` |
| `anim0.pal` | `377f1df94625421831641271a141242918a019a68ade26dc92569b47522dadfd` | `a38bf23949214f812bdd5b66f37fef46a3b597dddb87811a801864e5acc9e56e` |

`Screen.a(String,String,String,String,String,String)` is the sprite loader.
Its call at bytecode 803–815 supplies `anim.anm`, empty string, `anim1.png`,
empty string, `anim0.spr`, `anim0.pal`. Reads use **little-endian** 16-bit
integers (`Screen.b(InputStream)` and the short-array reader prove this).
The high byte in the stream helper remains signed: allocation lengths are
positive signed LE16, not arbitrary u16 extents. ANM/SPR/PAL parsing rejects
lengths above 32767 even if an unsigned interpretation would close the file.

- `anim.anm`: four LE u16 values `{1551, 0, 595, 679}`, followed by exactly
  1551 bytes. The final three values are offsets within that body. Offset 0
  starts **85 records of seven bytes** (`85 * 7 = 595`). The remaining
  animation table and command regions are described in the implementation
  section below.
- Sprite record: `{u8 x, u8 y, s8 width, s8 height, s8 originX,
  s8 originY, u8 source}`. The drawing method reads each field explicitly.
  Nonpacked records use x/y to select rectangles in their source image.
- For `source >= 128`, the loader **overwrites** x/y with a little-endian
  byte offset into the SPR body. It starts at zero and advances by
  `width * height` for each packed sprite in record order. Original x/y
  bytes are not the offsets used at runtime.
- `anim0.spr`: LE u16 `25011` followed by exactly 25011 raw palette indices.
  There are 56 packed sprites; their areas sum to **exactly 25011** for all
  five THUG packages and the Level Pack package. Maximum index is 107 in
  THUG and 126 in Level Pack; the runtime uses signed Java bytes as indices.
- `anim0.pal`: LE u16 byte length `512`, followed by 256 LE u16 colors. The
  loader's short-array helper divides the byte count by two; the header is
  not a count of colors. Rendering passes these values directly to Nokia
  `DirectGraphics.drawPixels(short[], ..., 4444)` with transparency enabled.
  The color words use ARGB4444. PNG export expands each nibble to eight bits
  and preserves alpha; visual and byte-level checks are described below.

Relevant bytecode: sprite-loader offsets 7–66 read ANM; 81–110 read SPR;
126–262 rebuild packed offsets over 85 records; 282–308 load PAL. Drawing
method `a(DirectGraphics,int,int,int,int)`, offsets 11–102 read each record;
113–143 resolve packed offsets; 508–591 expand indexed colors and call the
4444 pixel API. `source == 1` draws from `anim1.png` at offsets 422–460.

The `.mod` files here are **level tile/module metadata**, not MOD music.
For example, `street.mod` starts `64 04 02 08` and is 1101 bytes; the
resource is loaded along with `street.png`. `levels.lvl`, `objects.obj`,
`objects.dat`, `piperight.dat` and `voiture.dat` belong to level/gameplay
state. `Screen.a(String,int,String)` is an entry point for that work.
The `.ott` resources use Nokia's byte-array Sound API with format argument 1;
the resource census and loader evidence are below. No audio decoder is
established by the scene or sprite work.

### Implemented Screen sprite and animation reader (2026-09-05)

`ThugSpriteFile.Read(AssetSource)` binds `anim.anm` to `anim0.spr`,
`anim0.pal` and `anim1.png`; it supports filesystem and archive companion
lookup. `Parse(byte[],byte[],byte[],byte[])` provides the same parser for
buffer consumers. `ThugSpriteRenderer` produces relative animation frames.
The `thug-sprites` CLI accepts an ANM path or its immediate resource
directory and writes individual sprite PNGs, per-tick animation PNGs and
source-generated JSON manifests. The command preflights all programs and
reports unsupported commands or control ordering instead of dropping them.

There are 85 sprite records: 47 source-128 and 9 source-130 packed sprites,
27 source-1 PNG rectangles, and two zero-size source-0 placeholders (indices
2 and 76). Thus 83 nonempty PNGs export. Empty records remain in the JSON
manifest. The high source bit selects the packed path; source 130 uses the
same palette/index path as 128.

The PNG rectangles require an additional native color conversion. The
sprite loader calls `Screen.a(String,short,int,int)` with key `3855`
(`0x0F0F`). This method reads pixels through Nokia `getPixels(...,444)`
(RGB444), then sets alpha nibble `0xF` on every word except that magenta
key. Bytecode offsets 180–202 establish RGB444; 213–262 establish keying.
The reader quantizes each PNG RGB channel to its high nibble, keys magenta,
then expands nibbles to RGBA8. Exporting unmodified PNG rectangles would
retain magenta backgrounds and a different native color precision.

The ANM body regions are completely accounted for: bytes 0–594 are the
85 sprite records, 595–678 contain **42 little-endian u16 absolute body
offsets**, and 679–1550 contain 218 four-byte command records. All six
imported Screen-engine packages share this ANM byte payload. The animation
entry selector is `Screen.n(int,int)`, bytecode 20–63. It does nothing if
the target animation is already active (bytecode 0–11); that matters for
the transfer command below.

`Screen.h(int)` executes one animation update in this exact order:

| Command | Byte layout / behavior | Java bytecode offsets |
|---|---|---|
| `FB` | `FB andMask orMask xorMask`: update object flags, advance four bytes | 7–91 |
| `FF` | `FF targetLo targetHi unused`: jump to absolute ANM-body command offset | 94–145 |
| `FE` | `FE animationIndex recordSkip unused`: select animation, then advance its stored PC by `recordSkip * 4` | 146–206 |
| `FD` | Delete/deactivate the object; stop this update | 207–230 |
| `FC` | Keep the previous sprite, advance four bytes and return | 231–258 |
| `<85` | `spriteIndex signedDeltaX signedDeltaY eventFlags`: select sprite, add deltas, advance four bytes | 259–347 |

This is an ordered chain of conditional handlers, not an unrestricted
opcode loop. In particular, a jump into `FB` is not processed as another
flags operation during the same update. The reader rejects control ordering
which would reach an invalid sprite index. For an `FE` transfer to the
already active animation, the increment applies to the prior stored PC,
because `n(int,int)` does not reset it.

Object flag `0x04` mirrors the sprite and negates delta X. Sprite drawing
uses `x - originX` normally or `x + originX - width` when mirrored, and
`y - originY` vertically (`a(DirectGraphics,int,int,int,int)`, 148–186).
`g(int)` computes screen coordinates from object X/Y and a constant depth,
camera and object-type offset; its bytecode 0–75 confirms that these
animation X/Y deltas directly affect screen pixels when those other values
are held fixed. The preview renderer therefore preserves relative movement,
origins and mirroring, with a common transparent canvas per program.

The fourth frame byte is **not a duration**. `h(int):int` reads that byte,
and the gameplay update tests bit `0x20` (bytecode 881–892 of
`a(Graphics,DirectGraphics)`) to trigger trick/gameplay events. Manifests
preserve it as `eventFlags`. No native playback rate is assigned to the PNG
sequence. Full object visibility flags, game events, collision, camera and
depth movement are outside this animation interpreter.

Tracing starts with flags zero and no caller-supplied sprite, and stops at
a repeated `(PC, active animation, flags, sprite)` state or deletion. The
cycle start and relative displacement are retained. `FC` before any sprite
selection remains explicitly unknown and renders transparent; callers can
supply the initial sprite through `TraceAnimation`. This avoids inventing
an object type for a keep-current-sprite program. With those initial
conditions all 42 programs close, producing 241 ticks per package. Their
tick counts in table order are:

```text
2,2,6,3,3,2,4,4,6,4,4,4,4,17,4,4,4,10,10,14,4,4,4,16,
2,2,2,2,2,3,3,3,2,4,4,10,10,9,9,9,17,9
```

Independent Python/Pillow reference decoding produced these golden hashes
over concatenated sprite RGBA buffers in sprite-index order, including no
bytes for the two empty records:

| Asset family | Copies | Aggregate sprite RGBA SHA-256 |
|---|---:|---|
| THUG Screen | 5 | `ccb4c85a1ab16aecddce366f1823946b654d7108807ddb510f2a4604020d49d3` |
| THUG Level Pack Screen | 1 | `8a43db554519f736059b77b7c160d288ae488c3ec96f21b4c2add735b63d0216` |

THUG sprite 0 is 20×27 and has RGBA SHA-256
`3c971064ca74d6f9475357665680a7833b4f07d210b56ac710e232fbc55d574b`;
the Level Pack equivalent is
`3a1124a8c30a927fb364a12b4f57a3d03d9561cd4edf5c90711d2bfc887d8520`.
The shared source-1 sprite 1 has RGBA SHA-256
`8c36ae64675b1ec0e628893619742fa9f7c95c4a22068b52d44cfbe73f2df445`.
Contact sheets in `TestOutput/thug-sprite-reference/` were inspected: the
result shows coherent ramps, rails, car, props, pedestrians and animated
skater poses, with transparent backgrounds. Golden corpus tests pin all
sprite bytes and every program's tick count; synthetic tests independently
cover jumps, transfers, mirroring, event-byte retention, caller-state holds,
deletion and malformed bounds. The temporary reference probe is not a
durable tool because its result now lives in C# and tests.

### Implemented Screen level modules and object placement

`ThugLevelFile.Read(AssetSource)` resolves `levels.lvl` with its module,
image, object, type and sprite companions. `ThugLevelRenderer` exposes tile,
backdrop and object layers plus a composed authored-scene preview. The
`thug-scene <levels.lvl or resource directory> -o <directory> [--tick N]`
command writes each level's layer PNGs and source-generated `scene.json`.
This complements `thug-sprites`; it does not simulate the game loop.

`a(String,String,String,int)` loads an 8×8 tile sheet, a `.mod` module
table, then one level from `levels.lvl`. Its bytecode 22–169 converts the
sheet into contiguous tiles; 180–257 reads module records. `street.png`
and `beach.png` are 128×80, or 160 tiles each. THUG `street.mod` has
100 modules and is exactly 1,101 bytes; `beach.mod` has 62 and is exactly
683 bytes. Layout: `u8 count`, then `count` records containing
`u8 width=4, u8 height=2, u8 bits=8, eight u8 tile indices`. Each module
therefore draws at 32×16 pixels. The loader ignores the first two fields
and always reads eight indices. Its historical bit-depth helper simply
reads bytes, and the corresponding flush helper is a no-op in this build.

`levels.lvl` is a concatenation of five records with no outer count:
`u8 marker=1, u8 moduleWidth, u8 moduleHeight, u8 bits=8`, followed by
`moduleWidth * moduleHeight` module IDs. THUG record offsets are
0, 1604, 2733, 5337 and 7341; dimensions are 80×20, 75×15, 130×20,
100×20 and 130×20. EOF is exactly 9945. Its SHA-256 is
`154105227160c14c0a3ab4905f80c45e870fb6b55f15009e592aded1fe0d8852`.
The Level Pack instead has dimensions 50×20, 80×20, 80×20, 80×20 and
80×20, at offsets 0, 1004, 2608, 4212 and 5816, with EOF 7420 and
SHA-256 `2cc805cac37437eb8af67e9a0fd5ff387d5610fc4a8dd9a134d0a80c1be5d91d`.
The main loader explicitly selects beach modules for one-based levels
1/3/5 and street modules for 2/4 (`Screen` main-load bytecode 904–946).
The Level Pack changes the themes and branch polarity: Garden (29 modules)
for one-based 1/3/5, Frisco (45 modules) for 2/4, explicitly selected at
its main-load bytecode 902–946. It does not contain Beach/Street resources.
Module-within-tile indexing is `moduleIndex * 8 + localY * 4 + localX`.
Independent background-only rendering closes all ten maps against their
selected module and tile indices. THUG's first 2560×320 background has
RGBA SHA-256 `c1d524e5322bc0cb609c9b9fe3d5cdaf34b1e17206d6a3efd7c2fd2dedfb8023`;
Level Pack's first 1600×320 background has
`4f81948d7129ec1ef9d8c8e22d0c34942287e7d544d5170489ba4f05e79fcbae`.
These raw layers preserve transparent magenta RGB beneath alpha zero.

`objects.obj` also contains five concatenated tables: `u8 count`, followed
by `count` eleven-byte object records. Each record is
`s8 type, s8 flags, s16LE X, s16LE Y, s16LE depth, s8 paramA, s8 paramB,
s8 paramC`. THUG counts are 55/75/96/92/95, at offsets
0/606/1432/2489/3502, closing exactly at 4548; SHA-256
`24408b121ba386694b41630637d95e59dde08e320c723c4557e427221c18466d`.
Level Pack counts are 40/66/66/72/76, at offsets 0/441/1168/1895/2688,
closing at 3525; SHA-256
`2b746f47529433b0537c34ae7dc7db2762c41658a65c7c7282562d5fa8be8218`.
The object loader is `a(String,int,String)`, bytecode 251–757. Its shared
`b(InputStream)` combines an unsigned low byte with a **signed** high byte
times 256, preserving negative object coordinates.

`objects.dat` begins with a positive LE16 byte length (288), then 36
eight-byte object-type records. The object constructor adds signed type
record byte 7 to Y when signed byte 1 is nonzero. Projection `g(int)` is
`screenX = X - depth - cameraX + viewportX` and
`screenY = Y + depth - cameraY + viewportY + levelPixelHeight + type[1]`.
The exported record preserves raw Y and the constructor-adjusted Y separately.
Raw coordinates, flags, three parameters, file offset and all eight type
fields remain available even when the native visibility test hides an object.

The loader selects animation 0 for type 0 (the player), animation 37–41 for
types 27–31, and animation 1 otherwise. It ORs flag `0x80` into type 0 and
`0x02` into types 33/35. The constructor initializes current sprite to the
object type for animation 1 and otherwise leaves the zero-initialized sprite.
`ResolveObjects` applies an isolated animation update from exactly that
state: tick 0 is the first `h(int)` call, not a guessed time in seconds.
It preserves per-tick events without applying gameplay reactions. The
recorded animation cycle supplies repeated displacement for later ticks.

`a(DirectGraphics)`, bytecode 147–296, stably sorts non-player objects by
ascending depth, then X. Offsets 299–675 insert the player by comparing its
depth to each object's `depth + type[6]`, scanning backward. Types
1/4/5/16/17 subtract `type[7]` unconditionally; 3/6/12/15/18 subtract it when
`playerX > objectX-type[2]`; 10/11/13/14 use
`playerX > objectX-type[2]+type[3]`; 7/8/9 do not subtract it; other types use
`playerX > objectX`. This authored-object ordering is implemented. Drawing
tests `(flags & 3) == 0` at offsets 700–709 and uses the sprite's signed
origins and flag-4 horizontal mirroring.

THUG actively loads `bg{oneBasedLevel & 1}.png` with vertical anchor 120.
`f(int,int)`, bytecode 0–102, resolves the image and first/last fill colors;
`l(int,int)` uses arithmetic shifts for backdrop X=`cameraX >> 2` and
Y=`(cameraY-120) >> 2`. `b(Graphics,DirectGraphics)` wraps X, draws the image
strip at minus that Y, then fills above/below it. The backdrop image is
opaque RGB444; its fill-color helper `a(short)` uses the distinct expression
`nibble*16+15` per channel, while image pixels expand as `nibble*17`.
The overview repeats the strip beyond the native viewport width; its
manifest identifies that presentation extension.

Level Pack still ships `bg0.png` and `bg1.png` (128×62), but the complete
private/public `Screen` disassembly has no backdrop loading method or draw
call. Its main loader proceeds directly to the tile load, and its frame
renderer starts with tiles. An unused constant-pool string is insufficient
to attach a layer. Accordingly its scene backdrop is null; those unused
images remain independently accessible through general image support.

The independent Pillow reference renders ten distinct maps with 733 authored
objects (413 THUG, 320 Level Pack). Across the five identical THUG resource
copies plus Level Pack, the parser retains 2,385 object records and 30 maps.
Every module, tile, type, sprite and default-animation reference closes.
The first isolated update leaves 319 THUG and 284 Level Pack objects visible;
hidden records remain in the manifests. Corpus tests pin all ten raw tile
buffers, all ten placement sets, and all ten composed scene buffers.
Placement hashes serialize each object in file order as eight LE int32s:
sprite, X, adjusted Y, depth, screen X, screen Y, flags, event flags.

Representative independent scene RGBA SHA-256 values:

| Scene | Tile layer | Composed authored preview |
|---|---|---|
| THUG level 0, 2560×320 | `c1d524e5322bc0cb609c9b9fe3d5cdaf34b1e17206d6a3efd7c2fd2dedfb8023` | `fe943b960418d3a5b75d6152e34629682ac0253dcb8509fac46b81b0464bd8f2` |
| Level Pack level 0, 1600×320 | `4f81948d7129ec1ef9d8c8e22d0c34942287e7d544d5170489ba4f05e79fcbae` | `18a7137bfb295eb6f0c0c2629e17d3d3d94a8156570c4670aaf8e537cd4457e0` |

The corresponding reference images under `TestOutput/thug-scene-reference/`
were visually inspected: they show coherent Beach/Garden backgrounds with
rails, fences, benches, ramps, pickups and a placed player. Test coverage
also includes signed coordinates, native constructor offsets, horizontal
flip origins, viewport clipping, hidden records, player depth insertion,
quarter-scroll/fill colors, cycle displacement and broken cross-resource
references. Generated probes are disposable; durable goldens live in
`ThugLevelCorpusTests`.

The actual CLI was also run against both representative resource directories
using the coordinated third build. THUG exported 20 PNGs and five valid JSON
manifests; Level Pack exported 15 PNGs and five valid JSON manifests. Every
tile, object, composite and authored backdrop RGBA buffer matched the
independent reference, as did all 733 placement records and draw-list
closure. The app's reflection-disabled JSON configuration succeeded. All
22 THUG and 23 Level Pack input resource files retained their SHA-256 values.
Actual exports and logs are under `TestOutput/thug-scene-cli/`.

This remains an authored scene preview. Runtime physics, event reactions,
camera tracking, generated shadows and collision-selected split sprites
are unresolved. Source `a(DirectGraphics)` offsets 0–142 cycles through five
reserved object-shadow slots; the full maps contain up to twelve eligible
casters before runtime visibility culling, so an unlimited fabricated
shadow list would change the engine's behavior. The player shadow also
depends on collision-height lookup (offsets 870–955). The collision-selected
object field `V` controls split sprite drawing around the player at offsets
712–858 and 988–1008. These effects are explicitly listed as absent in each
manifest, with the underlying object/type data preserved for follow-up.

### Screen audio and video inventory boundary

Each THUG Screen archive contains 24 extracted files, including two classes,
nine PNGs and one 170-byte `intro.ott`, SHA-256
`e7c5caa44aa7ce8f86357ae3b3b51298ff7097c5fd705892df2035908eccb3d5`.
All five copies share that audio payload. Level Pack has 25 extracted files,
including two classes, nine PNGs and two OTT files: `intro.ott` is 231 bytes,
SHA-256 `7326d246c6d1298bf65bc691509dd5c567e7d14aeeb8ea3518812d0e53b9516a`;
`bonus.ott` is 17 bytes, SHA-256
`44eb507e89a0c2e91e7b644b543c0d7b7400f0af2d4542a95339b010a8a694d2`.

THUG `Screen.i()` offsets 5–89 opens `intro.ott`, reads it into a
zero-initialized 1000-byte buffer, and invokes
`com.nokia.mid.sound.Sound(byte[],1)`, `init(byte[],1)` and `play(1)`.
Level Pack `Screen.a(String)` offsets 13–95 appends `.ott` and uses the same
1000-byte buffer and format argument. This proves an authored audio route;
format 1 is Nokia `FORMAT_TONE`. Nokia's API documentation requires its
byte-array route to accept Smart Messaging OTA ringtones, including basic
and temporary songs, and refers to Smart Messaging section 3.6. See the
[Nokia UI API Sound documentation (SDK mirror)](https://nikita36078.github.io/J2ME_Docs/docs/Nokia_UI_API_1_1/com/nokia/mid/sound/Sound.html).
Interpreting that ringtone command bitstream requires a separate decoder.
No sampled audio or video filename is present in these extracted packages.
Neither of their two classes references `VideoControl`, `video/`,
`createPlayer` or `javax/microedition/media`. This is corpus/API absence
evidence for these six Screen packages, not a claim about every THUG mobile
release. The other THUG engine below does ship standard MIDI resources.

## THUG GameMIDlet engine: different binary grammar

Package `f4d087113f3ebff8cfa3e9450430eccbd687e5e5facf158f30b9e49fe427d1cc`
is version 1.53 and has eight loose `.mid` files. Package
`2d467bf3d7dde56ea862cf356239ec20bc462ad2fcbe0031166a35465634e297`
is 1.68.0 and has an additional `strings.bin`. These use `jamdat.GameMIDlet`
and obfuscated root classes, unlike `THUG.Screen`.

`mnu.bin` is a confirmed small record container: `u8 count=29`, then
`count+1` LE u16 **absolute offsets**, including the EOF sentinel. The first
offset is 61 = `1 + 2 * 30`; all offsets increase and the sentinel equals
EOF. Version 1.53 is 9826 bytes, SHA-256
`28ea19915f2e4e89d31ecc77b7f2a238d46c8e2cb1dd9d51bb9eeb6fc0d3b166`;
1.68.0 is 10552 bytes, SHA-256
`efd4966d9f80f193b0ed4141262c609b4753750e79e04643390f1796b9decc75`.
In 1.53, `c.class` maps resource index 29 to `/mnu.bin`; `d.c()` offsets
24–126 load the count and `count+1` offsets. `d.a(e,int)` offsets 30–68
seek and read the selected interval. The inner menu record schema is open.

### Implemented GameMIDlet image payloads and skater metadata

`ThugGameMidletFile.Parse(byte[])` reads one level resource file, preserving
its complete metadata and every descriptor, including kind-2 entries with
no image payload. `Read(AssetSource)` provides the same operation for archive
or filesystem consumers. `ThugGameMidletSpriteFile.Parse(box,seq,images)`
binds the two named skater sheets, reads all 32 sprites and verifies all 58
program entry points. `ThugGameMidletSpriteRenderer` exports anchored steps.

`thug-gamemidlet <resource directory> -o <directory>` reads `l0.bin` through
`l6.bin`, `s.box` and `s.seq`. It writes original embedded PNG payloads,
seven preserved metadata binaries, resource manifests, individual skater
PNGs and directional animation step PNGs/manifests. Every generated image
name has a numeric descriptor prefix and sanitized name, while its original
name remains in JSON. Every output is checked against the prepared input
path/content snapshot before the first artifact is installed, then written
transactionally. Broken later resources and alias conflicts fail before
partial extraction. JSON uses a generated serialization context.

The CLI bounds the complete batch to 64 MiB of resource inputs, sixteen
megapixels of decoded embedded images, and at most 8,192 animation steps or
sixteen megapixels of rendered animation output. It checks these aggregate
limits before materializing animation buffers. This matters even when every
individual program and canvas is valid. These are tool resource limits, not
claims about the original engine's allocation rules.

`l0.bin`–`l6.bin` contain named level resources such as `s1moto`,
`Subway_car_sm_60` and `swFloor_sm_60`. The seven level files, `s.box` and
`s.seq` are byte-identical between these two releases. Their loading entry
point is `h.a(InputStream):boolean`; `h.d()` opens `/l<index>.bin` and invokes
it at bytecode 42–99. `h.class` SHA-256 is
`7f738020270895b410c9c208dfe42479b59f0106453e8ea55ee83441f4e81518`
for 1.53 and `c79f5e88c6dd6e0da3b7a6193eda852b04bab8fb65d4ba9742398b33f89de5c7`
for 1.68.0. Offsets in this section refer to 1.53.

`h.a(InputStream)` offsets 2–80 read a positive LE32 metadata length, read
that many bytes into `br`, then call `h.a(InputStream,boolean)` with true.
The latter reads a marker byte (3 in all files), positive LE16 descriptor
count, then descriptors with a NUL-terminated ASCII name, signed kind byte,
and another byte. The second byte is read but unused on this loader path;
its observed values match descriptor indices. Preserve it without assigning
extra meaning. For every descriptor whose kind is not 2, bytecode 205–344
reads a positive LE32 payload length from the outer stream, reads that
payload and calls `Image.createImage(byte[],0,length)`. Every actual such
payload is a complete PNG. Kind 2 has no outer payload. The remaining
metadata stays in `br` for subsequent object/scene construction.

| File | Metadata bytes | Descriptors | PNG payloads | Kind-2 descriptors | Descriptor-table end within metadata | File bytes |
|---|---:|---:|---:|---:|---:|---:|
| `l0.bin` | 4367 | 36 | 19 | 17 | 437 | 15655 |
| `l1.bin` | 4424 | 37 | 20 | 17 | 448 | 14042 |
| `l2.bin` | 5875 | 36 | 18 | 18 | 472 | 14626 |
| `l3.bin` | 4870 | 36 | 16 | 20 | 515 | 13820 |
| `l4.bin` | 4965 | 42 | 23 | 19 | 601 | 15592 |
| `l5.bin` | 4088 | 29 | 16 | 13 | 403 | 14990 |
| `l6.bin` | 3323 | 12 | 7 | 5 | 95 | 10390 |

All fourteen physical files close exactly after their last PNG. Independent
Pillow full decoding succeeds on all 238 payload references; the 119 images
per release reduce to 83 distinct PNG byte payloads. `l0.bin` SHA-256 is
`534152d6f1ef3b5fd395cc724c26487cf6e7fcfcaf131176c0292a63775a6224`.
Its first named image `s1moto` occupies `[4375,5872)` and is a 242×22 PNG,
SHA-256 `a699e39d77461eb27819c6a1529a3f3d002aed4f5a2b84f7f83e9ce56cdf9565`;
`s2moto` occupies `[5876,7364)`, also 242×22,
SHA-256 `f0b155746915fefde5c175c2b87730cd7fb45796433c2638b08b72e2f3b2487a`.
Those skater sheets are image indices 0/1 in six maps and 3/4 in `l1.bin`.
Do not assume a fixed image index when binding the skater metadata.

`s.box` is 321 bytes, SHA-256
`87cd7c9561d276ad4b38d7e56417dea5c6f27d7d6aa4f307f95f73eccabfeb76`.
It begins with positive signed byte count 32, followed by ten-byte records:
signed byte height, width, two skipped bytes, origin fields E/F, then signed
LE16 source X/Y. `h.d()` bytecode 348–555 reads these into `r`; 558–588
subtracts the source X of each 16-frame group from every X in that group.
Offsets 591–628 convert origins to `14-E` and `21-F` using signed-byte
wrapping. The draw path uses width/height, these origins and the normalized
source rectangle; the selected frame's upper bits (`frame >> 4`) select the
sheet offset from the object's image index. All 32 rectangles close over
the two named PNGs. Independent crops produce coherent skater poses in
`TestOutput/thug-gamemidlet-sprites.png`; their concatenated frame-order RGBA
SHA-256 is `c3b060db18c3eb96d2ac498074e34d915e38596c2162b9e6e98ffa9fcdc54b2f`.

`s.seq` is 462 bytes, SHA-256
`0a8a1c5e69931d0fef9ce5f64fb489dc517ee987c805d5ea1109cfdaa636f74e`.
Its positive signed LE16 count is 230, followed by 230 signed LE16 words.
The first 58 words are program pointers, addressed in words within that
body. `h.c(int)` selects the animation pointer, adding 29 to the selector
when player facing equals -1. `h.a()` returns the current word as the frame
index. `h.d(int)` advances by one word, then adds a negative word to the
cursor as a relative loop displacement; it records whether that loop was
taken. All 58 entry points resolve to frame indices 0–31 and bounded loops.
The exported first step is the reset pose selected by `h.c(int)`; subsequent
steps correspond to successful `h.d(int)` advances. A backward jump into a
previously unvisited prefix may later close through fallthrough, so tracing
detects repeated word positions at the top of the loop and retains the last
relative jump separately. No additional negative-word opcodes are invented.
The timer accumulator uses threshold 25, but its caller time units and
gameplay state transitions have not been established here. Do not assign
an FPS from that literal alone. Unreachable/trailing words remain part of
the preserved program body; entry tracing is not proof they are padding.

Independent full decoding and animation rendering confirms that each release
contains 119 embedded image references, 32 skater sprites and 82 displayed
steps across 58 directional programs. The two releases have identical decoded
pixels and animation bindings. Corpus tests pin each of the seven banks'
concatenated image RGBA hashes, all 32 sprite pixels, every program length
and two complete multi-frame directional programs. Animation 27 has sprite
indices 9/13/3/14 and canvas `(-12,-17,26,24)`, with concatenated step RGBA
SHA-256 `91ba296c4117f3185bf3a0f67fdb1b81565bea2940eecb8d2a5bf912a1e72381`.
Its opposite-facing program 56 uses 22/18/28/17, canvas `(-14,-17,26,24)`,
and SHA-256 `f1d37bf6eea0a0394f92d528ab464fd412c6ac873d64c632149e41a563a22b22`.
Synthetic tests cover native signed arithmetic, sheet selection by name,
malformed bounds, invalid pointers/loops, the prefix/fallthrough cycle,
path-name containment, source preservation and aggregate output limits.

Actual CLI smoke validation succeeded for both releases with the coordinated
build: each produced 233 PNGs (119 embedded, 32 sprites, 82 animation steps),
66 valid JSON manifests and seven exact metadata binaries. Every encoded
PNG hash, decoded image/sprite RGBA buffer, sprite origin/rectangle,
directional program binding/loop/canvas and animation-step buffer matched
the independent reference. Recursive input fingerprints remained unchanged:
51 files in 1.53 and 44 in 1.68.0. Generated exports and logs are under
`TestOutput/thug-gamemidlet-cli/`. All 25 GameMIDlet synthetic, CLI and corpus
test cases passed in the coordinated targeted suite.

The image/skater command leaves scene metadata opaque. The separate scene
metadata command below now exports its authored tables; rendering and
runtime scene behavior remain separate work.

### GameMIDlet remaining scene metadata: source recovery

Read-only recovery after the sprite implementation establishes the remaining
metadata grammar. The evidence is the false branch of
`h.a(InputStream,boolean)` in the same 1.53 `h.class` identified above; this
branch skips the resource descriptors and parses the metadata already held
in memory. The seven resource files are byte-identical in 1.68.0. Offsets
below are relative to the metadata body, which starts at outer file offset
4. The record notation uses signed little-endian integers unless stated
otherwise. Native obfuscated field names are retained where interpretation
is incomplete.

| Section | Header | Record fields in file order | Loader bytecode offsets |
|---|---|---|---|
| Object definitions (`n`) | marker byte 2, s16 count | `s8 a; s16 b,c,d,e,f,g,h; s32 i` (19 bytes) | 449–889 |
| Background definitions (`o`) | marker byte 1, s8 count | `s8 a,b; s16 c; s8 d,e,f; s16 g,h,i,j` (15 bytes) | 895–1207 |
| Background layer selectors (`p`) | s8 count | `s8 a,b` (2 bytes) | 1210–1305 |
| Background segments (`q`) | s8 count | `s8 a,b; s16 c,d,e` (8 bytes) | 1308–1517 |
| Object instances (`l`) | s16 count | `s8 a; s16 b,c,d,e; s8 f; s16 g,h,i,j,k` (20 bytes) | 1713–2141 |
| Spatial/draw adjacency (`b8`) | s16 byte length | opaque byte block in the loader; internal format below | 3168–3238 |

There is no extra marker between the `p`, `q`, instance or adjacency
sections. Runtime fields such as `l.l/m`, `p.c` and `q.f/g/h/i` are not
serialized. The loader reads the two marker bytes but does not test them;
the values shown are observations from all seven unique files.

| Level | Definition start/count | Background definition count | Layer count | Segment count | Instance start/count | Adjacency header/bytes | Metadata end |
|---|---|---:|---:|---:|---|---|---:|
| 0 | 437 / 37 | 8 | 6 | 49 | 1671 / 70 | 3073 / 1292 | 4367 |
| 1 | 448 / 43 | 5 | 4 | 5 | 1395 / 80 | 2997 / 1425 | 4424 |
| 2 | 472 / 38 | 4 | 4 | 2 | 1285 / 106 | 3407 / 2466 | 5875 |
| 3 | 515 / 37 | 6 | 4 | 103 | 2147 / 78 | 3709 / 1159 | 4870 |
| 4 | 601 / 40 | 6 | 3 | 23 | 1648 / 87 | 3390 / 1573 | 4965 |
| 5 | 403 / 30 | 7 | 3 | 14 | 1203 / 72 | 2645 / 1441 | 4088 |
| 6 | 95 / 19 | 3 | 2 | 24 | 704 / 94 | 2586 / 735 | 3323 |

Independent Python struct parsing closes every metadata stream exactly.
All 587 instances resolve to one of the 244 definitions, and all definitions
resolve to a resource descriptor. Every placed instance uses an embedded
PNG; image-less kind-2 descriptors appear only in unused definitions. Every
image-bearing background segment also resolves to an embedded PNG. This
distinction prevents treating intentionally absent unused images as missing
scene dependencies. The full per-record values, source offsets and source
hashes are retained in the local probe
`TestOutput/thug-gamemidlet-metadata.json`.

`n.a` selects the image descriptor, `n.b/c` select the source origin,
`n.d/e` are the clipped sprite width/height, `n.f/g/h` are the native
object extents used for repetition, and `n.i` holds object flags.
Instances bind `l.a` to a definition and retain position `l.b/c/d`,
state bits `l.e`, background interleave layer `l.f`, extents `l.g/h/i`
and two additional authored shorts `l.j/k`. The latter fields also enter
collision logic; assigning a stronger semantic name needs further tracing.
`h.a(l,int)` offsets 330–363 establish screen X as `l.b-cameraX` and
screen Y as `am-(l.d+l.c)+(a5>>8)`. For nonplayer objects, offsets
662–679 additionally subtract `player.d-l.d` from screen X.
The helpers `h.i/j(int)` are arithmetic right/left shifts by 8.
`h.d()` sets `am=canvasHeight-40`, and the native scene clips between
Y=40 and `am`. The preview must make these camera/viewport choices explicit.

The same draw method at 756–945 repeats along exactly one selected axis:
X first when `l.g>n.f`, otherwise vertical when `l.h>n.g`, otherwise
depth when `l.i>n.h`. Counts use Java integer division, not scaling or
rounding up. The depth branch offsets the first copy and traverses the
copies in reverse depth. `b.a(Image,i)` clips a rectangle and draws the
whole PNG at the corresponding source-origin offset; source rectangles
that protrude past PNG edges must follow clipping semantics rather than
being resized. State-dependent visibility at draw offsets 21–328 and
player insertion among overlapping objects remain runtime concerns.

Background definitions select image `o.a`, flags `o.b`, vertical origin
parameter `o.c`, source X/Y `o.g/h` and tile width/height `o.i/j`.
Segments use layer `q.a`, definition `q.b`, horizontal repeat count
`q.c`, elevation `q.d` and depth `q.e`. A negative definition (`-1` in
this corpus) is a horizontal gap of `q.c` pixels. `h.d()` offsets
1207–1305 resets the cumulative X cursor when the segment layer changes;
an image segment advances it by `q.c*o.i`, and a gap by `q.c`.
The native cached segment endpoint `q.f` is the resulting cursor minus
one. `h.g(int)` draws a selected layer and handles top-anchored images
(`o.b&1`), suppressed images (`o.b&64`), clipping and repeated tiles.
`p.a` supplies its initial segment index; `p.b` participates in parallax
scrolling in `h.q()`. The camera-dependent scrolling cache should not be
mistaken for another serialized coordinate.

The adjacency block starts with exactly `instanceCount+1` **unsigned**
LE16 offsets. The first offset equals that table's byte length, offsets
are monotone, and the final offset equals the block length in all seven
files. Consecutive offsets delimit unsigned-byte instance IDs, all of
which resolve. Native consumers `h.v(int)` and `h.s()` index this table
using `b6`, which is selected from horizontally ordered instances using
the camera bounds. This is a spatial and drawing candidate list, not an
opcode program. Across the corpus, its only omitted instance IDs are
player/spawn definitions (flag 1) and the two subway cars (flag
`0x400004`) handled by separate native draw branches. Exporting the
adjacency lists preserves authored order; inventing a generic Y sort
would lose that evidence.

`ThugGameMidletSceneFile` implements these typed tables with strict count,
reference and adjacency bounds. It preserves the native marker bytes,
unknown flag bits, signed authored fields, unused image-less definitions,
negative gap selectors and adjacency order. Background cumulative X and
endpoints use the Java loader's signed-int overflow behavior. No renderer
or gameplay interpreter is invoked.

`thug-gamemidlet-scene <lN.bin-or-resource-directory> -o <directory>` exports
`scene.json`, exact `level_metadata.bin` and `draw_adjacency.bin`, and the
original embedded PNGs under `images/`. A directory input requires all
seven levels and produces `level_00` through `level_06`; a single-file
input writes directly into the output directory. Manifests retain every
native field, source offsets, image bindings, source SHA-256 and explicit
runtime limitations. The command validates the entire input/output plan
before its first write, protects all adjacent source files, uses
transactional artifact writes and reflection-free JSON source generation.
Aggregate input, decoded-image and JSON output budgets are enforced.

Independent reference tool:
`tools/research/mobile-jamdat/inspect_gamemidlet_scene.py`.
It reads the source resources without executing Java and can compare all
typed values and exported PNG/binary artifacts using `--export <directory>`.
Corpus goldens cover every typed value, record offset, derived background
endpoint and ordered adjacency ID across both releases. Their concatenated
signed-LE32 field digest for level 0 is
`03e20abbe520096015bed9bb214fc83c8b37d9d59ecfbc3083dbfa1d702e35c8`;
the remaining six digests are pinned in `ThugGameMidletSceneCorpusTests`.
Synthetic coverage includes signed fields, ignored markers, unused images,
negative gap selectors, layer changes, Java coordinate overflow, malformed
references/counts, every truncated table, adjacency closure, source
preservation and whole-batch output preflight.

The coordinated CLI build completed successfully. Actual exports of both
releases each produced 119 original PNGs, seven JSON manifests and 14 exact
metadata/adjacency binaries. The independent tool compared every typed
record/value/offset, segment endpoint and ordered adjacency ID, plus every
PNG and binary byte; all matched. Recursive source fingerprints were
unchanged for 51 files in 1.53 and 44 files in 1.68.0. Logs and detailed
verification summaries are under `TestOutput/thug-gamemidlet-scene-cli/`.
All 34 new scene parser, CLI and corpus cases passed in the coordinated
88-test suite with zero skips.

`--render` adds a defined authored-spawn viewport as `scene_view.png` and
`scene_view.json`. Canvas dimensions default to 128×160 and are configurable;
the two native 40-pixel HUD margins are cropped, producing a 128×80 image.
The manifest names the selected spawn, animation reset frame, camera,
adjacency bucket, original candidate order, hidden initial-state alternates
and every visible image draw with its source instance/segment and clipping
rectangle. It retains the native X/Y/depth repeat precedence, background
interleave, source-image clipping, skater insertion and generated shadows.
The snapshot uses initial career goal-state bytes, authored car positions
and zero elapsed time/parallax phase; gameplay/collision transitions and
camera history are outside this defined asset view. No FPS is assigned.

The independent Pillow reference is
`tools/research/mobile-jamdat/render_gamemidlet_view.py`. Its seven default
RGBA hashes and visible draw counts are pinned in
`ThugGameMidletSceneViewCorpusTests`; the counts are 37, 29, 38, 19, 22, 21
and 11. Reference images were visually reviewed. Synthetic cases cover
source clipping, repeat-axis precedence, authored state preservation,
explicit unsupported inputs and whole-batch output/source-alias preflight.
The renderer bounds canvas dimensions, drawing operations, nested generated
objects and aggregate compositing work. All 45 scene tests passed in the
coordinated build. Actual rendered exports of both releases each produced
126 PNGs, 14 JSON manifests and 14 exact metadata/adjacency binaries.
Independent validation matched all 14 RGBA views, every visible draw tuple,
selected camera/spawn/frame/bucket, all typed metadata and original PNG/BIN
bytes. All 51/44 source-file fingerprints were unchanged. Evidence is under
`TestOutput/thug-gamemidlet-view-cli/`. An additional 28 actual CLI views
at 16×81, 176×208, 240×320 and 1024×1024 canvas sizes matched the independent
pixels and ordered draws for all seven levels. Those comparisons are under
`TestOutput/thug-gamemidlet-view-custom-cli/`.

Further draw-order inspection establishes that the union of ordering edges
from all adjacency lists contains cycles in every level. The lists therefore
cannot be replaced by one global object order. Some lists also interleave
decreasing layer IDs; the native background cursor advances as needed and
does not sort objects by layer. A usable authored viewport can retain a
selected native candidate list without requiring full gameplay simulation.
The initial player spawn is the flag-1 definition whose authored state low
nibble equals zero; it is not always the first player entry (mall instance
38 and warehouse instance 84 demonstrate this).

### GameMIDlet media census and embedded Nokia tones

Static audit tool `tools/research/mobile-jamdat/inspect_gamemidlet_media.py`
parses Java constant pools and `Code` attributes without executing game
code. Each GameMIDlet release contains 18 classes and 133 PNG payloads
(14 loose plus 119 embedded references). No PNG contains APNG animation
chunks. The image containers, BOX/SEQ sprite programs and seven scene
metadata streams now close exactly; they contain no additional movie
payload. The remaining `mnu.bin` offset table selects menu/UI records in
`d.a(e,int)`, not another media loader. Neither release references
`VideoControl` or a video MIME type. Version 1.53 references MMAPI MIDI
playback, and 1.68.0 references Nokia's tone API. Together with the earlier
complete Screen resource/loader census, this supports **prerecorded video
not applicable to these eight examined GameMIDlet/Screen packages**. Sprite
and skater animation remains applicable and is exported separately.
The same static audit additionally checked all six Screen packages: two
classes and nine static PNGs per package, no APNG chunks, and Nokia tone
references as their only media API references. Detailed local reports are
`TestOutput/thug-gamemidlet-media-census.json` and
`TestOutput/thug-screen-media-census.json`.

Version 1.68.0 has no loose audio files, but `h.class` initializes three
byte arrays in `<clinit>()V`. Its complete class SHA-256 is
`c79f5e88c6dd6e0da3b7a6193eda852b04bab8fb65d4ba9742398b33f89de5c7`.
The method's code starts at class-file offset 55919. The research tool
accepts only this audited class hash for tone recovery, then checks every
constant length/index/value, byte-array allocation, `dup`, `bastore` and
final field assignment. It emits the exact payload hex, SHA-256 and both
absolute and method-relative offsets.

| Field | Bytecode range (end exclusive) | Class-file start | Bytes | Cue IDs | Payload SHA-256 |
|---|---|---:|---:|---|---|
| `db` | 335–427 | 56254 | 16 | 2, 6 | `b273f5f8d367ae95808bfcfd2f3fbb2a87b327623600b7342dab89c787359a7e` |
| `dc` | 427–519 | 56346 | 16 | 7 | `b1ca7c573e51afe8675c61cf1e987d9c54e10d47d750ffdf06ebf736e2abe08d` |
| `dd` | 519–634 | 56438 | 20 | 0, 3, 5 | `d61f4502d5775b92d4cb9235ee4af0abd058351b31882bcabbe2aafcc9a1ab88` |

`h.a(int,byte[])` bytecode 27–54 constructs Nokia `Sound(data,1)`, sets
gain 128 and plays once. Cue dispatch in `h.a(int)` supplies priority 2
for these arrays; its later cue-3 branch is unreachable because cue 3 was
already handled by the first branch. All three reconstructed arrays pass
the independent OTA grammar inspector through exact EOF, with 4, 4 and 6
note/rest events. Their bytes are:

```text
db 024a3a4004000d1c5a06e08350270000
dc 024a3a4004000d1c82d4210334394000
dd 024a3a400400131c82d4210334234210493a0000
```

`thug-gamemidlet <resource-directory> --embedded-audio -o <directory>`
adds `audio/embedded_db.ott`, `embedded_dc.ott`, `embedded_dd.ott` and
`embedded_tones.json`. The manifest retains class SHA, field references,
method/file bytecode offsets, payload hashes and cue IDs; binary bytes stay
in their original OTT files. The 1.53 class profile produces an explicit
empty embedded-tone manifest, since its MIDI files are loose resources.
Unknown or modified class hashes, nonconstant instructions, malformed
array assignments and oversized classes fail before any artifact is
installed. Tone export uses the same complete output/source-alias preflight
and transactional writer as the sprite command. This optional path is
separate from scene rendering. All 19 new tests passed in the coordinated
133-case suite with zero skips. Actual CLI exports of both releases matched
the independent class-file reader for every tone byte and provenance field;
all 306 existing sprite/image/animation artifacts per release remained
byte-identical, as did every original source file. Downstream `audio`
conversion of the three exported originals produced 10,584, 6,615 and
10,584 mono PCM16 frames at 22,050 Hz. All 27,783 PCM samples matched the
independent synthesis reference exactly. Evidence and logs are under
`TestOutput/thug-gamemidlet-audio-cli/`.

The eight 1.53 MIDI files close their SMF track lengths and running-status
streams. They use 480 ticks per quarter note, tempo/time-signature metadata,
note-on/zero-velocity note-off events, program changes and pitch bends;
`cockgun2.mid` also has four channel-pressure messages. The zero-based
program union is 29, 46, 55, 62, 66, 74, 81 and 127, with percussion on
channel 9. `caralarm.mid` alone contains 229 pitch-bend messages. A fixed
piano or single oscillator would therefore discard authored instrument and
pitch behavior. No SysEx or controller-change messages appear in these
eight files. Detailed local event counts and musical end times are in
`TestOutput/thug-gamemidlet-midi-census.json`.

Read-only playback feasibility audit found the local Microsoft GS Wavetable
Synth output device and Windows `gm.dls`, but no installed FluidSynth,
TiMidity, WildMIDI or SoundFont package in this repository. The existing
`SeqSynthesizer` depends on PSX VAB sample banks; it is not a General MIDI
instrument bank. Windows' `MidiSynthesizer` can accept MIDI messages and
route its built-in GS synthesis to an audio output, making a separate GUI
preview path feasible. Its documented interface does not provide a PCM
pull/render API for the existing WAV conversion pipeline.
[Microsoft MidiSynthesizer documentation](https://learn.microsoft.com/en-us/uwp/api/windows.devices.midi.midisynthesizer?view=winrt-26100)
Cross-platform offline MIDI rendering would need an additional synthesizer
and a suitable instrument bank; upstream MeltySynth supplies SoundFont PCM
rendering, but its handling of this corpus's channel-pressure events would
need validation before claiming complete MIDI fidelity.
[MeltySynth upstream](https://github.com/sinshu/meltysynth)

## THPS4 animation metadata and integrity caveat

Package `45d613c2f60fad9635f96780d16506c08740352cf98409027b81cceebf118922`
is under `Tony Hawk's Pro Skater 4 (J2ME - Variants)/Variants/<hash>/Contents/`.
`i.class` SHA-256:
`8b339cb55ce726e07ea59cb50344d4da16ef595882e7d05c1b98b7a0c3ed8b85`.

Its `i.a(String,g)` reads `<stem>.seq` followed by `<stem>.box`.
BOX: one unsigned byte record count, then four signed bytes per record,
read directly at bytecode 308–421. The loader does not normalize newlines.
SEQ: unsigned byte sequence count, that many one-byte start offsets,
then frame-index bytes. Sequence lengths are adjacent start differences;
the final sequence reuses the preceding sequence's length (bytecode
105–166), rather than reading an EOF offset. The raw byte arithmetic wraps
through signed Java bytes. `.lst` files contain CRLF-separated source
animation names such as `lip3l.flc` and `grindBalance.flc`.

Seven BOX files close exactly at `1+4*count`; seven do not:

| File | Actual bytes | Declared grammar bytes |
|---|---:|---:|
| `ss2l.box` | 37 | 33 |
| `ss2r.box` | 35 | 33 |
| `ss3l.box` | 38 | 33 |
| `ss3r.box` | 36 | 33 |
| `ss4l.box` | 22 | 21 |
| `ss5l.box` | 43 | 45 |
| `ss5r.box` | 43 | 45 |

Several excesses coincide with embedded CRLFs, suggesting historical text
conversion, but this is **not proven** and a blanket CRLF repair is unsound:
`ss4r.box` and `tr.box` contain CRLFs while already having exact lengths.
Keep original bytes, report integrity failures, and seek an independent
package before implementing automatic repairs. Valid ZIP/PNG structure does
not establish validity of every shipped binary resource.
