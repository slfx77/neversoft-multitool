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

**First step.** The base constructor `0x800590C8` sets the flags halfword `+0x46 |= 0x16` (`ori` at
`0x80059144`, store at `0x80059148`), which includes bit `0x4`. When `0x8005A440` finds `+0x46 & 0x4` (`andi` at
`0x8005A44C`), it clears the bit (`andi 0xFFFB` at `0x8005A454`, store at `0x8005A464`), sets `dt = 2`
(`0x8005A460`, `0x8005A468`) and stores `Xblanks` into `+0x7C` (`0x8005A45C`, `0x8005A470`). It skips the
subtraction and the cap of 6. So an object's first frame step is exactly its speed. Of the halfword stores to
`+0x46` in the image, no other one sets bit `0x4`. The rest OR in other bits, clear bits, write zero, or write
other structures (`0x8002FCCC` copies vector fields into `+0x3C`–`+0x50` of another object type). When the object is animated (`flags & 2`), `0x8005A440` then copies the frame
`+0x124` to `+0x14C` and `+0x14E`, the anim `+0x126` to `+0x150` and the direction `+0x13D` to `+0x13F`
(`0x8005A4B8`–`0x8005A4D0`) before the frame step runs. Spider-Man 2 does the same with `dt` at `+0x68`
(constructor `0x80062F54`, store at `0x80062FD4` in the 2001-8-15 image).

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

## Apocalypse: frame advance and sampling

Read from `SLUS_003.73` (Apocalypse, 1998-10-13) without running it. All addresses are RAM addresses. Offsets are
from the animated object.

**Result.** Apocalypse draws whole frames only. One animation frame passes per logic tick at the default speed,
and the logic ticks once per 2 vblanks. That is 30 frames per second, so its clips are stored as THPS2's: Step
keys at 30 Hz, a clip of N frames lasting N/30 s. There is no `TimeScale`.

**Frame advance: `0x80063164`.**

- The frame is 16.16 fixed point. The whole frame is one byte at `+0x18`, the fraction a u16 at `+0x12C`, the
  speed an s32 at `+0x130`. Direction `+0x129` adds or subtracts the speed (`0x80063188`, `0x80063194`).
- The speed is added as it is: no multiply, no global scale, no per-object `dt`.
- The default speed `0x10000` is set by the constructor `0x80062F64` (store at `0x80062F8C`).
- Mode `+0x128`. Mode 0 (set by `0x80063038`) stops on the target `+0x12A` and sets the finished flag `+0x12F`
  on the same call. Mode 1 (set by `0x80063118`) resets the frame to 0 when it reaches the count `+0x12E`, and
  sets it to count−1 when it goes below 0. There is no second target, hold, ping-pong or bounce mode.
- The routine reads the frame byte signed, so a clip of 128 frames or more would go wrong after frame 127. Whether
  any clip is that long is not established.

**Logic tick.** `0x8002FF90` counts its calls in `gp+0x438` and does its work only on every second call
(`andi` at `0x8002FFD8`, skip at `0x8002FFEC`). Its work includes the object-list walk `0x80063770` →
`0x8006338C` → `0x80063164` (`flags & 2`).

- The main loop `0x80030AD4` calls it twice per pass (`0x80030B68`, `0x80030B80`).
- After the flip it takes `d = Vblanks − 2 − start` (`0x80030C24`–`0x80030C30`). It calls once more if `d > 0`
  (`0x80030C74`) and again if `d ≥ 2` (`0x80030C94`), unless `0x800FF304`, `0x800FF818` or `0x800FF8F1` blocks
  it.
- So a pass of 2 to 4 vblanks makes one call per vblank, and the logic ticks once per 2 vblanks.
- A slow pass is made up with whole extra ticks, not with a larger step.

**Sampling.** Every pose comes from the whole frame `+0x18`.

- **Tag `0x2A`.** Matrices at `entry.offset + frame*parts*24` (render `0x8007F340`, `0x8007F4B4`; part builders
  `0x8007CC10`, `0x8007CD74`).
- **Tween clips.** These go through `0x8007CECC` → `0x8007CF38`. The weight is `((frame − keyStart) << 12) / span`
  from the same byte (`0x8007CF5C`), and the blend is GPL with sf=1.
- **Objects with flag `0x4`.** These use the buffer at `+0x164`, built from the same whole frame by `0x8006331C`.
- There is no tag `0x2C` branch, and no routine above reads the fraction.

**Not established.** What the catch-up gate words mean. The pace of the other caller, `0x80014920`.

## THPS1 prototype (1999-1-4): frame advance and sampling

Read from `PSX.EXE` (THPS 1999-1-4 prototype) without running it.

**Result.** The THPS2 scheme. It draws whole frames only, and one frame passes per game frame at 2 vblanks per
frame: Step keys at 30 Hz, N frames last N/30 s.

**Frame advance: `0x8003452C`.**

- The whole frame is a signed byte at `+0x18`, the fraction a u16 at `+0x142`, the speed an s32 at `+0x148`
  (default `0x10000`, constructor `0x80034304`, store at `0x8003433C`).
- The step is `speed * TimeScale >> 8`, with `TimeScale` at `0x80095B40` (`0x80034530`–`0x80034564`).
- **Mode `+0x13E`.** Mode 0 stops on the target `+0x140` and sets the finished flag `+0x145` on the same call.
  Mode 1 wraps to 0, and below 0 to count−1. The step is applied in every mode. Only 0 and 1 are ever stored.
- **`TimeScale`.** Computed by `0x8001BBC0` as THPS2's `FPS_Display`: `Total*256/6` over three game frames of
  `Xblanks` (`0x80095D8C`), with `Total` clamped at 15. It has no slow-motion divide and no frame-rate division.
- **Game logic.** `0x8001B2BC` is called twice per pass (`0x8001C1B8`, `0x8001C1D0`) and does its work on every
  second call (bit 0 of `gp+0x458`, `0x8001B310`). So the object walk `0x80034A1C` → `0x8003462C` → `0x8003452C`
  runs once per pass, before `FPS_Display` (`0x8001C1F0`).

**Sampling: `0x80011930`.** Every branch uses the whole frame.

- **Tag `0x2A`.** `entry.offset + frame*parts*24`, frame read at `0x800119DC`.
- **Tween clips.** These go through `0x8004F928` → `0x8004F990`, with the weight from the whole frame.
- **Tag `0x2C`.** The record is rebuilt only when the frame differs from `+0x13D`.
- No sampling routine reads the fraction.

**Differences from THPS2.**

- Game logic is called twice per pass with an odd/even skip.
- Mode 0 sets the finished flag on the same call.
- There is no second target and there are no modes 2 to 4.
- The frame is a byte.

**Not established.** Whether any clip has 128 or more frames. The pace of the other caller, `0x8004179C`.

## THPS1 final (1999-8-22): frame advance and sampling

Read from `SLUS_008.60` without running it.

**Result.** The THPS2 scheme with the fields moved. It draws whole frames only, and one frame passes per game
frame at 2 vblanks per frame: Step keys at 30 Hz, N frames last N/30 s.

**Frame advance: `0x80043F70`.**

- The whole frame is an s16 at `+0x144`, the fraction a u16 at `+0x14C`, the speed an s32 at `+0x150` (default
  `0x10000`, constructor `0x80043D04`, store at `0x80043D3C`).
- The step is `speed * TimeScale >> 8`, with `TimeScale` at `0x800D1774` (`0x80043FF8`–`0x8004402C`).
- **Mode 0.** THPS2's top block is kept: the second-target swap and the finished flag `+0x14F`, set one call after
  the frame reaches the target (`0x80043FDC`–`0x80043FF4`).
- **Mode 1.** Wraps to 0, and below 0 to count−1.
- There are no modes 2 to 4. Only 0 and 1 are ever stored to `+0x148`.
- **`TimeScale`.** Computed by `0x80025440`, which has the same shape as THPS2's `FPS_Display`: `Total*256/6`
  over three game frames of `Xblanks` (`0x800D1A24`), `Total` clamped at 15, divided by 4 when the slow-motion
  word `0x800D1720` is set. The value 128 stored at graphics init (`0x8006B1AC`) is overwritten every pass.
- **Game logic.** `0x80024868` is called twice per pass (`0x80026AD4`, `0x80026AEC`) and does its work on every
  second call (bit 0 of `gp+0x668`). So `0x800444BC` → `0x800440EC` → `0x80043F70` runs once per pass, before
  `FPS_Display` (`0x80026B0C`).

**Sampling: `0x80013CD4`.** It has the same shape as THPS2's `0x80023ED0`, and every branch uses the whole frame
`+0x144`.

- **Tag `0x2A`.** Frame read at `0x80013D80`.
- **Tween clips.** These go through `0x80081448` → `0x800814B0`, with frame read at `0x800814C4` and GPL sf=1 at
  `0x80081678`.
- **Tag `0x2C`.** The record is rebuilt only when the frame differs from `+0x143`.
- No sampling routine reads the fraction.

**Differences from THPS2.**

- Game logic is called twice per pass with an odd/even skip.
- There are no modes 2 to 4.

**Not established.** The pace of the direct front-end callers `0x800507E4`, `0x80056754` and `0x80059794`.
Some of them step the same object twice per call (`0x800570E8` and `0x800570F4`).

## Spider-Man 2 (2001-8-15, 2001-8-13, 2001-9-28): frame advance and sampling

Read from `SLES_036.23` (2001-8-15), and compared instruction by instruction with `SLUS_013.78` of 2001-8-13 and
2001-9-28. The addresses are the 2001-8-15 image's unless noted.

**Result.**

- **2001-8-13 and 2001-9-28.** Whole frames at 30 Hz, exactly as Spider-Man final.
- **2001-8-15.** Whole frames, but not at 30 Hz. At 2 vblanks per game frame it advances about 1.44 frames per
  game frame.

**Frame advance: `0x800641A4`** (2001-8-13 `0x800641D8`, 2001-9-28 `0x800641C8`). This is Spider-Man final's
`0x8005A2DC` with the fields moved by −0x18.

- **Fields.** Frame s16 `+0x10C`, fraction `+0x12A`, speed `+0x130` (default `0x10000`, constructor
  `0x80063540`), mode `+0x124`, direction `+0x125`, finished `+0x126`, target `+0x128`, count `+0x12C`, `dt`
  `+0x68`.
- **Step.** The step is `speed*dt/2` when `dt > 2`, and `speed` otherwise.
- **`dt`.** The time step `0x80064350` takes it from `Xblanks`, capped at 6. It is set to 2 on the first step,
  through flag `0x4` of `+0x46`.
- **Mode 0.** Stops on the target and sets the finished flag on the same call.
- **Mode 1.** Keeps the overshoot (`frame − count`).
- **New in all three builds.** In mode 1, when bit `0x10` of the word `+0x110` is set, the whole frame is put
  back to its value before the step (`0x80064294`–`0x800642A0`, `0x800642D4`). The clip then holds its frame.
- **Identity between the three builds.**
  - The 2001-8-13 and 2001-9-28 frame steps are identical byte for byte (66 words).
  - The time step, the per-object step `0x800643EC`, the list walker `0x8006445C`, the logic routine
    `0x80031504` and the main loop `0x80031D1C` are the same instruction for instruction in all three images,
    apart from addresses and offsets.
  - The logic runs once per pass, with no odd/even skip.

**2001-8-15 changes.**

- **Step.** The frame step first multiplies the speed by 6/5 (`0x800641A4`–`0x800641DC`; Ghidra:
  `(speed * 6) / 5`).
- **Counters.** The vblank callback `0x800690D8` advances both Vblanks and Xblanks through accumulators by 307/256
  per vblank (`0x800690E0`, `0x80069134`). The 2001-8-13 accumulators add 256, and 2001-9-28 adds 1 directly.
- **Result per game frame.** Each 2-vblank game frame then gives `dt` = 2 (about 60%) or 3 (about 40%). The step is
  1.2 or 1.8 frames, about 1.44 on average.
  - As stored, the image drives NTSC timing (`GetVideoMode` returns 0), which is about 43 animation frames/s.
  - At 50 Hz it would be about 36 frames/s.
  - Either change alone would give 30 frames/s at 25 game frames/s.

**Sampling: `0x8001053C`.** The same instructions in all three images. It reads the whole frame only:

- **Tag `0x2A`.** `0x800105E4`.
- **Tween clips.** `0x80080B74` → `0x80080BDC`, frame read at `0x80080BF0`, GPL sf=1 at `0x80080DA4`. The tween
  has the same instructions as Spider-Man final's `0x80074310`.
- **Tag `0x2C`.** Rebuilt only when the frame differs from `+0x120`.
- Nothing but the frame step reads the fraction `+0x12A`.

**Not established.**

- Whether the 2001-8-15 disc's clips are the same data as the NTSC discs'.
- Whether retail `SLES_036.23` matches this dump.
- What sets `+0x110` bit `0x10`.
- The rate of the other frame-step caller, `0x80068B6C`.

### Spider-Man 2 2001-8-15 (`SLES_036.23`): frame rate on this image

Read without running it, with Ghidra's PS-X loader (December 8, 2026).

**Result.** This image plays animation at about **43.1 frames per second**. That is exactly 12071675/16777216
animation frames per vblank (921/1280 before integer truncation) at 2 vblanks per game frame, on its NTSC-timed
display. If it ran at 50 Hz, it would be about 36.0 frames per second. Its clips are the same bytes as on the NTSC
discs, so the extra speed comes from the code, not the data. The NTSC builds play the same clips at 30 Hz.

- **Display.** The game asks for PAL, with `SetVideoMode(1)` at `0x80077778`. But `GetVideoMode` `0x80096FD0`
  always returns 0, so `PutDispEnv` `0x8008E98C` never sets the GP1(08h) PAL bit (`ori 0x8` at `0x8008EAA0` is
  skipped).
  - The vertical-start offsets 19/16 are 0/0 here (`0x8008EC00`/`0x8008EC04`).
  - In 2001-9-28 the getter reads the stored mode word, and the offsets are 19/16.
  - The display therefore runs on NTSC timing. The vblank interrupt follows it, which is hardware behaviour.
  - Whether retail `SLES_036.23` has these bytes is not established.
- **Two compensations, both active.** Both are on the one path that sets `dt`, so the compensation is applied
  twice.
  - The vblank callback `0x800690D8` is the only one installed (`0x800777BC`). It adds 307/256 to `Xblanks`
    (`0x80069134`).
  - The time step `0x80064350` reads that counter for `dt`.
  - The frame step `0x800641A4` then multiplies the speed by 6/5 unconditionally, before its `dt` test.
  - At 2 vblanks per frame, `dt` is 3 on 51 of 128 frames. The step is 1.2 or 1.8 frames, about 1.44 on average.
- **Data.** All 81 `.psx` files on the 2001-8-15 disc that carry an animation chunk are byte-identical to
  2001-9-28's, including `mj.psx` and `spidey.psx`. The 20 files that differ are level files with no animation
  chunk.
  - Not established: whether the game reads `CD.WAD`, which differs in size between the discs, rather than the
    loose files.

NMT stores this image's clips as whole frames at that rate, on the same nominal 60 vblanks a second as every
other build's 30 Hz: 60 x 12071675/16777216, about 43.17 frames a second (`PsxClipFrames.PalClockFramesPerSecond`).

## Flat supers: characters without HIER (Apocalypse, THPS1 1999-1-4 prototype)

Read from `SLUS_003.73` (Apocalypse, 1998-10-13) and `PSX.EXE` (THPS 1999-1-4 prototype) without running
them (December 8, 2026). All addresses are RAM addresses. Offsets are from the drawn object unless a
record is named. The two images are byte-identical to `apocalypse_final.exe` and `thps1_proto.exe` in
the THPS2 prototype decompilation.

**Result.** The game draws every part of a character file that has an animation chunk (0x2A or 0x2C)
and no HIER chunk on its own: part *i* is file model *i* drawn with pose record *i* of the current
frame, as

    v_model = P_i · v + T_i        world = R_obj · v_model + objPos

`v` is the stored vertex, `P_i` the record's 3×3 (s16, 4096 = 1.0, element [r][c] at s16 index
`3r + c`, applied to column vectors and used as stored), `T_i` the s16 triple at record `+0x12`. There
is no parent chain, no bind vector and no use of the file's object table. In the THPS1 prototype `v`
and `T_i` are both stored ×16 and both shifted right by 4 before the transform; in Apocalypse neither
is.

**Apocalypse draw: `0x8007F340`.** Called from the item walk `0x8007EBDC` (at `0x8007EE78`) for items
with flags `& 2`.

- `0x8007F3A0`–`0x8007F444` build one matrix for the whole character at `sp+0x48`: rotation
  `R_view · R_obj` (`0x800854F4` on the 3×3 at `+0x144`) and translation `R_view · (objPos − camPos)`,
  with `objPos = +4/+8/+0xC >> 12`.
- The pose pointer (`0x8007F458`–`0x8007F4E0`) is the update buffer `*(+0x164)` when flags `& 4`, the
  lerp buffer `0x800ED760` (`0x8007CECC`) when the clip has a tween value, and otherwise
  `pAnimFile + entry.offset + frame·numParts·24`, with the frame byte `+0x18`, the clip byte `+0x1A`
  and `numParts = ppModels[−1]` (`0x8007F438`).
- The part loop takes `ppModels[i]` (`0x8007F680`), calls `0x80084578` (`0x8007F684`) and moves the
  pose pointer on by 24 bytes.

**Per-part setup: `0x80084578`.** It loads the character matrix, then the three columns of `P_i` as
V0–V2 and multiplies: rotation `R_view · R_obj · P_i` (RTV0–2, stored back at
`0x80084750`–`0x80084760`) and light `L · P_i` (LLV0–2). It loads `T_i` (`lh 0x12/0x14/0x16` at
`0x80084718`) and runs RT (MVMVA sf=1, cv=TR): translation `R_view · R_obj · T_i + t`. The vertex loop
`0x80080EF4` feeds each stored vertex to RTPS unchanged.

`0x8008445C` (`base · (P · V0 + T)` with a vector from the record table at region `+0x1C`) is not part
of drawing. It is reached only through `0x8007CC10` (58 call sites) and `0x8007CD74` (2), which return
part positions to game code.

**THPS1 prototype draw: `0x80052450`.** Called from `0x80051C10` (at `0x80051E84`). It has the same
shape: object matrix `+0x15C` (column 0 negated during the draw when `+0x134 & 2`), the sampler
`0x80011930` or the buffer `*(+0x17C)` when flags `& 4`, and `numParts` = u16 at region `+0x2C`. The
per-part setup is `0x800581AC`, the THPS2 `M3dAsm_SetSuperTransforms` (289 of 292 words identical); it
shifts `T_i` right by 4. The vertex loop `0x800543D4` is the THPS2
`M3dAsm_TransformAndOutcodeSuperVertices` word for word; it shifts each coordinate right by 4. When the
object origin is nearer than 1000 in view z, `0x80057FAC` and `0x80054608` keep both ×16 and shift the
results instead.

For 0x2C clips the sampler decompresses the clip once (`0x800114F8`) and then fills each part's record
on its own: channels 3–5 into `+0x12`, and the 3×3 from channels 0–2 by `0x8005939C`, the THPS2
`M3dMaths_RotMatrixYXZ` (only its sine table differs). With the table at `0x8008E800` holding
`{sin, cos}` pairs it gives `Ry · Rx · Rz` for column vectors, which is NMT's YXZ composition.

**Stitches.** Both loaders rewrite a vertex with pad `& 2` to `vx = vy << 3, vy = 0` (Apocalypse
`0x8007D9C4`–`0x8007D9EC`, THPS1 `0x8005076C`–`0x8005077C`). While the parts are drawn in order, each
pad `& 1` vertex stores its projected result one 8-byte slot further down a buffer that starts at
`base + 0x1F38` (Apocalypse, `0x800FFB18`) or `base + 0xC78` (THPS1, `0x800963B4`), and a pad `& 2`
vertex copies the slot `vx` bytes below the start. The disc value `vy` is therefore the number of the
source among all pad `& 1` vertices counted part by part. The THPS1 loader also copies the pad bits and
`vx` to per-vertex normals (`0x800507C4`–`0x8005085C`), so a stitched corner takes its source's lit
colour; Apocalypse's normal lighting `0x80081794` does not look at the pad bits.

**Tweened 0x2A clips.** `0x8007CF38` lerps all twelve shorts of each record (GPL, sf=1), and the result
is drawn as it is. An in-between `P` is not a rotation: in `bruce.psx` its shortest column reaches
0.826 (clip 2, frame 11, part 1), so the game draws that part up to 17% smaller across two axes.

**Rest.** No part matrix comes from anywhere but a clip record or the update buffer built from one.
The object table's positions, which NMT uses as the bind, are never drawn.

**Light.** Apocalypse has no light per object. A super with flags `& 0x80` is lit by the global light
matrix `0x800EE6F0` times `R_obj` (`0x8007F52C`), then `P_i` per part, with the colour matrix
`0x800EE710`, far colour `0x800FFA8C` and back colour `0x800FFA94`. Game code writes them: `0x8007C978`
(three directions, as rows) and `0x8007C9E4` (three colours, as columns) from `0x80042274`, and the
object routine `0x8005CF0C`, which also sets the back colour to 64. The THPS1 prototype lights a super
from the rig its `+0x3C` points to, set to `0x8008AC5C` by the item constructor `0x80033B50`: light
rows (0, 1, 0), (0, −1, 0), (0, 0, 1); colour rows (1, 0.5625, 0.5), (0.5, 0.8125, 0.5),
(0.125, 1, 0.5); back colour 0.125.

**Checked on data.** Stitch edges (face edges whose corners different parts draw) keep their length
under this rule: `bruce.psx` clip 0 frame 0 has a mean change of 3.9 units from the object-table
layout, and its upper arms reach 25.3 and 30.3 units against 22.0. Reading `P` transposed tears them
(mean 19.9, edges of 90.5 units), and so does taking pose record `obj[i].meshIndex` for model *i*
(mean 15.2). `hawk.psx` (0x2C) and `rasta_fe.psx` (0x2A) give the same picture.

**Not established.**

- Which clip and frame a character shows before game code starts one. The Apocalypse super
  constructor `0x80062F64` does not write `+0x18` or `+0x1A`.
- Which light values Apocalypse holds while a given character is drawn, and which characters are
  created with flags `0x80`.
- Which normal an Apocalypse polygon reads its lit colour by at a stitched corner (`0x800817FC` was
  not read for this).

NMT draws these characters natively (December 8, 2026): the character routes no longer require HIER, every
flat super takes the character assembly with positional part order, and a still picture shows the first
frame of the first clip, since the game has no rest layout. Which clip the game shows first is not read.
Not drawn as the game draws it yet: the shrink on in-between frames of tweened 0x2A clips (down to 0.826 of a
part's length in bruce clip 2), which needs matrix keys the model document does not have.


## Confirmed: which light rig draws each character (PS1)

Read from the executables and every `CD/*.bin` overlay on December 8, 2026. Light values are
listed in memory order, which is what `PsxEngineLight` takes: light-matrix rows (one per light),
colour-matrix rows (one per channel R, G, B; one column per light) and the back colour; 4096 is
1.0. Overlays are linked at address 0, so a store of an overlay table forms a small address and
a store of an executable table forms a full one. A scan of the executable alone misses both.

### Spider-Man (2000-9-1 final, SLUS_008.75)

The light field is item `+0x38`. The item renderer `0x80076480` loads it at `0x80076B50`,
`0x80076C7C` (light matrix) and `0x80076CAC` (colour matrix `+0x14`, back colour `+0x28`).
Item flags `0x80` light every face; `0x80 | 0x400` (`0x480`) also makes every face use its
corner normals (face mask `0xFFFF000C`, `0x80076664`); `0x80` alone uses the face normal (mask
`0xFFF70004`). Without `0x80` only faces with bit `0x4` are lit.

Every store of a light table into `+0x38`, executable and overlays together:

| Rig | Address | Stored by | Light rows | Colour rows | Back |
|---|---|---|---|---|---|
| Default item light | EXE `0x800A6214` | CItem ctor `0x80058D90` | (0,4096,0) (0,-4096,0) (0,0,4096) | (4096,2304,2048) (2048,3328,2048) (512,4096,2048) | 512 |
| Player | EXE `0x80098F1C` | player ctor `0x80048214` | (-2430,-2228,-2430) (2509,-2896,1447) (-648,-3711,-1607) | (3200,1040,2048) (2720,1600,1920) (2400,2560,2048) | 1800,1800,1440 |
| Boss | EXE `0x80098E00` and overlay copies | jonah, carnage, docock, lizard, mj, scorpion, spclone, submarin, superock, torch, venom | as player | as player | 1200,1200,960 |
| Mysterio | mysterio.bin `0x6FDC` | `0x3820`, `0x3930` | as player | as player | 1800,1800,1440 |
| Rhino | EXE `0x80098E40` | rhino.bin `0x15C`, `0x1F4` | as player | (4800,1560,3072) (4080,2400,2880) (3600,3840,3072) | 1800,1800,1440 |
| Black Cat | blackcat.bin `0x18D4` | `0x158`, `0x220` | (-2047,-2896,-2047) (0,0,4096) (0,0,-4096) | (1520,2000,1840) (1440,1920,1760) (1440,1920,1760) | 1760,1600,1600 |

The boss rig is one 52-byte value, byte-identical at EXE `0x80098E00`, carnage.bin `0x6CD4`,
docock.bin `0x54AC`, lizard.bin `0x380`, mj.bin `0x3A0`, scorpion.bin `0x8BFC`, spclone.bin
`0x1748`, submarin.bin `0x35C`, superock.bin `0x556C`, torch.bin `0x18D8` and venom.bin `0x9114`.

**Owners.** Each boss overlay constructor calls the base `0x80039E6C`
(→ `0x80059680` → `0x800590C8` → CItem `0x80058D60`, which stores the default light), loads its
model with `InitItem` `0x8005904C`, stores its rig into `+0x38`, its type into `+0x34` and sets
flags `0x480`: blackcat/bc2 (319), carnage (314), docock (308), jameson/jjjj (316, jonah.bin),
lizard (326), mj (303), mysterio (311), rhino (307), scorpion (310), mariner (submarin.bin),
superock (309), torch (328), venom/venom2 (313), and the Spider-Man clone (spclone.bin, 327).
The player `0x80047DF8` takes the player rig, flags `0x480`, model `spidey`, type 50.
The crowd overlays never store a light or flag `0x80`, so their figures keep the default light
and only bit-`0x4` faces are lit: thug.bin (thug, henchman, henchngt), cop.bin (police, swat),
hostage.bin (hostage, hostagef), chopper.bin, lizman.bin (lizman, lizman2), simby.bin
(symbi_02, sym_dark, sym_gen, sym_base, fire), turret.bin, and mysterio.bin's softeyes and
softspot. brock, captain, daredevl, jjviewer, mjviewer, mystview, ock_suit, parker and punisher
are made only by the character viewer; control only by the front end (shell `0x196C0`, flags
`0x482`).

**The player rig changes at run time.** `0x80048808` moves a brightness `b` (player `+0x574`)
toward a target and rewrites the table's colour matrix and back colour as the stored values
times `b/256` (`0x80048880`–`0x800489C4`); directions never change. The target is 256, or 160
while the player stands on a face whose `+0xE` has bit `0x80` (`0x80036554`, `0x80037088`).
The stored bytes are the `b = 256` state.

**Character viewer** (shell.bin `0x5300`–`0x5820`). The face walk gives the item shell
`0x19834` and flags `0x480` when some face has bit `0x4`. A switch on the type then stores a
light whatever the faces: 50 → `0x198D0`, 700 → `0x19A3C`, 319 → `0x19904`, 701 → `0x199D4`,
303 and 719 → `0x19AD8`, 704 → `0x1989C`, 703 → `0x19868`, 307 → `0x1996C`, 314 → `0x199A0`,
310 → `0x19BF4` (the boss rig), 308 → `0x19B0C`, 309 → `0x19A08`. Every other type keeps
`0x19834`. A figure without a bit-`0x4` face never gets flag `0x80`, so it is drawn unlit.

### Tony Hawk's Pro Skater (1999-8-22 final, 1999-1-4 prototype)

The light field is `+0x3C`. In the final, the skater constructor `0x80041E5C` ends by storing
`0x800A8118` (`0x80042370`): light rows (0,4096,0) (0,-4096,0) (0,0,4096), colour rows
(640,2944,320) ×3, back 2176. The colours match THPS2's `Skater_DefaultLight`, but light 3
points +Z, not (-3857,0,1380). Both in-game creators (`0x80025A88`, `0x80025CD0`) keep it. The
credits skater (`0x800506D0`) gets `0x800BE3F8`, THPS2's `Skater_CreditLight` byte for byte.
The other front-end skaters (`0x8005622C`, `0x8005933C`) get `0x800BE444`: rows as above,
colour rows (0,2944,0) ×3, back 3136. In the prototype the skater constructor `0x80032E14`
replaces the item light `0x8008AC5C` with `0x8006F8FC` (`0x800331EC`), which has the same values
as `0x800BE444`. Every prototype skater, in game and front end, uses it. The taxi keeps the
item light. No code writes into any of these tables.

### Apocalypse (1998-10-13, SLUS_003.73)

There is no light per item. The item walk calls the item's virtual at vtable `+0x2C` when
flags `& 0x80` (`0x8007EE28`–`0x8007EE48`), right before the draw. The draw loads the global
light and runs NCCS only for such items (`0x8007F4EC`, `0x8007F6D4`). The base slot is empty
(`0x8006399C`). Flag `0x80` is set only for Bruce (`0x8005C654`, method `0x8005CF0C`) and The
Beast (`0x80040A30`, method `0x80042038`), so every other super is drawn unlit. Neither method
writes constants:

- **Bruce:** light 1 points up with grey `min(item +0x23, 64)·16`, or comes from a light-source
  object (its colour ·16, horizontal direction). Light 2 points down with the item RGB `+0x20`
  ·16, normalised by `+0x23`. Light 3 lies along the camera yaw (table `0x8010863C`) with light
  2's colour. The back colour is 64.
- **The Beast:** up (2048,2048,2048). Down is a random orange, R `Rnd(256)·16`, G
  `Rnd(R/32)·16`, re-drawn on every call. Light 3 comes from an attached object or is
  (2560,1024,0). The back colour is 64.

### Spider-Man 2: Enter Electro (2001-8-15 PAL, 2001-9-28 Rev1)

The code is not the Spider-Man final's:

- **Player.** The player copies `0x800A0638` (Rev1 `0x800A043C`) to a working table and points
  `+0x38` at it (`0x8004FCAC`). Light 3 is zero there. Brightness scales it as in Spider-Man.
  Script opcode 231 replaces its light 1 and light 2 colours and its back colour.
- **Characters.** The common base constructor `0x800405A0` gives each character a private copy
  of a shared rig (`0x800A59D4`, filled from `0x800A016C`). Script opcode 232 can rewrite the
  shared rig. thug.bin, xmen.bin and sentry.bin then copy per-model tables into the private
  copy; sandman2, selectro, specweb, terminal and the EXE (`0x80012EF0`) animate it.
- **Character viewer.** The viewer copies the record of `charlite.dat` that bears the model's
  name (exact, case-insensitive match) into the item's light (shell `0x10C`, called at
  `0x37D0`). A figure without a record gets the default light values.

### Not established

- Spider-Man: the owner of symbiote.psx (no code names it).
- Apocalypse: the item RGB Bruce carries, the light-source objects of each level, and how a
  non-`0x80` super's bit-`0x4` faces are drawn.
- Spider-Man 2: the values of script opcodes 231 and 232 in each level, and the animated
  overlay rigs over time.

## Confirmed: Spider-Man final, which regions run colour pulses and texture wibbles

Read from `SLUS_008.75` (Spider-Man, 2000-9-1, NTSC) and its CD overlays without
running them (December 8, 2026). Addresses are RAM addresses in the executable and
file offsets in an overlay, since overlays are linked at 0. The pulse routine is
`0x8007ABDC` and the wibble routine is `0x8007A764`. Both are the THPS2 routines
with gate 6 and the 16-step tile-wrap cap, on the `+1` per vblank clock (variant
`GateSix`). This section says only which regions they are given, and when.

**Every call.** No routine is called through a pointer: neither address occurs as
a data word or a `lui` pair, and these are all the `jal` sites in the executable
and the 30 overlays.

- **Render setup** `0x80075D0C`:
  - pulses Env0, Env1, the object region and the items region
    (`0x80076228`–`0x80076258`);
  - wibbles the object region (`0x80076268`);
  - never wibbles the items region.
- **M3d_Render** (`0x80076480`) wibbles Env0 and Env1 while it draws EnviroList
  (`0x80076568`, `0x80076578`).
- **Frame routine** `0x8002BD5C`. It runs once per in-level main-loop pass, after
  game logic. Right after the render setup and before anything is drawn, it
  handles four named regions (`0x8002BE14`–`0x8002BEEC`):
  - wibbles `expgrnd` while the counter `0x800B4E24` is non-zero;
  - if a ring object exists (`0x800B4E44`): wibbles and pulses `firering` when the
    ring's `+0x108` is set, and otherwise wibbles `ring`;
  - wibbles and pulses `fire` while `0x800B4F1C` is non-zero;
  - wibbles and pulses `firedome` while `0x800B4E5C` is non-zero.
- **torch.bin** `+0x350` wibbles the Human Torch's own region (`torch.psx`) on
  every update.
- **shell.bin** `+0xC124`–`+0xC184` is the front-end character viewer. It wibbles
  its viewer object's region, and wibbles and pulses a `fire` region it loads for
  object type 324.

**Where the named regions come from.** The region loader `0x80069A60` is the
counterpart of `Spool_PSX`; the level script's `0x7E` and `0x80` commands call it.
After a load it compares the name, ignoring case (`0x8005F1D4`), and keeps the slot
for four names:

| Name | Region kept in | Store at |
| --- | --- | --- |
| `expgrnd` | `0x800B4E28` | `0x80069C04` |
| `fire` | `0x800B4F20` | `0x80069C2C` |
| `firedome` | `0x800B4E60` | `0x80069C4C` |
| `firering` | `0x800B4E64` | `0x80069C68` |

Clearing the slot (`0x800695D0`) puts each back to -1. `ring` and `items` are
loaded once at boot into protected slots: `items` into the items byte `0x800B53CC`
(stored at `0x8006C2C0`) and `ring` into `0x800B4E40` (stored at `0x8006C2E0`).
`webdome2` and `webdome3` are loaded at boot as well, but have no tag-6 or tag-7
data.

**Each condition is the life of the object that draws the file.**

- **ring and firering.** The ring object `0x80020BE0` replaces any earlier ring and
  records itself in `0x800B4E44`. It stores its type at `+0x108` and draws `ring`
  for type 0 and `firering` otherwise. Its destructor clears `0x800B4E44`
  (`0x80020F2C`).
- **firedome.** The web dome `0x8002677C` draws `firedome` model 1 when its fire flag
  `+0x100` is set, and counts itself in `0x800B4E5C`. Its debris (models 0, 2 and 3,
  `0x800265E8`) are its children, and its destructor destroys them before it
  uncounts itself.
- **fire.** It is counted by the Symbiote overlay's `fire` object: `simby.bin`
  constructor `+0xE5C` and destructor `+0xF04`.
- **expgrnd.** It is counted by the explosion object `0x8001DA78`, which `thug.bin`
  creates. That object spawns the `expgrnd` model 0 and model 1 pieces and deletes
  itself once its model-0 piece is gone (`0x8001DBEC`).

So `ring`, `firering`, `firedome` and `expgrnd` model 0 are on screen only while
the routine runs on their region each frame. Other `expgrnd` pieces come from
`0x8001D680`, `turret.bin` and a script command at `0x8003CFAC`, and they do not
keep the wibble running. Only the script command can place model 2, and whether a
level does so was not read.

**Never run.** `expscorp` (loaded only by `l7a5_t.trg`) is in no global and is
never the environment, object or items region, so neither routine ever runs on it.
The items region is pulsed every frame but never wibbled. Its one wibble item has
zero velocities and zero amplitudes, so the wibble would change nothing anyway.

**What a never-run file shows.** `ParsePSX` (`0x80074E84`–`0x80074F58`) keeps the
file's own UV halfwords (`+0x14`–`+0x1A`) texture-local on animated-texture faces
(bit 5, texture window from the texture). In all six files every wibbled face has
that bit, and its own UVs equal the wibble record's base texels: ring 54/54,
firering 54/54, firedome 60/60, expscorp 18/18, expgrnd 72/72, items 24/24. The
stored colour table is different: its words at pulsed indices are not the pulses'
serialized states (firering index 1 is stored as `(168,63,0)`, while key 0 is
`(110,10,0)`). No never-run file in this build has pulse data, though.

**What NMT draws.**

| File | Wibble | Pulse |
| --- | --- | --- |
| `ring.psx` | animated with the build clock | none in the file |
| `firering.psx` | animated with the build clock | animated with the build clock |
| `firedome.psx` | animated with the build clock | animated with the build clock |
| `expgrnd.psx` | animated with the build clock | none in the file |
| `expscorp.psx` | stored UVs (= base texels), still | none in the file |
| `items.psx` | stored UVs (= base texels), still | animated with the build clock |

**How NMT uses it (December 8, 2026).** `PsxSurfaceEffectRegionReader` reads the named regions and whether every
call to the two routines was resolved (`PsxSurfaceEffectProfile.NamedRegions`, `EveryCallRead`) from the build's own
code; `PsxSurfaceEffectRegions` then gives each file and effect kind Runs, NeverRuns or NotRead. A never-run wibble
draws still at the parsed coordinates, which equal the stored ones on every wibbled face of the six files; a
never-run pulse stays refused until the parse keeps the stored colour words. Builds where a call is unread keep their
earlier verdicts.

## Confirmed: stitched references and sprite corners on statics (Apocalypse, THPS1, THPS2, Spider-Man, Spider-Man 2)

Read without running them (December 8, 2026), using Ghidra's PS-X loader and the raw code words, from:

- `SLUS_003.73` (Apocalypse, 1998-10-13);
- `SLUS_008.60` (THPS 1999-8-22);
- `SLUS_008.75` (Spider-Man 2000-9-1);
- `SLUS_010.66` (THPS2 2000-9-19);
- `SLES_036.23` (Spider-Man 2 2001-8-15).

Each is byte-identical to its copy in the THPS2 prototype decompilation's `original/crossgame`. All addresses are RAM
addresses. Data: every loose `.psx` file at most three folders deep under each build (762 files). `CD.WAD` was not
read.

### Stitched references outside supers

**Result.** The draw path decides how a stitched reference is resolved. The file does not.

- An item draws a reference as a plain position. The position is the one the loader writes: `(vy << 3, 0, vz)` of the
  disc vertex, in the item's own model space.
- A super resolves it through the stitch buffer, as described under "Flat supers".
- Of the five builds, only Apocalypse `tube_obj.psx` has references without an animation chunk.

**Loader.** Every region's meshes are rewritten with no super test: a vertex with pad `& 2` gets `vx = vy << 3`,
`vy = 0`.

- Apocalypse: `0x8007D9C4`–`0x8007D9EC`.
- THPS2 prototype `M3dInit_ParsePSX`: see `psx_model_load_format.md` §5.1.
- The Apocalypse item-table pass (`0x8007DBB8`–`0x8007DC3C`) adds only item flag 0x20. No item becomes a super at load.

**Item path (flag 2 clear).** In every executable, the vertex loops an item reaches test no pad bit but 0x10.

- Apocalypse: the walk is `0x8007EBDC`. It skips items with flags `& 0x8001` (`0x8007ECA4`) and sends flags `& 2` to
  the super draw (`0x8007EE60`).
  - An unrotated item without flag 0x200 goes to BlockVertices `0x800809B0`, through `0x8007FC60`
    (`0x8007F0A4`–`0x8007F0DC`).
  - Any other item goes to `0x80080D84`, through `0x8007F904`.
- In the four Neversoft v4 executables, the test `srl 16; andi 2` occurs only in:
  - the four super vertex loops: Spider-Man `0x8007B864`, `0x8007BA68`, `0x8007BC6C`, `0x8007BD6C`; THPS2
    `0x80095300`–`0x80095808`; Spider-Man 2 `0x8008818C`–`0x80088694`; THPS1 `0x80085F64`–`0x8008646C`;
  - the normal-lighting routine (the THPS2-prototype `M3dAsm_GetDynamicLighting` form: Spider-Man `0x8007BFCC`, THPS2
    `0x80095A68`, Spider-Man 2 `0x800888F4`, THPS1 `0x80086A4C`);
  - collision code, which tests face words.

**Super path (flag 2).**

- The Apocalypse super draw `0x8007F340` sets the stitch write pointer (`gp+0xC5C` = `0x800FFB18`) to projected base +
  `0x1F38`. It does this once, before the part loop (`0x8007F60C`/`0x8007F620`).
- The part vertex loop `0x80080EF4` publishes each pad `& 1` result one slot down (`0x80081044`–`0x80081064`) and saves
  the pointer back (`0x80081080`).
- A pad `& 2` vertex (`0x80080F90`) copies the slot `vx` bytes below the start (`0x800810B8`).
- The reference therefore takes the screen position of the k-th source, counted over that super's parts in part order.
  The counter is reset per super.

**Lit items.** The Neversoft lighting routine also resolves pad `& 2` normals: it takes the colour from stitch colour
slot k. For an item, though, its source writes start from the global `FreeStitchVertex`, which the item path never
resets. Not established: what a lit static item with references shows. No file in these builds has one.

**`tube_obj.psx`.** The file has 85 objects and 85 meshes. Every object has flag 0 and angles 0.

- Meshes 14–25, which objects 14–25 place, form one figure about 185 units tall.
  - Objects 22 and 23 cross-place: object 22 draws mesh 23 and object 23 draws mesh 22.
  - The figure has 36 sources and 37 references. Each reference is `(0, k, 0, 2)` on disc and names a source in
    another mesh.
  - k counts pad `& 1` vertices over the file's meshes in mesh order.
- As items, the references are drawn at `(8k, 0, 0)`. The 139 edges that touch them average 134 units, up to 299.
- Read as stitches at their sources' positions, the same edges average 40, up to 76.
- Not established: whether the game draws these meshes. It might draw them as placed items, as items spawned by
  `tube_t.trg` (which names `tube_obj`), or as a super. Streamed level sections, not object banks, are what
  `0x8006F500`/`0x8006EBF4` link into the environment list.

**How NMT draws `tube_obj.psx` (December 8, 2026).** As a super until the game's own path for it is read (the owner's
call): part i as model i, and each reference at the transformed position of the k-th source over the parts in part
order, so the figure stays joined. `PsxMeshSemantics.IsUnreadStitchedFigure` names the case; the next step is to read
the trigger code that spawns it, and switch if the game draws it otherwise.

### Sprite corners

**Result.** The five builds hold 2440 sprite meshes. Every one has the arrangement NMT reads:

- four type-0 positions, then four type-0x10 corners, and one quad face (4, 5, 6, 7);
- corner anchor>mate sets {0>2, 1>2, 2>0, 3>0} (2433 meshes) or {0>3, 1>3, 2>1, 3>1} (7);
- every placing object unrotated, with item flag 0x200 clear.

All five executables expand the corners with the same handler, `R11 = 10485`. They differ only in the row-0 stretch
`s` of the camera view. With `c = R11 / (4096·s)`, the corner rule of `PsxSpriteCornerProjection` applies unchanged:

| Build | Handler (R11 word) | View build | s | c |
|---|---|---|---|---|
| Spider-Man 2000-9-1 | `0x8007C090` (`0x8007C098`) | `0x800761A4`, 512×240 | 6553/4096 | 1.600031 |
| THPS2 2000-9-19 | `0x80095B2C` (`0x80095B34`) | `0x800915E8`, `0x80091AD8`, 512×240 | 6553/4096 | 1.600031 |
| Spider-Man 2 2001-8-15 (PAL) | `0x800889B8` (`0x800889C0`) | `0x80082A74`, 512×256 | 6144/4096 | 1.706543 |
| THPS 1999-8-22 | `0x80086B10` (`0x80086B18`) | `0x80083610`, 512×240 in levels | 6553/4096 | 1.600031 |
| Apocalypse 1998-10-13 | `0x80080B9C` (`0x80080BA4`) | `0x8007EA60`, row 0 × 8/5 | 8/5 | 1.599884 |

**THPS 1999-8-22.** `SetResolution` `0x800820E4` has three callers.

- `0x8004944C`, in the game display setup `0x800491E8`: 512×240.
- `0x80082060`, in `0x80082054`: 512×240.
- `0x8006B180`, in the front-end setup `0x8006B01C`: 640×480. `a0 = 640` is loaded at `0x8006B15C`, nine words
  earlier.

Levels are drawn in 512×240:

- The front-end loop `0x8005BB70` reaches the level runner `0x80026E98` through `0x8006B434`.
- The runner's first display call is `0x80071F3C` (at `0x80026F04`), which calls `0x800491E8` and `0x80082054`.
- 640×480 is set again only after the level ends.

The item path tests the angles and flag 0x200 at `0x8008430C`–`0x80084338` before BlockVertices `0x80086D2C`.

**Apocalypse 1998-10-13.** There is no `SetResolution`; the game display is 512×240 (`0x80068084`). The render setup
`0x8007E63C` builds the view at camera `+0x74` from the transpose at `+0x54`:

- Row 0 is `(m << 3) / 5`: a signed divide through `0x66666667` that truncates (`0x8007EA60`–`0x8007EAAC`).
- Rows 1 and 2 are copied.

The handler `0x80080B9C` matches Spider-Man's word for word. Only the global addresses differ: projected base
`0x800FFAC0`, viewport `0x800FFB08`. The block path is taken only for items with zero angles and flag 0x200 clear
(`0x8007F0A4`–`0x8007F0D0`).

**Not established.** Arrangements other than the two corner sets above, and sprites on rotated items. Neither occurs
in these builds.

**How NMT reads them.** `PsxSpriteExpansionReader` returns (R11, row-0 numerator, denominator): (10485, PixelAspectY,
4096) from `SetResolution` and its callers, or (10485, 8, 5) from Apocalypse's view build (`PsxFixedStretchViewBuild`).
A caller that loads W or H a few words before the `jal` is read through straight-line code
(`PsxSetResolutionCallers`); callers with more than 256 lines (the front end's 640×480) are set aside when a
non-interlaced caller exists, a rule drawn from the builds on hand. The THPS1, Spider-Man and THPS2 prototypes then
read 512×240 too; HARNESS.EXE (512×256 and 512×240) stays refused.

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
