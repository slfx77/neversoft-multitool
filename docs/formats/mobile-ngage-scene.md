# N-Gage scene bindings and bounded TRG rails

Static audit of the supplied N-Gage package, 2026-09-05. The original
`tonyhawk.exe` contains the gzip-wrapped LXCE image described in the
[native media audit](mobile-native-video.md). Its 928,312 decoded bytes have
SHA-256 `aaff134ecd7321edd2fd080bb66877f525409f99b6ab5088f761114472c4746e`.
ARM addresses below map to LXCE file offsets by subtracting `0x401000-0x38`
within the code segment. No game code was executed.

`python tools/research/mobile-native/inspect_ngage_scene.py --json <report>`
reads the original package, independently inflates all DTRZ members, inventories
all rail extents and boot commands, audits the nine unresolved platforms, and
compares the two PS1 final corpora. Its report records source hashes, exact
native instruction windows, node offsets and raw trailer bytes. The optional
`--disassemble <start> <end>` renders an ARM window with Capstone. The measured
report is `output/mobile-ngage-scene-audit.json`.

## Boot selection and bank scope

The N-Gage loader at `0x4B2FE4` reads the node count and rebases the explicit
offset table at `0x4B305C–0x4B30A0`. Its initial-script selection at
`0x4B31C4–0x4B3284` closely follows the PS1 engine, with an additional mode
condition:

```text
if players == 2 and mode != 10 and any AUTOEXEC2 node exists:
    execute all AUTOEXEC2 nodes, in node order
else:
    execute all AUTOEXEC nodes, in node order
```

The player-count global is `0x6611E0`; the mode global is `0x4D7274`.
`0x4B3224` and `0x4B3274` call the same command interpreter at `0x4B40BC`.
Opcode `0x8E` dispatches through table entry `0x4B4344` to `0x4B45C4`:
it stores the inline name at `0x4DD3D8`, advances the string, resolves the
region through `0x4A6460`, and replaces the region byte at `0xA63964`.
Thus later `SetObjFile` commands replace earlier selections. An AUTOEXEC2
with no such command does not implicitly run AUTOEXEC or borrow a similarly
named bank. The node pass at `0x4B50CC` walks the whole offset table and has
no spatial-region filter.

The existing ordinary two-player/HORSE companion selection is therefore
supported by the port's own code. Reduced Jam, Mall, Roswell and San Francisco
banks deliberately omit single-player models. Downhill and Venice AUTOEXEC2
scripts name no object bank. Mode 10 is an explicit exception; its semantic
name is not inferred here. Filename suffixes alone cannot express every
runtime selection.

### Explicit startup export

`ngage-scene <game_data.dz | extracted-resource-directory> -o <output>` exports
all 22 available geometry regions with explicit native globals. `--root SkVen_2.psx`
limits the selected geometry; `--players 1|2` defaults to 1, and `--mode <integer>`
defaults to 0. Player count and mode select the boot script independently of
the geometry filename. Mode 10 takes the ordinary AUTOEXEC path even with two
players; no semantic name for that native integer is invented.

The importer carries an optional `NgageStartupSelection` record, defaulting to
null for existing mesh callers. Before applying its policy it verifies one of
the thirteen exact original trigger hashes and an authored `SpoolEnv` registration
of the selected geometry. The selected startup bank must be present and parseable.
A boot script that names no bank retains that absence. The manifest preserves
the selected globals, node order, bank and geometry source hashes, all original
trigger bytes, raw object records, authored placement matrices, final scene
nodes, visibility groups, and texture/source-member bindings.

This makes Venice's supplied `SkVen_2.psx` usable with the authored single-player
`SkVen_O.psx` bank; ordinary player-two selection correctly retains no bank.
Hangar, New York and Philadelphia show why geometry suffixes are insufficient:
their ordinary boot scripts already select their supplied `_O2` banks.

Startup `SpoolIn` (`0x7E`) operands also provide a bounded texture-library fallback
for the selected bank. `SkRosO2.psx` is the source-proven case missed by ordinary
filename pairing: it references three textures and embeds none, while its
AUTOEXEC2 spools `SkRos_L`. The explicit path appends those source-named libraries
after existing embedded/ordinary library precedence. No null-state caller gains
an inferred library search.

The command protects the complete source inventory (or original DTRZ carrier and
adjacent originals) and preflights every output destination before writing.
It inventories at most 256 PSX/TRG members, four MiB per member and 64 MiB decoded,
and limits the retained output plan to 512 MiB. Before mesh parsing, a raw v4
table pass bounds object/mesh counts and aggregate vertex/normal/maximum-triangle
work, including repeated pointers and invisible faces. A separate two-million
operation bound precedes scene expansion and charges all stored bank placements,
possible item substitutions, and every TRG node's possible bank, pickup and
complete traffic-super work, including disabled states. Synthetic tests exercise
repeated hidden objects, cancellation, and items/traffic expansion independently
of successful scene exports. `inspect_ngage_scene_work.py` measures 420,871
aggregate source operations and a maximum conservative scene estimate of
1,213,419 over all 66 original state/region combinations
(`output/mobile-ngage-work-census.json`).

The source reference is reproducible with
`tools/research/mobile-native/inspect_ngage_startup.py`: 22 original roots and
66 selections for `(players, mode)` values `(1,0)`, `(2,0)` and `(2,10)`. It reads
original DTRZ bytes and independently retains boot command offsets and every raw
bank object. `validate_ngage_startup_export.py` checks actual command output and
independently decodes all 2,334 original PSX palette/index pages for embedded-pixel
comparison. The exported geometry remains the shared PS1 authored overview;
event timing, computed script targets and the runtime visibility of every bank
entry are not simulated.

The actual CLI run exported all 66 state/region combinations successfully to
`output/mobile-ngage-startup-smoke`, using the final isolated production DLL under
`output/mobile-midi-ngage-final-smoke-bin`. The independent verifier
checks original source hashes and complete trigger bytes, exact selected boot
nodes and spool operands, every bank record, and the complete bank/TRG overlay
placement census. It derives the supplied PLATFORM model defaults directly from
their raw records: 245 scripts contain one model-reference operand; four Roswell
scripts set their default in the first instruction before two later conditional
replacements. MANIPOB primary/alternate records are checked separately.

| Native state | Regions | Saved triangles | Saved rigid mesh placements | Authored bank/TRG placements | Embedded image pixel checks |
| --- | ---: | ---: | ---: | ---: | ---: |
| Players 1, mode 0 | 22 | 137,386 | 13,183 | 489 | 2,153 |
| Players 2, mode 0 | 22 | 127,518 | 12,336 | 240 | 2,020 |
| Players 2, mode 10 | 22 | 137,386 | 13,183 | 489 | 2,153 |

All 6,326 saved image checks match the original indexed pixels and the existing
PS1 portable ABR conversion. This verifies exported pixels, including the three
Roswell library textures; it does not claim glTF's blend equations duplicate the
original framebuffer. All 1,218 authored placement matrices agree with original
position/angle words within 0.00134 source units (float32 export arithmetic).
Every mode-10 GLB is byte-identical to the same single-player geometry root.
The measured report is `output/mobile-ngage-startup-validation.json`.

The final manifest adds `sceneMeshes`, joining every document mesh index to its
name, submitted triangle count, skin status and existing local overlay separation.
Running the verifier with `--require-mesh-map` matched **all 38,702 saved rigid
mesh placements** to their composed document matrices, with maximum float32
rounding difference 0.001465. Separately, 28,224 direct geometry/bank node origins
match the original object tables or independently reconstructed TRG placements.
The shared PS1 exporter deliberately rebases 9,584 transparent per-face origins
to their centroids; those receive the complete document-to-GLB check rather than
being mistaken for changed authored object positions. Pickup nodes retain the
existing shared terrain-grounding policy and also receive the saved-matrix check.

All 66 final GLBs have exactly the same hashes as before the mesh-map metadata
addition. `output/mobile-ngage-startup-metadata-compatibility.json` records that
comparison and the final totals. The coordinated build and ten affected
MIDI/N-Gage CLI tests passed; the wider startup/profile and work-budget tests
were included in the preceding coordinated validation. No shared build was
launched by the research scripts.

The saved Venice single-player and Roswell ordinary two-player GLBs were rendered
and visually inspected as coherent beach/skatepark and terrain/indoor-ramp
overviews, respectively. Their images are
`output/mobile-ngage-startup-smoke/venice-startup.png` and
`output/mobile-ngage-startup-smoke/roswell-startup.png`; no game was executed and
no native-framebuffer oracle is claimed.

## Missing platform references

The nine PLATFORM records previously reported as unresolved all carry flags
`[0,2,4]`, with startup flag 1 absent:

| TRG | Nodes | Model checksum |
| --- | --- | --- |
| `SkHan_T` | 299 | `648403F0` |
| `SkWare_T` | 126, 127, 129, 130 | `DFAB78F7` |
| `SkWare_T` | 133, 134, 135, 136 | `CD5EBCC3` |

At `0x4B5188–0x4B51C4`, initial BADDY creation calls the flag-membership
routine `0x4B32C8` with value 1 and skips creation if absent. These nine
records therefore do not represent missing initial-scene geometry. Flags
2 and 4 control a subsequently created object's active/autosuspend behavior;
they do not replace startup flag 1.

An independent link census finds no incoming ordinary node links to any of
the nine. None has an aligned `C_SEND_PULSE_TO_NODE` (`0x42B4`) immediate
reference anywhere in its TRG. The decoded Hangar scripts have five such
references, targeting 406, 404, 405, 407 and 112; Warehouse has none. The
negative raw scan is conservative even about occurrences that might merely
be operand bytes. These checks establish the absence of these explicit
authored creation paths, without making claims about arbitrary computed
or native targets. The platform records and their missing model references
remain preserved; no substitute drawable is fabricated. The three checksum
byte sequences are absent from all 88 decoded PSX members, corroborating
the existing parsed-mesh-table census.

## Native background bindings

The original N-Gage executable retains the PS1-style background path. Opcode
`0xAB` dispatches to `0x4B4728`, aligns and reads a model checksum plus three
angle words, allocates `0x13C` bytes, and calls the background constructor
`0x40E908` at `0x4B4768`. The constructor resolves the selected object region,
resolves the checksum, clears item flag 2 and body flags 6, and attaches the
new instance to `BackgroundList` at `0x4D4004`. A complete aligned ARM branch
scan finds only that one constructor call; the code and data segments contain
no stored pointer to the constructor.

The list head is initially zero at LXCE file offset `0xD2E3C`. All seven
literal references are accounted for: enable (`0x40E8A4`), disable
(`0x40E8F4`), constructor (`0x40E99C`), destructor (`0x40E9FC`), list cleanup
(`0x44EF38`), AI (`0x45D364`) and rendering (`0x45D58C`). The render routine
at `0x456870` returns immediately for a null head. For a created background it
uses the camera rotation plus optional object angles, ignores item translation,
and sets the far-depth value `0x7FFF`. Thus a camera-locked layer requires the
native registration, rather than merely resembling an enclosing dome.

The supplied thirteen TRGs have **no authored BackgroundCreate command**.
This conclusion does not rely only on the shared command parser: the independent
inspector examines every aligned raw `0x00AB` occurrence. All fifteen are the
ordinary link value 171, strictly inside their own counted link arrays in node
types 6, 8, 10 or 12. There are no occurrences elsewhere, including the two raw
tombstones. The report preserves each original offset, owner node, link index
and all thirteen source hashes. Together with the native list audit this rules
out a background-layer registration in the supplied authored scene scripts.

The inherited geometric sky fallback labeled eight bank instances across seven
root exports as camera-locked layers despite that absence. `NgageSceneProfile`
now recognizes the thirteen exact trigger SHA-256 values and selects explicit
registrations only, retaining the bank geometry and its stored translations.
It does not infer a revision from a filename, platform label or common header;
other PSX triggers keep their existing classification. This does not establish the native
visibility of every unreferenced bank model; that remains a separate authored
placement question. The source evidence does not justify deleting those models.

`NgageSceneProfileTests` exercises absent, malformed and unreadable companion
handling. `NgageAssetCompatibilityTests` checks the thirteen original identities,
header/interior/EOF mutations, length changes, and exclusion of all 34 original
main-disc THPS1/THPS2 PS1 triggers. Its representative scene assertions retain
all triangles, original bank translations and explicit flat backdrop colours.
`validate_ngage_sky_export.py` compares actual before/after GLBs independently:
every local triangle, every unaffected node, scene metadata and the corrected
bank positions read directly from the original PSX object records.

The actual corrected `mesh` exports are in `output/ngage-native-sky-smoke`.
The independent before/after comparison passes for all 11,005 SkSF triangles
and 2,691 SkVans triangles. All unaffected node transforms and complete scene
metadata, including the explicit backdrop, are unchanged. SkSF bank object 6
now exports at `(-2454.2222,-6352,-953.3333)`; SkVans objects 0 and 1 export at
`(0,0,0)` and `(0,-2506.6667,0)`. These match the original signed object words
divided by 9216 with the existing glTF Y/Z sign conversion. No sky tag remains.
The new GLB hashes are respectively
`08c523d085c3245ae5f38261122c605826286eeb3ea1d7ead3855bd6d738113c` and
`6432de96eca2a6fae2d9cefe408118474f76044209c273d1fa383b303de1bb45`.
Exact source offsets and comparison results are retained in
`output/ngage-native-sky-validation.json`.
The corrected SkVans GLB also rendered successfully in Blender; both preserved
bank rings occupy their distinct stored heights around the coherent park.
This is an asset-layout check, without a native framebuffer comparison. The
coordinated 150-test batch passed with zero skips, including all rail boundary,
N-Gage scene, revision-mutation and PS1 exclusion checks; the Windows build
finished with zero errors and eight warnings.

Flat backdrop colour is separate. `0xCA` at `0x4B47C8` combines its two words
as `(arg0 << 16) | arg1`, writes `0x4D43B0`, and calls `0x42C808`. The update
routine uses bits 16–23, 8–15 and 0–7 as R, G and B. Value `0xFFFFFFFF`
disables the clear operation. Existing explicit backdrop colours therefore
remain applicable even when there is no registered sky mesh.

## Rail extent correction

The two final records previously considered truncated are normal short
RAILDEF forms. The earlier reader used the v2.0 eight-byte trailer rule for
both rail types and could read into the next node; only the final records
exposed that mistake as an EOF error.

After the type, links, four-byte alignment, three signed position words and
terrain word, the supplied files have these exact remaining extents:

| Source | Type 10 RAILDEF | Type 11 RAILPOINT |
| --- | --- | --- |
| Nine N-Gage v2.1 TRGs | Eight bytes | Eight bytes |
| Four N-Gage v2.0 TRGs | 1,402 two-byte `FFFF` tails; one zero-byte tail | 258 eight-byte tails |
| THPS1 PS1 final | 1,975 eight-byte tails | 326 eight-byte tails |
| THPS2 PS1 final | 6,677 zero-byte tails; 1,984 eight-byte tails | 394 eight-byte tails |

The PS1 comparison explicitly scans each main game's top-level `CD` directory.
The THPS2 sample build also contains `BMX/BMXCD/bkfact_t.trg`, with 95 additional
full-tail type-10 rails and SHA-256
`88a6546410a6a6b03f157b9035f6bc05de111488503599e59f4a134744adf12e`.
The independent report records that separate bundled BMX content without adding
it to the 9,055-rail THPS2 reference. An initial test enumerated the whole build
and counted all 9,150; all its per-record field and extent checks still passed.

The zero-tail N-Gage record is `SkNY_T` node 621 at `0x4840`. The short EOF
records are `SkPh_t` node 1137 at `0x881C` and `SkVen_T` node 1065 at
`0x8070`. All full trailers in the measured PS1/N-Gage sets end in `FFFF`.
The header version alone does not determine the presence of these extra
words, and the file must not be reclassified as version 2.1 to bypass them.

Native `Trig_GetPosition` at `0x4B53A0` handles both rail types: the common
path `0x4B546C–0x4B54BC` aligns after the links, copies the three source
position words with `<<12`, and returns the pointer just after those words.
The loader addresses subsequent nodes through the offset table rather than
walking a presumed fixed trailer. A rail-component constructor separately
reads the signed flag word at that returned pointer plus six (`0x496740`).
This is not permission to infer a flag value from bytes beyond a short node;
the current structured reader exports only the proven common rail fields.

`TrgNode.ParseRailPoint` now bounds the link count, alignment, position and
terrain to the node's own end. For v2.0 type 10 it accepts exact zero-byte
and exact `FFFF` short tails; other v2.0 records retain the full eight-byte
requirement within their own node. Partial or invalid short tails retain
`RawHex`. Version 2.1's existing trailer policy stays unchanged, while its
common reads receive the same boundary protection.

`TrgRailBoundsTests` covers both endian orders, short records at EOF and
before poisonous following bytes, incomplete common fields, exaggerated
link counts, partial trailers, and every common field of all 11,356 rails
in the two PS1 final corpora. The N-Gage compatibility check expects all
3,922 rails to decode and only the two separate `FFFF` tombstones to remain
raw.

The actual compiled `trg` command exported all 13 files and 9,231 nodes to
`output/ngage-rail-bounds-smoke`. Running the inspector with
`--validate-trg output/ngage-rail-bounds-smoke` matched every rail offset,
link, position and terrain value against the original DTRZ. Only the two
former EOF rails changed JSON, by removal of `rawHex`; all other node
properties remained identical to the preceding export. The extracted 13
source TRGs still match their original archive members.

Fresh `mesh` exports of SkSF and SkVans also remained byte-identical to the
previous complete GLBs, at 11,005 and 2,691 triangles. Their SHA-256 values
are respectively `49c7cf23ad5490540dea9a2f242052d9c464735846fca04fc1e83d43fc189df5`
and `cff91d9064383b1ed029ff5c73018ba3cb7de56f9752ff46bcc28da4b8d6e65e`.
