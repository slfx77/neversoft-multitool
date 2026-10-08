# Loose STR posters and shared cache adoption

This continues M3 and TB2/TB3/TB6 from NMT `75840e23`. The exact Shared
implementation is recorded by this candidate's `shared/Multitool.Shared`
gitlink. It extends the current native gallery with realized loose STR posters,
preserving VID1, existing table/search/check/focus behavior and source retirement.

Both managed adapters execute Shared Media's `CachedVideoPoster`. NMT's former
content-hash and cache-identity implementations are removed. The VID1 key schema
and effective options remain unchanged; a complete legacy-key vector checks
correspondence. A distinct STR recipe includes its existing 150-sectors-per-second
timing assumption. Cache identity includes the actual source, complete relative
occurrence, original basename, captured content hash and pixel bounds.

The existing STR byte-array APIs and the new poster source now use one NMT
sector parser. Standard 2336-byte sectors and RIFF/CDXA 2352-byte sectors are
read without a whole-movie normalization copy. Metadata scans and seeks retain
only one group's chunk locations and skip compressed payloads. Legacy duplicate
chunk ordering, first dimensions, signed frame identities, incomplete-group
handling, unaligned-prefix fallback and rate inference are preserved. Legacy
audio extraction still returns its required complete byte array; that separate
streaming migration is not completed here.

The strict poster profile admits complete frames up to 16 MiB compressed,
2048 pixels on either axis and 1,048,576 pixels total. It uses the shared
duration-tenth position capped at one second, with exact rational tick seeking.
Only the selected complete frame is MDEC-decoded. Unsupported v3 or malformed
selected data produces a failure, never a successful black cached image.
MDEC's original three-argument signature and arithmetic remain; its new token
overload checks cancellation before allocation, between macroblocks and during
RGB conversion. Interrupted source reads require reset before reuse.

New tests cover independent DC-only pixel fixtures, selected-frame timing,
RIFF/short reads, metadata-only scans, malformed groups, admission limits,
cancellation, shared cache behavior and legacy VID1 key bytes. All are **UNRUN**.
The original STR/MDEC regression files are unchanged. Source-token comparison
of MDEC verifies only the cancellation-plumbing extraction; it is not a
compiled pixel test or evidence of runtime responsiveness.

Acceptance remains open for current build/test execution, private-corpus STR
imagery, native list/thumbnail rendering and retained selection, source
replacement/shutdown overlap, keyboard and language behavior, and the prior
retirement probe. Archive occurrence/streaming ownership, FFmpeg-backed posters,
automatic file watching, live monitor-DPI changes and the existing coarse
metadata-scan cancellation remain outstanding. No CLI command or serialized
output is intentionally changed by this refactoring.
