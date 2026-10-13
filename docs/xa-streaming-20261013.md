# Standalone XA conversion

Unprepared XA conversions now consume an owned source cursor through
`AudioSourceInput` and Shared output transactions. The GUI and CLI use this route,
including collision-renamed CLI outputs. Source/archive leases remain owned by
their existing callers. The Shared pin remains
`2d7a030488c7f160999dcb4ad1fb986488a701a2`.

The application retains its XA codec: complete repeated-subheader admission,
first coding byte per channel, ascending channel order, predictor history,
flat/per-channel names and raw stereo/37800 Hz fallback are unchanged. Explicit
prepared payloads retain precedence. Each channel publishes only after its writer
closes. Later cancellation or failure preserves previously completed channels and
the interrupted channel's previous destination. Ordinary failures retain the
existing failed result with zero reported output count.

## Processing limits

For C channels, S sectors and G decoded sound groups, processing is O(C*S + G).
Live conversion buffers are independent of input duration: at most 256 channel
records, one 2336-byte sector and an 8064-byte PCM write buffer, plus the existing
decoder's fixed-size working allocations. Raw input uses one 128-byte group.
Forward-only inputs require an O(N) Shared disk snapshot; seekable sources borrow
their remaining range. Existing per-output PCM byte limits remain.

Source-backed discovery now obtains durations and channel rows in one scan.
Seekable metadata reads only repeated subheaders; forward-only input uses the
existing disk snapshot. Parent and selected-channel previews also use bounded
conversion, retaining the flat/ch00 parent policy and exact child channel names.
The GUI retains its source lease through metadata publication, preparation and
any failed input retirement. Existing cancellation and stale-row guards remain.

The preceding committed preview checkpoint completed a WAV before playback.
The direct-playback successor below replaces that GUI prerequisite. Legacy public
byte-array/physical conversion buffering and per-group decoder allocations remain.
No codec mathematics, dependencies, CLI options or serialized fields changed.

## Standalone conversion verification

The focused checks compare complete WAV bytes with the unchanged byte-array
decoder and independently inspect format/sample extents and predictor carry.
They exercise fragmented/forward-only sources, malformed later subheaders,
prepared-payload priority, planned stems, CLI collisions, cancellation, source
failure, retained successful outputs and failed cursor retirement.

| Final check | Result |
| --- | --- |
| Release Full locked portable/test build | 921 warnings, zero errors; 210.79 seconds |
| Release Full locked Windows 19041 build | 626 warnings, zero errors; 305.85 seconds |
| Affected tests | 81 passed, zero failures; one explicit corpus case not run |
| New XA cases | All 17 passed |

The seven changed source/test files have no reported diagnostics in either final
build. Existing diagnostic debt remains; NuGet vulnerability lookup was
unavailable during these builds. Both used isolated compilation, one MSBuild node
and the existing build coordinator. The initial build's six new analyzer warnings
were corrected before the final builds and tests.

Final build and test results are recorded in canonical Shared's
`docs/validation/nmt-xa-streaming-20261013.json`. Native GUI interaction and
private-corpus acceptance remain separate; this is not release validation of a
clean checkout. Unrelated inherited application changes and staging are preserved.

## Discovery and selected-channel preview

The successor adds portable `XaExtractor.ProbeSource` and source-backed
`ExtractChannelToWav` APIs. Both reuse the converter's complete-input admission
and the existing `AudioSourceInput` owner. Channel metadata remains bounded to
256 identities. Fixed-width metadata fields reject overflow explicitly.

A seekable metadata scan costs O(S) header reads and O(C) metadata; selected
preview costs O(S + G) with the same fixed sector/PCM buffers as conversion.
Forward-only sources additionally use O(N) temporary disk. Each completed WAV
uses O(P) disk for P output bytes; playback preparation latency is still the
complete selected decode. The native session and independent waveform cursor
adopt the completed WAV through the existing Windows-first path.

The frozen successor passes the Release Full locked portable/test build
(921 warnings, zero errors, 257.21 seconds) and Windows 19041 build
(414 warnings, zero errors, 256.10 seconds). None of the seven changed source/test
files reports diagnostics. These are affected builds, not evidence that all
historical analyzer findings have disappeared.

All 73 executed cases pass, including 21 new metadata/selected-preview cases;
one existing explicit corpus case was not run. The first test invocation rejected
an output filename containing a path before executing tests; the corrected
invocation produced the passing receipt. Focused WinUI ownership review found no
introduced issue. The final source/payload receipt is canonical Shared's
`docs/validation/nmt-xa-preview-20261013.json`.

Native interaction remains pending under the separate Bethesda session's desktop
reservation. This does not qualify direct XA decoded-sample playback or release
readiness.

## Direct decoded-playback successor

The GUI prepares only the selected channel's original encoded sectors. A parent
uses its sole channel, or literal channel zero for a multi-channel file; a child
uses its exact channel byte. Raw parents retain the existing stereo/37800 Hz
interpretation. Prepared files pass through installed Windows codecs first,
optional FFmpeg second, and the application XA provider last. No complete WAV is
required by this route.

The application adapter retains one sector, one PCM window and predictor history.
Shared owns native playback, transport, synchronization, source retirement and
independent waveform cursors. Seeking replays predictors to a complete sample
frame and supports exclusive EOF; interrupted cursor work requires a successful
seek before further reads. Only fixed four-bit coding 00/01/04/05 is admitted by
the application decoder. Eight-bit, reserved/emphasis and changing coding are
explicitly unsupported there, after native/FFmpeg have had their opportunity.

Preparation is O(N) encoded scanning/copying with bounded working storage; replay
seeking is O(S) sectors/groups before the requested frame. Encoded staging and
full header admission still precede playback. Forward-only inputs may require
the existing disk snapshot, and archive OpenRead can retain its own buffering.
Application-codec waveform generation works through independent sessions, but its
persistent envelope cache remains unavailable without a decoder fingerprint.

All 40 focused cases pass without skips on the corrected candidate. The Full
locked Release portable/test build passes with 921 warnings/zero errors (297.96
seconds); Windows 19041 passes with 311 warnings/zero errors (270.38 seconds).
None of the 11 changed implementation/test files has a reported diagnostic.
Existing warning debt remains, and NuGet vulnerability lookup was unavailable.
The initial build exposed three introduced analyzer findings; all have corrected
passing successors. The first candidate also passed its 40-case run.

Checks cover all four fixed coding modes, exact legacy PCM, partial reads,
forward/backward replay and EOF, channel identity, unsupported/corrupt input,
encoded projection, source-close cancellation and retryable input retirement.
This includes the final source-close cancellation guard caught during review.
Native interaction and real-corpus codec fidelity acceptance remain open.
Canonical receipt: `Multitool.Shared/docs/validation/nmt-xa-playback-20261013.json`.
