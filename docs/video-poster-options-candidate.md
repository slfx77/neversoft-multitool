# Immutable VID1 poster settings

This source candidate extends `43b933f87b53fb5f39182fba0a7b210aa66137e8` and keeps
Shared pinned to `a8d441c6dca00bf330bd932110c0bdfedb2e8865`. It prepares the existing
bounded poster path for correct cache identity. Persistent storage and native
gallery requests are separate, unfinished integrations.

`Vid1DecoderOptions` captures effective settings once. The exact object travels
through `Vid1Poster`, the streaming source, the existing presentation provider,
the decoder and its retained frame context. Macroblock and coefficient decoding
use that object, including all eight initial/escape coefficient lookups. Reset,
reference restore and recovery reuse the same context and settings.

Existing playback/conversion callers retain null options and their existing
environment read points. No second decoder, lookup table or pixel fitter is
introduced. The poster source captures effective settings when none are supplied;
a cache caller must capture before lookup and pass that same object for decoding.

| Input | Captured behavior |
| --- | --- |
| Reader mode | Canonical buffer layout, shared/independent cursors and flag-offset skipping |
| Rounding bias | Parsed low bit, or an explicit automatic state resolved from each frame |
| Intra prediction | All, luma, chroma or none |
| Intra scan | Automatic, zigzag, horizontal or vertical |
| Intra write offset | Signed integer; invalid or absent means zero |
| Field prediction | Enabled only by the exact opt-in string `1` |
| Inter residual bundle | Case-insensitive `B`; otherwise A |
| Low-peek lookup | The coefficient decoder's existing process-latched value |
| Logging limit | Captured diagnostic frame limit, excluded from pixel identity |

Reader-mode normalization preserves the existing case distinctions. Null, empty
and exact `shared-coded` share one coded-payload cursor. Exact `coded-flags` uses
two coded-payload cursors; `bitstream` uses two bitstream cursors; `header` and
`legacy-header` use two legacy-header cursors. `header-split` uses a legacy-header
VLC cursor and bitstream flags. Only `split-no-flagskip` is recognized without
case sensitivity; other unknown values use split coded/bitstream cursors with
flag skipping. Lowercasing every mode would change decoding behavior.

Numeric parsing retains the existing current-culture rules. Serialization uses
invariant effective numbers. The bounded, fixed-field `PixelCacheIdentity`
distinguishes automatic rounding from forced zero and includes every captured
pixel setting. Raw text cannot inject identity fields. Logging and localized
display text do not alter pixel identity. The identifier describes options only;
the final cache key must also identify exact source/occurrence content, original
filename, decoder/variant policy, timing recipe and requested dimensions.

Capture reads eight session environment keys once each and obtains low-peek
behavior from the already effective static latch. It never substitutes a fresh
`VID1_LOW_PEEK_MODE` value for that latch. Sequential capture is not an atomic
environment transaction, but the captured combination remains immutable and is
the combination actually used by the decoder. No environment reader or raw
unbounded input strings are retained in the options object.

## Verification boundary

Five new test/fixture files define **128 UNRUN cases**: 97 normalization/identity
cases and 31 coefficient/pipeline cases. The latter use explicit short bit patterns,
expected coefficients and bit positions. A complete synthetic intra macroblock
asserts one successfully decoded block, zero failures, zero recoveries and exact
plane values; separate reconstruction offsets produce distinct expected RGBA
colors. Interleaved sources, backward/forward seeks, reference restore and shared
poster composition check retained settings and owned output. Tests do not mutate
process environment variables.

The source-hashed JSON review records changed/new callables separately from
preserved legacy bodies. Source mapping confirms retained coefficient algorithms
and tables after removing only option parameters, forwarding and fallback guards.
This is source evidence, not compiler, test-runner or pixel execution. Actual
recovery-branch execution, a subprocess check of static initialization, and retail
presentation parity remain open. The existing opt-in intro/credits/atvi hash tests
are unchanged; the canonical external `atvi.vid` fixture is available at 1,821,888
bytes. No private corpus is copied into the checkpoint.

A coordinated isolated build of the `net10.0` test project with locked restore
ended at 05:40:05 UTC on September 13, 2026 with exit 1: `Timed out waiting for
build admission.` It did not reach the SDK. The existing two-slot coordinator
and 4 GiB free-memory requirement were preserved; memory measured 2.997 GiB
before the request and 2.515 GiB after its timeout. The durable exit receipt and
separate output logs are retained under main Shared
`TestOutput/poster-options-build-v1`. Current compilation and test execution
remain unverified.

The original GUI, CLI and prior video tests remain unchanged. No GUI poster or
cache-hit claim is made. Native adoption must retain source leases until thumbnail
workers finish, reject stale work, keep options stable for the in-memory session,
and translate expected poster-profile refusals into unavailable thumbnails.
Archive ownership and duplicate occurrence identity still need adapters; a window
lease alone does not own a separately opened legacy archive backend.
