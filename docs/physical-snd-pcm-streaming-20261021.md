# Physical SND and Xbox PCM input streaming

October 21, 2026. Source implementation only: unbuilt, unexecuted and uncommitted.
This slice closes the complete encoded-array allocation in the public physical
`Thug2PcSndDecoder.ConvertToWav(path, outputDirectory)` and
`XboxPcmDecoder.ConvertToWav(path, outputDirectory)` methods, including their
existing physical fallback in `AudioConversionOperation`. It does not qualify
playback, listening, application acceptance or release readiness.

## Implementation and compatibility

The two path methods reuse the existing `AudioSourceInput.PrepareSnapshot` and
Shared `SeekableInputSnapshot`. The complete input is captured with fixed memory,
and its original cursor closes before format admission or output creation. The
snapshot remains owned through conversion and retires through the existing
`RetireSnapshot` and retirement collector. `PhysicalWaveConversion` is a small
policy adapter; it adds no source, lease, decoder or transaction framework.

A complete capture is necessary for the existing compatibility behavior: the old
methods finished `File.ReadAllBytes` before admitting output, and callers can
replace their original input by giving it a `.wav` name. Reading a still-open
original while truncating that same path would break this case. These methods
therefore use temporary processing storage rather than copying encoded bytes
into one managed array. The temporary snapshot deletes on close; it is not an
evidence copy or backup.

SND retains its complete physical-length discriminator, PCM marker, decoded
byte-count relation, odd-nibble rule and existing stateful decoder. Xbox retains
whole-block truncation, mono/stereo interpretation and every complete block's
header validation before writer-format checks, decoded-size checks, directory
creation or output truncation. Its bounded preflight passes absolute block
indexes to the unchanged `XboxImaAdpcm.ValidateHeaders` implementation.

The byte overloads share only their former direct writer bodies with the new
physical route. They still borrow the supplied array without reopening its
original source. Exact PCM math, WAV headers, sample/byte caps, filename stems,
one-file result counts, direct overwrite/truncation and partial output on writer
failure remain. The already streamed source methods and their transactional
output policy are unchanged. This compatibility slice adds no cancellation to
the existing synchronous public signatures.

## Explicit costs and failure boundaries

- Physical conversion now writes, hashes and rereads an encoded snapshot:
  `O(E)` temporary disk for encoded extent `E`, bounded by `Array.MaxLength`.
  No input-sized managed array is required. Shared captures with its existing
  pooled 64 KiB buffer; temporary storage can fail before output is admitted.
- SND conversion workspace remains at most 147,456 bytes plus fixed owners,
  headers and runtime buffers. Xbox preflight uses at most 65,536 encoded bytes;
  the existing bounded decoder still allocates a small sample array per window.
  This is not a bound on cumulative allocations, process RAM or filesystem cache.
- Ordinary input, codec and output failures keep the existing `ErrorMessage`
  result. A failure carrying pending input/snapshot retirement propagates with
  the existing owner markers instead of discarding a retryable owner. A failed
  final retirement may retain the already completed result in diagnostics.
- Oversized inputs remain capped, but the snapshot's explicit overflow error and
  temporary-storage errors replace incidental complete-array allocation failures.
  External latency, disk availability, mutation through already-open handles and
  operating-system/runtime costs are not eliminated.

## Authored acceptance work

The new `PhysicalSndPcmConversionTests` declares ten cases across five methods.
It supplies independent small SND and Xbox samples, checks exact complete WAV
bytes, direct prior-output truncation, parent creation, same-path conversion,
missing-file diagnostics, released handles and a bad late Xbox block taking
precedence over an invalid writer rate without touching the destination.

Two warmed allocation regressions create eight-MiB physical inputs using
`SetLength`, a tiny audio prefix and one trailing byte. They assert less than
two MiB of calling-thread managed allocation during conversion and exact small
WAV output. They create no eight-MiB fixture array and dispose all fixture files.
These assertions are **authored, not executed**; they are not measured evidence.

The next qualification combines these cases and affected existing SND/Xbox
checks with the pending deck/JAMDAT batch in one serial portable-runtime, tests
and Windows build window. The original prepared batch remains historical and
unexecuted. No SDK/native window is held while CONTROL is active.

The source-bound callable review is
[physical-snd-pcm-streaming-20261021.json](complexity/physical-snd-pcm-streaming-20261021.json).
Historical byte-conversion receipts keep their original source hashes; changing
these facades and writer bodies does not relabel those receipts as current.
