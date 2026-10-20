# Bounded prepared Xbox PCM candidate

**SOURCE ONLY — UNBUILT / UNEXECUTED.** Base NMT checkpoint is
`da98af76676793e4dbe6a1bff5d0486c72c58db8`, exact Shared pin
`15d3458e67a4feb407f10175684ff40049069606`. The five claimed source/test/docs
paths had no intersection with the then-pending SND R2 or native R11 source/proof
guards. That historical check followed referenced qualification-freeze metadata
only; no compiler products were read. The batch is now terminal/returned as
confirmed by root, and this candidate stays dirty and ready for root review.
No SDK, test/discovery, native/GUI, resource/slot/queue, seal,
index, commit or pin action was performed by this source-only candidate.
The five-path claim is recorded in the canonical mailbox.

The test-source deferral is resolved. Its temporary `.cs.pending` name kept the
SND test-only build's default compiler inputs unchanged. After root confirmed
that batch terminal/returned, a verified in-workspace move restored
`tests/NeversoftMultitool.Tests/Core/Formats/Audio/XboxPcmBytePcmTests.cs`.
No copy or byte change occurred: SHA-256 remains
`0274f4caaa945932102eedb241bccd6f26093e96b30d31f10862e4d61bffc448`.
All M6 test paths/ranges now resolve directly to that canonical source; the
`.pending` file is absent. No test exclusion or project edit was introduced.
This restoration does not build or execute the Xbox candidate.

The public byte `XboxPcmDecoder.ConvertToWav` previously decoded all complete
ADPCM blocks into one PCM array. It now wraps the supplied bytes in a noncopying,
non-writable `MemoryStream` and reuses the existing `WriteDecodedBlocks` helper.
No new decoder, Shared API, transaction, snapshot, adapter or owner is introduced.
The public file facade still reads all encoded bytes; the compatibility input
array remains caller-owned and unchanged. Normal source conversion retains its
existing transaction, source/lease retirement and cancellation behavior.

Before any output creation, the byte route retains stem, RIFF and format
admission, then validates every complete block header in original block/channel
order, with step index before reserved byte. The validator is extracted verbatim
from `XboxImaAdpcm.Decode`; public decoding calls it before its original sample
allocation and retains its decoding loop, errors and ignored partial tail.
There is no full PCM predecode merely to validate. A late invalid header still
precedes writer admission, leaves an existing output unchanged and creates no
missing output directory.

After complete header admission and the explicit no-audio result, `Path.Combine`
keeps its original ordering. The existing Shared `WritePcm16` stream overload
validates the WAV format against `Stream.Null` with empty samples, retaining its
exact sample-rate/byte-rate diagnostic before the existing PCM byte cap. The
header-only API's different diagnostic is not substituted. `ValidateSampleCount`
then preserves `Array.MaxLength` PCM-byte admission. Missing-parent creation,
`File.Create` overwrite/truncation, partial output on I/O failure, ordinary error
normalization, filename spelling and `SamplesWritten=1` remain.

The resource-admission change deliberately removes incidental full-array
allocation/overflow failures for enormous decoded extents. Such requests now
reach the existing PCM byte cap without allocating the complete PCM array;
those incidental CLR failure messages are outside the byte-parity guarantee.
This is a bounded-processing repair, separate from ordinary format/output
compatibility.

For B complete encoded blocks, C channels and S=64BC decoded samples, header
preflight is O(BC) time/O(1) space, and conversion remains O(S) time. The existing
window writer keeps up to 18,432 encoded bytes, 65,536 serialized bytes and one
current decoded short array of at most 65,536 bytes: 149,504 bytes of local working
buffers, excluding caller input, stream/runtime state and unreclaimed older
arrays. **Total managed allocations still grow with S**, because the unchanged
decoder allocates a new short array per window. No constant-total-allocation or
process-memory claim/test is made. Output disk is 44+2S bytes. Concurrent mutation
of the caller's array is not frozen; a change after preflight may fail during
direct output and retain a partial file under the existing policy.

The new focused file declares six methods / 19 cases: public-decoder plus Shared
writer parity for varied mono/stereo blocks, multiple windows and hostile
ignored tails; late step/reserved/both-header failures before missing-directory
or existing-target changes, including precedence over stereo writer rate failure;
both actual prepared-operation entry points with a forbidden original opener;
exact writer rate diagnostic before output; parent creation/direct overwrite/
truncation; and ordinary output failure without stage artifacts. Existing codec
golden/header-validation, source conversion and output-stem fixtures are unchanged.
All new cases remain unbuilt/unexecuted. Exact callable ranges, extraction proof
and bounded analytical costs are recorded in the
[scoped M6 review](complexity/xbox-pcm-prepared-bounded-pcm-20261020.json).
