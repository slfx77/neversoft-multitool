# PS1 Character Animation Format — Diagnostic Findings

Snapshot of what the `psxanim` CLI command revealed about PS1 `.psx` character
animation data, derived from the THPS2 PSX prototype decompilation
(`\\wsl.localhost\Ubuntu\home\slfx77\thps2-psx-proto`) and validated against
sample files from THPS2 prototype, Spider-Man, and Apocalypse builds.

> **Per-game format variation:** The decompilation describes the **THPS2
> prototype** format. Spider-Man (later in 2000) and Apocalypse (1998) use
> related but **different** layouts for the per-anim entry table. The codec
> itself is unchanged across games.

## Confirmed: codec works on all PS1 Neversoft games

The `DecompressStream` port at
[PsxAnimDecompressor.cs](../../src/NeversoftMultitool/Core/Formats/Animation/PsxAnimDecompressor.cs)
produces clean, structured s16 output across all four samples we've tested:

- **THPS2 prototype `hawk2.psx`** anim 0 (1 frame × 19 bones × 6 channels):
  consumes 247 bytes of structured data; bone 0 decodes to
  `(Rx=-154.6°, Ry=-4.4°, Rz=-5.8°, T=(-0.32, -0.91, 0.13))` — a plausible
  bind pose.
- **Spider-Man `carnage.psx`** anim 1 (30 frames × 19 bones): consumes 1370 / 1378
  byte budget — 8-byte alignment leftover, exact match.
- Smooth frame-to-frame progressions, channel ranges consistent with rotations
  + translations.

## Confirmed: per-bone block layout

Each compressed-stream block (one per animation) holds:
```
[ bone 0:  ch0_stream  ch1_stream  ch2_stream  ch3_stream  ch4_stream  ch5_stream ]
[ bone 1:  …                                                                       ]
…
[ bone (N-1): …                                                                    ]
```

Each `chN_stream` is one independent `DecompressStream` invocation. Per bone,
the 6 streams are concatenated; the `src` cursor advances continuously through
all `numBones × 6 × streamLen` channel-frame samples for the animation.

## Confirmed: channel order

| Channel | Field | Meaning | Citation |
|---|---|---|---|
| 0 | `boneFrame[+0]` | Rotation around X (s16) | DECOMP.cpp:472, 523 |
| 1 | `boneFrame[+2]` | Rotation around Y | DECOMP.cpp:473, 523 |
| 2 | `boneFrame[+4]` | Rotation around Z | DECOMP.cpp:474, 523 |
| 3 | `boneFrame[+6]` | Translation X | DECOMP.cpp:524 |
| 4 | `boneFrame[+8]` | Translation Y | DECOMP.cpp:525 |
| 5 | `boneFrame[+0xA]` | Translation Z | DECOMP.cpp:532 |

Rotation matrix is built via `M3dMaths_RotMatrixYXZ(SVECTOR *euler, MATRIX *out)`.
The wrapper's angle convention is confirmed from assembly (`angle & 0x0fff`);
the exporter consumes the result through `Matrix4x4`/glTF's row-major convention
as `qy * qx * qz`, which is the transpose of the usual column-vector
`Ry · Rx · Rz` expansion.

## Confirmed: playback rate is a 30 Hz game tick (settled 2026-08-20)

Skeletal frames advance on the **game tick, which is 30 Hz** — not on the 60 Hz
vblank. Both clocks exist in the engine and are easy to confuse, so the chain is
recorded here in full.

`CSuper::UpdateFrame` (`OB.cpp:1034`) advances the 16.16 frame accumulator by
`AdjustedSpeed = mAnimSpeed * TimeScale >> 8`. The default `mAnimSpeed` is
`0x10000` (1.0), so at nominal speed exactly one anim frame elapses per call.
It is called once per game frame, via
`Ob_AI` → `CBody::InterleaveAI` → `CSuper::UpdateFrame`, inside `Game_Logic`.

`TimeScale` is defined by `FPS_Display` (`MAIN.cpp:1649-1690`):

```c
(&FPS)[FPSIndex] = Xblanks - LastXblanks;   /* vblanks used by this game frame */
Total = FPS[0] + FPS[1] + FPS[2];           /* over three game frames          */
averageFPS = 60 * 3 / Total;
if (Total > 5 * 3) Total = 5 * 3;           /* slowdown clamp: TimeScale ≤ 640 */
TimeScale = 256 * Total / (2 * 3);
TimeScaleSquared = (TimeScale * TimeScale) >> 8;
XFramesShifted += TimeScale * 2;
XFrames = XFramesShifted >> 8;
```

`TimeScale` is 8.8 fixed point, so its neutral value is 256, reached at
`Total == 6` — **two vblanks per game frame**. That is the cadence the entire
time base is normalised against, and `averageFPS` reads 30 at exactly that
point. `XFrames` re-derives a frame count from `TimeScale`
(`+= TimeScale * 2`), so it inherits the slowdown clamp above (at most 5
vblanks per game frame, averaged over three frames).

**Surface animation does not use `XFrames`.** It reads the vertical-blank
counter `Xblanks` directly: `MyVSync` increments `Xblanks` once per vertical
blank (60 per second on NTSC) unless the game is paused or frozen, and
`M3d_RenderSetup` latches it each render setup as `XblanksThen = XblanksNow;
XblanksNow = Xblanks`. The UV wibble (`M3d_PreprocessWibblyTextures`)
evaluates its scroll and sine from the absolute `XblanksNow`;
`M3d_PreprocessPulsingColours` advances each colour pulse by
`XblanksNow - XblanksThen` (1 if the counter went backwards, no upper clamp).
Spider-Man final latches the same counter in its render setup. So UV wibbles and
colour pulses run at 60 Hz in vblanks while skeletal frames tick at 30 Hz.

Two engine details NMT follows for these effects:

- **Wibble sine gate.** At load `M3dInit_FlagZeroWibbles` (named in the THPS2
  prototype) overwrites each tag-6 item's `ZeroUAmplitudes`/`ZeroVAmplitudes`
  bytes: an axis keeps its sine only when some corner of some face in the item,
  including faces NMT sets aside, has an amplitude nibble at or above the
  routine's gate on that axis. Below the gate only the scroll remains; once an
  axis is on, every corner draws its own amplitude. The gate is not a property
  of the file version: it is the immediate of the routine's eight
  `srl 4; slti/sltiu; beqz/bnez; sb zero,0xE/0xF` tests, and NMT reads it from
  the disc's own executable (`PsxEngineProfile`, found by
  `PsxEngineProfileResolver` from the model's folder or up to four parents).
  The shipped executables give:
  - **6** — Spider-Man 2000-4-29 and 2000-6-12 prototypes and final
    (SLUS_008.75); Spider-Man 2 prototype, final and rev1; THPS2 2000-3-29 and
    2000-6-2 prototypes.
  - **2** — THPS2 2000-5-9 demo and final (SLUS_010.66), THPS3 (SLUS_014.19),
    THPS4 (SLUS_014.85).
  - **No routine** — THPS1 final and 1999-1-4 prototype, Apocalypse, Spider-Man
    1999-12-15 prototype, and Spider-Man on the 2000-2-4 demo disc
    (HARNESS.EXE). The file's bytes stand, and they are 0 in every shipped
    file, so every non-zero amplitude is drawn.
  - **Not read** — the port executables NMT reads for the default item light
    alone (THPS2 Dreamcast and the Spider-Man Dreamcast prototype 1ST_READ.BIN,
    THPS2X Xbox default.xbe): their wibble routines were not read, so the file's
    bytes stand.

  A game can sit in its own folder on another program's disc. The 2000-2-4
  disc boots a launcher (SCED_026.36) and keeps Spider-Man in SPIDEY/; THPS2
  final keeps the BMX demo in BMX/. Such a folder holds its own `*.HED`/`*.WAD`
  pair below the boot executable, so the resolver reads instead the one PS-X
  EXE that names that archive (`\SPIDEY\CD.WAD`), looking in the folder first
  and then above it: HARNESS.EXE for Spider-Man, and BMX/X.EXE for BMX. X.EXE
  is only a loader; the BMX engine is an overlay (GAME.BIN) with no PS-X EXE
  header and is not read. BMX files are therefore treated as if no executable
  were found: stored wibble bytes, no default light.

  When no executable is found (a loose file, an archive with no disc folder
  around it) the stored bytes stand as well. Spider-Man PC's wibble routine
  (SpideyPC.exe 0x00475FB0) has no gate and draws every non-zero amplitude; no
  port has a PS-X EXE, so v6 files keep all of their sines. The same profile
  says whether the executable carries `M3d_DefaultLight`, the rig static items
  are lit with: every PS1 executable above except Apocalypse's. When the search
  finds no PS-X EXE, the resolver looks in the same folders, nearest first, for
  a port's main executable and reads it for that light alone. THPS2 for
  Dreamcast (1ST_READ.BIN, file offset 0x1C7708) and THPS2X for Xbox
  (default.xbe, file offset 0x27A2B4) carry the same 52 bytes, little-endian,
  and their code stores the block's address into an object field as the PS1
  item constructor does, so their static items keep the rig, in the export and
  in the native packet preview. No v3 or v4 file of either port on hand has a
  lit static item, though: every v4 file there with a lit face is a character
  with HIER and an animation chunk, which the character writer draws without
  the default rig and the static packet preview refuses before its light
  check. The Spider-Man Dreamcast prototype's 1ST_READ.BIN, Spider-Man for
  Windows (SpideyPC.exe) and THPS for N-Gage carry neither of its matrices, so
  lit faces of their static items keep their authored colours.
- **Pulse walk and rounding.** A key whose Interval is 0 is passed through in
  the same tick and is never the current key; a pulse whose intervals are all
  0 would hang the game (NMT holds its serialized key). The blend weight is
  `IR0 = (t << 12) / Interval` by integer division, and the GTE gives
  `c0 + floor((c1 - c0) * IR0 / 4096)` per channel, so a falling channel drops a
  whole byte as soon as `t > 0`. `PsxColourPulseEvaluator` implements both.

`Core/Formats/Animation/PsxAnimationBank.DefaultPreviewFps = 30f` is therefore
correct, and `PsxAnimationBankTests.DefaultPreviewFps_IsTheEngineGameTickNotTheVblankRate`
re-derives it from the constants above rather than restating the answer.

> ⚠️ The matched decomp's converter handoff
> (`thps2-psx-proto/docs/anim_metadata_tables.md` §1, "What the converter should
> actually do") says to use *"1 anim-frame per game tick at 60 Hz"*. **That
> guidance is wrong** — it conflates the vblank interrupt rate with the game
> tick rate. Following it doubles the duration of every exported clip.

## Spider-Man final: frame advance and sampling

Read from `SLUS_008.75` (Spider-Man, 2000-9-1, NTSC) without running it. All
addresses are RAM addresses. Offsets are from the animated object. The code was
decoded with the MIPS reader used for the pulse and wibble survey (December 8, 2026).

**Result.** Spider-Man final draws whole frames only. At its default speed and
its normal pace of 2 vblanks per game frame, one animation frame passes per game
frame, which is 30 frames per second. So its clips are stored the same way as
THPS2's: Step keys at 30 Hz, a clip of N frames lasting N/30 s.

**Frame advance: `0x8005A2DC` (the counterpart of `CSuper::UpdateFrame`).**
The game-logic routine `0x8002BBD4` runs once per main-loop pass and walks the
object lists through `0x8005A54C`. For each object, `0x8005A4DC` runs the time
step `0x8005A440`, then `0x8005A2DC` if the object is animated (flags `& 2`),
then a virtual call.

- The frame is 16.16 fixed point. The whole frame is an s16 at `+0x124` and the
  fraction a u16 at `+0x142`. The speed is a 16.16 s32 at `+0x148`. Its default,
  `0x10000`, is set by `0x80059680` (store at `0x800596A4`).
- There is no global `TimeScale`. Each object keeps its own `dt` at `+0x80`:
  the number of vblanks since its last time step. `0x8005A440` takes it from
  `Xblanks` (`0x800B546C`), caps it at 6 (`slti 7` at `0x8005A490`), and sets it
  to 2 on an object's first step.
- The step is `speed` when `dt <= 2` (`slti v1,3` at `0x8005A2E4`). Otherwise it
  is `speed + speed*(dt-2)/2`, which equals `speed*dt/2` (`0x8005A2F0`–`0x8005A304`).
- The main loop never takes less than 2 vblanks. Its length is `max(2, d+1)`
  vblanks, from the waits at `0x8002C26C` and `0x8002C28C`. So in normal play
  `dt = 2`, the step is `0x10000`, and the frame grows by exactly 1 per game
  frame.
- Slower passes are made up in proportion to the vblanks that passed, up to
  6 vblanks (3 frames per tick). THPS2 differs: it averages over three game
  frames and stops at 2.5 frames per tick.
- Game code also sets other speeds: `0x20000`, `0`, a value read from a script,
  and a value derived from movement. These change how long each whole frame
  stays on screen. None of them produces a pose between two frames.

**End rules.** Only two values of the mode byte `+0x13C` are ever stored.

- **Mode 1 (cycle).** Set by `0x8005A278`. When `frame >= N`, the frame becomes
  `frame - N`, keeping any overshoot; THPS2 resets it to 0 instead. When
  `frame < 0`, it becomes `frame + N` (`0x8005A3A0`–`0x8005A3C4`). At the default
  speed the frames run 0 … N−1, and the clip wraps after frame N−1 has had its
  own tick.
- **Mode 0 (run to a target).** Set by `0x8005A18C`. A target of −1 means N−1.
  The frame stops on the target, and the finished flag `+0x13E` is set on the
  same tick (`0x8005A394`). THPS2 sets that flag one call later. Spider-Man has
  no second-target, ping-pong or bounce mode.

**Sampling: `0x80010614` (the counterpart of `Decomp_GetAnimTransform`).**
It matches THPS2's `0x80023ED0` instruction by instruction, with the offsets
moved. Every branch picks its pose from the whole frame `+0x124`:

- **Tag `0x2A`.** Returns the matrices stored for the frame at
  `entry.offset + frame*parts*24` (`0x800106BC`).
- **Tag `0x2C`.** Decompresses the clip once per animation change. It then
  builds the record at `parts*frame`, but only when the frame differs from the
  last frame it built (`+0x138`, at `0x8001092C`).
- **Tween clips (`0x2A` with a tween flag).** These go to `0x80074310`. Its
  weight is `((frame - key0) << 12) / interval`, computed from the whole frame
  (`lh 0x124` at `0x80074324`). The blend is GPL with sf=1, the same as section
  3 above.

The fraction `+0x142` is read by nothing except `0x8005A2DC` itself.
Objects with flag `0x4` take this whole-frame pose and add fixed rotation and
translation offsets to each part (`0x8007452C`). They do not blend between
frames.

**Not established.**

- Whether `dt` ever drops below 2 in play. That would need `Xblanks` to stop
  while game logic keeps running (word `0x800B4F44` set while `0x800B4990` is
  clear). If it happens, the step is the full speed.
- What the game does after a mode 0 clip finishes.
- How often a level runs passes longer than 2 vblanks.

## Confirmed: scales

- **Rotation**: PSY-Q angle units, low 12 bits = 360°. The decompiled
  `M3dMaths_RotMatrixYXZ__FP7SVECTORP6MATRIX` wrapper masks each X/Y/Z channel
  with `0x0fff`, shifts by two, and indexes the engine sin/cos table. Multiplier:
  `(s16 & 0x0fff) / 4096.0 * 360.0` for degrees, or
  `((s16 & 0x0fff) / 4096.0) * 2π` for radians. Earlier diagnostics inferred
  `65536` from Carnage's broad raw span, but that contradicts the runtime
  wrapper and over-damps Spider-Man's motion.
- **Translation — RESOLVED (2026-07-06) via the hand-asm GTE walkthrough**
  (`thps2-psx-proto/docs/m3dasm_gte_walkthrough.md`, §6 fixed-point contract):
  - Reference unit: 1 world unit = the integer unit of camera `Position` and
    of `Item.Position >> 12` (item/object positions are i32 20.12 → `/4096`).
  - **s16 anim translation channels are world × 16 (12.4)** — the SAME unit
    as s16 model vertices. `Decomp_GetAnimTransform` copies them raw into
    `SMatrix.t` and preserves the ×16 scale through the whole hierarchy
    (child: `(parent.rot × anim_t) >> 12 + parent.t`; the 4.12 rotation
    cancels the `>>12`). The engine rebuilds every bone origin from anim data
    each frame — there is **no bind fallback**.
  - The only scale change in the render path is one `>>4`, applied to BOTH
    operands together: `M3dAsm_SetSuperTransforms` shifts `bone.t` and
    `M3dAsm_TransformAndOutcodeSuperVertices` shifts vertex XYZ. Therefore a
    converter must divide anim translations by the **same divisor as
    vertices** (`ScaleDivisor`, which already contains the ×16), emit them
    **absolute** (no frame-0/bind anchoring), and let the parent chain
    compose. Versus 20.12 bind positions: `s16 = fp12 >> 8`, so
    `anim_raw/ScaleDivisor` lands exactly in bind-offset units.
  - All engine shifts truncate toward −∞ (`sra`, MVMVA `sf=1`); no rounding
    anywhere. Rotation channels are model-space absolute; only translations
    chain through the hierarchy.
  - Historical note: the earlier `TranslationDivisorScale=16` default
    double-applied the `>>4` (it is already inside `ScaleDivisor = 2.25×16`)
    making translations 16× too small, and the bind-anchored delta emission
    had no engine counterpart. The "raw anim t vs obj.Position isn't a
    constant factor across bones" confusion came from comparing
    parent-relative anim values against absolute bind offsets without
    hierarchy composition.
  - **Stitch vertices — RESOLVED (2026-07-06, decomp stitch contract + disc
    probe).** The decomp's `docs/stitch_vertex_contract.md` (InsertStitch
    PERFECT\*, Create_CountStitches PERFECT, Super-vertex transform asm)
    establishes the RUNTIME form: reference = `vx = index×8` (first
    halfword), `vy = vz = 0`, flags at `pad` (+6, bit0 = source, bit1 =
    reference); consumed as `readAnchor − vx` into a downward-growing global
    8-byte-stride buffer — arithmetically identical to sequential source
    #(vx/8). BUT the ON-DISC form is the mirror: probing bruce (v3), mullen
    (v4), and THPS1 proto+final hawk via `psx-mesh-dump` shows ghosts stored
    as `type == 2` exactly, `vx = vz = 0`, and a **raw global sequential
    index in `vy`** (bruce: indices 0..73 against 74 type-1 sources; type
    histograms exactly {0,1,2}, no bit-4 values). The engine's loader /
    create-a-skater assembly (`InsertStitch`) re-encodes disc → runtime.
    The multitool's existing decode (vy = global index, type-1 collected in
    mesh-storage order) matches the disc format and needs no change; the
    earlier suspicion that it caused the character-mesh garbling is
    withdrawn. With the 2026-07 anim fixes, proto hawk renders correctly
    except the arms (separate, narrower mesh issue).

## Confirmed: codec sample-count formula

The C reconstruction at DECOMP.cpp:114 writes an extra "endpoint" sample per
outer iteration that doesn't match the formula
`segLength × numSegments + 1 + remainder = StreamLength`. Removing that extra
write is required for the formula to balance — the endpoint u16 is still READ
(advances srcIdx) and becomes the next outer iteration's `prev`, but it isn't
emitted as an output sample. This is a reconstruction artifact (~95% match
rate has 5% tolerance).

## Open: per-game entry table layout differs

The hierarchy block's per-anim entry table varies between games. The codec
runs identically on all of them — but mapping `logical animation index → entry`
requires the correct per-game layout.

### THPS2 release / Spider-Man PSX (Sept 2000) — full entry table

Per the decomp agent's analysis of DECOMP.cpp:484, the THPS2 release format has
a monolithic table at `hierData+4`, 8-byte stride, layout
`(u32 poolOffset, u32 frameCount)`. Spider-Man uses the same layout.

```
+0x00 : u32 numStreams                   (= number of animations, 44 for both samples)
+0x04 + i*8 : per-animation entry (8 bytes):
              +0x00: u32 poolOffset       (relative to pool start)
              +0x04: u32 frameCount       (= streamLen)
+0x04 + numStreams*8 : start of compressed stream pool (extends to ~EOF / next chunk)
```

The `RunAnim` u8 read at `animTable + animIdx*8 + 8` lands on entry[0]'s
+0x04 = frameCount's low byte, confirming the layout via runtime access
pattern.

**Crucially**: anim entries are **NOT** sorted by pool offset. animIdx 0 may
live at the very END of the pool (carnage anim 0 has `poolOffset = 102,296`
out of a ~127 KB trailing region). The "trailing 24 KB" of `(u8, u8)`
patterns I previously interpreted as a metadata table is actually just
**anim 0's compressed stream data** plus the streams of other late-indexed
animations — not a separate metadata block.

This explains the previously-mysterious carnage anim 0 "overflow": with the
old (incorrect) layout interpretation, anim 0's data was being read from a
pool location that didn't actually belong to it. The NEW interpretation
places anim 0 in the trailing region where the structured `(u8, u8)`
patterns are real codec headers from the start of bone 0's first channel.

Per-anim byte costs vary by encoding density — short anims (few frames,
many static bones) compress to ~33 bytes/bone, complex anims to ~100/bone.
The codec stops naturally at `streamLen` frames per channel; **byte budget
between consecutive entries is meaningless** because entries aren't sorted
by offset.

### ~~THPS2 PSX prototype — sparse table~~ RESOLVED (2026-07-06): the sparse layout never existed

The "PrototypeSparse" variant was an artifact of two stacked parser bugs and
has been removed:

1. The original hint (hawk2's "42 streams / 13,236 pool") came from the
   pre-chunk-tag parse reading 8 bytes early — those values were the chunk
   HEADER (tag 0x2A = 42, size 13,236). Fixed in the May 2026 anchor fix.
2. After the anchor fix, the classifier still demoted any v2 table with fewer
   than 5 valid entries to "sparse" (`MonolithicMinValidEntries` was
   calibrated against the mis-anchored data), recovering a chimera entry —
   entry 0's frame count decoded against entry 1's data offset. mj.psx
   (declares 2) parses perfectly as monolithic: entry 0 = (offset 0x14 —
   exactly `4 + 2×8`, the byte after the table — 80 frames), entry 1 =
   (offset 0xF58, 48 frames).

`RunAnim` (PERFECT-matched in the decomp) confirms there is only ONE table
layout: the engine indexes the same monolithic 8-byte entries directly at
runtime for every file, with no per-file variation and no load-time rebuild.
After accepting monolithic tables whose declared entries ALL validate, the
corpus classifies as 588 DirectMatrix + 227 Monolithic — matching the 227
files the chunk walk finds with 0x2C exactly — with **zero files recovering
fewer entries than declared**.

### Apocalypse PSX (1998) — v3 format

For croc and demon, the first animation parses correctly, but subsequent
entries report absurd frame counts (65,560, 131,106). The high u16 of each
"frame count" field is consistently `1` for v3 files. Likely interpretation:
**v3 packs `(u16 frameCount, u16 flags, u32 poolOffset)`** where flags carry
per-animation metadata. Confirming this needs an Apocalypse-specific
decompilation pass; the THPS2 PSX prototype source has no v3 code paths.

## Per-sample summary

| Sample | Era | numStreams | Pool size | Outcome |
|---|---|---|---|---|
| THPS2 proto `hawk2.psx` | v4 (March 2000) | 42 | 13,236 | mis-anchored read (42/13,236 = chunk header); actually a 1-entry v1 monolithic table |
| Spider-Man `carnage.psx` | v4 (Sept 2000) | 44 | 102,296 | full table; carnage anim 0 over-reads (slot overlap?) |
| Spider-Man `blackcat.psx` | v4 (Sept 2000) | 44 | 34,660 | full table; under-fills (anim slack) |
| Apocalypse `croc.psx` | v3 (1998) | 42 | 13,228 | v3 entry packing differs |
| Apocalypse `demon.psx` | v3 (1998) | 42 | 32,220 | same v3 packing |

## Resolved: chunk-tag-aware parsing (May 2026)

The original parser started reading at `meshBlockEnd` (the byte after the last
mesh block), which by happy accident landed 8 bytes BEFORE the actual anim
chunk data on every file we tested. The 8-byte offset meant we read the chunk
header (`tag:u32, size:u32`) as the first u32 ("numStreams") + first entry's
first u32 — which is why carnage's "44 streams" and hawk2's "PrototypeSparse
header (42, 13236)" all aligned: 44 = the 0x2C chunk tag, 13236 = the chunk
size, etc.

The fixed parser:

1. Walks the tagged-chunk chain from `data[4]` (engine's `metaTop`) looking for
   tag `0x2A` (v1, uncompressed direct-matrix SMatrix per bone per frame) or
   `0x2C` (v2, DecompressStream-compressed Euler+translation). Per
   `ProcessNewPSX` (SPOOL.cpp:884-928) the engine overwrites `pAnimFile` with
   each matching chunk, so the **last** match wins.
2. Reads the entry table from the chunk DATA (offset = chunk header + 8). All
   entries share the same 8-byte layout regardless of v1/v2:
   ```
   +0x00 u32 dataOffset (relative to chunk start)
   +0x04 u16 frameCount (total PLAYBACK frames)
   +0x06 u16 tweenFlag  (stored keyframe interval − 1; v1 only)
   ```
   Splitting `frameCount` into a u16 + u16 tween field is what unblocks
   Apocalypse v1 parsing — the previous u32 frameCount interpretation rejected
   entries with `(1 << 16) | frames` as "absurd" frame counts.
3. **Tween keyframe reduction (RESOLVED 2026-07-06, M3dUtils_InterpolateVectors
   PERFECT + both call sites):** when `tweenFlag != 0`, the v1 payload stores
   only keyframes every `interval = tweenFlag + 1` frames — both engine call
   sites pass `framesPerKey = tweenFlag + 1`, so even `tweenFlag = 1` means
   half the frames are stored. Stored record count =
   `(frameCount − 1) / interval + 1`. Playback lerps every s16 cell (all four
   SMatrix vec3 rows — 3 rotation rows AND the translation, component-wise,
   NOT slerp) between records `keyStart/interval` and `keyEnd/interval` with a
   truncating 1.12 factor `((frame − keyStart) << 12) / (keyEnd − keyStart)`
   via GTE GPL sf=1 (`a + ((b − a) × factor >> 12)`, truncation, no rounding).
   End-of-anim (keyEnd ≥ frameCount): cycle mode (loopMode 1) wraps toward
   keyframe 0 with denominator `frameCount − keyStart`; otherwise the window
   clamps back one interval and the factor EXTRAPOLATES past the last stored
   record. **The converter defaults to the CYCLE branch**
   (`PsxAnimationOptions.OneShot = false`), because an exported clip is
   normally previewed looping; `psx-anim-export --one-shot` selects the
   non-cycle branch instead. Loop mode really is runtime per-instance state the
   file does not record, so this is an export policy, not a decode fact — which
   is why it is selectable rather than inferred. (This paragraph previously
   claimed the non-cycle branch was the default, the opposite of the shipped
   behaviour; corrected 2026-08-19.)
   The corpus survey found 3,896 entries with
   tweenFlag > 1 and thousands more carry tweenFlag = 1 (nearly all of
   Apocalypse + the Spider-Man v1 family); v2 (0x2C) entries are always 0.
   Before this fix the converter read `frameCount` full records from
   keyframe-only payloads — e.g. bruce.psx anim 0 (40 frames, tween 2) stores
   14 records but 40 were read, so ~65% of every such anim was garbage.
4. For v1 (0x2A) the per-frame payload is `numBones × 24-byte SMatrix`
   (3×3 s16 rotation matrix + 3-vector s16 translation; PSY-Q 4096 = 1.0
   fixed-point). The decoder extracts YXZ Euler angles from each matrix and
   re-encodes into the same `short[boneCount, 6, frameCount]` channel layout
   the v2 path produces, so downstream consumers don't care which wire format
   ships in a given file.

### Survey of v1 (0x2A) presence

The cross-game corpus walk found **588 files** across every
sampled Neversoft PS1 build that use the v1 chunk tag — including all of
Apocalypse, both Spider-Man PSX prototypes, and ~150 character files across
THPS / THPS2 / THPS2X. v2 (0x2C) accounts for the remaining 227 files. The two
tags are distributed by build era: Apocalypse is overwhelmingly v1, Spider-Man
final is mostly v2, THPS2 final mixes both.

## Resolved: animation naming (May 2026, partial)

`Spool_FindAnim` (SPOOL.cpp:1692) walks an in-memory linked list of 0x45
animation packets looking for 8-char ASCII names. Cross-referencing
`PreProcessAnimPacket` (psx_decompiled.c:59115) and inspecting real 0x45 chunks
confirm the on-disk layout now walked by `PsxAnimDumpWalker`:

```
+0x00 u32 count
For each entry:
  +0x00 char[8] name (NUL-padded)
  +0x08 u32 frameCount
  +0x0C frameCount × 8 bytes of frame data ({reserved:u32, meshIdx:u32}-pairs)
  next entry at +0x0C + frameCount*8
```

Sample names from `bits.psx` and `cost*.psx` files: `FIREBALL`, `EXPFIRE`,
`SHADOW`, `smoke`, `ribbon`, `xtri`, `webknot`, `cost99`, `costarm`,
`costbag`, `costblk`.

**However:** the 0x45 chunk is exclusive to *sprite / effect / costume*
PSX files. **Character files (carnage, hawk2, blackcat, mullen, etc.) do not
carry a 0x45 chunk at all.** Per `ProcessNewPSX` the chunk types found in a
character PSX are limited to `0x06`/`0x07`/`0x0A`/`0x2A`/`0x2C`/`"HIER"`/`"RGBs"`,
with the animation indices addressed numerically via `RunAnim(this, animIndex)`.
The text-based animation name → group index mapping the engine uses is built
at startup from per-game `*.psh` text files (`Create_LoadPSH`,
psx_decompiled.c around the `AnimGroupTable` references), which the shipped
disc does not contain.

Implication for the multitool: human-readable names like `walk`, `ollie`,
`grind` can't be recovered from a character `.psx` alone. The current
`anim_{i}` labeling stays. A future plan could parse 0x45 chunks for *sprite*
PSX exports if those formats become user-visible.

## How to re-run

```bash
dotnet build src/NeversoftMultitool/NeversoftMultitool.csproj --framework net10.0

dotnet run --project src/NeversoftMultitool --framework net10.0 -- psxanim \
  "Sample/Builds/Tony Hawk's Pro Skater 2 (2000-3-29, PSX - Prototype)/CD/hawk2.psx" \
  --anim 0 --bone 0
```

- `--anim N` — which animation slot to dump
- `--bone N` — which bone within that animation to print frame-by-frame
- `-v` — full per-frame output for every bone (not just summary)
