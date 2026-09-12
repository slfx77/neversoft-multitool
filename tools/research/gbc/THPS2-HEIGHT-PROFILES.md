# THPS2 group-1 height-profile ownership

`thps2_height_profiles.py` proves the four word prefixes selected by original
`2E71`. They belong to global stages **0, 2, 4 and 6** through the existing
group/selector table at `6:4BBB`. Group-0 terrain grids consumed by `2E0D`
are separate owners. This research does not implement a full controller or
claim alignment with rendered background pixels.

## Source-owned boundaries

`2E71` selects one of four **bank-first** three-byte far pointers at
`8:6DFC`. The last owned height word is bounded by an independently selected
following record, rather than a background width or the next height root.
The original `323C` consumer selects that next record through `11:4758` when
`C277` is nonzero. It reads a count byte followed by four-byte-stride records.
The opposite branch selects `11:474C`, whose target exactly equals the end
of the first counted record in all four stages.

| Global stage | Selector | Height root | First following owner | Bounded words | Following count / bytes | Next opposite-direction owner |
| ---: | ---: | --- | --- | ---: | --- | --- |
| 0 | 0 | `9:4000` | `9:5610` | 2,824 | 3 / 13 | `9:561D` |
| 2 | 1 | `9:5720` | `9:69E0` | 2,400 | 4 / 17 | `9:69F1` |
| 4 | 2 | `11:4764` | `11:6294` | 3,480 | 3 / 13 | `11:62A1` |
| 6 | 3 | `107:4000` | `107:61A0` | 4,304 | 5 / 21 | `107:61B5` |

The count-plus-stride grammar is established by original instructions at
`3269..32A2`. Four original no-match calls consume each complete following
record and end at its independently selected opposite-direction owner.
Thus the boundary does not rely on a guessed padding marker. The owned
height prefixes have no length field. Their values are retained as raw
little-endian words; the prefix bounds do not prove every coordinate is
reachable during gameplay.

Using the next height root would be incorrect even for stage 0: `9:4000`
to `9:5720` spans 2,960 words, including several independently owned records
after the height prefix ends at `9:5610`.

## Query and state contract

The direct `2E71` entry takes world X in **HL**. It first stores that input
in `C008/C009`, saves the incoming bank shadow `C021` in `FFFA`, selects
bank 8 for the root, selects the profile bank, reads one word, and restores
both the actual ROM bank and `C021` to the incoming bank shadow. An incoming
actual bank that differs from the shadow is therefore not preserved.

The raw lookup is:

```text
selector = C5F5                         // owned selectors are 0..3
byteOffset = (worldX * 2) & 0xFFFF
readAddress = (profileAddress + byteOffset) & 0xFFFF
DE = little-endian word at the selected bank/readAddress
```

There is no bounds check or clamping in the original helper. Input bit 15
is lost when doubling, so `x` and `x + 0x8000` read the same word while
retaining different raw input bytes at `C008/C009`. The proof includes these
aliases at both ends of each owned prefix. It also executes the first
foreign record read and the authored camera maximum as explicit boundary
examples; they are not promoted to supported profile data.

The complete direct RAM projection is **five bytes**, ordered as
`C008`, `C009`, `C021`, `C5F5`, `FFFA`. World X in incoming HL and the actual
ROM bank are separate explicit inputs. There are exactly **12 ordered
non-stack writes**: two input-coordinate writes, the `FFFA` save, and three
mapper selections, each writing `C021`, `2000`, and `3000`. The selector and
bank-shadow byte end unchanged. No palette, terrain-grid result, art request
or object state is an additional direct input.

On return, DE is the sampled word, A its low byte, BC the doubled offset,
and HL the sampled address plus one. The original AF is preserved across
the final bank restore. Its Z flag comes from the high-byte doubling; H and
C come from adding the doubled offset to the profile address. The proof
compares all these outputs, the full fixed 4 KiB WRAM window, the five-byte
projection, selected bank, SP and ordered writes. Its direct caller uses an
explicit HRAM return word; stack execution and hardware timing remain
outside a proposed pure query API.

`2E64` is an optional wrapper: it adds `C198/C199` (camera X) to
`C91E/C91F` (object X) modulo 65,536 and falls through to `2E71`. These four
bytes extend the projection to nine bytes. The wrapper does not select or
mutate an object, and does not apply camera movement again. Twelve wrapper
cases include the `0xFFFF + 1 -> 0` boundary.

## Camera bounds are a separate source fact

Stage setup `1E28..1E43` selects group-1 script pointers at `1E4A`, yielding
scripts `1ED3`, `1EFE`, `1F29`, and `1F54`. Their `16` command dispatches
through `1984` to `184D`, then `1854` copies mode 2 and eight bytes into
`C184..C18C`. Four original calls verify those exact payloads.

| Global stage | Camera-command address | Authored min/max Y | Authored min/max X | Height word count |
| ---: | --- | --- | --- | ---: |
| 0 | `1EEE` | 0 / 296 | 16 / 2,640 | 2,824 |
| 2 | `1F19` | 0 / 296 | 16 / 2,640 | 2,400 |
| 4 | `1F44` | 0 / 296 | 16 / 3,584 | 3,480 |
| 6 | `1F70` | 0 / 344 | 16 / 4,096 | 4,304 |

Stages 2 and 4 have camera maxima beyond their owned height prefixes. These
values therefore cannot authorize array reads. Whether ordinary controller
flow can reach those reads is unresolved here. The source controller at
`5:7153` reconstructs world X at `C2B3/C2B4`; direct height calls occur at
`5:641C`, `654A`, and `71ED`, while `5:7222` adds or subtracts one before the
call at `722C`. That lookahead must also satisfy ownership bounds in a
portable query API.

Retained selector-intervened `frame_003300_wram.bin` captures for global
stages 0/2/4/6 all contain stage-0 bounds `02000028011000500a`. The intervention
occurs after the startup script was selected, so these captures establish
neither four stage-specific bound observations nor native height-helper
execution. Their existing source files remain unchanged.

## Portable implementation and proof

`GbcThps2HeightProfiles.Load` verifies the exact cartridge and exposes the
four prefixes, far-pointer owners, stage selection records, following-record
boundary evidence and authored camera sources. `ReadSource` returns an
independent byte copy of a catalog-owned source. Its immutable level records
retain camera bounds separately from the word count.

`Query(globalLevel, index)` accepts only `0..wordCount-1` and returns the raw
word, input/index and exact source address. `QueryNative(control5, worldX,
actualRomBank)` preserves raw 16-bit input and bit-15 aliases only when the
computed two-byte read remains inside the prefix. `QueryFromObject(control9,
actualRomBank)` adds the camera and object inputs modulo 65,536. Both native
projections return immutable complete control snapshots, the final bank,
A/F/BC/DE/HL and all 12 ordered non-stack writes. The caller's input remains
unchanged, including on rejected reads or cancellation. Stack execution,
controller flow and hardware timing remain external.

The proof runs **13,008 owned-prefix queries** and **52 edge/wrapper
queries**, totaling **757,588 original query instructions**. Every prefix
word matches the direct ROM word, with separate arithmetic and state
comparisons. Four additional original counted-record calls establish the
following owners, and four `1854` calls verify authored camera payloads.
**Native height-helper call boundaries: zero.** No emulator was run for this
research.

```powershell
python -B -X utf8 tools/research/gbc/thps2_height_profiles.py
```

The retained report is
`TestOutput/gbc-thps2-collision/height-profiles/proof.json`; its adjacent
`source.txt` preserves the disassembled consumers. The script rejects an
existing output directory to preserve completed proofs. The report SHA256 is
`c651a397f7433a7e995d582ff7ba1d3a22ae9465bf844903f3653d8b4352580b`.

`make_thps2_height_profile_reference.py` packages this retained proof into
`GbcThps2HeightProfiles.json` without repeating the source queries. It pins
the original generator and report hashes, retains every original source and
result record, and adds explicit initial control/bank metadata from the
original generator's `prepare`/`query` loops. The portable fixture is 157,907
bytes, SHA256
`c33409857c310d0bd9594201ef97bad09a2ee68d7fdee22202085b38b18e1e47`.

Four focused Core facts cover every source owner and authored camera payload,
all 13,008 original prefix words, and all 52 original boundary/wrapper cases.
The native projection accepts 46 owned cases and rejects six foreign reads;
the accepted cases include 12 wrappers and eight raw bit-15 aliases. These
facts also check registers/flags, every ordered write, cancellation and
defensive ownership. The coordinated build passed with zero warnings and
errors in 37.72 seconds. All four height-profile facts passed within the
19-fact catalog/CLI suite (zero failures or skips, 15.178 seconds), recorded
in `TestOutput/gbc-integration/gbc-catalog-build-02.log` and
`TestOutput/gbc-integration/gbc-catalog-tests.log`. Full controller behavior and terrain
response remain separate work.
