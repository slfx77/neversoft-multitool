# Tony Hawk's Pro Skater: N-Gage native asset compatibility

Measured 2026-09-05 against the imported package
`427a75ca5c45de74edb9275b97fecfc69f4e1d7f65af19dd9723850f454149ed`.
The source member is `system/apps/tonyhawk/game_data.dz`, 10,359,607 bytes,
SHA-256 `25d08de1eae83489e96d9dde76291bb3f0bfc82df0627ba9cec4e34a48738eaa`.
See [the container note](mobile-ngage-zodiac.md) for DTRZ byte structure.

The existing PSX geometry, TRG placement and PSX animation paths process the
N-Gage assets. This is evidence of format reuse and useful scene export, not
an assertion of exact N-Gage runtime rendering or complete authored content.
The [native scene audit](mobile-ngage-scene.md) now records explicit source-gated
player/mode startup-bank selection through `ngage-scene`, the source-named
Roswell texture-library fallback, and original trigger evidence for absent
startup platforms and unregistered camera-centered skies.

## Reproduction and scope

The extraction used `output/mobile-wiring-smoke/thps-ngage/game_data`.
CLI outputs are reproducible with `mesh`, `psx --subdirs --no-dds`, `trg`,
and `audio` on that directory. Local logs and outputs are under
`TestOutput/mobile-ngage-*.log` and `TestOutput/mobile-ngage-assets/`.
`NgageAssetCompatibilityTests` reads the preserved DTRZ directly through
`ArchiveAssetBackend`, so its corpus tests do not require that extraction.

The DTRZ contains 428 entries, 16,765,652 decoded bytes. Its ordered decoded
aggregate SHA-256 is
`0fe3399a2e0da7cfa82684a90f3ca3e9471fbb54212e610f5b0b7a3cd96689eb`.
The extracted root has 88 PSX, 13 TRG, 10 VAB, 10 REC, 95 BMP, 9 FNT,
4 TXT, 1 DAT and 3 extensionless files; remaining members are in nested
directories. The VAB audit below addresses the root sound-effect banks.
Native soundtrack/video inventory belongs to the separate mobile media
audit; absence of a video extension in this root is not proof of absence
inside the package or proprietary streams. REC denotes gameplay replay
data here and has not been claimed as decoded video.

## Geometry and animation

All 69 geometry-bearing PSX files exported GLB successfully, with a total
147,216 output triangles. The other 19 PSX files are texture libraries,
not failed mesh conversions. The new corpus checks cover finite vertex
coordinates, resolved triangle/quad indices and stitched attachment closure.

31 same-name PSX files are byte-identical to the THPS1 PS1 final corpus.
These include `bits.psx`, three animated traffic models, many front-end and
two-player skaters, and the Burnside/Downhill/Jam/Mall/Roswell/School/Vans
object banks. `SkVen_O2.psx` additionally matches THPS2 PS1 final exactly.
This supports reuse; the N-Gage TRGs differ from console files and cannot
be replaced by their counterparts.

26 PSX members contain animation tables: 23 compressed tag `0x2C` banks and
three direct-matrix tag `0x2A` traffic banks. All 950 declared slots decode,
covering 23,598 frames. Eleven 19-bone two-player skaters have 78 slots each;
eleven front-end skaters have one 29-frame clip each. `C_Cable.psx`,
`C_Taxi.psx` and `C_Van.psx` each have five bones and one two-frame direct
matrix clip. The remaining `skater.PSX` has one bone and 78 mostly static
placeholder slots; it is **not** an external 19-bone skater animation bank.

The compressed codec reads a three-byte bit window at its final channel.
Giving it only the interval through the next slot causes lookahead errors
even when no channel consumes bytes beyond that interval. Three final
slots (`muska_2p.PSX`, `Rynld_FE.PSX`, `Steamr2p.PSX`) likewise require
lookahead after the chunk. Existing full-pool decoding supplies those bytes;
tests separately verify consumed byte extents against the next distinct slot
offset or chunk end. Direct-matrix slots use their own decoder and keyframe
stride, not the compressed reader.

`hawk_FE.PSX` (49,984 bytes, 19 bones, 542 output triangles) exports its
embedded 29-frame clip. Rendering that GLB at time 0.4 shows a coherent
skater, clothing, board and articulation. `SkVans.glb` renders a coherent
warehouse/skatepark with ramps, rails, walls and roof. These are static
render checks, without a captured N-Gage framebuffer oracle.

The named Models rows and CLI select the original front-end assets straight
from `game_data.dz`. Each of the eleven skaters carries its own body, board
and 29-frame character-select clip. The browser and headless portrait
commands use the same source.

```powershell
NeversoftMultitool mesh skater "<N-Gage install>"
NeversoftMultitool mesh skater game_data.dz hawk --format glb -o skaters
NeversoftMultitool mesh-render game_data.dz --skater hawk -o previews
NeversoftMultitool generate-actor-thumbnails "<N-Gage install>" -o portraits
```

The menu outfit is the named export. The numbered two-player animation
banks remain separate assets. Product build, visible gallery, and source
framebuffer comparisons are pending.

## Scene assembly and object placement

22 level/variant roots resolve through the shared companion resolver.
The following original audit table uses ordinary filename-based selection.
`ngage-scene` additionally exposes the independent native player/mode globals;
the exact boot rules and reproducible 66-state census are in the
[native scene note](mobile-ngage-scene.md#explicit-startup-export).
The table records available bank objects, total placements after TRG
overlay, placements tied to TRG nodes, resolved pickups and traffic models.
Bank objects carry stored translations; matching trigger nodes replace
coincident instances or add additional authored instances. Corpus tests
check static bank translations and trigger translations in glTF coordinates,
plus finite unit rotations and representative whole-scene triangle counts.

| Root | Selected bank | Objects | Placements | TRG placements | Pickups | Traffic |
|---|---|---:|---:|---:|---:|---:|
| SkBurn | SkBurn_O | 1 | 1 | 0 | 0 | 0 |
| SkBurn_2 | SkBurn_O | 1 | 1 | 0 | 0 | 0 |
| SkDown | SkDown_O | 5 | 23 | 19 | 22 | 3 |
| SkDown_2 / SkDown_H | none | 0 | 0 | 0 | 22 | 3 |
| SkHan_2 | SkHan_O2 | 20 | 72 | 53 | 17 | 0 |
| SkJam | SkJam_O | 7 | 12 | 6 | 21 | 0 |
| skjam_2 | skjamo2 | 2 | 2 | 0 | 21 | 0 |
| SkMall | SkMall_O | 7 | 27 | 23 | 21 | 0 |
| SkMall_2 | SkMallo2 | 2 | 8 | 6 | 21 | 0 |
| SKNY_2 | Skny_O2 | 5 | 13 | 8 | 17 | 0 |
| SkPH_2 | SkPH_O2 | 8 | 31 | 24 | 24 | 2 |
| SkRos | SkRos_O | 11 | 18 | 12 | 0 | 0 |
| SkRos_2 / SkRos_H | SkRosO2 | 6 | 13 | 9 | 0 | 0 |
| SkSchl / SkSchl_2 | SkSchl_O | 6 | 13 | 8 | 17 | 0 |
| SkSF | SkSF_O | 9 | 40 | 34 | 11 | 3 |
| SkSF_2 | SkSF_O2 | 2 | 2 | 1 | 11 | 3 |
| SkVans | SkVans_O | 2 | 2 | 0 | 0 | 0 |
| SkVen_2 | none | 0 | 0 | 0 | 22 | 0 |
| SkWare | SkWare_O | 25 | 31 | 30 | 12 | 0 |

Nine PLATFORM references cannot resolve against **any** of the 88 PSX mesh
hash tables: `SkHan_T.trg` node 299 references `648403F0`; `SkWare_T.trg`
nodes 126/127/129/130 reference `DFAB78F7`, and nodes 133/134/135/136
reference `CD5EBCC3`. The native follow-up proves all nine omit startup-create
flag 1, so they are not missing initial-scene geometry. They also have no
ordinary incoming node links or explicit immediate pulse targets in their
TRGs. Their absent model references remain preserved; computed or native
creation paths are not inferred. See the [scene-binding audit](mobile-ngage-scene.md).

Two-player bank selection excludes some single-player references from the
shared TRG: 6 in Jam, 17 in Mall, 3 in Roswell and 33 in San Francisco.
Their hashes exist only in the corresponding single-player bank. Downhill
and Venice variants select an AUTOEXEC2 branch with no object bank.
Automatically attaching a similarly named bank would contradict the decoded
registration branch. The native loader confirms this selection for ordinary
two-player modes and adds a mode-10 exception; its semantic context remains
separate from filename-based scene selection. The native node pass has no
spatial-region filter. Later event timing is not reconstructed.
These outputs are an authored scene overview, not a simulation of one game
frame, traffic motion or event visibility.

The initial seven root exports contained geometrically classified sky layers: SkBurn, SkBurn_2,
SkDown, SkRos, SkSF and SkSF_2 have one; SkVans has two. Representative
scene totals are SkVans 2,691 and SkSF 11,005 triangles. The
[native sky audit](mobile-ngage-scene.md#native-background-bindings) proves
the supplied scripts never register a camera-locked background. The exact
N-Gage trigger revisions now use explicit registrations only; those eight
bank instances retain their original translations and ordinary geometry.
Flat backdrop colour remains separate and its native RGB interpretation is
proven. Visibility of every unreferenced bank model remains separate from
the absence of a sky binding. The earlier orthographic SkVans research render
used the inferred sky anchors and is not an exact game-appearance comparison.

## Triggers, textures and audio

All 13 TRGs parse, totaling 9,231 nodes: nine use version 2.1 and four use
2.0. `IsSpiderMan` in the existing API is a grammar selector, not a reliable
game identifier for this corpus. The original audit retained four raw records:

| File / node | File offset | Reason |
|---|---:|---|
| SkPh_t / 733 | `0x59B2` | Two-byte `FFFF` tombstone |
| SkPh_t / 863 | `0x6FCA` | Two-byte `FFFF` tombstone |
| SkPh_t / 1137 | `0x881C` | Final RAILDEF ends after terrain + `FFFF` |
| SkVen_T / 1065 | `0x8070` | Final RAILDEF ends after terrain + `FFFF` |

The [rail extent follow-up](mobile-ngage-scene.md) establishes that the last
two are ordinary short type-10 records. Another 1,400 interior type-10 nodes
have the same two-byte tail; SkNY node 621 has no tail. The old reader silently
read across interior node boundaries. The bounded reader now accepts exact
short type-10 extents, preserving all 3,922 rails' common fields, and retains
the two tombstones as raw data. Full type-11 trailers remain required in
v2.0. No placement node used above fell back to raw data, and no file is
reclassified to version 2.1.

The original texture CLI audit exported 2,333 of 2,334 images. `bits.psx` exported
115/116: its last texture has a complete header, palette and pixel payload,
but lacks two expected end-alignment bytes. The source is 26,942 bytes,
SHA-256 `94a6b213471bd642fb2cb70e6d5119e7f808e533e9a89dbaf30ee5c9b5228fbd`,
byte-identical to the reused THPS1/THPS2 PS1 file. At this audit point the
strict decoder rejected missing padding. The subsequent final-alignment fix
accepts the complete last payload while still rejecting missing pixel bytes;
`PsxFinalAlignmentTests` covers all 116 imported `bits.psx` textures.

All ten VAB banks convert using the existing audio CLI, yielding **212 WAVs
with zero conversion failures**: comp 14, downtown 32, jam 17, mall 21,
roswell 21, school 15, sf 26, shell 9, Skate2 39 and ware 18 samples.
Successful sample decoding does not establish runtime program selection,
mixing, pitch or soundtrack behavior. No audio reader change was required
for these sound banks.

## Bitmap font reuse

The existing `fnt` command also exports **all nine N-Gage fonts**, producing
nine PNG atlases and nine JSON manifests with **285 stored glyphs**. The actual
CLI was run against the extracted copies after comparing each byte with its
original `game_data.dz` member. No reader change was required.

`tools/research/mobile-jamdat/validate_ngage_font_export.py` independently reads
every metric, palette word, packed pixel and final alignment byte. Its report,
`output/mobile-ngage-font-validation.json`, records exact consumption of all
**56,648 source bytes**, agreement for every stored field and glyph rectangle,
and complete RGBA equality for **103,264 glyph pixels / 199,168 atlas pixels**.
All nine extracted sources and both original native carriers remain unchanged.
`output/mobile-ngage-font-contact.png` contains the actual exports; visual
inspection confirms coherent letter, punctuation and digit art in all nine.

| Font | Bytes | Stored glyphs |
|---|---:|---:|
| credits.fnt | 5,292 | 49 |
| goalf.fnt | 8,052 | 45 |
| ingame1.fnt | 4,880 | 46 |
| mainf.fnt | 12,052 | 45 |
| score.fnt | 1,416 | 11 |
| start_1.fnt | 14,004 | 28 |
| stats1.fnt | 5,100 | 40 |
| tapes1.fnt | 3,332 | 10 |
| time.fnt | 2,520 | 11 |

All nine use the existing paletted layout: little-endian glyph count, 16-byte
records containing width units, height, baseline and advance width, then a
16-word CLUT and sequential four-bit glyphs. Visible width is four times the
stored width units; low nibbles precede high nibbles. Each glyph's packed
payload is rounded to four bytes, and the last glyph ends exactly at EOF.

This comparison establishes stored-art and metric reuse under the existing
font export policy: `0x0000` is transparent; other RGB555 entries are opaque,
with channels expanded using `floor(channel * 255 / 31)`. Bit 15 is retained
in JSON. It does not establish the N-Gage port's native text-compositing
behavior. No character map is selected by default, and every stored glyph's
character remains null. The generic manifest's candidate character maps and
synthesized fallback describe the existing PS1 loader policy; neither is
additional data stored in these nine files or a proven N-Gage runtime binding.
