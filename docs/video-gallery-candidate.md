# Loose VID1 gallery poster candidate

The video browser now connects realized VID1 thumbnail tiles to the shared
worker, persistent cache and timed poster recipe. Explore passes its actual
folder snapshot; the browser retains its own lease until all detached workers
finish. Source replacement and window shutdown await the same retained cleanup.

This continues M3 and TB2/TB3/TB6 from `0080e428`, using exact Shared submodule
`7ead1fac733044af311112aa611624364cf65911`. It preserves the existing
table, sorting, column sizing, check state, search, preview focus and playback
controller. Language changes update metadata without recreating the poster
session. Only loose VID1 files enter this producer; archives and other video
formats retain their existing unavailable-artwork presentation.

The producer reads and hashes through 64 KiB buffers, using the actual source
identity, full occurrence, original filename, content hash, immutable decoder
settings, versioned recipes and requested size for its cache key. Optional
storage failures do not discard decoded output. Windows retains the same
read-protected source handle. Other platforms decode a private snapshot capped
at 512 MiB per request, separately from the shared cache's 512 MiB application
budget. That copy describes captured bytes, not an atomic filesystem snapshot.

Thirteen new portable test cases cover actual persistent hits, content changes
that retain size/time metadata, pixel-affecting settings, unavailable storage,
source mismatch, cancellation, bounded reads and unambiguous identities. Their
status is **UNRUN** until a current coordinated build and test receipt exists.
The earlier 128 option cases and preceding timing tests retain their recorded
status; no new source review upgrades them to passing tests.

Native consumer checks remain open: visible poster rendering, source changes
during decode, shutdown overlap, table/check/focus continuity, keyboard access,
localized tooltips, native recycling, and pane departure stopping playback.
Private-corpus poster fidelity, automatic invalidation for files changed without
refresh, live monitor-DPI changes, archive streaming/occurrence ownership and
other video producers remain outstanding. The legacy metadata scan still has
coarse cancellation boundaries. CLI commands and exported fields are unchanged.

Scoped source reviews are in `docs/complexity/video-gallery-app-v1.json` and
`docs/complexity/video-gallery-producer-v1.json`. These distinguish new work
from unchanged prior methods and do not complete the program-wide quality gate.
