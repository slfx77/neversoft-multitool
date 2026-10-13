# Bounded STR malformed-audio fallback

STR conversion now prepares its existing malformed-XA fallback without collecting
the complete encoded soundtrack or decoded PCM in memory. `StrRawAudioFallback`
consumes the existing reader's complete normalized sectors, carrying 128-byte raw
groups across their boundaries. Headers and trailing bytes remain part of that
legacy raw interpretation, with continuous stereo history at 37800 Hz.

The normal sectored-XA path is unchanged. Malformed input still produces only the
legacy flat `audio.wav` when its length permits raw decoding, and still returns
no audio selection to the video muxer. This does not claim that malformed audio
has become a supported playback format. Shared remains pinned at
`8e7fe705633ae390a5d8cc657ba3fdddcb800bf8`.

## Ownership and interruption

A bounded payload preflight preserves the original source-read-before-output
failure order, including unaligned input and an output-path conflict. An aligned
fallback then makes a second payload pass into the existing staged-output helper.
The writer is synchronous and closes before publication or cleanup, matching the
enclosing STR converter's result and scratch-lifetime contract. No asynchronous
writer owner is introduced.

The deliberate interruption improvement is that a failed second pass discards its
stage and preserves a previous final scratch file. Source failures and cancellation
propagate; ordinary decoder/output errors remain video-only. Scratch-directory
deletion retains the surrounding converter's existing best-effort policy. A broader
retirement redesign is not claimed by this change.

With `n` input sectors, preparation remains O(n) time and O(1) auxiliary storage:
the existing sector buffer, one raw group, one group's PCM/samples and stereo
predictor history. There is no duration-sized encoded or PCM allocation. The extra
payload pass is confined to malformed subheaders and preserves source-error order;
it is not a throughput improvement claim.

## Validation scope

Nine new cases cover plain and RIFF/CDXA inputs, four/eight mixed audio sectors,
complete WAV-byte equality with the retained byte decoder, unchanged video cursor,
source-error/cancellation precedence, staged-output rollback and output conflicts.
The existing one/four-sector malformed cases and affected STR conversion tests
remain unchanged. The final Full locked portable/test build passes with 921
warnings and zero errors; none are reported in the changed files. All 39 affected
cases pass, including the nine new fallback cases and four unchanged GBC oracle
cases, with no skips. The first run also passed; its single introduced CA1068
parameter-order warning is corrected in this final source. The Full locked Windows build also passes with 311 warnings and zero errors,
with no changed-file diagnostics. Existing warnings remain quality debt.

A separate inherited two-file GBC fixture-path checkpoint uses `FindGbcRom` and
current build names while retaining every ROM hash, driver-state/register-write
assertion, scenario count and instruction-sequence reference. It adds no GBC audio
fidelity claim and does not regenerate reference values.

Evidence: canonical Shared `TestOutput/str-raw-streaming-20261013/` and
`docs/validation/nmt-str-raw-streaming-20261013.json`. Native playback, real-codec
acceptance, existing diagnostics and platform/release gates remain open.
