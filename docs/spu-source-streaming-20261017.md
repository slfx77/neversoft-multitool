# SPU source streaming

The current implementation removes complete encoded/PCM preparation from the
extensionless CLI SPU conversion branch and bounds stream stereo detection.
The existing VAG decoder, registered conversion operation and input owner remain
responsible for decoding, publication and retirement. Shared stays pinned to
`9dc5490df1f82923ed7563bda6a2322c495c5a4c`.

DSP probing still precedes SPU conversion. The extensionless SPU request retains
its complete-input read and original encoded-size ceiling before decoding or
creating output; an early end marker cannot hide a failed suffix read. Prepared
bytes keep priority. Conversion does not gain the separate discovery alignment
gate. Existing rates, output planning, names, counts and CLI exits are preserved.

Stream stereo detection retains two minimum and twenty-four maximum complete
chunk pairs, first-end semantics, channel predictors, complete 1,024-sample
absolute-amplitude windows and the original Pearson calculation. It reads through
a 64 KiB encoded window and two bounded envelope arrays, replacing the encoded
prefix, deinterleaved channels and complete PCM arrays. The public byte/span
compatibility detector remains unchanged.

A retained seekable cursor is not an immutable copy of mutable source data.
Decoder work now interleaves with detector reads, so externally timed mutation
or cancellation need not occur at the former wall-clock instant. Deterministic
read boundaries, error identity and request tokens are the qualification targets.
Forward-only preparation can still use temporary disk; native/process memory and
unrelated codec buffers are not covered by calling-thread allocation checks.

The combined seven-runtime/four-test-file batch passed Release/Full portable
and Windows builds and all 159 affected cases, including 45 new cases, with no
skips or failures. The final test build reports 625 warnings and Windows 293;
there are no final changed-file findings. Two initial test-only CA1861 findings
were repaired without changing runtime, literal oracles, cases or allocation
ceilings. The original 159-case pass and diagnostic output remain recorded.

All 25 required source/PE/PDB occurrences and the actual test-deployed application
match the eleven frozen source files. The warmed detector allocates 130,120
calling-thread managed bytes while reading a 4,718,592-byte prefix; the final
CLI measurement is preserved in qualification-summary.json. These observations
do not measure native/process memory. Native GUI/listening, broader archives and
corpus, other platforms and release readiness remain separate.

The current evidence directory is
`../Multitool.Shared/TestOutput/nmt-headerless-vag-streaming-20261017` relative to
the repository root. `source-freeze-r3.json` captures the final test-only cleanup after the
initial qualified runtime freeze; all original records are preserved. No desktop, WSL, publication,
consumer pin change or routine payload copy is part of this batch.
