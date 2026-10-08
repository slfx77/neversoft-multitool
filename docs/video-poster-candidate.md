# Bounded VID1 first-frame processing candidate

This continues milestones 3 and 6 and TB2 of the existing shared foundation.
The baseline is `2312cce8a70f0c04131f4522a844aacded08b142`. The recorded gitlink
identifies the exact Shared implementation. This is a source checkpoint with
unrun acceptance, not a completed video-poster migration.

| Area | Implementation | Consumer integration | Acceptance |
| --- | --- | --- | --- |
| Shared first-frame recipe | One borrowed presentation frame becomes an owned, fitted RGBA image | `Vid1Poster.ReadAsync` invokes the shared implementation through `IVideoSource` | 19 Shared cases authored, unrun |
| Bounded VID1 input | Seekable stream scan retains the first compressed frame and checks the complete tag census | Portable NMT adapter uses the existing VIDH/VIDD parser and decoder | 42 NMT cases authored, unrun; private-corpus and measured memory checks pending |
| Video gallery posters | First-frame primitives only | Existing video-symbol fallback remains in the gallery | Timestamp selection, cache, source leases and GUI lifecycle remain pending |
| Shared table repairs | Reference subscriptions, normalized notification roots and deterministic mixed-string ordering | Adopted through this checkpoint's exact Shared pin and existing native table facade | 10 cases authored, unrun; native interaction pending |

## Processing and ownership

`Vid1PosterReader.Read` borrows a readable, seekable stream, scans from offset zero,
and leaves it open. The owner must prevent concurrent reads or mutation. The reader
checks root/HEAD/FRAM/VIDD extents, header timing/dimensions, declared frame count and
every frame's classification tag. Later compressed bitstreams are skipped; their
syntax is not validated. The first bitstream uses the unchanged full parser's
field interpretation, including its existing partial-frame fallback behavior.

The first VIDD chunk is limited to 16 MiB including its header. Coded dimensions
are limited to 2,048 each and 1,048,576 pixels, before compressed-payload or decoder
allocation. The frame parser still makes its existing bounded payload, bitstream
and coded-payload copies. Decoder planes, reference and macroblock state remain
proportional to admitted dimensions. This eliminates whole-video buffering for
this new path; existing playback/conversion and archive buffering are unchanged.

`Vid1PosterSource` owns one frame's managed decoder and pixels. It starts no audio,
playback worker or native player. It emits the first presentation frame as straight
RGBA, then EOF. It reports no full-video duration and cannot seek. The first-frame
emission matches the existing presentation provider; subsequent reordering is
outside this adapter. The shared recipe copies or fits those borrowed pixels before
the wrapper disposes the adapter. The returned image owns its pixels independently.

Cancellation reaches stream-copy loops, decoder macroblock boundaries and pixel
rows. Underlying synchronous reads, parser copies, recovery probes, fallback
copying and YUV conversion remain cooperative gaps; no latency measurement is
claimed. Canceled in-progress reads consume the one-frame adapter, which callers
must dispose. Reads and disposal are serialized by the caller.

## Compatibility and remaining TB2 work

The full parser now shares one filename/tag classifier with the bounded reader.
Filename overrides, tag votes and long-form tie precedence are preserved. Existing
decoder callers use default uncanceled tokens; recovery and playback
algorithms are unchanged. The original video UI, CLI files and prior video tests
remain unchanged. The CLI preservation check covers all 220 files using the exact
case-sensitive Git path `CLI`.

The accepted seekable-video default remains **10% of duration, capped at one
second**. The first-frame helper covers only the nonseekable/unknown-duration
branch. VID1 already has known timing and existing seeking support; giving this
limited adapter `CanSeek = false` does not satisfy that format's accepted default.
Bounded decoding to the requested timestamp must precede completed gallery adoption.

Persistent cache integration must include actual content and source occurrence,
recipe, requested size and effective decoder options. In particular,
`VID1_LOW_PEEK_MODE` is latched in a static decoder field, while other diagnostic
switches are read dynamically; current environment values alone cannot identify
all effective behavior after an in-process change. Resolve that policy before
persisting posters. Retain the existing 512 MiB application cache owner, source
generations and leases when integrating actual gallery requests.

## Verification

[The source manifest](video-poster-candidate.json) binds physical and normalized
source hashes, 71 preserved legacy method bodies, all existing CLI/UI and prior
video-test files, and the exact source boundary. The corrected receipt includes
339 unchanged files. An earlier 119-file receipt omitted CLI due to a case-sensitive
pathspec mismatch; it remains historical evidence with an explicit correction.

[The scoped callable review](complexity/video-poster-nmt-v1.json) covers 57 new or
modified authored callables, including fixtures. Existing decoder algorithms retain
their prior complexity-review status; optional cancellation additions are reviewed
separately. The Shared poster review covers 26 callables, and table repairs cover 48.

All 71 new cases across these three scopes are **unrun**. Source/hash and parser
checks do not establish compiler, runtime, rendering or memory acceptance. The
synthetic pixel fixture may exercise neutral decoder fallback and cannot substitute
for retained retail-frame comparison. Required native gallery/cache checks, source
replacement, actual builds, published payload correspondence and platform gates
remain outstanding. NMT's stable-release README is unchanged.
