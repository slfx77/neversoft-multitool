# THPS2 counted intervals, segments and indexed path

The fixed-bank consumers `2EAC..32A7` own **100 stage/list bindings**, resolving
to **92 distinct counted lists / 1,234 bytes / 258 records**. A separate
`3077` reader owns a bounded **543-record, 2,715-byte indexed path prefix**.
These are small coordinate-data assets in the verified THPS2 cartridge;
the names below describe their consumers and record grammar, not complete
collision response, gameplay behavior or alignment with rendered pixels.

The original cartridge remains unchanged, SHA256
`9b3505986288ff7f7648472e3caa555c044ec1f6b0e8f656f64811fd65b489a3`.
Bank numbers in this document are decimal and addresses hexadecimal.
All stage-selected families use global stages **0, 2, 4 and 6**, mapped to
selectors 0..3 by the existing group-1 entries at `6:4BBB`.

## Counted source ownership

Every pointer below is **bank first, little-endian address second**. A list
owns its count byte followed by exactly `count * recordBytes` bytes. Empty
lists own one byte. Bounds come from the original count and loop stride;
adjacent pointers, background dimensions and padding do not define them.

| Family | Root table | Lists per stage | Record bytes | Consumer | Record bindings |
| --- | --- | ---: | ---: | --- | ---: |
| Interval 4728 | `11:4728` | 1 | 4 | `2EDD` → `2EAC` | 6 |
| Interval 471C | `11:471C` | 1 | 4 | `2EF9` → `2EAC` | 31 |
| Interval 4710 | `11:4710` | 1 | 4 | `2F15` → `2EAC` | 9 |
| Interval 46C8 | `11:46C8` | 1 | 4 | `2F31` → `2EAC` | 1 |
| Classified intervals | `5:7093` | 12 | 4 | `2F5E` | 156 |
| Directional segments | `11:4734` | 2 | 6 | `2FE0` | 8 |
| Slope segments | `11:46D4` | 5 | 6 | `30A6`, `31A2` | 47 |
| Zero-direction anchors | `11:474C` | 1 | 4 | `323C` | 15 |
| Nonzero-direction anchors | `11:4758` | 1 | 4 | `323C` | 15 |

There are 288 record bindings before deduplication. The last two families
are exact aliases of classified-interval slots 10 and 11, respectively,
accounting for the eight shared lists and 30 shared records. Their bytes
must retain both consumer bindings. The nonzero-direction lists also form
the independently owned neighbors that bound the existing height profiles.

| Selector | Interval counts: 4728 / 471C / 4710 / 46C8 | Directional counts: 0 / 1 | Slope counts: slots 0..4 |
| ---: | --- | --- | --- |
| 0 | 1 / 6 / 2 / 1 | 0 / 4 | 2, 2, 0, 0, 6 |
| 1 | 0 / 8 / 2 / 0 | 0 / 0 | 1, 0, 1, 2, 6 |
| 2 | 1 / 7 / 2 / 0 | 0 / 0 | 2, 2, 1, 1, 9 |
| 3 | 4 / 10 / 3 / 0 | 2 / 2 | 0, 0, 2, 3, 7 |

The retained proof contains every root, list and individual record source
range, raw bytes, SHA256, slot and global-stage binding. Counted ranges
occupy banks 9, 11 and 107. No record requires reading across its ROM bank.

## Consumer contracts

All arithmetic is native 16-bit arithmetic unless a comparison is stated
otherwise. `x` denotes `C008/C009`, and `y` denotes `C00A/C00B`; controller
callers explicitly copy their world-coordinate words into these scratch
locations. A captured scratch value alone does not identify its producer.

`2EAC` reads `count` at `2EBD`, advances by four bytes per record and returns
the first pair `[firstWord, secondWord]` satisfying
`firstWord <= x <= secondWord`. The four wrappers select their root in
bank 11 and preserve AF across the final bank restore. **Z=0 means match**;
Z=1 means no match. An empty list leaves HL at its count byte; exhausted
nonempty lists leave it after the last record. The original scans source
order and does not require sorted or disjoint records.

`2F5E` scans twelve classified interval lists in slot order. It uses a
36-byte stage stride and a three-byte slot stride at `5:7093`, with a count
byte and four-byte pair records. Each pair has the same inclusive predicate.
On match it returns **Z=1**, `FFFB=slot+1` and `FFFD=zero-based record index`.
No match returns Z=0 and clears FFFB. FFFC is the current remaining count,
and FFFD is scratch from the last visited list on failure; it must not be
interpreted as a selected record when FFFB is zero.

`2FE0` selects `11:4734 + selector*6 + C277*3`. Its owned direction values
are 0 and 1. Six-byte records are three raw words `[low, high, edge]`.
The first condition is `low < y <= high`; its lower bound is exclusive.
Direction 0 requires `edge >= x && edge < ushort(x+8)`. Direction 1 requires
`edge < x && edge >= ushort(x-8)`. The original uses the wrapped endpoints
and unsigned comparisons, so these are not abstract circular intervals.
The first matching record returns Z=1; failure returns Z=0. FFFB retains
the remaining count. The third word is a coordinate threshold in this
consumer; it is not a pointer or a semantic terrain-bit field.

`30A6` and `31A2` share five lists per stage, selected with a 15-byte stage
stride. Each six-byte record is `[firstWord, secondWord, referenceWord]`.
Slots 0..3 require `firstWord < x <= secondWord`. Slot 4 instead requires
`firstWord < ushort(x+8)` and `secondWord >= ushort(x-16)`.

`31A2` only tests that horizontal condition and skips the third word.
`30A6` computes an ordinate from the third word and the distance from the
first word: subtract the distance for slot 0, add it for slot 1, subtract
its arithmetic half for slot 2, add its arithmetic half for slot 3, and
use the third word unchanged for slot 4. The result wraps to 16 bits.
It accepts a signed ordinate-minus-y difference of **-4 through +3** and
returns the computed ordinate in BC. Both consumers scan slots and records
in source order and return Z=1 on match, Z=0 on failure. Their final FFFB
mapping is 1, 2, 3, 4, 0 for slots 0..4. Thus **FFFB=0 alone does not
distinguish a slot-4 match from no match**.

`323C` selects `11:474C` when C277 is zero and `11:4758` otherwise. It reads
the first word of each four-byte record and skips the second word. It
returns B as the first matching zero-based record index, or FF on failure;
DE is the wrapped `x-firstWord` difference for a match. Direction zero
accepts differences 0..3. Nonzero direction accepts FFFD..FFFF, corresponding
to -3..-1; equality is excluded. The skipped companion word remains owned
raw data and is independently read by the aliased interval classifier.

The proof retains all resulting A/F/BC/DE/HL/SP values and ordered writes,
not only a derived match result. Each wrapper saves incoming C021 to FFFA
and restores both the actual ROM bank and its shadow to that incoming
shadow, even when the initial actual bank differs. Source selection and
mapper writes remain explicit. Stack execution and interrupt timing are
outside a proposed portable reader.

## The separately indexed five-byte path

`3077` multiplies incoming HL by five and adds `11:63CE`. Each record writes
its byte to C00C, its first word to C008/C009 and its second word to
C00A/C00B. The helper has no count, index validation or stage selection.
Its two source callers are `5:726F` and `5:7328`, using `C2C6/C2C7` as index.

The group-1 controller at `5:5BF2` gates this path setup on selector 2,
corresponding to global stage 4. Original setup `5:7230` explicitly reads
the first record's first word at `11:63CF`. Its other branch explicitly
reads `11:6E65` and adds **0x021E (542)** to the coordinate difference.
The identity `63CE + 542*5 + 1 = 6E65` establishes the supported prefix
through record 542, with **end-exclusive address 11:6E69** and last owned
byte **11:6E68**. It contains 543 complete records.
The bytes after that endpoint are FF, but the supported prefix does not
derive its bound from those bytes.

The first and last words are `(1696,330)` and `(1800,330)`, with selector
byte zero. Intermediate records contain a non-monotonic path and nonzero
selector bytes. The source does not support treating the first word as an
array index or inferring constant interpolation between endpoint positions.

The later exit check at `5:7396` tests index thresholds 534 and 16 after
the earlier reads; it is not a pre-read clamp. It therefore does not
authorize arbitrary restored C2C6/C2C7 values. A bounded reader must reject
indices outside 0..542. The supported prefix is not a claim that all those
indices are naturally reachable or that a full controller has been modeled.

## Bounded catalog and reader

`GbcThps2SegmentCatalog` provides exact-ROM `Load`, `SupportedSha256`,
immutable `Levels`/`Families`/`CountedLists` and `ReadSource(Source)` returning
copies of owned bytes. Grid and height catalogs remain independent. Each
family has a stable consumer-based ID, its root-table source, number of slots
per stage and consumer entries. Each `ListBinding` has global stage, selector,
slot, exact pointer and shared `CountedList` owner, with explicit count/data
sources, record size and ordered typed records.

Pair records expose two raw unsigned words; triple records expose three.
Family metadata supplies their consumer meaning. Each record retains its
index and exact source ownership. This permits typed JSON export without
guessing gameplay names. The eight alias pairs share the same immutable
`CountedList` instance while preserving both bindings. `IndexedPath` exposes
its stage gate, caller anchors, 543 records and prefix-bound policy. Its
record type contains `SelectorByte`, `FirstWord` and `SecondWord`.

`FindInterval`, `Classify`, `FindDirectional`, `FindSlope`,
`FindSlopeInterval` and `FindAnchor` retain the exact inclusive/exclusive
bounds, source-order first match and 16-bit wrapping above. They accept only
registered global stages and return a source-owned match object or null.
Slope matches expose the native slot code separately; zero remains a valid
code on a slot-4 match. `ReadIndexedPath` accepts only indices 0..542.
Sources and returned collections are immutable, and caller ROM bytes are
copied before catalog construction.

These helpers do not fabricate register outputs or controller behavior. A
future native projection can use the proof's 12-byte control layout, explicit
initial actual bank, resulting registers and ordered writes. It must retain
the different success-flag and slot-number conventions. No emulator run was
needed for the catalog implementation.

## Original proof and retained observations

```powershell
python -B -X utf8 tools/research/gbc/thps2_segments.py
```

The bounded run passed **5,435 original calls / 2,805,999 instructions**:
382 simple interval calls, 690 classifier calls, 296 directional calls,
2,794 slope-ordinate calls, 444 horizontal-only slope calls, 286 anchor
calls and all 543 indexed-path records. Cases cover source endpoints,
byte/word boundaries, wrapped inputs, directional margins and ordinate
tolerances. Independent arithmetic predicates match original flags/results.
Every byte of the 92 counted lists was read by at least one original case.
Full fixed WRAM remains unchanged except the indexed reader's five explicit
output bytes; control snapshots, registers, stack return, selected bank,
ordered writes and physical source reads are retained per case.

The proof is
`TestOutput/gbc-thps2-collision/segments-01/proof.json`, 45,403,171 bytes,
SHA256 `9d566446f676434ec481de64e018be4e1c578c3ac36dd41cd44c5c6aa84875ac`.
Its adjacent `source.txt` preserves the disassembled consumers and path
ownership gates. The generator SHA256 is
`3a2939680d22839d6b68ef944bf0acd6b6a519d6b1dad717d930d9fa6de210f3`.
The output directory is never overwritten. `make_thps2_segment_reference.py`
packages the unchanged source graph and all 5,435 cases without repeating
original execution. Before packaging each selected record, it checks the
retained original flags, HL and final physical source read. The classifier's
HL repointing to FFFB is handled explicitly; its physical record read still
proves ownership. The resulting `GbcThps2Segments.json` fixture is 1,658,963
bytes, SHA256
`056ab2e2ab4a08373353e20fc3edaed9d8066661bea7c491d234e8797bf4339f`.

Four focused Core facts compare all 100 source bindings, 92 distinct owners,
258 typed counted records and eight shared-owner aliases; all 4,892 original
predicate results; all 543 indexed records and caller source spans; and
invalid inputs, cancellation and defensive ownership. They explicitly
exercise successful slope matches whose native slot code is zero.
The coordinated build passed with zero warnings or errors in 17.82 seconds.
All four segment facts and all eight terrain CLI cases passed in the
43-case integration run. That run had 41 passes and two separate audio
fixture hardware-input failures, tracked by the audio integration work.

The six actual terrain CLI exports then passed independent verification in
38.190 seconds: 2,561 files, 3,579,418 bytes and 87,496 legacy terrain word
values, plus 150 segment bindings, 377 counted records and 1,086 indexed path
records across the scoped exports. The verifier checks selected-level scope,
shared-owner aliases, every typed value and exact binary source accounting.
All protected inputs and the frozen CLI remained unchanged. Results are
retained under `TestOutput/gbc-integration/terrain-cli-segments-01`.

The scan of 18 retained THPS2 trace files (149 rows) finds **zero segment
helper boundaries**. Seven retained natural frame snapshots are indexed
with hashes as passive coordinate observations. The four gameplay frames
from `thps2-level-natural-03` retain selector 0, scratch and controller
coordinates, and both direction values. The older two runs retain zero
controller coordinates and are not treated as gameplay-query proof.
No native match result, native path execution, controller reachability or
additional rendering claim is inferred from those snapshots.
