# Game Boy Color research

This workflow retains source evidence and native oracles for the supplied Tony Hawk
cartridge images. Implemented subsets live in the application; unfinished graphics,
interrupt/timing and APU work still use these references. The instruction runner and
fixture builders also reproduce independent expected values for the C# tests.
Python 3.10 or newer is required; the inventory uses only the standard library.

Run the source census from the repository root:

```powershell
python tools/research/gbc/inventory_gbc_sources.py
```

The default inputs are the five Tony Hawk ZIP filenames supplied by the user in
`~/Downloads`. Explicit positional ZIP paths select a different collection;
`--output` overrides the default `TestOutput/gbc-inventory/inventory.json` report.
No ZIP member is extracted and source files are read only. The report records
full archive and member hashes, duplicate groups, ZIP member integrity, complete
Game Boy header bytes and decoded fields, both cartridge checksums, and the hash
of each 16 KiB ROM bank. Original hashes, sizes, and modification times are checked
again after the census.

The initial corpus contains three unique ROMs across five ZIPs: THPS1, THPS2,
and THPS3. Both repeated THPS2 archives and both repeated THPS3 archives are
exact ZIP and ROM duplicates. All three images pass the Nintendo logo, header
checksum, global checksum, and declared ROM length checks. This establishes
source identity and integrity; it does not establish asset-format support.

Header field meanings and checksum formulas follow the maintained primary
[Pan Docs cartridge header reference](https://github.com/gbdev/pandocs/blob/master/src/The_Cartridge_Header.md).

## THPS1 and THPS2 static comparison

After the inventory, run:

```powershell
python tools/research/gbc/compare_thps12.py
```

The standard-library workflow reads the inventory's original ZIP members and
checks their ROM hashes. It writes `TestOutput/gbc-thps12/comparison.json` plus
bank-aware disassembly excerpts using `tools/reverse-engineering/gbc/gbc_disasm.py`.
The report contains exact bank duplicates, maximal byte-identical bank-zero
spans, ordinary ASCII strings, raw instruction-byte searches, and untyped runs
of possible far pointers. A byte-pattern hit or pointer-shaped run is not an
asset-format identification.

Initial source evidence establishes a related engine family:

- THPS1 has 55 unique banks among 64; its ten repeated banks are filled with
  `FF`. THPS2 has 126 unique banks among 128; three banks contain the same fill.
  This blank bank is the only complete bank shared across the two games.
- Bank zero has 15 byte-identical spans of at least 64 bytes. These include the
  palette-upload body and OAM DMA routine. The shared cartridge logo also appears
  in the census and must not be counted as engine evidence.
- Both starts at `000:0150` initialize the same hardware registers, set
  `SP=FFEE`, select ROM bank 1, call `001:4000` to initialize APU state, and call
  `001:4002` from their main loop. THPS1 uses bank registers `2100/3100`; THPS2
  uses `2000/3000`. Both have temporary bank shadows at `C021/C022`, but their
  persistent audio-bank shadows are `C4F6` and `C644` respectively.
- The audio-update ranges `001:404C..4749` (THPS1) and `001:4051..474E`
  (THPS2) match for 1,790 bytes / 1,070 linearly decoded instructions after
  relocating 16-bit audio-state operands by `-1000` (`DEE0..DFFF` to
  `CEE0..CFFF`) and bank-one code/table operands by `+5`. Every other byte is
  identical. The following 12-entry command table and the later 28-entry
  command table also relocate every target by five bytes. This comparison
  explicitly stops at the first source-referenced dispatch table; it does not
  treat that table as code.
- THPS2 contains literal skater names, seven level labels, board names, and
  statistics labels in bank 6. Relevant scans find only the cartridge title in
  THPS1. This is not evidence that THPS1 lacks those assets; its text encoding
  or text rendered into graphics still needs examination. Neither scan found
  usable plain-ASCII author, copyright, or sound-driver credit strings.

These are concrete initial graphics tracing points:

| Operation | THPS1 | THPS2 |
|---|---|---|
| Indexed six-byte transfer descriptor submission | `000:091E`, base `007:401C` | `000:080C`, base `007:71EC` |
| Transfer queue cursor | `C103..C104` | `C0A1..C0A2` |
| Transfer queue consumer | `000:0ACA` | `000:09E9` |
| VRAM DMA path | `000:096D` | `000:085B` |
| CGB palette upload | `000:05C6` | `000:05CA` |
| OAM DMA helper copied to `FFEE` | `000:11E5` | `000:119E` |

The descriptor consumer reads `{u8 count, u8 bankAndFlag, u16 source,
u16 destination}`; the lower seven bank bits select a ROM bank when nonzero,
and the high bit participates in VRAM-bank selection. Submission copies all
six bytes from its source table into the queue. The native branches distinguish
tile maps from tile pixels using destination address and may load paired
attribute/tile data; they still require a complete source-table census and
runtime validation before an export policy is chosen. Palette upload uses
`LDH [C],A` with `C=68/69` or `6A/6B`, so searching only literal `E0 69` misses
this path.

The report's far-pointer runs are separate, lower-confidence leads. THPS1's
largest run starts at `007:45B1`; THPS2 has candidates at `005:7093`,
`008:6AC2`, and `008:6E07`. Their grouping, bank selection, and consumers need
to be established before they can be called graphics or compression tables.

The subsequent [THPS1/THPS2 audio-table census](THPS12-AUDIO.md) resolves both
audio banks in each title, the 14 nonempty music descriptors, effect-table
extents, and native stop/keep/start channel semantics. The production catalog and
untimed state sequencer implement the reviewed source behavior; APU rendering
remains unfinished. The [audio inspection command](THPS12-AUDIO.md#production-inspection-command)
exports bounded selections, state bytes and ordered register events.

The [audio state investigation](THPS12-AUDIO-STATE.md) records exact scheduling,
modulation, envelope and pitch behavior, bounded source instruction checks, and
the [native completed-drain oracle](BIZHAWK.md#confirmed-thps12-audio-driver-oracle).
The [production state sequencer](THPS12-SEQUENCER-PROPOSAL.md) matches 1,066 native
drain snapshots and 2,929 ordered register writes. A separate instruction-derived
fixture set covers all 91 logical music/effect scenarios over 10,920 updates.
PCM, register timestamps and interrupted-drain replay remain unimplemented.

The separate [THPS3 audio investigation](THPS3-AUDIO.md) identifies both native
sequence-driver banks, game selectors and eight wave streams. Its reusable
`thps3_audio.py` decodes exact wave-memory blocks, checks all source copy extents,
and compares a representative complete stream with native BizHawk state/register
events. Production `GbcThps3AudioCatalog` and `GbcThps3WaveStream` expose the
hash-gated catalog, original priority gate and explicit untimed timer state.
`gbc-audio-streams` exports the original tables and packed bytes, memory-order
digital indices, and full state/register traces. `validate_audio_streams_export.py`
checks those exports against original request/timer instructions, including exact
instruction and bank metadata. Packed and unpacked wave-memory values remain
inspection artifacts; sequence translation, interrupt timing and PCM rendering
are separate work. The source runner and native comparator remain independent
references for that unfinished integration.

The [THPS3 bank3F sequence proof](THPS3-SEQUENCES.md) closes the actual primary
and secondary command graphs and inventories channel-specific instruments and
parameter scripts. Its independent state model reproduces the full 111-byte
driver state and ordered register writes against original instructions and raw
native music/effect snapshots. `validate_thps3_sequence_model.py` reproduces
those checks without launching an emulator. `GbcThps3AudioSequencer` translates
the bounded bank3F state operations with immutable snapshots and transactional
bounds. The shared `gbc-audio-events` command exports THPS3 selection/update
traces; `validate_thps3_audio_events_export.py` checks actual exports against
original instructions. Interrupt scheduling and PCM are outside this layer.

The [THPS1/THPS2 graphics investigation](THPS12-GRAPHICS.md) resolves native
transfer tables, the corrected 58-entry THPS1 static-map extent, 52 source-bound
backgrounds, original-framebuffer comparisons, and THPS2's default LZSS path.
The remaining native graphics selectors and scrolling/sprite ownership are
still being examined.
