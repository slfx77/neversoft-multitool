# PSMF decoded playback

PSMF conversion uses the bounded ATRAC demuxer in `PsmfAudioExtractor`.
`WriteOma` exposes its format, I/O and cancellation failures without turning them
into codec declines. `PrepareAudio` returns an owning `PsmfPreparedAudio` for the
compressed OMA file; its original PSMF cursor remains borrowed. Physical,
prepared-byte and source-stream conversion use this same preparation.

The existing `TryWriteOma` compatibility API still returns ordinary failures as
`false` plus the original diagnostic. Video-only input creates no OMA file or
output directory. Prepared-file retirement follows decoder retirement; a failed
deletion retains the exact owner and path for an explicit retry. No complete
movie or decoded PCM buffer is added.

The application provider is now implemented and registered after Windows and
Shared's optional FFmpeg fallback. Its affected portable tests and Windows build pass; native GUI acceptance
remains open. The provider verifies original
PSMF bytes and the revision-0012 track inventory before opening codec components.
It combines original H.264 video with privately demuxed ATRAC3+ audio through
Shared's existing decoder/session and MediaPlayerElement bridge. No full movie
transcode or application frame timer is added. Clean unavailable components can
use the existing conversion fallback; malformed source, I/O, cancellation and
pending cleanup remain failures.

`PsmfAudioClock` binds PES PTS to pointer-selected access units and retains at most
1,048,576 anchors. Reads stop at anchor boundaries. Rational sample progression
preserves quantization and positive gaps. The audio clock's whole 33-bit wrap
epoch is aligned to the actual decoded video clock; a half-period ambiguity
remains unsupported rather than moving tracks to an invented common start.
Original private-stream identity replaces the generated OMA track identity.

`PsmfAudioDecoder` keeps the full decoded capacity, with no inferred trim or mute.
Seeking resets the child decoder to its own origin, replays/discards bounded
4,096-frame windows and returns the actual source-clock sample position. A
canceled or failed seek blocks reads until a complete seek succeeds. Its existing
Shared owner retires the decoder before the generated OMA file. Waveform identity
includes the actual codec identity and original clock recipe.

## Established timing inputs

[Jpcsp's pinned AU reader](https://github.com/jpcsp/jpcsp/blob/00ac4d6daedd89c0492093ae83fb0d3d819af414/src/jpcsp/HLE/modules/sceMpeg.java#L2262-L2278)
reads a big-endian 16-bit pointer at private-payload offset 2. The AU header is at
`4 + pointer`, after the channel and three private bytes. `FFFF` indicates no new
timestamped AU start. PES PTS/DTS therefore belongs to the indicated AU rather
than the beginning of a continuation fragment.

The unchanged `shaba.pmf` fixture is 352,256 bytes, SHA256
`a1eddbb35db73b364d6d02d5201bebab83243253590e9a06d2afdb049c278f68`.
Its 146 AUs contain 299,008 decoded-capacity frames at stereo 44.1 kHz. All 41
non-sentinel private pointers coincide with validated 568-byte AU boundaries.
The first three timestamped targets are AU0 at 85,820, AU4 at 102,538 and AU8 at
119,257 ticks on the 90 kHz source clock. The header declares 90,000–690,600.
These observations do not turn encoded capacity into a presentation window.

The candidate formula `headerStart + (AU - 1) * 2048 * 90000 / 44100` is close but
not an exact source rule: its floor exceeds the observed AU18 and AU25 PTS by one
tick. Keep actual anchors. Neither exact equality to that formula nor repeated
integer 4,180-tick additions is an admission rule for PCM timing.

## Initialization and presentation are separate

[Jpcsp's low-level decoder](https://github.com/jpcsp/jpcsp/blob/00ac4d6daedd89c0492093ae83fb0d3d819af414/src/jpcsp/HLE/modules/sceMpeg.java#L2785-L2822)
initializes and decodes a complete AU; it applies no RIFF `fact`/368-sample trim.
Its [higher-level player](https://github.com/jpcsp/jpcsp/blob/00ac4d6daedd89c0492093ae83fb0d3d819af414/src/jpcsp/HLE/modules/scePsmfPlayer.java#L835-L857)
mutes the first complete output buffer. That player retains or drops whole
buffers against its seek target and ends ordinary playback after stream drainage.
This is not evidence for discarding exactly 2,048 source samples or clipping PCM
at the header end. Emulator policy is distinct from verified THUG2 scheduling
and Sony hardware behavior.

## Remaining acceptance

Normal Full portable, test-project and Windows consumer builds pass with
313/625/290 warnings, zero errors and no findings in the changed files. The
initial provider/nullability and test-only analyzer findings were repaired before
acceptance. All 201 affected cases pass, including 84 new cases, real H.264 and
ATRAC samples from the compact original movie, exact OMA bytes and repeatable PCM
after a reset/replay seek. Four explicit corpus cases remain unrun. Fourteen
source/PDB bindings and two actual test deployments match. These are component
and compiled-consumer results, not a full suite or native playback claim.

The native player still needs first-frame readiness, audible A/V synchronization,
pause/seek/replay, source replacement and shutdown verification. Exact THUG2
scheduling and hardware parity remain separate from source-grounded codec
composition. Additional PSMF revisions or unsupported clock discontinuities
require their own evidence before admission; no flag silently enables them.

Pinned primary references and measured packet coordinates are recorded in
`Multitool.Shared/TestOutput/nmt-psmf-prepared-input-20261016/timing-references.json`.
Current implementation qualification is recorded separately under
`Multitool.Shared/TestOutput/nmt-psmf-playback-20261016/`.
