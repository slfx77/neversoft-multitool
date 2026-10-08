# Bounded VID1 poster positioning

This development candidate extends `7860d0ffa78b59d86d503b008642a1a17ee06a04`.
Its exact Shared dependency is recorded by the `shared/Multitool.Shared` gitlink.
The root README continues to describe the published release.

`Vid1Poster.ReadAsync` now executes Shared's default poster recipe: seek to 10%
of the known duration, capped at one second, then copy one presentation frame
into independently owned, fitted RGBA pixels. Shared owns the policy and pixel
fitting; the application owns VID1 parsing, decoding and frame ordering.

## Sequential source and timing

`Vid1PosterStreamSource` borrows a readable, seekable stream. Metadata inspection
performs the existing complete chunk/tag census and variant classification,
without retaining all compressed frames. Decoder planes and the RGBA buffer are
allocated lazily after dimension admission. The cursor parses increasing VIDD
indices and preserves inherited sprite-header state between frames.

The existing `Vid1BgraPresentationFrameProvider` accepts either the complete
parsed file or the new sequential frame callback. Both paths execute the same
reference/B-frame ordering and held-frame flush. The decoder retains dimensions;
the complete-file provider still owns its parsed-file reference through the
callback. Existing complete-file parsing, seeking anchors, playback and conversion
remain available. The complete parsed frame list must remain stable during use.

Seeking resets the compressed cursor, sprite state, decoder references and
presentation state, then decodes forward. Presentation timestamps use exact
rational arithmetic, rounded down to 100-nanosecond ticks. Seek selection uses
those same rounded boundaries, including exact NTSC frame timestamps. Seeking
to the known end returns EOF without decoding the intervening frames.

The source serializes no work itself. Its caller must prevent concurrent reads,
seeks, disposal and source mutation. Returned pixels are borrowed until the next
operation; Shared copies them before retiring the adapter. Disposal drops managed
references and leaves the input stream open. A canceled or failed active operation
requires a seek/reset before another read. Preflight cancellation, invalid times
and seek-budget rejection preserve the established position.

## Explicit allocation and work profile

- Source dimensions: at most 2,048 per axis and 1,048,576 pixels.
- Each inclusive compressed VIDD chunk: at most 16 MiB, checked before allocation.
- Each reset-and-forward pass: at most 256 compressed frames, including reorder
  lookahead. Seek admission reserves the worst case; it can conservatively reject
  a particular B-frame sequence that would use fewer reads.
- Output: Shared's requested bounds, at most 2,048 per axis, with no enlargement.

The parser makes bounded transient chunk/payload/bitstream/coded-window copies,
approximately four times the admitted compressed chunk size. Decoder planes,
macroblock state and a bounded number of presentation pixel buffers remain
additional costs. This is a structural allocation bound, not a measured peak RSS
claim. No accumulating compressed-frame list or seek-anchor cache is created by
this source. The census still visits the complete file's chunk metadata; later
compressed bitstreams are parsed only when needed. Source length changes are
rejected, but equal-length mutation is the caller's ownership responsibility.

## Verification and remaining integration

Four new test/fixture files define 25 cases covering default timestamp composition,
NTSC boundaries, reset/forward seeks, EOF, B/reference ordering, cancellation,
input failure, borrowed ownership, skipped later payloads and budget rejection.
These cases are **UNRUN**. Tiny synthetic bitstreams can exercise neutral fallback;
comparison with the complete-file provider is not a retail-pixel oracle. The
default composition also checks read work against timed and first-frame sources,
so equal fixture colors alone cannot hide an always-first-frame implementation.

The accompanying JSON manifest binds source bytes and the scoped callable review.
It separately records preserved legacy bodies and unchanged CLI, application UI
and prior video-test files. Arithmetic/control-flow models and syntax parsing are
source-review evidence, not C# execution, analyzer completion or rendered parity.
Current compiler, private-frame, allocation, native-interaction and final platform
build/publish gates remain open.

Shared's coordinated Media test request ended at 05:13:58 UTC on September 13,
2026 with an admission timeout before SDK execution. Its durable logs and exit
receipt are retained at main Shared `TestOutput/poster-timing-v1/media-attempt-2`.
This supplies neither a compilation result nor NMT test execution. The 4 GiB
memory admission rule and existing two build slots remain unchanged.

The video gallery still uses its existing fallback presentation. Persistent cache
integration must identify the exact source occurrence/content, original filename,
decoder policy, effective decoder options, timing recipe and requested dimensions.
Reading environment values before and after decoding is insufficient: one option
is statically latched and others are sampled during decoding. Immutable effective
options must drive the actual decode, or persistent caching must be bypassed.

Actual gallery adoption also needs the window source lease and cancellation to
outlive thumbnail work. A browser lease does not own a separately opened legacy
archive backend. Archive streaming and duplicate-entry identity require their own
adapter integration. This checkpoint does not claim UI posters, all-video TB2
acceptance or completed browsing/media migration.
