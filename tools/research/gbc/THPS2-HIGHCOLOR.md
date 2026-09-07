# THPS2 GBC high-color title source

`thps2_highcolor.py` reconstructs the selected **160×144 authored title
background entirely from ROM**. It matches all 23,040 pixels of four retained
native boot framebuffers. A separate nine-sprite source prompt explains the
fifth framebuffer exactly. No captured colors or pixels enter the renderer.

Verified cartridge SHA256:
`9b3505986288ff7f7648472e3caa555c044ec1f6b0e8f656f64811fd65b489a3`.
All banks below are hexadecimal. This is bank **19**, decimal 25.

```powershell
python -B tools/research/gbc/thps2_highcolor.py
```

Default output: `TestOutput/gbc-thps2-highcolor/highcolor.json`, `title.png`,
`press-start.png` (transparent source sprite layer), `title-with-prompt.png`,
original source buffers, and instruction-aligned disassembly excerpts.
The tool only reads the cartridge and retained native captures. It does not
execute the cartridge or alter emulator configuration.

## Native selection and bounded source schema

Literal caller `006:407D` selects display script `006:419A`. The script's transfer
command at `006:41AC` selects descriptors **90,91,92,45**, in that order. Its
native call at `006:41B2` invokes `000:356A`, which saves the previous bank,
selects bank 19 and calls `019:4000` before restoring that bank.

The bank-19 loader directly selects two compact byte planes. Each of its two
loops copies 20 bytes for each of 18 rows, using the same 18-entry little-endian
WRAM destination-offset table. It writes tile IDs to `D000` and attributes to
`D400`, then sets `C057=1` to request their VRAM transfer.

| Resource | CPU source | Physical interval, end exclusive | Shape |
|---|---|---|---|
| Destination row offsets | `019:405B` | `06405B..06407F` | 18 u16: 0,32,...,544 |
| Tile map | `019:407F` | `06407F..0641E7` | 20×18 signed tile IDs, 360 bytes |
| Attributes | `019:41E7` | `0641E7..06434F` | 20×18 native attributes, 360 bytes |
| Palette stream | `019:434F` | `06434F..0653CF` | 132 chunks × 32 bytes = 4,224 bytes |

The palette stream immediately follows the two explicitly sized map planes.
Its extent comes from the consumer's **132 iterations**, with **16 POP BC
instructions per iteration**, not from guessing an image boundary. It is one
palette-update schedule, not 132 image records. No further high-color resource
table is inferred from adjacent data.

| Transfer | Source | Target | Original bytes | Referenced title tiles |
|---|---|---|---:|---:|
| 90 | `07A:4000` | VRAM0:`8800` | 2,048 | 128 |
| 91 | `07A:4800` | VRAM0:`9000` | 2,048 | 128 |
| 92 | `07A:5000` | VRAM1:`8800` | 2,048 | 104 |
| 45 | `013:63E0` | VRAM0:`8000` | 2,048 | 0; separate prompt OBJ artwork |

All 360 background cells have distinct complete 16-byte tile owners after
ordered uploads. Transfer 92's 24 additional tiles are preserved in its source
extent. The attributes use palette bits 0..2 and VRAM bank bit 3; this exact
source has no flip or priority bits. The selected LCDC is `C7`, so background
tile addressing is signed. Scroll X/Y are both zero.

## Palette schedule and native timing evidence

`000:3579` disables interrupts, performs OAM DMA and the prompt/controller work,
selects bank 19, saves SP, and assigns `SP=434F`. It enables palette-index
autoincrement with `FF68=80`, waits for CPU-visible LY to become zero, and
streams words to `FF69`. Each iteration waits until STAT bit 1 is clear, then
writes 16 little-endian RGB555 words. The 64-byte palette index wraps, so these
32-byte chunks alternate slots 0..3 and slots 4..7. It restores SP and enables
interrupts after the final chunk.

The first two chunks **begin** on physical VBlank line 153. The second can
finish during line 0's OAM period, before visible pixels. Later chunks begin in
successive HBlanks and complete before the next line's pixels use those slots.
The early LY reset is distinct from the physical PPU line counter. The
[Pan Docs LY issue](https://github.com/gbdev/pandocs/issues/646) documents that
distinction; the [STAT reference](https://gbdev.io/pandocs/STAT.html) defines
the mode bits and CGB double-speed dot relationship. The title-specific phase
and actual source schedule are independently established by the following
native captures, rather than assumed solely from those references.

`TestOutput/gbc-bizhawk/thps2-highcolor-timing-01` records every one of 132 exact
`35B0` execute hits in one selected frame. E takes values 0..131, SP advances
`434F,436F,...,53AF`, bank shadow stays 19, and BGPI alternates its 0/32-byte
halves. The last POP sequence consumes through `53CE` and leaves SP at `53CF`.

`TestOutput/gbc-bizhawk/thps2-highcolor-write-start-01` records eight exact
`35B9` pre-write states. The **native serialized PPU** `lyCounter/ly_` values
are `153,153,0,1,2,3,4,5`; `lineTime_` is 912 and `ds_` is 1. Both isolated
hidden runs completed their frame/hit bounds and preserved original ROM and
configuration hashes. The script verifies these records on every run.

Do not use System Bus peeks of `FF44/FF41` as computed timing values: these
debugger reads expose stale backing IO bytes. In the first `35B0` hit the CPU
has already observed LY=0, while the bus peek still says `99`. The report uses
the native PPU fields instead. Serialized CPU `cycleCounter_` can also lag
inside execute callbacks; no cycle-perfect CPU write timestamp is claimed.

The resulting authored palette selection for raster row `y`, 0..143, is:

```text
slots 0..3: chunk min(130, 2 * floor((y + 1) / 2))
slots 4..7: chunk min(131, 2 * floor(y / 2) + 1)
```

Row 0 uses chunks 0 and 1; row 1 uses 2 and 1; row 2 uses 2 and 3. Row 130
and all subsequent rows use the final pair, 130 and 131. Each pixel chooses
its palette slot from the original attribute and its color from the original
2bpp tile. RGB555 uses the capture's vivid conversion `(component*255+15)/31`.

## Separate prompt and exact framebuffer comparisons

`000:35F7` maintains a separate blinking prompt. Table `000:3637` contains count
9 and nine four-byte `{relativeY,relativeX,tile,attribute}` records. Native
base OAM coordinates are Y=`90`, X=`34`; the visible artwork occupies nine
8×16 sprites at screen origin 44,128. Tiles are `30,32,...,40`, attribute 03,
and color index zero is transparent. Transfer 45 supplies their bytes; the
script at `006:41B7` selects OBJ palette **18** from `004:4C14`, 64 bytes.

When `C023` is zero or bit 5 of the updater's `C028` is clear, the updater hides
the nine records by assigning OAM Y=`F0`. Otherwise it copies the authored
records. OAM DMA occurs before the updater, and C028 is incremented afterward,
so captured live OAM is a pipelined state, not a direct evaluation of the
current captured counter. Comparisons use the independently source-authored
visible/hidden OAM forms, preserving that timing distinction.

| Original `thps2-boot-01` frame | Source image | Different pixels |
|---|---|---:|
| 720 | Background + source prompt | 0 |
| 840 | Background | 0 |
| 960 | Background | 0 |
| 1080 | Background | 0 |
| 1200 | Background | 0 |

All five captures also match all 720 map/attribute bytes, all four complete
2,048-byte upload ranges, final BG palette chunks 130/131, and source OBJ
palette 18. The prompt accounts for exactly 664 visible framebuffer pixels.
This gives **115,200 exact compared RGBA pixels** across the retained captures.

Background RGBA SHA256:
`d39db4fdd86c2c6b762c5758b74e7be7550088339a5d465fd0af25f4c0d0d11a`.

Background plus prompt RGBA SHA256:
`773258f399a68076526e28de474b151374cf2852912267c88a68af146c4329dd`.

The source streamer does not apply a fade table. These results establish the
selected authored title and the two observed prompt states. They do not claim
a general cycle-accurate PPU, all hardware revisions, arbitrary scene entry/exit
states, or complete sprite/animation support. Ordinary static map selector 13
is stale during this path and must not label the title image.
