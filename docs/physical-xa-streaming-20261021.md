# Physical XA conversion with bounded decoding

October 21, 2026. Source-only candidate: unbuilt, unexecuted and uncommitted.
The public physical `XaDecoder.ConvertToWav(path, outputDirectory)` now reuses
NMT's existing bounded XA conversion and owning physical snapshot adapter. It
no longer requires a complete encoded array or complete per-channel PCM lists.
The byte-array API remains unchanged as a legacy comparison reference.

## Reused behavior

`PhysicalWaveConversion` captures the entire original into Shared's existing
bounded delete-on-close snapshot and closes the original cursor before outputs
open. This retains full physical read admission and conversion over the input's
own path. Its already recorded temporary-storage and retryable-retirement
boundaries apply; see [physical SND/PCM scope](physical-snd-pcm-streaming-20261021.md).

`XaStreamConverter` shares its existing format and channel orchestration through
a narrow per-WAV writer callback. Source conversion still uses its existing
transactional writer and protected source path. Physical compatibility conversion
uses a direct writer, preserving original overwrite/truncation and partial-file
behavior. No new decoder, source owner, lease framework or feature flag is added.

Both routes reuse the same existing repeated-subheader discriminator, first
coding byte per channel, ascending channel order, single-file and multi-channel
names, sample counts, raw fallback, decoding histories and PCM kernels. The
physical route keeps a zero result count on ordinary failure even when an earlier
channel has completed. That earlier file remains installed; later channels are
not attempted. Input and decoded byte caps precede output admission. The legacy
`DecodeSectored`, `DecodeRaw` and byte overload are unchanged.

## Costs and limits

- A physical encoded input of extent `E` uses `O(E)` temporary processing disk,
  the existing 64 KiB snapshot copy buffer and a hash pass. The snapshot is
  retired after conversion. Temporary read/write/close failures are new possible
  I/O failures, and a temporary read failure during direct writing can leave a
  partial current WAV. Pending retirement retains its existing owner markers.
- Metadata contains at most 256 channel identities. Conversion uses one sound
  group or normalized sector, reusable PCM/sample windows and per-channel history.
  It rescans sector headers for each selected channel: a conservative time bound
  is `O(C * E + S)` for `C <= 256` channels and `S` decoded samples. This is a
  memory reduction with an explicit reread cost, not a throughput claim.
- Byte-array conversion still retains its supplied input and whole PCM lists.
  Source conversion's transactional behavior is unchanged. No new cancellation
  guarantee is added to the synchronous physical signature.
- These bounds do not measure process RAM, filesystem cache, disk capacity,
  native costs or overall application performance. Arbitrary temporary-storage
  failures and operating-system latency remain external costs.

## Authored checks

The new physical test class declares 11 cases across six methods. Small raw,
mono, stereo and mixed-channel fixtures compare complete WAVs against the
unchanged byte implementation and independently check formats and filenames.
Cases cover first coding-byte precedence, full repeated-subheader admission and
raw/unrecognized fallback, same-path conversion, direct truncation, missing-file
diagnostics and exclusive handle access after return. A blocked later channel
must retain the first completed file, leave a later channel absent and report the
original direct-output error with zero result count.

A separate regression creates a two-MiB raw file with `SetLength` and one
128-byte group, then converts after a tiny warmup. It asserts less than one MiB
of calling-thread managed allocation, a 7,340,076-byte WAV and independent sparse
sample coordinates without loading the full encoded input or output. This check
is authored and **not run**; no allocation result is claimed.

Qualification is folded into the existing unexecuted deck/JAMDAT/physical-audio
preparation. The affected XA stream, preview, byte-kernel and decoder checks plus
one bounded real fixture are selected; no new full-corpus sweep is added.
Builds, tests, audio review, native playback, platform and release gates remain
open. [Scoped callable review](complexity/physical-xa-streaming-20261021.json).
