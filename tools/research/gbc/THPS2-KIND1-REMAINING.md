# Remaining THPS2 kind-1 sprite ownership

The retained kind-1 table has **92 records**. Frames 39/40 already belong to
the separate map-18 widget catalog. This audit reconciles the remaining **90**
records with the **15 kind-1 initializers** and the literal creator calls in
bank 6. It closes **15 additional source-selected assets**, frames **25..37
and 41/42**; **75 records** still have a producer or ownership gap.

Cartridge SHA256:
`9b3505986288ff7f7648472e3caa555c044ec1f6b0e8f656f64811fd65b489a3`.
Bank and CPU addresses are hexadecimal; counts and frame indices are decimal.

## Options menu: frames 25..37

Starter `06:6579` selects display script `06:6654..6690`. Its ordered uploads
are **46,47,48,49,50,51,29,30,31,32**, followed by map 10 and **OBJ palette 12**
at `04:4A54` (64 bytes). Callback `06:66B7` creates four type-10 objects;
`06:6754` creates the submenu's three. The submenu transition at `06:6625`
and return at `06:6644` clear/recreate objects while preserving the loaded
graphics context.

Type 10's initializer at `03:4B8E` supplies kind 1, initial frame 25, tile
addend 0 and draw enable. The creators replace object field 3 from the exact
frame/Y pairs at `06:67E8` and `06:67F0`. Selection updates at `06:6705` and
`06:6799` write the selected object's frame offset 1 and palette addend 0;
unselected objects receive offset 0 and palette addend 1. The submenu heading
is excluded from that selection loop and retains frame 25 / palette addend 0.
The X positions use the 13-byte frame table at `06:67F6` after adding the
selected frame offset.

| Frames | Role | Palette addend | Physical artwork owner |
|---|---|---|---|
| 25 | Submenu heading | 0 | Transfer 46 |
| 26/27 | Submenu item | 1 / 0 | Transfer 47 |
| 28/29 | Submenu item | 1 / 0 | Transfer 47 |
| 30/31 | Main-menu item | 1 / 0 | Transfer 48 |
| 32/33 | Main-menu item | 1 / 0 | Transfer 49 |
| 34/35 | Main-menu item | 1 / 0 | Transfer 50, VRAM bank 1 |
| 36/37 | Main-menu item | 1 / 0 | Transfer 51, VRAM bank 1 |

The other artwork owners use VRAM bank 0. The audit resolves every 32-byte
8×16 piece against the **last overlapping transfer in the selected script**,
retaining the complete upload owner and each consumed source subrange.
Background uploads 29..32 do not replace those OBJ allocations. The 13 frames
contain **101 pieces**; their complete upload owners total **3,264 bytes**.
The largest source scanline has ten candidates, so the upcoming isolated
preview proof must retain the shared hardware sprite-plane policy.

These are potential asset contexts after the creator/selection updates.
They do not assert that all objects are simultaneously allocated, visible,
or at their initial positions in a captured frame. Frame 38 is not selected
by these two source tables and has not been added by visual similarity.

## Progress screen: frames 41/42

Starter `06:73DF` selects script `06:7412..7440`, which loads transfers
**74/75** and **OBJ palette 28**, at `04:4E2C`. Callback `06:746C` allocates
type 17, kind-1 frame **41**, at authored object X/Y `50/18`. It calls
`06:785D`, which allocates type 18, frame **42**, for set bits among the four
progress bits read through the selected level record. Frame 42's authored X
is `10`; Y comes from the seven four-byte rows at `06:78C9`.

Both frames consume transfer **75**, descriptor `08 11 70 68 00 80`:
**128 bytes from `11:6870` to VRAM bank 0 at `8000`**. Frame 41 consumes the
first 64 bytes with palette addend 0; frame 42 consumes the final 64 with
palette addend 1. Both are 16×16 source boxes with left/top `(0,-8)` and two
pieces. Their source positions, normalized preview origin `(8,24)`, allocation
conditions, and later controller activity remain distinct.

Four already-retained snapshots contain enabled frame 41 objects:
`thps2-level-natural-02` frames 3000/3300/3600 and
`thps2-level-natural-03` frame 3000. All four have the exact complete 128-byte
upload in physical VRAM bank 0 and palette 28 in `C0F6..C135`. These are
**data-plane comparisons only**. This audit does not compare hardware OAM or
framebuffer pixels, and does not claim an observed frame 42 object.

## Explicit remaining gaps

| Frames | Source lead and remaining work |
|---|---|
| 0..21 | Initializers 3/4/6/8; no correlated literal bank-6 creator in this audit. Retained frames 2/4/5/7/9 are observations only. |
| 22 | Initializer 9 and program 4; correlated bank-6 creator still missing. |
| 23/24 | Cursor creators `06:5725`, `5EB7`, `4DC1`; correlate each screen's final art/palette allocation and program-4 visibility. |
| 38,90,91 | No selection edge from the closed options family; producer remains unidentified here. |
| 43..81 | Type 20 creator `06:5826` writes `43 + 3*C273 + C664`. Dynamic upload builder `06:5C8F..5CFA` selects records through `5EC7/601B`, then submits `0762` to `8000/8A00`; prove record extents and final palette selection. |
| 82 | Type 21 creator `06:5A93`, tile addend 32 / palette addend 1, points to transfer 88 at `8200`; close the list-driven caller/allocation context. |
| 83..89 | Type 23 creator `06:4E53` selects `83 + C666[C653]`; dynamic art/palette producers and selector extents remain to be proved. |

All **13 literal `CALL 2D37` / `CALL 2CFF` byte sites in bank 6** are
reconciled: 12 are the listed kind-1 creator instructions and one is the
existing kind-0 menu creator at `06:45F3`. This finite byte-site inventory
does not establish the absence of dynamic calls, tail calls or creators in
other banks, and is not a whole-ROM reachability claim.

## Retained audit and next proof

`thps2_kind1_remaining_audit.py` completed **PASS**. Its
`TestOutput/gbc-thps2-kind1-remaining-01/audit.json` is **236,256 bytes**,
SHA256 `d6ca08de8f454228131001a97fde124eba2077ba0c2094b84c3a6fbec0431c9b`.
The folder has a `.keep` marker. Original ROM, prior censuses and the eight
retained WRAM/VRAM input files preserved their bytes, hashes and timestamps.

The audit adds **zero original instruction calls, zero native emulator calls
and zero rasters**. The approved next step is a separate original-helper and
independent Python pixel fixture for these 15 source-bound frames, preserving
both physical VRAM banks, authored source bounds, palette selection and the
four retained frame-41 observations as separate evidence.

The subsequent `make_thps2_kind1_menu_reference.py` fixture completed **PASS**:
**15 original `08:40A6` helper calls / 8,013 instructions**, **190 source
ranges / 8,728 referenced bytes**, and **15 independent Python rasters /
13,824 RGBA pixels / 3,626 opaque pixels**. It composes complete owned uploads
in their physical VRAM banks, then crops the complete normalized source box.
Original calls preserve seeded unused-OAM canaries; the separate canonical
asset OAM fills unused slots with `(F0,00,00,00)`.

`GbcThps2Kind1Menus.json` and
`TestOutput/gbc-thps2-kind1-menu-proof-01/proof.json` are identical
**378,356-byte** files, SHA256
`ebf6d5a9ee5aae2febf31be892a19daf3973b28ee2e8145b1181610a74d148e6`.
The retained folder has `.keep`. There are **zero native calls or new native
pixel comparisons**. Constructed helper objects use source-selected
kind/frame/tile/palette fields, normalized positions, and explicit zero filler
in unrelated fields; they are not captured complete post-creator objects.
Existing generic/widget/texture goldens and original helper files are
unchanged. Independent source-audit review passed; fixture review is pending
before Core integration.
