# THPS2 unresolved static maps: explicit selector audit

**Maps 1, 3, 4, 5, 6, 9, 14 and 20 remain raw-only.** Six have no selector in
the closed explicit caller set. Maps 3/4 have a source-owned selector in a
dormant animation controller, but its normal main-state entry is bypassed and
its calculated source ranges overlap other owned assets. This is not evidence
of additional valid animation frames or cartridge-wide unused data.

This 2026-09-09 audit reads the original ROM and retained reports/captures.
It executes no original instructions, starts no emulator, renders no images
and changes no Core code. Original ROM bytes and modification time are
unchanged, SHA256
`9b3505986288ff7f7648472e3caa555c044ec1f6b0e8f656f64811fd65b489a3`.
Bank:CPU addresses below are hexadecimal; map IDs and counts are decimal.

## Closed explicit selector set

Static entry `0A12` submits mode 2; `0A16` submits mode 0. The common writer
`0A43` stores mode A at `C176`, map B at `C177`, destination C at `C178`
and tile addend D at `C181`. `0A19` submits scrolling mode 1 and uses a
different descriptor table. The script map handler selects among these
entries from its fourth parameter.

The full-ROM absolute CALL/JP byte-pattern scan, including conditional forms,
finds exactly the following sites. The sites are confirmed against their
instruction-aligned local consumers, not treated as code solely because a
byte pattern matched.

| Entry | Source callers and map domains |
|---|---|
| `0A12` | Script handler `0:1813`; native `6:69E5` selects 19, `6:6E51` selects 18, `6:7467` selects 21..27. |
| `0A16` | Script handler `0:1805`; native `4:5ED3` selects 33..40. |
| `0A19` | Script handler `0:180E`; scrolling callback `0:1CBF`. |
| `0A43` | No absolute CALL/JP reference; reached from the wrappers above. |

All **32** absolute script-start sites targeting `190A` are accounted for:
31 immediate `LD DE` sites select 28 unique roots; `0:1E41` selects the seven
level scripts through bounded arrays at `1E44` and `1E4A`. Together these are
exactly the **35** roots already retained in the screen census. Its structural
walk has no stop or unknown opcode. The literal static map operands cover
21 distinct IDs; their intersection with the unresolved set is **3 and 4**.

No native static selector or explicit script selects maps **1, 5, 6, 9, 14,
20**. The audit does not substitute scrolling IDs, adjacent upload descriptors
or visually plausible palettes for missing owners. No direct `LD [C176],A`
or `LD [C177],A` byte-pattern writer exists; the known state writer uses HL.
This observation does not close arbitrary pointer writes or indirect calls.

## Maps 3/4: exact dormant selector and bypass

`0:0319` selects bank 3 and calls `4800` each main tick. That controller
dispatches on `C63A`. Its state-1 arm at `3:480B` selects script `3:4A86`
through `3:481A`; the script contains:

| Command | Operands | Meaning |
|---|---|---|
| `3:4A93` | `10 03 00 00 00` | Static map 3, destination 0, addend 0, mode 0. |
| `3:4A9B` | `10 04 01 00 00` | Static map 4, destination 1, addend 0, mode 0. |
| `3:4AA3` | `12 E4 E4 E4 00 00` | Initial BG/OBJ palette selector 0. |

Callbacks `4AB1`, `4ADB` and `4AE0` reset camera/control state, wait for
`C023` and request fade state. The script itself uploads no tiles. The later
native controller supplies changing graphics, palettes and attributes; the
initial palette command alone does not establish a complete image owner.

The sole literal writer which starts this controller with `C63A=1` is
`0:2088..209E`, which also writes `C63B=0`. However, the main `C26B` dispatch
table at `1FC4` assigns state 9 to **2082**, whose entire body is
`3E 06 EA 6B C2 C9`: set `C26B=6`, then return at `2087`. The post-logo
transition at `203E` sets state 9 and therefore takes this bypass, not the
adjacent old starter. State 10 still points to `209F`, which waits for
`C63A=0`, but that does not start the controller.

There is no absolute CALL/JP to `2088` anywhere in the ROM and no raw `8820`
word in the examined code banks 0..6. Nineteen raw word matches exist in later
banks; none has an established pointer-table or execution owner. The report
retains those offsets rather than interpreting them as branches. Only three
direct `C63A` writes occur: the starter at `208A`, controller transition to
2 at `3:4822`, and controller exit to 0 at `3:483E`. This is an explicit
path closure, not a proof against every possible mutable/indirect producer.

## Controller arithmetic is not a valid frame catalog

For the dormant selector value `C63B=0`, byte `3:4A85` supplies a count of
**36**. For frame index `i=0..35`, the source tables derive:

```text
bank = 0x60 + floor(i / 2)
base = (i even) ? 0x4000 : 0x56E0
palette = base + 0x0000, 64 bytes
attributes = base + 0x0040, 20 * 17 bytes
upload 0 = base + 0x01A0, 0x0800 bytes -> VRAM 9000
upload 1 = base + 0x09A0, 0x0700 bytes -> VRAM 8800
upload 2 = base + 0x10A0, 0x0640 bytes -> VRAM 8000
```

`3:4927..4981` builds the ordered six-byte upload records and submits them
through `0845/084B`. The source-bank byte sets bit 7 for even frames, selecting
VRAM bank 1, and leaves it clear for odd frames. `13EF..1436` copies the
340 attribute bytes into the first 17 rows of the WRAM attribute buffer,
OR-ing the opposite-buffer VRAM bank bit. `3:49A4..49B6` copies the 64-byte
frame palette via `1289`. The display-buffer switch and index advance occur
later, after the queued work has completed; these formulas make no timing
or framebuffer claim.

The tables `3:49B7` and `3:4A17` physically contain 96 entries, but only their
first 36 are selected by the initialized count. The resulting read windows
are 5,856 bytes each, ending at `base+16E0`, and stay within a ROM bank.
Bank confinement alone does not establish animation ownership. In particular,
calculated frame 22 starts at **6B:4000**, exactly the source-owned global-6
height-profile root. Its first 64 bytes are 32 height words `00DB`, not an
independently selected animation palette. Calculated frame 0 begins at
`60:4000`, the compressed sprite-art header selected by descriptor
`7:67D4` (`00 60 00 40`). The existing `GbcThps2Sprites.json` fixture records
that descriptor as `artTables[22].records[12]`, with header `30 00 F5 00`,
245 stored token bytes and 512 decoded sprite bytes. No rendering or
image-validity inference is made from the dormant reads of those bytes.

The useful future boundary is a naturally selected `3:480B` with its incoming
`C63A/C63B` producer and return stack, followed by `3:4927` and the exact
physical upload/palette reads. Forcing the dormant state would only prove
that the retained code can read those locations; it would not prove normal
reachability or original animation ownership.

## Raw owners and retained observations

All eight ordinary static descriptors remain preserved. Maps 3 and 4 share
the same 320-byte map source and expanded tile indices but use distinct
728-byte dictionary prefixes and attributes. Both are 20x32 tile rectangles,
not 160x144 screenshots. Map 20 is a 4x12 tile rectangle. The report records
each descriptor, raw map, required dictionary prefix, dimensions and expanded
plane hashes independently of any missing graphics owner.

All **93** retained THPS2 WRAM snapshots were inspected and hashed: 49 static
mode-0 snapshots, four static mode-2 snapshots and 40 scrolling snapshots.
None selects any unresolved static map, and all retain `C63A=0`. The scrolling
observations with map IDs 1, 3 or 4 do not select the ordinary descriptors.
The 18 retained trace files contain 149 rows and zero static-helper
boundaries; all are indexed with their hashes. These are passive observations,
not native execution proof of the dormant controller.

The retained audit is
`TestOutput/gbc-thps2-static-owner-audit-01/audit.json`, **525,703 bytes**,
SHA256 `a09fe8f4ad8759cdc1827211f2b0f695e61975ea29e0e8231a4de490b1c50ce4`.
It pins the prior screen report, all script-start sites, exact code/table
sources, the arithmetic read windows, raw map owners and capture hashes.
Its adjacent `source.txt` preserves relevant disassembly. Reproduce only into
a fresh output directory:

```powershell
python -B tools/research/gbc/thps2_static_owner_audit.py --output TestOutput/gbc-thps2-static-owner-audit-02
```
