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

This completes streaming for standalone conversion only. XA discovery, channel
preview and legacy public byte-array/physical conversion overloads remain
buffered. Per-group decoder allocations remain. No codec mathematics, formats,
dependencies, CLI options or serialized result fields changed.

## Verification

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
