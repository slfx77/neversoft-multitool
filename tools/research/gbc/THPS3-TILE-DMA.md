# THPS3 animated tile payloads and the DMA boundary

The fixed presentation call `25C0 -> 3:4000` selects 18 raw tile payloads
for five levels. The current level export owns their initial tiles, maps and
palettes, but does not declare or export these replacement payloads. The
[call-site audit](THPS3-PRESENTATION-CALLS.md) records that ownership gap and
the source task writers that bound the selectors.

The new proof executes the original selector, queue producer and one-record
consumer, comparing independently stated packet and ordered-write models.
It also resolves every affected reference in the initial source maps. It
does not execute a native emulator, emulate a DMA memory transfer, establish
animation timing or claim that the source task triggers occur during a run.

```powershell
python -B tools/research/gbc/prove_thps3_tile_dma.py --output TestOutput/gbc-thps3-tile-dma-proof-new
```

The authoritative retained report is
`TestOutput/gbc-thps3-tile-dma-proof-02/proof.json`: **970,330 bytes**, SHA256
`a9c26bd4c152999731e862543a3ac7795b602b899757dbfd9e6f344621c02465`.
The original cartridge is SHA256
`1320a14ccfcd0e36a578620ea943da13655f85ed2a99f31eb96bd43b7bde57ec`.
All protected source, prior reports and initial decoded exports retain their
bytes, hashes and mtimes. Both evidence roots have `.keep` files.

The proof passed **3,164 original calls / 165,506 instructions**, reaching
162 distinct instruction locations. It compares **32,202 non-stack writes**
and retains **15,460 original stack writes** separately. There are 73 explicit
`FF55` requests, 500 source-contract rejections before instruction execution,
and **zero native calls**. The first report, `proof-01`, remains historical:
its detailed `beforeRegisters.PC` was sampled before the runner assigned the
entry PC. `proof-02` corrects that metadata; execution, comparisons and totals
are unchanged. No production code, fixture, compiled executable or existing
CLI actual evidence changed.

## Selector ownership and coverage

Addresses in this document are hexadecimal; counts and selectors are decimal.
`C9A2` and `C9B4` are early-return gates. Only if both are zero does `DB47`
index nine words at `3:400E..401F`. Levels 5–8 return without reading `C9DC`
or `D4B3`. The consumer has no local level-range guard, so the proposed source
contract rejects ungated selectors outside 0–8 before entering the original
dispatcher.

| Level | Consumed selector | Bank-6 source address | Bytes |
|---:|---|---|---:|
| 0, Rio | `D4B3` bit 3 | `4FC0`, `4FE0` | 32 each |
| 1, Foundry | `C9DC=0` | `5080` | 128 |
| 1, Foundry | `C9DC!=0`, then `(D4B3 >> 1) & 7` | `5100`, `5180`, `5200`, `5280`, `5300`, `5380`, `5400`, `5480` | 128 each |
| 2, Canada | `C9DC=0,1,2` | `5540`, `5580`, `55C0` | 64 each |
| 3, Airport | `D4B3` bit 3 | `5630`, `5660` | 48 each |
| 4, Suburbia | `D4B3` bit 3 | `56D0`, `5710` | 64 each |

These are 18 distinct payloads / 1,632 bytes, all destined for **VRAM bank 0,
`9000`**. The finite Canada values come from the retained task writes, not a
range check inside the selector. Foundry's original branch treats every
nonzero byte identically before reading the counter; its extra byte tests
establish that arithmetic, without establishing natural occurrence of all
those mode values.

The 3,070 boundary producer calls cover all 256 counter bytes for each of
eight declared level/mode combinations; every remaining nonzero Foundry mode
byte with counters 0 and 14; every nonzero value of each early gate with
otherwise invalid level/mode bytes; and the four no-op level entries. Another
18 calls retain complete representative traces for the individual payloads.
The report records exact consumed selector addresses. Counter and mode bytes
that the original path does not read are not inspected by the semantic
selector contract. There are 247 rejected ungated level bytes and 253 rejected
Canada mode bytes. These rejections are proof-contract checks, not claims
about an existing production API or original in-game validation.

## Queue publication and ordered consumer writes

The bounded queue input is explicit: record `C900..C907`, lock `C918`, pending
count `C919`, read cursor `C91A` and write cursor `C91B`; all four control
bytes start at zero. This proves one empty record. It does not establish a
general queue capacity, cursor ring, wraparound policy or concurrent producer.

Producer `3:4097`, helper `0C9D` and tail `0CA6` publish this eight-byte packet:

`[16-byte block count - 1, 01, 06, 00, source low, source high, 00, 90]`.

Its 12 ordered non-stack writes are `C918=1`, the eight packet bytes,
`C91B=8`, `C919=1`, then `C918=0`. The instruction proof retains the original
`RST00` / `RST18` inline-table dispatch and real original stack writes. It
does not replace them with a fabricated direct call to the selected case.
The synthetic external return is `3FFF`, installed at `FFDC`; the four
possible original stack-write bytes `FFD8..FFDB` are excluded from the
semantic mutable-memory comparison and retained explicitly in every detailed
producer trace. Every other byte of the 64 KiB harness address space is
compared, including unchanged VRAM and ROM bytes.

The consumer begins separately at fixed `0CB0`. Its declared input is the
published record, pending count 1 and read cursor 0. Both actual ROM bank and
shadow `FF8B` start at 3. `FF4F` and `FF70` are explicit **raw read values**;
the 18 payloads are each tested with the pairs `(01,01)`, `(FE,F9)`, `(FF,FF)`
and `(00,00)`. These are source-instruction inputs, not assumed normalized
hardware states or newly observed native reads. No banked-WRAM data access
occurs inside this consumer.

Each accepted one-record operation produces these 18 bus writes, in order:

1. Save the shadow ROM bank, raw `FF4F` and raw `FF70` reads to `FF8C`, `FF8D`,
   `FF8E`.
2. Write packet bytes to `FF70`, `FF8B`, mapper `2150`, and `FF4F`.
3. Write source low/high to `FF52`/`FF51`, destination low/high to
   `FF54`/`FF53`, and block count minus one to `FF55`.
4. Restore `FF8B` and mapper `2150`, then write back the saved raw values to
   `FF70` and `FF4F`.
5. Set read cursor `C91A=8` and decrement `C919` to zero.

The actual mapped ROM window is restored. Mapper writes remain cartridge
control events; they never mutate cartridge bytes. `FF55` remains an ordered
DMA request. The harness stores written I/O values only to compare an
**untimed port-latch model**; it does not assert post-DMA register readbacks,
normalize hardware reads or fabricate transferred VRAM. Busy, empty and
high-bit/D=0 consumer inputs return without any bus writes or hardware reads.
An additional high-bit/D=1 case emits the same 18 writes after clearing bit 7
in B. Those two flagged records are deliberate helper-boundary inputs; the
18 source packets themselves have bit 7 clear. This makes 76 consumer calls,
73 accepted requests and three skipped consumers.

## Exact initial-map ownership and pixel effects

All initial compressed tile/map streams used here are decoded through both
existing independent Python codec forms, matched to their cartridge owners
and unchanged retained decoded files. Logical map words preserve the
dictionary index, metatile flips, source/final corner, tile coordinates and
raw/final attributes. The report stores each dictionary pair's exact ROM
offset and each four-color palette's offset. Background color zero remains
opaque, as in the initial level renderer.

| Level | Visual dictionary | Initial palette | Affected bank-0 positions | Palette indices | Same tile indices in bank 1, excluded |
|---|---|---|---:|---|---:|
| Rio | `7:4000` | `2F:7727` | 4 | 2, 4 | 24 |
| Foundry | `7:6130` | `2F:7F3E` | 24 | 7 | 158 |
| Canada | `8:4000` | `2F:7F7E` | 4 | 0 | 5 |
| Airport | `9:4000` | `2F:7FBE` | 6 | 3 | 34 |
| Suburbia | `9:5C38` | `30:7F31` | 8 | 0 | 24 |

Tile coordinates are 8×8 positions in the initial map. Rio occupies
`x=0..1, y=124..125`. Foundry has a 4×2 block at `x=134..137, y=30..31`
and two more at `x=58..61, y=77..78` and `x=210..213, y=77..78`.
Canada occupies `x=110..111, y=57..58`. Airport uses the two three-tile
columns `x=172,175`, `y=125..127`. Suburbia occupies the two mirrored 2×2
blocks at `x=250..253, y=126..127`. The report retains each piece separately,
including the flips and palette differences within those groups.

There are **46 unique affected tile positions** across the five initial
maps. Across the 18 payloads, **264 tile comparisons / 16,896 RGB pixels**
yield **12,099 changed pixels**. Every payload changes every one of its
referenced tile positions. The per-payload changed-pixel counts are:

| Level | Counts in the source-address order above |
|---|---|
| Rio | 162, 172 |
| Foundry | 1536, 1068, 1077, 1074, 1041, 1044, 1023, 1023, 972 |
| Canada | 212, 222, 215 |
| Airport | 316, 296 |
| Suburbia | 316, 330 |

Each comparison retains the exact payload tile offset, initial/replaced RGB
hashes and changed-pixel count. This is enough to identify finite independent
asset frames using the initial maps and palettes. It does not establish the
current runtime map, palette, display enable, task state, counter cadence,
DMA scheduling or a whole-level native screenshot match.

## Minimal additive implementation boundary

The next bounded implementation can be an exact-cartridge
`GbcThps3TileAnimationCatalog` with 18 immutable source contexts. Each context
can expose its level, canonical selector inputs, raw source owner, payload,
destination bank/address, eight-byte queue packet and affected initial-map
references. A source selector can accept explicit byte-valued gate, level,
counter and mode inputs, applying the source early-return order and rejecting
only consumed selectors outside the proven domain. It returns either one
context or an explicit skipped result; it supplies no clock or default game
state. Mutating a runtime queue is unnecessary for asset extraction.

The existing initial level catalog can supply map and palette context for
isolated replacement previews. A compact tile strip and independently
rendered affected map groups would keep the output finite without inventing
temporal ordering. A later full-background variant can replace only the
selected bank-0 prefix while preserving initial bank-1 tiles, maps and
palettes. Any output should identify its source-selected/static scope.

If a low-level queue operation is subsequently desired, keep publication and
one-record consumption separate. Require a supplied queue snapshot and
mapping/raw-read inputs, preflight the exact supported record boundaries and
cumulative event limits, return globally ordered memory, cartridge-control
and hardware-register writes, and reject unsupported state transactionally.
Do not promote this one-slot proof into a general queue or live DMA scheduler.
The source traces and original/independent pixel hashes can become compact
portable goldens when the catalog is approved; they have not yet been copied
into the production fixture tree.
