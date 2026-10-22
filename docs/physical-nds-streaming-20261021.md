# Physical Nintendo DS audio streaming

October 21, 2026. Source implementation only: unbuilt, unexecuted and uncommitted.
The public physical NDS audio API now uses the existing full physical snapshot,
content-based STRM/SWAV/HWAS interpretation and bounded PCM producers instead of
complete encoded and decoded arrays. The legacy byte API and codec kernels remain
unchanged. This does not establish real-game, listening or playback acceptance.

## Behavior and ownership

The original input fully captures and closes before format or output admission,
including same-path conversion. Existing Shared snapshot ownership, deletion and
retryable retirement are reused. The physical adapter has a narrow exception
predicate overload so NDS continues returning ordinary I/O/access failures while
invalid path arguments propagate. Its decoder/output wrapper retains the byte
API's existing known exception filter. SND, Xbox PCM and XA keep their existing
broad ordinary-error adapter by calling the original two-argument overload.
Pending ownership always propagates before ordinary error normalization.

The physical NDS wrapper preserves plain filename stems, content dispatch,
foreign/zero-sample skip results, sample geometry and decoded byte limits. It
validates the complete PCM producer into Stream.Null before creating output,
then writes the same producer directly. A malformed late block therefore cannot
truncate a prior WAV. This intentionally decodes twice. A captured temporary
input read failure on the second pass can still leave a partial direct WAV.
Source-based conversion retains its existing transactional output policy.

HWAS's producer now restores its captured header-end offset before each call.
Previously it borrowed the cursor left after the detection prefix, which was
correct for one call but would consume padding after preflight on a second call.
The existing header parser requires that complete 512-byte prefix. STRM and SWAV
already reset their own block/sample coordinates; their implementations are
unchanged. No playback clock, codec revision or loop-synthesis policy changes.

## Explicit costs and limits

Encoded input E uses O(E) delete-on-close processing disk and the existing 64 KiB
capture buffer/hash. Header and codec workspace remain bounded; complete PCM is
not collected. Time is O(E + 2S) for decoded samples S plus container/block
traversal and filesystem costs. This is not a throughput or process-RAM result.
The decoded byte cap is checked before the dry run; oversized decoded requests
now reject without a huge decode/allocation attempt. Explicit snapshot overflow
and temporary-storage failures replace incidental former complete-array failures.
The snapshot's overflow exception can propagate through NDS's narrow input
filter; this resource-limit boundary is recorded separately from normal codec
compatibility and is not an unsupported-codec fallback signal.

Ordinary direct overwrite/truncation and output failure behavior remain. Invalid
late codec data fails before output. Existing temporary-storage, read, flush and
retirement failures are not eliminated, and CPU/filesystem cache/latency are not
bounded by these managed working-buffer claims. No new cancellation guarantee is
added to the synchronous public signature.

## Authored acceptance work

The new physical NDS class declares 17 cases / nine methods. It compares small
STRM, SWAV PCM8, SWAV ADPCM and HWAS WAVs against the unchanged byte API, including
independent nonzero ADPCM samples. It covers a positive-frame malformed late STRM
block, sample-limit rejection without large allocation, foreign/empty skips,
plain stems, input-path errors, same-path conversion, direct truncation and
exclusive handle access. Existing source/CLI tests remain selected.

One regression creates a two-MiB PCM8 SWAV with SetLength and a tiny prefix/tail,
then asserts less than one MiB of synchronous calling-thread managed allocation
and the expected 4,194,348-byte WAV with sparse PCM readback. No complete large
input/output is materialized. These are test expectations, **not executed results**.

The existing unexecuted deck/JAMDAT/physical-audio build preparation is extended
in place. Unchanged whole-cart decoder sweeps remain explicitly NotSelected;
normal bounded oracles are retained. No GUI, native, SDK/test run, package/pin,
release or distribution claim accompanies this source-only slice.

[Current scoped review](complexity/physical-nds-streaming-20261021.json) supersedes
only the changed physical-adapter portion of the earlier
[physical SND/PCM review](complexity/physical-snd-pcm-streaming-20261021.json).
Historical source hashes remain intact; unchanged facade/decoder reviews keep
their narrower scope.
