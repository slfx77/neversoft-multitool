# VID1 soundtrack selection and THPS3 page transparency

VID1 now exposes each validated, supported soundtrack to the existing Shared native
track selector. Its application adapter owns one lazily prepared bounded PCM source,
retires the previous source before reusing input, validates the selected format, and
preserves aligned seeking. Source leases survive actual process retirement. The
existing first-track default, video-only behavior, CLI and output contracts stay intact.
Waveform identity includes the exact selected track; preparation does not decode every
soundtrack up front. Actual native switching and FFmpeg listening coverage remain open.

The THPS3 rider page already distinguishes transparent palette index zero from opaque
black. Its textured materials now declare binary Mask with cutoff 0.5, and both rest
and morph adapters retain that declaration. The THPS3 thumbnail recipe advances from
v2 to v3. Positions, indices, normals, UVs, sidedness and the separate THPS2 admission
policy remain unchanged. This addresses the source alpha defect behind the reported
black polygons; the same-camera corrected capture is still pending.

The final source passes Full/Release isolated portable and Windows builds, with
937 and 292 warnings respectively and zero errors. Neither build emits a diagnostic
in the eleven changed files. All 85 focused cases pass without skips: 84 synthetic
and the original actual-ROM writer case. The run binds 29 source/PDB occurrences and
the actual test-deployed/test-executed payloads. All 25 locks, 312 inherited status
records, original staging, README and exact Shared pin remain unchanged during checks.

The first portable run also passed all 85 cases. Before the first Windows build,
27 brace findings and one asynchronous cancellation finding were fixed together.
Two member-level exceptions preserve the aggregate argument name and the original
failed request while shutdown still performs actual ordered retirement. No broad
analyzer suppression was added. Existing repository diagnostics and M6 work remain.

This is component qualification, not complete Neversoft migration or release readiness.
Native interaction, corrected visual evidence, real multi-track playback and platform
checks remain distinct acceptance gates.

[Source hashes and actual run](validation/vid1-track-selection-and-thps3-alpha-20261019.json).
