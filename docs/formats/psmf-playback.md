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

Direct decoded playback is **not registered yet**. Windows-first admission and
the existing conversion fallback retain their current behavior. OMA extraction
removes original PSMF timestamps, so opening the OMA alone cannot establish its
relationship to the video clock.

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

## Next integration

1. Associate validated source PTS with the pointer-selected AU. Preserve original
   occurrence identity, timestamp quantization and supported wrap/discontinuity rules.
2. Adapt bounded OMA PCM reads onto that source timeline. Keep decoder state,
   source-derived timing and any explicit presentation policy separate.
3. Seek by reopening/replaying from frame zero and discarding bounded windows;
   compare linear and seeked PCM rather than assuming arbitrary-AU decoder restart.
4. Compose the mapped audio child with original H.264 video through Shared's
   existing decoder/session and native clock. Drain children before releasing
   OMA, preparation and original source ownership.
5. Verify first-frame readiness, audio/video timing, pause/seek/replay,
   cancellation, replacement and failed retirement in the actual consumer.

The scoped implementation can proceed using these contracts without requiring
hardware capture first. Exact game scheduling and hardware parity remain wider
acceptance work. No new delay, trim or player-mute policy has been implemented.

Primary-reference details and measured packet coordinates are recorded in
`Multitool.Shared/TestOutput/nmt-psmf-prepared-input-20261016/timing-references.json`.
