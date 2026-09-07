# Zodiac native outfit and board selection

This follows the [native model-pose correction](mobile-zodiac-model-poses.md).
The source is the same imported Zodiac ARM image, SHA-256
`d5dfa574470175fb48d18cba5a0239ee919498694a1321536185512739f34dc7`;
all offsets are decompressed image offsets. Only static bytes were inspected.

## Native tables and texture bindings

ARM `0x57F9C` indexes a nine-pointer directory at `0xA0D30` by group, then adds
`36 * signedSelection` to that group's base. `0x58080` counts records up to a
first-word `0xFFFFFFFF` sentinel. There are 134 records across nine groups;
group 8 is the complete-outfit path and holds 36 records at `0xA23A0`.

The native consumers establish these fields of each 36-byte record:

| Offset | Proven use |
| --- | --- |
| `+0x00` | Item identifier, also checked against the terminal sentinel |
| `+0x04` | Base texture part list, 12-byte records terminated by part id 7 |
| `+0x08` | Overlay texture part list, same termination |
| `+0x0C` | Face-selection bit mask, read as a byte |
| `+0x10` | Alternate part index, or `0xFFFFFFFF` |
| `+0x14..+0x20` | Additional native item state words, retained without invented labels |

Each texture part record contains `{partId, artDescriptorPointer,
paletteDescriptorPointer}`. The descriptors each retain four words; their
first word is the authoritative texture-directory label index. Loader
`0x62D0C–0x62DFC` reads that index, clears descriptor words 1–3, and obtains the
payload offset from `textures.bin`'s live 52-byte directory. Some initial
descriptor offsets are stale, including a chest-decal entry. They must be
preserved as source metadata rather than used as payload addresses.

All 736 descriptors referenced by the nine outfit groups and board table
resolve to exact labels in the supplied texture bank. Full outfits use 36
ordered base-part lists, all with indexed type `0x30` art; none has an overlay
list. The corresponding standalone body, clothing and decal groups remain a
separate scope. Full-outfit binding does not require guessing decal blending.

Board accessor `0x57F64` selects a 12-byte record at
`0xA28D4 + (ownerIndex * 10 + boardIndex) * 12`. All 190 records resolve to
part 5 and valid indexed board pages. The bounded selector exposes that flat
native record index, 0–189; it does not infer an owner from an outfit's art name.
Thus cross-character combinations are an explicit asset-inspection choice.

## Authored face masks

The rider construction path accumulates a mask from the selected outfit at
`0x5EE4C–0x5EE7C`, binds the explicit board at `0x5EE80–0x5EEB0`, and sends the
mask to the descriptor at `0x5EEB4–0x5EEBC`. Thumb `0x8F30C–0x8F41A` walks
each part's face records and copies a face only if bit `face[11]` is set in
that mask. The final byte is therefore a **variant bit index**, not a generic
visibility Boolean.

The ordinary rider face blocks contain these flag counts:

| Part | Source faces by variant bit |
| --- | --- |
| 0, morph body | bit 0: 138; bit 1: 14; bit 2: 14 |
| 1, rigid head | bit 0: 32; bit 3: 8; bit 4: 5 |
| 2, rigid deck | bit 6: 12; bit 7: 16 |

Full outfit record 0 points exactly to `hawk_body`, `hawk_shirt01`,
`hawk_shorts01`, and `hawk_shoes01`, in that order, and has mask `0xC5`.
Board record 0 is `hawk_board01`. This corrects the existing explicit Hawk
preview to **212 faces**, removing 14 alternate body faces and 13 alternate
head faces from its former simultaneous 239-face output. Other supplied
outfits select 212, 217 or 220 faces according to their native masks.

## The extra block is an alternate deck part

Only full outfits 28 and 29 have a nonnegative alternate-part field: both name
part 2. Their body labels are `mindy2_body` and `mindy_body`; both have mask
`0xD5`. Accessor `0x57C74` returns the alternate index and the rider caller at
`0x5EEF8–0x5EF04` invokes Thumb `0x8ED24` with that index and enable 1.

The selector substitutes the vertex pointer from S3D header `+0x48`, records
the alternate part in descriptor `+0x108`, and rebuilds the face list. The face
builder then takes that part's faces from immediately after all ordinary face
blocks. For the audited rider these are the 28 faces at payload `0xB80`, all
with flag 0, and the 20 authored vertices at `0xD60`. The alternate faces index
only vertices 0–19. They replace the deck part and use its existing per-frame
translation, rotation and common frame anchor.

The renderer retains the original part's vertex count 24. The four extra
transformed slots run into the first frame's header/body bytes after the
20-vertex block. No selected face references those slots. The pose reference
preserves this bounded source read for exact native-pointer comparison; the
export emits only faces using the 20 real alternate vertices. It does not
invent four additional vertices as an authored mesh.

Both full outfits select 217 faces including all 28 alternate faces. The
independent all-5844-frame alternate-part Q30 position digest is
`fb1ac8ae160f0287958152256ec5262cbb9ba87a69539504e4af6535c8e2ba0a`.
Its serialization follows the model-pose reference: frame, part, vertex,
then XYZ as little-endian signed 64-bit values.

## Reproduction and implementation status

`tools/research/mobile-native/inspect_zodiac_outfits.py` reproduces all nine
native groups, every texture-descriptor join, all 190 board bindings, face
selection indices and independent full-page pixel hashes for every full outfit
with board 0 and every board with outfit 0. Its local full report is
`output/mobile-zodiac-outfits.json`. The alternate-part reference is reproduced
by `inspect_zodiac_model_poses.py --alternate-part`.

The reviewed production slice has landed: `ZodiacRiderAppearance` and audited source
table records, an alternate-part option on the gated pose reader, optional
selected-face arguments on the shared standalone writers, and `zodiac-model`
options `--outfit 0..35` and `--board 0..189`. Defaults select record zero in
both tables. Ordinary GBA writers preserve their null/default behavior.

Schema 3 records the outfit's raw words and ARM offset, chosen mask, board
owner/local/flat index, descriptor pointers and authoritative label indices,
selected face source offsets, and alternate-block scope. The exact rider
payload and texture bank hashes gate native selection. Unknown payloads retain
the prior fallback only when no explicit appearance selector is requested.

The portable texture remains the authored indexed 64x64 page converted from
BGR555. Native 128x128 postprocessing, individual clothing/decal combinations,
animation cadence and generated morph-normal lighting remain separately
identified limitations. Tests cover all 226 outfit/board page selections,
all alternate pose frames, source mutation rejection, default and alternate
export geometry, and explicit-selection manifest/source protection.

The independent actual-output check is
`tools/research/mobile-native/validate_zodiac_outfit_export.py --run --dll <snapshot>`.
It exports the 226 static selections above and six animated selections: outfits
28 and 29 with board 189, each using clips 0, 101 and 201 at an explicit 37 ticks
per second. It checks every selected triangle corner and UV at every exported
tick, embedded page pixels, all descriptor/table fields, original frame headers
and preserved S3D payloads. The first invocation omits both appearance options
to exercise the corrected command default. All 36 independent frame-zero face
sets have no collapsed triangles before GLB conversion.

## Completed application validation

The coordinated CLI/test build passed with zero errors and 22 warnings. All
21 tests across the five outfit/model-pose/command classes passed with no skips,
including the shared GBA null-option byte comparison. The Windows build also
passed with zero errors and eight warnings. Logs are
`output/mobile-zodiac-outfit-build.log`, `output/mobile-zodiac-outfit-tests.log`
and `output/mobile-smaf-zodiac-windows-build.log`.

All **232 actual CLI exports** passed independent comparison: the 226 static
selections plus six animated selections. They contain **49250 triangles** and
cover **242796 posed triangle corners and UVs**, **232 embedded page images**
with exact RGBA bytes, and **1379472 complete frame-header comparisons**. Static
positions matched exactly. The largest animated coordinate residual was
`7.62939453125e-6` GLB units, from saved float32 morph deltas. Every original
PRC/THSL hash and preserved S3D payload remained unchanged. The report is
`output/mobile-zodiac-outfit-smoke/validation.json`; its invocation log is
`output/mobile-zodiac-outfit-actual.log`.

Representative actual GLBs were rendered with `render_zodiac_pose.py` and
visually inspected: default Hawk, outfit 29's alternate rigid part, and outfit
29/board 189/clip 201 at exported tick 18. Previews are in the same output
directory as `default-hawk.png`, `outfit29-alternate.png` and
`outfit29-clip201-tick18.png`. They use neutral viewer lighting and the explicit
37-tick export rate; these are portable asset previews, not native framebuffer
comparisons. The [partial native clock trace](mobile-zodiac-animation-clock.md)
records why the source's fixed-point update steps do not yet establish FPS.

For example, `zodiac-model THSL.dat --index 0 --outfit 29 --board 189 -o models`
exports that explicit static selection. Add `--clip 201 --fps 37` to export its
authored clip using the stated playback rate. Omit the two appearance options
for native full-outfit record 0 and board record 0.
