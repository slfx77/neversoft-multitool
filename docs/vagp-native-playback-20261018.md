# Headered VAGp native playback

The implementation sends eligible original VAGp input through Shared's
existing native playback session. Windows codecs remain first, followed by
optional FFmpeg and the application decoder provider. Shared still owns native
sample delivery, the player clock, transport, timeline analysis and waveforms.
There is no new player, timer, Shared API, CLI contract or dependency pin.

The application provider reuses the legacy 48-byte VAGp header interpretation
and existing SPU ADPCM block decoder. One 16-byte encoded block and 28-sample
window preserve predictor history and arbitrary caller read sizes. The first
end block is included; later blocks, a partial declared tail and bytes outside
the declared extent retain the existing decoder policy. Seeking replays the
predictors to the actual requested frame or earlier end. Interrupted reads and
seeks require a successful seek before reading resumes.

One original forward cursor checks the header and copies the exact encoded
input into immutable staging with a 64 KiB window and an EOF check. Its private
suffix is `.vag`; the original display identity is retained independently.
Unsupported raw/stereo/KVAG and conservative output-limit profiles keep the
existing WAV fallback. Recognized truncation, I/O errors, cancellation and failed
retirement propagate rather than becoming an unsupported-codec result. Failed
cleanup retains the same owners for explicit retry before the source lease.

Opening does not scan or decode the complete payload. Duration is initially
unknown. Shared's independent background timeline cursor measures the real end
and then enables total time and native seeking; optional analysis failure leaves
duration and seek unavailable. Waveform work does not become the playback clock.
This preserves the legacy headered mono interpretation; source revisions and
channel flags have not acquired broader fidelity claims.

The implementation contains 27 decoder/provider and 15 encoded-preparation cases,
including literal PCM, end/tail handling, replay, cancellation, faults and owner
retirement. All 77 affected cases in the combined rest/VAG batch pass, 59 new,
zero skipped or failed. Full portable/tests and Windows builds pass with
625/293 warnings, zero errors and no changed-file findings. All 31 source/PE/PDB
occurrences and the actual test deployment match. Six initial test-only analyzer
findings were repaired without changing runtime behavior, case identities or
literal expectations; initial evidence remains preserved.

Native transport/listening, Windows fallback, timeline/waveform publication,
source replacement, pane deactivation, corpus coverage, platforms and release
readiness remain separate acceptance work. The THPS3 images from this batch
are native model evidence, not audio playback evidence. The exact source and
consumer qualification are in canonical Shared
`TestOutput/nmt-native-browser-audio-20261018`.
