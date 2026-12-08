# THPS1 additional scrolling backgrounds: maps 6, 7 and 8

The three maps are additional source-owned 512x512 backgrounds. They belong to
the three-choice mode whose `C446` values are 5, 6 and 7; their graphics and
palettes are separate from both the five downward-scrolling levels and the
existing static bitmap bindings. This closes their asset ownership gap. It
does not extend the five-level collision contract or establish complete
presentation coverage.

Research checkpoint: 2026-09-09. The bounded Core catalog and four fixture tests
pass in the coordinated 22-case scrolling/bitmap/texture suite. The released
CLI also passes the complete actual-export verification below. This research
launched no emulator or build.
The original 1,048,576-byte ROM retains its bytes and modification time:
`a365aa4da19001f6894ce64ba1cf184e9144362353cdf3db3eae49ac8a8a347c`.
Bank:address notation is hexadecimal; selector and map numbers are decimal.

## Source contract

`6:5588` starts the choice screen and clears `C504`. The input paths at
`6:55F6..5618` wrap that selector through 0, 1 and 2. `6:55CF..55D6` writes
`C446 = C504 + 5`. A separate literal entry at `6:5580` writes `C446 = 7`.
`5:6B56` selects display script `5:6EBF` for the original `1D35` scheduler.
Both this script and the transition script at `5:6EF2` invoke `5:6F17`.
The exact script bytes and consumers are retained in the proof.

Callback `5:6F17` advances `C543` through three phases:

1. Phase 0 selects the four-byte row at `5:6F7A + (C446-5)*4`, queues each
   transfer through `091E`, then publishes through `095D`. The first zero
   terminates the row. It advances `C543` to 1.
2. Phase 1 selects the background palette at `5:6F86 + C446-5`, writes its
   ID to `C116` and the separate OBJ palette ID 2 to `C117`, then advances
   `C543` to 2.
3. Phase 2 selects the map at `5:6F89 + C446-5`, calls `0AF8` with that map,
   destination 0 and tile addend 0, then clears `C543`.

| Choice | C446 | Map | Transfers, in source order | BG palette | Descriptor | Chunk table | Dictionary prefix |
|---:|---:|---:|---|---:|---|---|---|
| 0 | 5 | 6 | 66, 67 | 31 | `7:4552` | `7:4791` | `2C:4000`, 904 bytes |
| 1 | 6 | 7 | 119, 120, 121, 122 | 62 | `7:455A` | `7:479D` | `2C:4B88`, 1,488 bytes |
| 2 | 7 | 8 | 130, 131, 132 | 63 | `7:4562` | `7:47A9` | `2C:5958`, 1,312 bytes |

The eight-byte descriptors are respectively `0202e5480700402c`,
`0202e54807884b2c` and `0202e5480758592c`. Each owns a 2x2 grid at `7:48E5`
whose four bytes are `00 01 02 03`, indexed as `y*width+x`.

`0AF8` reads each two-byte chunk-table root from `7:45A1 + C446*2`. Each
selected table contains four address-first, bank-last pointers to 512-byte
chunks. The chunks store 256 low index bytes followed by 256 high bytes.
Each dictionary record supplies four attribute/tile pairs in TL/TR/BL/BR order.
The maximum referenced index owns exactly the dictionary prefix shown above;
each prefix ends at the independently selected first chunk.

| Map | Four chunk addresses, all in bank 2C |
|---:|---|
| 6 | `4388`, `4588`, `4788`, `4988` |
| 7 | `5158`, `5358`, `5558`, `5758` |
| 8 | `5E78`, `6078`, `6278`, `6478` |

The same initializer copies a separate three-byte auxiliary root from
`7:456A + C446*3` into `C1E8`, `C1E6`, `C1E7`. For these contexts the bytes
are `40 00 98`, `40 00 9C`, `16 00 98`, at `7:4579/457C/457F`. These writes
are proved and retained as setup metadata; they are not needed to expand the
owned background raster and do not establish a new collision family.

Every selected transfer contributes pixels, and every referenced tile has a
complete 16-byte owner. Map 6 uploads 4,096 bytes from bank `1B`; map 7 uploads
6,912 bytes from bank `26`; map 8 uploads 6,144 bytes from bank `26`. Transfer
flag bit 7 selects VRAM bank 1. The materializer preserves signed BG tile
addressing, attribute bank selection, palette selection and X/Y flips.
The raw 64-byte palettes are at `4:4F31`, `4:56B1`, `4:56F1`.

The script's common transfers 73, 74 and 75, later transfer 61, OBJ palette 2,
actor initialization and fade/wait commands remain separate setup evidence.
They must not be silently treated as owners of the background pixels. The
transition script has different preparation steps and shares the same
three-phase background callback.

## Original and retained native proof

Reproduce with the existing original-instruction runner:

```powershell
python -B tools/research/gbc/thps1_extra_scrolling.py
```

The [proof.json](../../../TestOutput/gbc-thps1-extra-scrolling/proof.json)
is 208,001 bytes, SHA256
`b19a105779c78752f47c1961a6722767be5f015a40a4f820a4fb3f5250b35df5`.
It retains exact source ranges/hashes, the script bytes, all transfer owners,
setup results, original loader results and capture provenance. The adjacent
map folders retain grid, expanded tile/attribute planes, dictionary prefixes,
raw/effective palettes and both palette renderings.

The original-code proof executes 21 calls and 279,786 instructions: the nine
callback phase cases plus twelve calls to original loader `0CA9`. Each map is
loaded at four 256-pixel quadrant origins, with its original descriptor,
chunk table and dictionary. All 12,288 resulting tile/attribute pairs match
the separately expanded 64x64-cell maps. Registers, flags, bank, WRAM hash,
scratch bytes and normal return outcome are retained per call. This proves
the selected source and loader result; it does not simulate interrupt timing
or claim every camera/stripe transition.

Retained natural captures from `thps1-sprite-default-mode-01` and `-02` provide
18 map-6 frames. Every selected background upload matches ROM; 5,872 visible
tile/attribute comparisons match both the WRAM ring and physical VRAM. The
retained native PPU palette equals the source full-bright palette, calculated
per RGB555 word as `word | ((word >> 8) & 2)`. Raw palette colors remain
available separately. Screenshots use the retained vivid 5-bit expansion.

All 348,160 compared screenshot pixels match. Comparison excludes the lower
16 HUD rows, all OAM bounding boxes and coordinates outside the map; it uses
the displayed camera obtained from the captured camera and signed previous
delta. Frame 2130 is explicitly excluded because its live palette is black
during the transition. The proof pins run/config/probe and capture hashes,
rechecks both copied ROM hashes, and verifies no memory intervention was
configured. These are retained frame comparisons: **native loader-boundary
calls are zero**. The mode-02 watch at `700F` is a skater initializer return,
not a scrolling-loader boundary. Maps 7 and 8 have **zero native coverage**.

| Map | Complete effective-palette RGBA SHA256 |
|---:|---|
| 6 | `826efb96bf4856a1910332cd98d38f9a619d12b82425ae30955fbc91b3cca4c5` |
| 7 | `255ff6a96dacad5ee1e4c3926083e24878156ac9c26a236185496533ea36d0ff` |
| 8 | `6fe90fcac86384f8a466ee5fbc720542aea2f6f3967488ff197802070fb54ff1` |

None of the three dictionary roots matches the 58 static map descriptors.
None of the complete 512x512 rasters matches the 52 existing bound static
rasters, whose dimensions are 160x144 or 256x256. Thus these are additional
complete background entries; this comparison does not claim that every
individual tile or cropped motif is unique. The existing static maps 27/28
use dictionary `2C:6678`, after these owned ranges.

## Bounded catalog and additive routing

`GbcThps1ExtraScrollingCatalog` now supplies a separate three-entry collection
with explicit choice, native `C446` and map IDs. It preserves the existing
five-level indices and terrain API bounds, reuses the established source
record types and CGB renderer, and retains per-context transfer counts and
zero-terminated rows. Raw palette bytes and full-bright rendering policy
remain explicit.

Each immutable entry exposes its descriptor/grid, chunk-root/table and
four chunk sources, required dictionary prefix, ordered transfer descriptors
and payload sources, palette selector/data, auxiliary root and exact selector/
callback/script evidence. `ReadSource` accepts registered owned sources only;
all read methods return copies. `RenderBackground` accepts the entry index
0..2 and disposes an in-progress result if cancellation arrives before
publication. Catalog names are `scrolling_map_06/07/08`.

Root-owned integration appends these entries at common bitmap indices 52..54
with source kind `extra-scrolling` and actual map IDs 6..8. The texture catalog
appends them after its existing 438 entries to preserve prior sprite indices.
The Windows route verification is tracked separately.

The portable [GbcThps1ExtraScrolling.json](../../../tests/NeversoftMultitool.Tests/GoldenFiles/GbcThps1ExtraScrolling.json)
retains all three source graphs, expanded planes, palette variants and complete
raster hashes, the 21 original results, and the 18 native map-6 masks/hashes.
It is 258,527 bytes, SHA256
`ad9c3187d4fac4e1f028c1adb01f0b597cec19531a942f3d4c926061b09fae17`.
The four focused facts cover exact ownership and all 14 selector evidence
roles, independent dictionary ends, selected transfer queues and bank flags,
both palette raster variants, all original loader cells, 348,160 native
pixels, identity/bounds/copy isolation and cancellation. Broader gameplay,
collision and complete presentation claims need their own consumer proof.

## Coordinated build and actual CLI export

Root build 7448 passed with zero warnings/errors in 48.58 seconds. Test 51793
passed all 22 cases, with no failures or skips, in 18.945 seconds; these include
the four new catalog facts and the common bitmap/texture/export regressions.
The released CLI DLL SHA256 is
`0a4381f17c3dd17159e72a54e166fc797bf16f1ec67231e78224431114a5e251`.

The fresh [actual run](../../../TestOutput/gbc-thps1-bitmaps-actual-scrolling-01/run.json)
passed in 10.254 seconds. Its
[independent verification](../../../TestOutput/gbc-thps1-bitmaps-actual-scrolling-01/verification.json)
checks exactly 608 exported files: all 52 prior static rasters, 103 selector
contexts and 1,240,576 pixels, plus the three new rasters and 786,432 pixels.
The added family owns 82 distinct exported source ranges, 28,305 source bytes
and 42 selector-evidence bindings. Raw/effective palettes, expanded tile and
attribute planes, physical VRAM and every source file match the original ROM
and independently generated fixture. No additional files are accepted.

The run pins 12 input identities before/after: original and copied ROM, CLI
assembly and runtime metadata, ImageSharp assembly, both goldens and the
runner/verifier sources. All hashes and modification times remain unchanged.
`run.json` SHA256 is
`675152cb02e868c1d3100b8914d753b1fe5fb9da372f215c53e589d37ff3b4b2`;
`verification.json` SHA256 is
`e79a6960581a5427d35116f1036557b1293587baface9d30893fdcec1a625261`.

Reproduce with a fresh output directory and that released binary:

```powershell
python -B tools/research/gbc/run_thps1_bitmaps_cli_verification.py --cli TestOutput/gbc-scrolling-build/bin/NeversoftMultitool/debug_net10.0/NeversoftMultitool.dll --expected-cli-sha256 0a4381f17c3dd17159e72a54e166fc797bf16f1ec67231e78224431114a5e251 --output TestOutput/gbc-thps1-bitmaps-actual-scrolling-02
```

`validate_thps1_bitmaps.py` still accepts historical 52-image exports. It
validates the additional family when present; `--require-extra` requires all
three new entries. The actual runner always sets that requirement.
