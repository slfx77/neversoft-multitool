# THPS3 GBC initial static source map

This is an open investigation, not an asset-support claim. Reproduce against the
user-supplied ROM or its ZIP:

```powershell
python tools/research/gbc/thps3_static_census.py "path/to/Tony Hawk's Pro Skater 3 (USA, Europe).zip"
```

The script requires SHA-256
`1320a14ccfcd0e36a578620ea943da13655f85ed2a99f31eb96bd43b7bde57ec`.
Reports, source excerpts and disassembler verification live under
`TestOutput/gbc-thps3/`. No original game code is executed by these scripts.

## Proven source anchors

- Header `000:0101` jumps to `000:058E`. Startup stores boot A at `FF89`, checks
  `11` hex, and requests a speed switch through `FF4D` / STOP when needed.
- `000:05E3..05E9` selects bank 1 by writing `2150`, with bank mirror `FF8B`.
  Direct-flow traversal exposes 33 writes to that ROM-controller register.
- `000:005B` copies BC bytes from HL to DE; `000:0064` copies B bytes. `000:008F`
  clears BC bytes at HL. These are native loops, not compression formats.
- `000:0E2A..0EA3` consumes compressed source at HL and writes destination DE.
  Flags are consumed low bit first; literal, two-byte short back-reference, and
  longer back-reference branches are present. Zero long distance ends the
  stream. Length eight has an additional source extension byte. The complete
  source is retained in `decompress.txt`; the bounded production decoder,
  CGB bitmap catalog and independent native comparisons are now documented in
  [THPS3-GRAPHICS.md](THPS3-GRAPHICS.md).
- `000:0DBA` reads two bank/u16-address pairs from a descriptor. It decompresses
  the first to `9000`, copies `9800..9FFF` to `8800..8FFF`, then decompresses the
  second to `9800`; the final descriptor byte is stored at `C600`.
- Descriptor `000:0587` is specifically the **non-CGB fallback**: the caller
  `06AD..06B5` returns immediately when `FF89 == 11` hex. Its two streams are
  `02B:69D2` (physical `0AE9D2`) and `02B:711D` (`0AF11D`). It must not be
  presented as the ordinary CGB title bitmap.
- `000:0CB0..0D07` consumes a queued graphics transfer record and sets WRAM,
  cartridge and VRAM banks before writing `FF51..FF55`. It restores all three
  bank selections. `graphics-dma.txt` retains the literal field access order.
- Audio init `000:2196..21B7` explicitly selects bank `3D`, calls `3D:4009`
  and jumps to `3D:4000` with E=0. The four veneers at `3D:4000/4003/4006/4009`
  target `45EE/46B4/400C/4753`. Direct traversal from those veneers yields 1,266
  instructions and 29 direct writes to audio registers; indirect `[C]` and
  `[HL]` writes are additionally present and are not counted as direct targets.
- `3D:45EE` selects a source record at `3D:485A + E*14`. `3D:404B` selects
  a u16 pointer at `3D:4A1A + byteSelector*2`. Record extents are not yet proven.
- Fixed-bank `000:21EA` selects two-byte records at `2140 + A*2`; flags and
  the second byte feed the sound request queue at `21C6`. This provides a
  source-level bridge from game sound selectors to the bank-3D driver.
- A separate timer-vector path (`0050 -> 095E`) reaches `0983..09F6`, which
  advances a stored source pointer by 16 and streams a block to `FF30..FF3F`,
  then retriggers the wave channel. It needs its own sample/cadence analysis;
  decoding the bank-3D sequence driver alone would omit this asset route.

The subsequent [audio investigation](THPS3-AUDIO.md) resolves the second driver
in bank3F, the 43 game selectors, 32/7 primary descriptors, and eight direct
wave streams. All 1,462 copied source blocks pass native-instruction assertions;
a representative 253-block stream matches 5,825 real BizHawk register writes.
Exact APU rendering, interrupt placement and complete sequence decoding remain open.

The visible `HOTGEN STUDIOS LTD` and `MUSIC AND SOUND EFFECTS` credits are text
anchors at physical `0CA4F` and `0CAF9`. Raw occurrences of their u16 CPU address
are retained as candidates only; none is asserted to be an instruction consumer.

## Next executable evidence

Use the separately maintained BizHawk probe to capture registers and selected
bank mirror `FF8B` at exact execute address `0E2A`; dump destination VRAM/WRAM
after its return. An exact graphics-transfer hook at `0CED` records the DMA
source/destination registers after queue setup. The wrapper needs exact-address
closures because local BizHawk callback arguments are absent.

For audio, record calls at `21C6` (B/C request) and the bank-3D veneer entries
with the current bank confirmed. Trace timer `FF04..FF07`, `FF10..FF3F` writes
and the separate source fields `C46A..C46C` before committing to a renderer's
clock or sample rate. Preserve track loop/stop behavior explicitly.

The 4,657-instruction fixed-bank traversal starts from the header and all five
hardware interrupt vectors, including vectors whose enabled state is not yet
proven. Thirteen indirect/unresolved-bank edges remain. It is not a complete
code/data partition, and it does not prove runtime reachability or asset coverage.
