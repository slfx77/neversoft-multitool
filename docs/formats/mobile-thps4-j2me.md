# THPS4 J2ME sprites and sequence export

The imported Down2Mobile THPS4 1.0.0 package has fourteen BOX/SEQ/PNG sets.
`Thps4J2meSpriteFile` interprets their draw bounds and authored frame lists;
`thps4-j2me-sprites <game.jar, BOX or resource directory> -o <output>` exports cropped
sprite PNGs, aligned sequence-step PNGs, source hashes and JSON metadata.
The retail package contains 289 sprite records, 80 sequences and 750 sequence
steps. Two records have an empty draw rectangle. Their sequence steps produce
transparent frames, and the sprite manifest keeps their original signed bounds.

Use `image "<original game.jar>" -o <output>` to export both the original PNG resources and the visible BOX sprite crops. On the retail 1.0.0 JAR, this command produced 27 resource images and 287 sprite crops, all matching the original pixels. The dedicated sprite command also exports the aligned sequence steps.

This is the separate THPS4 J2ME engine, not the GBA/Zodiac format or either
Underground Java engine. Package SHA-256:
`45d613c2f60fad9635f96780d16506c08740352cf98409027b81cceebf118922`.
See [early Java formats](mobile-jamdat.md) for the original integrity census.
Only static `javap` disassembly and resource reads were used.

## Drawing and sequence semantics

`i.a(String,g)` reads an unsigned BOX count and four signed bytes per
record: X offset, Y offset, clip width and clip height. `i.a(int,int)`
adds the first two to the caller's object anchor, and places width/height
in the target `j` object's draw bounds. These are not source-image X/Y.

`c.b()` constructs the horizontal sprite sheets with the following cell
sizes. The five `ss` sizes come from static arrays `b.k` and `b.aC`.

| Stems | Cell width | Cell height |
| --- | ---: | ---: |
| `tl`, `tr` | 25 | 29 |
| `hb` | 34 | 14 |
| `vb` | 9 | 33 |
| `ss1l`, `ss1r` | 23 | 20 |
| `ss2l`, `ss2r` | 24 | 17 |
| `ss3l`, `ss3r` | 24 | 18 |
| `ss4l`, `ss4r` | 20 | 26 |
| `ss5l`, `ss5r` | 20 | 19 |

`j.a(String,Image[],int,int,int,int,int,boolean)` retains the original
cell width separately from the later BOX clip width. Its private drawing
method `a(Graphics,int,int,int)` divides the frame index by the original
column count to select a sheet, takes the remainder for the column, sets
the BOX-sized clip, and draws the PNG at `destinationX-column*cellWidth`.
Every supplied set uses one sheet and one horizontal row. The exporter
therefore crops `[frame*cellWidth,0,width,height]` and retains BOX X/Y as
the frame's relative draw offset. Native PNG color/alpha is preserved.
Each sequence uses a common transparent canvas encompassing its offsets.

SEQ begins with an unsigned sequence count followed by that many byte
starts. The loader computes each length from adjacent starts, casting the
difference back to a signed Java byte. This supports the signed wrap in
the 26-sequence `tl` and `tr` tables. The final sequence reuses the preceding
length. Frame indices are then read **sequentially**, not by seeking to
each stored start. All fourteen supplied SEQs close at exact EOF under
this algorithm. Negative lengths, invalid signed frame indices, truncated
data and unconsumed tails are rejected.

`i.b()` advances the sequence and either loops or holds its final step
according to caller state; `i.d()` performs the equivalent reverse step.
`i.a()` selects `(length-1)/2`. Exported sequences preserve authored order,
without assigning caller state, duration, FPS or gameplay meaning. The
normal rider's fixed viewport translation `(30,39)` and background restoration remain
outside the relative sprite preview.

## Integrity and verification

`hb`, `ss1l`, `ss1r`, `ss4r`, `tl`, `tr` and `vb` have exact BOX lengths.
The other seven lengths disagree with their declared record counts. In the
retail `i.a(String,g)` bytecode, instructions 311–426 read the count, fetch
four signed bytes per record, then close the stream. Five files have trailing
bytes that the game never reads. In `ss5l` and `ss5r`, both final dimension
reads return −1 at EOF. The handset draws nothing for those two clips.
`j.a(Graphics,int,int,int)` clips the whole offset sheet, so a wide rectangle
can show the start of the next cell. NMT uses those rules when the matching
loader and drawing classes accompany the irregular files. The sprite manifest
records the BOX file length. [MIDP 1.0 graphics and clipping](https://docs.oracle.com/javame/config/cldc/ref-impl/midp1.0/jsr037/javax/microedition/lcdui/Graphics.html)

`python tools/research/mobile-native/inspect_thps4_j2me.py --output <JSON>
--contact <PNG>` independently parses the Java-derived layout and renders
with Pillow. Its output is pinned in `GoldenFiles/Thps4J2meSprites.json`,
including source, per-frame, per-sequence-step and aggregate RGBA hashes.
The contact sheet shows coherent skater trick poses and balance meters.
Synthetic tests cover signed wrap, fixed stride, signed offsets, invalid
bounds, exact EOF and partial-directory failure reporting. An export directly
from the retail JAR produced 287 standalone sprites and 750 sequence frames.
All 1,037 PNGs across the fourteen sets matched independent Pillow composites
pixel for pixel, including the transparent steps for the two empty clips.

The authored scene export below adds backgrounds and source-defined rider
placement. Runtime animation selection and timing remain separate from a static
pose inspection in the [parity tracker](mobile-parity.md).

The native scene loader selects `alc.png` for scene index zero and
`cal.png` otherwise (`c.b()`, bytecode 201–247). Both are 176×208 baked
backgrounds, including environment and sky. `c.a()` constructs ten draw
objects in order: `tl`, `tr`, `hl`, `hr`, `uib`, `hb`, `vb`, `sc`,
`ss<selected+1>l`, `ss<selected+1>r`. It binds the four animation controllers
to their relevant instances; visibility and position are later updated by
gameplay. The scene export distinguishes these constructor placements from the
later normal-rider anchor update. The package's
authored audio and prerecorded-video applicability audit is closed in the
[media inventory](mobile-media-inventory.md); it does not require invented
3D meshes, skies or media streams.

`THPS4.mas_startAppienwpkdoz()` reads the handset canvas width/height into
`G/ag`, then centers the 176×208 background using `N=(G-176)/2` and
`g=(ag-208)/2` (bytecode 28–69). These device dimensions are not a second
authored level size. `c.l()` resets the rider's `al/aV` position to
`27*256,75*256`, facing `x=1`, sequence selector `S=1` (bytecode 114–139).
`k.a(int)` multiplies by 256 and `k.b(int)` performs signed `>>8`.
The final drawing setup in `c.run()` uses `(al>>8)-20,(aV>>8)-30` as
the animation anchor (bytecode 3544–3608). After BOX offsets and the fixed
`j` translation, the rider's sprite top-left is therefore
`(al>>8)+BOX.x+10,(aV>>8)+BOX.y+9`. This is an exact source-derived
projection, not a guessed isometric transform. The sequence table and
caller controls still determine the pose and visible directional instance.
`d.a(Graphics,Image)` restores old bounds in reverse instance order,
then draws visible instances in increasing index order (bytecode 0–103).

The ten constructor placements from `c.a()` are listed below. `W/H` are
handset dimensions; these records describe construction before the later
animation-anchor update. The last boolean passed through `d.a(j,IIIZ)`
becomes the instance's visibility field `j.o`.

| Index | Asset | X | Y | Initially visible |
| --- | --- | --- | --- | --- |
| 0 | `tl` | 0 | 80 | No |
| 1 | `tr` | 0 | 80 | Yes |
| 2 | `hl` | 0 | H−33 | Yes |
| 3 | `hr` | W−88 | H−33 | Yes |
| 4 | `uib` | 8 | 42+17×menu selection | No |
| 5 | `hb` | (W−34)/2 | (H−14)/2 | No |
| 6 | `vb` | (W−9)/2 | (H−33)/2 | No |
| 7 | `sc` | 0 | 0 | `!THPS4.B`; frame `aY` |
| 8 | `ss<selected+1>l` | 0 | 80 | No |
| 9 | `ss<selected+1>r` | 0 | 80 | No |

`i.a(sequence,loop)` resets the step cursor to zero. Its `b()` and `d()`
methods advance or reverse one step, then loop or clamp at the selected
sequence's end. Direction zero uses `tl`, direction one uses `tr`.
`c.run()` sleeps 40 ms at bytecode 3886–3889 after processing each loop;
processing time and caller-controlled stepping mean this is not proof of
a fixed 25-frame-per-second animation rate.

`inspect_thps4_j2me.py --scene-reference <directory>` produces an independent
rider/background layer reference at the reset coordinates, facing right,
sequence 1 and step zero. That selects `tr` sprite 7 at pixel `(47,94)`.
The two 176×208 outputs have been visually inspected; the rider sits on
the left platform in both authored halfpipe environments. HUD overlays
and gameplay state are excluded from this defined layer reference.

## Authored scene export

```text
thps4-j2me-scene <game.jar> -o <output>
thps4-j2me-scene <Contents> -o <output> --scene 1 --facing 0 --sequence 1 --step 0
```

The default exports both backgrounds, each with `background.png`, a transparent
`rider.png` layer, and `scene.png`. The rider uses the authored reset coordinates
`(27,75)`, facing one, normal sequence one and step zero. That selects `tr`
sprite seven and places it at `(47,94)`. `--scene` selects `alc` (zero) or
`cal` (one); `--facing` chooses the independent `tl` or `tr` sheet. Sequence and
step select an exact authored normal pose while keeping this explicitly fixed
position. Invalid indices are rejected, and no FPS is assigned.

`scene.json` preserves all ten constructor draw slots, including HUD coordinate
expressions, conditional visibility, frame selection and special-sheet asset
patterns. Slot seven's visibility is explicitly `!THPS4.B`: `c.a()` bytecode
223–260 passes false when that flag is true, and true otherwise. The normal
rider's `(30,39)` translation is conditional on the `j` instance flag; it is
not indiscriminately added to the HUD constructor coordinates. HUD/UI objects
remain separate metadata and do not cover the authored environment in these
layer exports. The sprite command exports the special moves separately.

Before assigning revision-specific semantics, `Thps4J2meSceneFile.Read` verifies
the original SHA-256 of `c`, `i`, `j`, `k`, `d`, `THPS4` and `b` classes. The
manifest records those hashes and all required background/rider inputs, plus
the complete adjacent source inventory. It includes exact sequence frames,
BOX offsets, sheet crop coordinates, final placement and decoded RGBA hashes.
The complete output plan is checked against all adjacent originals before any
artifact is installed, including unused special-move resources. JSON uses
`Utf8JsonWriter` and works with reflection-based serialization disabled.

Independent Pillow references cover the default pose, the opposite direction
and the last step of normal sequence zero on both backgrounds. The default
composite RGBA hashes are
`c0acaceefa370e3d23801f03f77c3cf0602341f653e2b976d7944ffd14f4523e`
(`alc`) and
`fc92ebfefc314ca6245a590ee14f113b5805bb6a3f1e308543d1f1a89ce3ee6d`
(`cal`). `Thps4J2meSceneTests` also exercise signed clipping, transparent-source
RGB preservation, alpha compositing and exact constructor metadata;
`Thps4J2meSceneCommandTests` cover whole-plan source protection, revision and
later-background rejection, cancellation and optional pose selection.

All nine scene tests passed in the coordinated build. Three actual CLI exports
then exercised the default pose, facing zero, and sequence zero step six on
both backgrounds. `validate_thps4_j2me_scene.py` independently reconstructed
the original BOX/SEQ/PNG data with Pillow and matched all 18 exported layers
pixel for pixel, along with every sequence, crop, draw-position and source-hash
record in the three JSON manifests. All 75 adjacent original files retained
their pre-export hashes. Both default composites were visually inspected;
the rider aligns with the left platform in each halfpipe. The actual command
also confirmed that manifest export works with JSON reflection disabled.
