# PSP ATRAC3+ WAVE audio window

Implemented and centrally verified 2026-09-05: all 12,122 corpus playback-window headers,
nine real ffmpeg conversions, and synthetic sample/loop/publication regressions pass.
This is not a claim of full-corpus audio decoding or hardware/GUI playback comparison.

## Scope and observed failure

The retained PSP inventory contains 12,122 `.at3` files across THUG2 Remix and the two
Project 8 revisions. Its existing header gate proves exact RIFF sizes and data ending at
EOF, not successful decoding of every stream. The bounded real-conversion checks cover
one mono and one stereo fixture per build. Their initial failures expose whole decoded
blocks exceeding the authored `fact` count: examples are 6,410 → 10,240, 6,880 → 10,240,
49,392 → 53,248, and 188,349 → 192,512 PCM frames. These mismatches require a source-derived
window, not weaker frame-count assertions.

The correction is bounded to the known ATRAC3+ WAVE profile: a 52-byte `fmt ` payload,
format tag `0xFFFE`, ATRAC3+ GUID `E923AABF-CB58-4471-A119-FFFA01E4CE62`, 2,048 samples
per encoded block, and an eight-byte `fact` with positive authored count and delay.
The PSP-compatible reader independently recognizes the GUID and mono/stereo 44,100 Hz
layout. A generic RIFF signature or `.at3` suffix does not establish this contract.
[PPSSPP WAVE reader](https://github.com/hrydgard/ppsspp/blob/cd052ea6404bf3a53a2fa963aaede1ce2a44cdc2/Core/Util/AtracTrack.cpp)

The 2026-09-05 read-only header census reports:

| Build | Files | Base `fact` delay distribution |
| --- | ---: | --- |
| THUG2 Remix final | 2,744 | 2,048 × 2,743; 2,588 × 1 |
| Project 8 final | 4,689 | 2,048 × 4,688; 3,151 × 1 |
| Project 8 revision 1 | 4,689 | 2,048 × 4,688; 3,151 × 1 |

All use the stated `fmt`/`fact` sizes, 744-byte whole encoded blocks, and exact RIFF/data
extents. Totals are **3,953,853,449 authored PCM frames** versus **3,995,465,728 raw block
capacity frames**. Every window fits, with trailing padding between 0 and 2,047 frames.
The initial read-only census is now pinned by the three-build C# header/window gate in
`At3DecoderConversionTests`; it is not a 12,122-file decoder run.

## Implementation and regression gates

`At3RiffPlaybackWindow` walks bounded chunk prefixes without loading compressed payloads.
The recognized profile requires exact RIFF extents, unique `fmt`/`fact`/terminal `data`,
whole authored-size encoded blocks, and at most the proven single forward-loop descriptor.
Malformed recognized profiles fail before conversion; other GUIDs/codecs retain the generic
conversion path and do not inherit this timing rule. Large pre-data metadata uses the same
streaming validation for loose files and archive bytes.

The ffmpeg bridge treats decoder errors as failures, requires complete PCM16 at the authored
rate/channels and full raw encoded capacity, and then copies only the validated interval
through a 64 KiB buffer into a private staged WAV. Existing destinations are replaced only
after final validation. Short, long, already-trimmed, malformed, and failed decoder outputs
leave the old destination intact. `AudioDurationProbe` reports `factCount / sampleRate` from
this same validated source window.

The passing bounded conversion gate covers six mono/stereo examples across the three builds
plus all three `SND0.AT3` menu files. These nine exports have exact authored frame counts;
the menu exports preserve inclusive loop bounds and raw play-count metadata. Synthetic
interleaved ramps independently pin the exact copied sample bytes, variable delay, nonzero
play counts, arbitrary valid PCM data offsets, and loose/archive parity. Generic-codec
fallback and source/destination safety remain covered separately. The AT3 classes pass
76 tests including their three explicit all-header gates and nine explicit real conversions.

## Authored sample interval

`fact[0]` is the number of output PCM frames per channel; `fact[1]` is the base leading
skip. The firmware adds 368 frames for ATRAC3+, initializes decoding at that position,
and uses an inclusive endpoint one less than the position plus `fact[0]`. Thus the
half-open interval in untrimmed decoder output is:

`[factDelay + 368, factDelay + 368 + factCount)`

The output has exactly `factCount` frames. For a delay of 2,048, its first frame is raw
frame 2,416. End padding is the remaining decoded capacity after that interval; it is
not another duration field. Removing only a suffix would preserve the wrong beginning.
[Firmware buffer initialization](https://github.com/uofw/uofw/blob/30bf7392f8cac7a540d6062793260af7b18bb586/src/kd/libatrac3plus/libatrac3plus.c#L1411)

PPSSPP's newer context uses the same interval. Its parser distinguishes eight-byte
`fact` from extended forms; vgmstream independently applies the base delay plus 368
to FFmpeg's raw ATRAC3+ output. This is a codec/container-specific correction, not a
general WAV trimming rule.
[PPSSPP context](https://github.com/hrydgard/ppsspp/blob/c5e4d0d90dfa1687f15124fc5a7aa85433e30551/Core/HLE/AtracCtx2.cpp#L131),
[PPSSPP WAVE parser](https://github.com/hrydgard/ppsspp/blob/cd052ea6404bf3a53a2fa963aaede1ce2a44cdc2/Core/Util/AtracTrack.cpp),
[vgmstream FFmpeg correction](https://github.com/vgmstream/vgmstream/blob/9ce4cd6c39b7cc3a1f963ae9bbf377b9ee20393e/src/coding/ffmpeg_decoder_utils.c#L95)

Require complete block alignment and checked arithmetic. With
`rawCapacity = dataBytes / blockAlign * 2048`, the interval must fit entirely within
that capacity. Validate the produced PCM layout and raw frame count before applying
the window, so a decoder that already trims cannot be silently trimmed twice. A short
decode is a failure, never grounds to reduce the authored count. Capacity/header tests
establish bounds, not an independent hardware PCM oracle or the validity of every
compressed frame.

## Loop coordinates and runtime ownership

For the eight-byte form, loop positions are translated into the exported PCM domain by
subtracting the base `factDelay`, **not** `factDelay + 368`. Runtime loop positions gain
368 while the output origin gains `factDelay + 368`, so the extra offset cancels. Keep
the inclusive loop end and reject out-of-window bounds rather than clamp them.
[PPSSPP loop initialization and output coordinates](https://github.com/hrydgard/ppsspp/blob/c5e4d0d90dfa1687f15124fc5a7aa85433e30551/Core/HLE/AtracCtx2.cpp#L131)

Only the first `smpl` loop is consumed by this runtime path. Its serialized play-count
word is not loaded as the runtime repeat counter: initialization sets that counter to
zero, and `sceAtracSetLoopNum` supplies the caller's value. Positive values decrement
on backward jumps; negative values continue repeating. Preserve the original `smpl`
play-count word in WAV metadata, including zero/nonzero values, without inferring or
materializing a caller's finite or indefinite playback policy from it. Raw `playCount=0`
does not prove that the game always loops.
[Firmware loop control](https://github.com/uofw/uofw/blob/30bf7392f8cac7a540d6062793260af7b18bb586/src/kd/libatrac3plus/libatrac3plus.c#L498),
[PPSSPP loop parsing](https://github.com/hrydgard/ppsspp/blob/cd052ea6404bf3a53a2fa963aaede1ce2a44cdc2/Core/Util/AtracTrack.cpp)

The only three measured `smpl` carriers are the builds' `SND0.AT3` files. Remix stores
inclusive bounds `(2588, 747151)`; both P8 copies store `(3151, 771727)`. Each has one
type-zero loop, cue ID zero, fraction zero, play count zero, and a 60-byte `smpl` payload
whose raw sampler-data-size word is 24. Translating the bounds yields `(0, factCount-1)`
in all three. The unusual size word is retained as an observed field, not evidence for
extra sampler bytes or a different runtime repeat policy.

## Independent corroboration and exclusions

The PSP autotest fixture `sample.at3` has `factCount=247501`, `factDelay=2048`, and SHA-256
`03f9460ba67592e585181e500a517dbabc019d9788586c8153ef39180394786a`.
Its recorded first decode returns `0x690` frames: `2048 - 368 = 1680`. This corroborates
the partial first output frame; it is not a PCM comparison of the Neversoft corpus.
[PSP decode expectation](https://github.com/hrydgard/pspautotests/blob/e0af903b7da906d93978ef7c097a35d0089648a3/tests/audio/atrac/decode.expected)

Twelve-byte or missing `fact`, zero count/delay, ATRAC3 rather than ATRAC3+, other GUIDs,
and other layouts are outside this correction's derived profile. Extended `fact` uses
a different skip field/adjustment, and zero-delay fallback differs between the inspected
consumers. Do not extrapolate the eight-byte rule to them. PMF/OMA audio, runtime mixer
gain/resampling, codec-level PCM accuracy, and game-controlled looping remain separate.
