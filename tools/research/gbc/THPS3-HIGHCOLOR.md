# THPS3 GBC high-color pictures

`GbcThps3HighColorCatalog` owns the three fixed-ROM records at `2110..213F`,
selected by C at `1E90`. These are separate from the nine ordinary `0D08`
bitmaps. The pictures show the title logo, Career Complete and All Careers
Complete. Natural startup reaches selector 0 at frame 604 in the retained run.
The literal selector 1 caller is `1:4DF2 -> 1:4E13`; selector 2's natural caller
remains unresolved. Controlled C=1/2 cases prove those records' native rendering,
without claiming natural reachability.

## Source layout and ownership

Each 16-byte record contains five bank/u16-address triples and one unconsumed
zero byte. All five streams use the existing `0E2A` codec. Independent token and
native-sentinel decoder forms agree on every consumed source byte and output.

| Slot | Decoded bytes | Native destination |
| --- | ---: | --- |
| 0 | 2,048 | VRAM0 `8800..8FFF` |
| 1 | 3,712 | First 2,048 to VRAM0 `9000..97FF`, then 1,664 to VRAM1 `8800..8E7F` |
| 2 | 360 | Compact 20x18 tile IDs copied into VRAM0 map `9800` |
| 3 | 360 | Compact 20x18 attributes copied into VRAM1 map `9800` |
| 4 | 4,608 | 144 chunks of32 palette bytes at banked WRAM `C9E5` |

Every selected signed tile has a complete upload owner. No unrelated VRAM
contents are supplied as missing art. Raw and decoded exports retain the whole
source extent, including the title's unused final 15 palette chunks.

## Palette timing and prompt

At `1F08`, SP is saved then changed to `C9E5`. `1F24..1F5B` pops and writes
32 palette bytes per iteration. Native pre-write PPU states show that chunks 0/1
begin on physical VBlank line 153, while LY already reads 0; subsequent writes
occur during successive HBlanks. System Bus LY/STAT snapshots alone are stale
for this purpose. Both initial halves are ready for visible line 0.

For scanline y, the first half uses `min(lastEven, 2*floor((y+1)/2))`; the second
uses `min(lastOdd, 2*floor(y/2)+1)`. The title's last chunks are 128/127, with 129
iterations ending at LY 127. The other pictures use 142/143, with 144 iterations
ending at LY 142. The title updater restores palette 0 to white for rows 129 onward.

Title setup `2046` separately decodes `2D:60EE`: 119 stored bytes become 320 bytes
of tiles, uploaded to VRAM1 `9000`. It generates twenty sequential tile IDs and
attributes 08 at map `9E00`. `2093` checks FFA6 bit 4, selects this alternate
background map for rows 129..135 using palette `2100`, then restores the normal
map and white palette `2108`. This prompt is a background-map overlay, not OAM.
Captured HRAM is after the updater increments FFA6; native comparison uses the
previous byte. Exported PNGs contain the authored background alone; the prompt's
compressed/decoded tiles and both palettes remain separate source artifacts.

## Reproduction and validation

`run_thps3_highcolor_probe.py` creates a private full emulator/runtime/config/ROM
copy through the existing launcher. Its separate Lua helper records a bounded
960-frame run, the first completed load, one full palette iteration sequence,
eight pre-write native states and three framebuffers. Selector0 is read-only;
selectors1/2 change C exactly once at the original loader. No ROM/PC/SP/map edits
are made. Every run checks its original ROM and configuration hashes.

Run it once per selector with a fresh output directory named
`thps3-highcolor-0-01`, `-1-01`, `-2-01` under a native capture root. Then run:

```powershell
python -B tools/research/gbc/thps3_highcolor.py <verified-rom> --output TestOutput/gbc-thps3-highcolor --native-root TestOutput/gbc-bizhawk --golden tests/NeversoftMultitool.Tests/GoldenFiles/GbcThps3HighColor.json
```

All 33,264 loaded picture bytes, 417 palette chunk/SP/index observations and 24
pre-write physical scanline states match. Nine native framebuffers match the
independent source renderer: 207,360 pixels. Two title frames include the prompt;
their 227 changed pixels each match the independently rendered map-row overlay.
The other seven match the background alone.

The common catalog now exposes 12 THPS3 entries. `gbc-bitmaps` produces 139 files,
including 12 PNGs, all 51 ordinary/high-color stream pairs, the separate prompt
stream pair and metadata. The actual output passes `validate_thps3_bitmaps.py`
with `--highcolor-capture-root`, checking exact membership, every raw/decoded
source, all 276,480 image pixels and retained native captures. Evidence:
`TestOutput/gbc-integration/thps3-highcolor-bitmap-verification.json`.

Three focused catalog tests cover the independent source/native goldens,
common-catalog rendering, unknown inputs, cancellation and snapshot isolation.
Existing CLI/Texture tests include the added records and late-batch conflicts.
General sprites, gameplay animation, live fades and arbitrary PPU emulation
remain separate work.
