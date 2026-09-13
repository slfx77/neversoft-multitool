# Shared thumbnail failure handling

The Video browser already uses the shared `ThumbnailLoader` for managed and
external-decoder posters. Its next shared pin recognizes expected decoder startup
and completion failures at that common boundary. A missing or unusable executable
and a process completion timeout now follow the existing failed-artwork
publication path instead of leaving a pending marker after worker fault recovery.

Expected per-image errors retain a null result in the existing source-session
cache, matching adapters that already return null. Re-realizing the same tile can
reuse that result. Source refresh creates a new cache and retries; ordinary LRU
eviction also permits retry. The cache limits remain 1,024 entries and 32 MiB of
accounted pixel payload, with null results charged one byte. This does not bound
the complete object graphs retained by keys or native decoders. No persistent
failure record is added.

Cancellation and replacement retain the existing worker drain, source lease and
dispatcher generation checks. A late failure from a retired source cannot publish
over its replacement. Exceptions outside the existing data-error set and the two
new process-error types still reach worker diagnostics.

Shared's opt-in `--thumbnail-failure-probe <new-receipt-path>` uses the actual
native loader, dispatcher and gallery. Its five cases contain 28 assertions for
startup, timeout and malformed-data failure markers, negative reuse, successful
refresh, cancellation and stale replacement results. These checks remain unrun
until a current ControlGallery build and native execution are available. Manual
realization transitions in the probe do not establish full scrolling or keyboard
acceptance, and cache eviction remains a separate validation case.

The five synthetic FFmpeg pixel/profile checks retained in Shared separately
passed with direct Gyan 9.0.1 executables. They validate external commands against
owned QTRLE fixtures. They do not execute this loader, managed process ownership,
JSON/PAM parsing, source leases or game-specific video admission. Persistent
FFmpeg runtime identity, actual game fixtures, current application compilation
and GUI acceptance remain open.

This adoption changes the Shared pin and this record. NMT processing, CLI,
playback, existing tests and application source remain preserved. It does not
complete the broader application migration or authorize publication.
