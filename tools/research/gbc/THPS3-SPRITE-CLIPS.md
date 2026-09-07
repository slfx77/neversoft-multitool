# THPS3 authored sprite clips

`thps3_sprite_clip_census.py` follows the original controller's explicit
selectors into bank5. Its count-driven closure contains **717 clips and 5,000
frame words**, including all18 clips retained by the separate natural timeline
capture. This is a source inventory and an untimed state proof; it does not
claim that every controller combination occurs naturally.

The supported ROM is the1MiB THPS3 cartridge with SHA256
`1320a14ccfcd0e36a578620ea943da13655f85ed2a99f31eb96bd43b7bde57ec`.
Source bytes and modification time are protected. No emulator was launched
for this census. The shared research timeline helper was not changed.

## Source ownership

Fixed `260F` loads `HL=4069`, `C=2` and calls task initializer `1468`.
The initializer records C as the task's ROM bank and HL as its entry point.
Bank2 `40B3` subsequently supplies `DE=410C`, `A=2` to scheduler `14CE`, which
maps A and jumps to DE. The census traverses direct bank2 control flow and
these exact `LD DE; LD A,2; JP14CE` transitions.

Two controller tables are independently reachable before adding their
callback roots. Bank2 `537E` selects table `5602`; `5FCF` selects table `62A2`.
Consumer `56F5/5708` advances eight-byte records until the first zero condition
pointer. The tables contain16 and17 records, respectively. Each record has
a condition pointer and three callback pointers; `5384` and `5FD5` dispatch
the callbacks. Their immediate arguments supply the additional animation
selectors and phase descriptors.

The resulting closure contains5,563 code instructions. The walker stops at
the indirect callback sites and the inline `RST00` table at bank2 `6BDE`;
it does not treat those table bytes as sequential code. Explicitly decoded
callback fields supply the relevant indirect roots. This is not a complete
partition of all bank2 code and data.

| Data shape | Source consumer | Proven inventory |
|---|---|---|
| Eight-way slope roots | Fixed `384B`; `D7C2 &7` |9 unique16-byte tables |
| Four-way orientation rows | Fixed `388E/38C8`; `D7A7 &3` |171 unique8-byte tables |
| Five-way speed rows | Bank2 `5AAC`, fixed `38E3`; bucket clamped to0..4 at `5AE7` |8 unique10-byte tables |
| Three-phase descriptor | Bank2 `5407`; word fields3,5,7 |7 descriptors of9 bytes |
| Three-phase paired descriptor | Bank2 `6080`; word fields3,5,7,9,11,13 |7 descriptors of15 bytes |

The nine slope roots are bank5 `4000`, `4074`, `4138`, `458C`, `4628`,
`4C14`, `4C24`, `4D9C`, and `4DAC`. The root `4628` uses the common eight-word
layout, but its controller wrapper `42B3` allows only slope selectors0/1;
other slopes fall back to `4000`. The report preserves that gate. The other
six stored words are not claimed as naturally accessed through that wrapper.

The speed path first chooses one of two four-word tables in **bank2** at
`5AF6/5AFE`, based on `D7B2`, then indexes by `D7A7 &3`. Those words identify
five-word rows in **bank5**. This bank distinction matters: the same CPU
address can hold unrelated controller instructions in bank2 and clips in
bank5.

The phase descriptors begin with a trick selector byte and a16-bit rate;
they are not arrays of clip pointers. Their explicit word fields point to
bank5 four-way rows. Nine more four-way rows pass through RAM `DB52/54/56`:
the exact immediate stores at `63B5/63DD/6405` supply the three sets, and
`6486/64D6/6568` consume them. Arbitrary restored RAM pointers are not added
to the inventory.

Every root, row, clip and descriptor retains its source address, exact byte
length, hash, pointers and source owner. Neither plausible-pointer scanning
nor a following pointer determines an extent. Alias pointers retain their
individual owners while sharing one decoded clip.

## Clip data and state

A clip is a nonzero count byte followed by exactly that many little-endian
words. The low12 bits select the artwork frame, bits13/14 supply the object's
orientation flags, and **only the last word's bit15 controls looping**.
Bit12 is retained as uninterpreted metadata. In this source inventory all
bit12 values are zero, and no nonfinal word sets bit15.

The717 clips occupy10,717 bytes. Their lengths range from1 to20 frame words;
52 clips loop, and the others clamp at the final frame. Frame IDs range
from0 through1679. Together with144 slope-table bytes and1,448 row-table
bytes, the count-driven ownership covers **bank5 `4000..7014`** continuously:
12,309 bytes. The remaining4,075 bytes at `7015..7FFF` are uniformly `FF`;
they are recorded as observed remaining bytes, not decoded as clips or code.

The frame word does not specify an artwork group. Player initialization at
bank2 `40CD` reads the group from `2:4000[D775]`. The known15-character prefix
chooses group1 for selectors4/5/9 and group0 otherwise. A global bound on
D775 is not claimed here. The separate direct clip at bank5 `7004` explicitly
switches the object to group4 at bank2 `5775`, saving the previous group in
DBE4. A renderer must retain the caller's group instead of attaching one
universal group to every clip.

The separate [timeline research](THPS3-SPRITE-TIMELINE.md) documents `37A9`
initialization and `37BE` stepping. Two selection details are also proven by
the original instructions:

- `388E` always updates the rate and selected pointer. It preserves the
  accumulator if the previous clip appears anywhere in the selected
  four-way row, including a different orientation; otherwise it resets it.
- `384B` preserves the accumulator unconditionally when its slope-root
  address equals the root shadow at `D7AB/D7AC`. A changed root uses the
  preceding membership rule. The selector itself does not validate whether
  a retained accumulator is valid for the newly selected clip.

## Reproduction and independent fixtures

```powershell
python -B tools/research/gbc/thps3_sprite_clip_census.py <canonical-game.gbc>
```

Default outputs are under `TestOutput/gbc-thps3-sprite-clips`:

- `census.json`: complete source-owned roots, rows,14 phase descriptors and
  717 clips, plus source evidence, exact extents and coverage assertions.
- `sequence-golden.json`:7,653 original-instruction cases and449 retained
  native pairs. This is suitable for a later C# fixture without deriving
  expected state from a translated implementation.
- Eight short source excerpts covering entry, selection, callback bounds,
  descriptor fields and RAM-mediated rows.

The original instruction cases execute613,616 SM83 instructions:
724 selector reset cases,684 orientation counter-retention cases,528
slope/root cases,717 initializations and5,000 frame steps. All27 object
bytes are checked, along with the relevant boundary flag and restored ROM
bank. Step cases use rate257 and fractional accumulator255 at every authored
frame; the separate timeline validator contains broader arithmetic edges.

Fixture expected bytes, flags and bank are copied only from the SM83 runner
after it executes the original source. A separately expressed state model
is used as an assertion, never as the fixture producer. `sourceCases`
records the operation, explicit input selectors/rate/root, complete before
and after object bytes, and resulting flags/bank. `step.carry` is the
timeline boundary result. The fixture's default object address and initial
bank apply to source cases; native pairs retain their actual object address.

The native section copies before/after bytes directly from the original
`sprite-timeline.tsv` in `thps3-sprite-timeline-natural-01`, verifies their
agreement with the root timeline report, and records report/trace/probe
hashes. It preserves the existing scope:449 complete object/GPR pairs,
440 full-bus pairs, and9 explicit interrupt-overlap pairs excluded from
full-bus replay. These are the previously retained group0 observations,
not new natural coverage of all717 clips.

No playback duration, renderer result, controller reachability, CPU-cycle
clock, or hardware timing is inferred from this inventory.

## Production API

`GbcThps3SpriteClipCatalog` loads only the verified cartridge and retains
immutable roots, rows, phase descriptors, callback and speed-orientation
tables, source owners and clips. `ReadSource` and `ReadClipSource` return
copies of registered source bytes. The private timeline source view contains
only the12,309 owned bank5 bytes; the catalog exposes no full-ROM buffer.

`GbcThps3SpriteTimeline.Restore` clones all27 object bytes plus a separate
16-bit slope-root shadow and command ordinal. Snapshots and results expose
read-only copies. Its methods correspond to the original calls:

| Method | Source operation |
|---|---|
| `InitializeClip(address, rate)` | `37A9`, preserving other object bytes and external root shadow |
| `SelectOrientation(table, selectorByte, rate)` | `388E`, including low-byte-first membership comparison |
| `SelectSlope(root, slopeByte, orientationByte, rate)` | `384B`, including masked selectors and root retention |
| `SelectSpeedFrame(table, bucket)` | `38E3`, for a registered speed-table bucket0..4; installs rate0 |
| `AdvanceFrame()` / `AdvanceFrames(commands)` | Explicit `37BE` calls, reporting the old selected frame and carry/loop/clamp |

All addresses belong to registered source records. Restored state may contain
stale pointers/cursors so initialization or selection can repair it. Advancing
an unregistered clip or out-of-clip cursor fails without changing any bytes;
the API does not promote adjacent source reads into an authored clip extent.
Original selectors can retain an accumulator that is invalid for the newly
selected clip, exactly as documented above. A later advance detects that
unsupported state instead of silently resetting it.

Each call/batch is transactional across object bytes, root shadow and ordinal.
Cancellation, source-read limits, command limits and ordinal overflow roll
back the entire batch. A batch contains at most4,096 explicit calls; this is
an execution bound, not a timing unit. The object's group byte is always
preserved. No renderer or CLI dispatch is added by these classes.

The coordinated cross-platform build passed with zero errors. All seven
THPS3 focused tests passed, including the independent source and retained
native fixtures; the combined THPS2/THPS3 timeline run passed 13 tests with
no failures or skips.

## Bounded animation PNG export

`gbc-sprite-animation <rom> --clip 0x4160 --context 0 --rate 256 --steps 120 -o <directory>`
selects an explicit registered bank 5 clip and source artwork group. The
context is required and limited to groups 0..4; addresses accept decimal or
`0x` hexadecimal. The raw unsigned 8.8 rate defaults to 256 and accepts
0..65535. Steps default to 120 and are bounded to 1..4096 original `37BE`
calls. These values carry no frame duration or controller scheduling claim.

The isolated initial object contains the supplied group at byte 12 and zero
in every other byte, with an external root shadow of zero. Original `37A9`
then installs the requested clip and rate. This input is explicit export
context, not an inferred native controller default. The manifest retains
the initial, initialized and final 27-byte states and every ordered update,
including its full state, old selected frame word, accumulator and boundary
flags. Artwork uses the selected group's default source palette.

Each unique source frame/orientation produces one PNG. Every PNG shares a
canvas made from the union of the selected source-origin bounds, preserving
the same object origin across the sequence. Ordered updates reference these
deduplicated files. Original frame bounds, placement, source references,
palette bytes and pixel/file hashes remain in the manifest. The original
clip bytes, packed RGB555 palette and three state files are also exported.
All selected frame ownership and all output paths are checked before any
publication. The plan is bounded to 128 MiB of unique canvas raster work and
32 MiB of encoded output, with the existing source/adjacent-file protections.

`validate_thps3_sprite_animation.py <directory>` independently runs the
original `37A9`/`37BE` instructions and the research source sprite renderer.
It checks every state transition, all exported RGBA pixels, the common
canvas, source metadata, file membership and hashes. Its report is written
outside the export. Seven command test cases cover looping, clamping,
group 4 clip `7004`, deduplication, bounds and publication/source guards.
The command's coordinated cross-platform compile passed with zero errors.
The three actual exports below also pass the independent verifier; all use
rate 256 and 120 explicit updates. All seven focused command tests passed
in the coordinated animation/text run: 17 total tests, no failures or skips,
40.815 seconds (`gbc-integration/gbc-animation-text-tests.log`).

| Clip/group | Original instructions | Unique PNGs | Canvas pixels compared | Files / bytes |
|---|---:|---:|---:|---:|
| `4160` / 0, loop | 9,698 | 15 | 17,280 | 21 / 145,427 |
| `408C` / 0, clamp | 12,212 | 3 | 2,304 | 9 / 94,375 |
| `7004` / 4, special group | 12,097 | 8 | 8,192 | 14 / 116,099 |

The outputs are under
`TestOutput/gbc-integration/thps3-sprite-animation-{loop,clamp,special}-01`.
Sibling `*-source-validation.json` reports retain the exact manifest hashes
and comparison totals. `thps3-sprite-animation-actual-runs-01.json` records
the command arguments and source ROM/compiled CLI identities. Both protected
files retain their original bytes and modification times. Across the three
runs, all 360 full state transitions and 27,776 canvas pixels match; this
adds actual export validation without widening the natural controller or
timing scope described above.
