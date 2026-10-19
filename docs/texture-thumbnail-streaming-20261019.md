# Texture thumbnail stream adoption — October 19, 2026

Source checkpoint only: no build, tests, native interaction or allocation benchmark
has run for this candidate. Shared remains pinned at `9dc5490df1f82923ed7563bda6a2322c495c5a4c`.

The existing producer now hashes seekable inputs through Shared's bounded copier.
A warm cache hit requires no snapshot or decoder invocation. A miss captures one
bounded immutable snapshot; its own bytes govern the final cache key even when
input changes during rewind. Forward-only input is captured once.

The existing v1 cache recipe and byte framing remain, including the **Int32**
encoded length, original occurrence, texture index, cell size and raw SHA-256.
Cache budget, worker scheduling and companion eligibility are unchanged.

Standard-image thumbnail decoding uses the same owning stream adapter as selected
previews and executable exports. Encoded bytes are materialized lazily only when
an existing legacy decoder asks for `ReadBytes`. Decoded RGBA and codec allocations
remain; legacy archive `OpenRead` implementations can still buffer internally.
Cold requests can use up to 64 MiB of temporary disk per active request.

The native loader owns the producer ahead of its original source lease. Workers
drain before child cursors, snapshot and original input retire. Failed cleanup is
retained for explicit retry and blocks further preparation. Successful cleanup
precedes cache publication and returned pixels. Ordinary completed tile errors
retain their original diagnostics without becoming a second pane-cleanup failure.

Eight new cases in the existing thumbnail tests cover independent old-v1 cache
entries, real PNG seekable/forward input, mutation/rekeying, cancellation, original
cursor-close failure and ordered prerequisite retry. They are **unexecuted**; the
existing test bodies and fixtures remain. The actual Windows producer/source
replacement and final cache interaction gates remain open.

The prior [standard-image checkpoint](standard-image-streaming-20261019.md) remains
historical for its recorded source. Ordinary tree expansion/expand-all is still a
buffered compatibility path. No whole-application migration or release gate closes
from this source checkpoint.

Scoped reviews: [producer](complexity/texture-thumbnail-snapshot-input-20261019.json),
[consumers](complexity/texture-thumbnail-consumer-streams-20261019.json),
[tests](complexity/texture-thumbnail-streaming-tests-20261019.json).
